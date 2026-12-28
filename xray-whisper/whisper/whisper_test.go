package whisper

import (
	"bytes"
	"context"
	"crypto/rand"
	"encoding/hex"
	"errors"
	"fmt"
	"io"
	mrand "math/rand/v2"
	"net"
	"net/netip"
	"sync"
	"sync/atomic"
	"testing"
	"time"

	"github.com/apernet/quic-go"
	"github.com/xtls/xray-core/transport/internet/hysteria/congestion"
)

// both ends use BBR, as in Xray.
func bbr(c *quic.Conn) { congestion.UseBBR(c, "standard") }

// path is a UDP relay between clients and a server with a delay, a random
// loss and, if set, a rate limit with a short queue, each way.
type path struct {
	t       testing.TB
	front   *net.UDPConn
	server  net.Addr
	delay   time.Duration
	loss    atomic.Uint64 // per million
	rate    int           // bytes per second each way; 0 = no limit
	queue   time.Duration // how long a packet may wait for the rate
	shuffle float64       // the share of packets that arrive late, out of order

	mu    sync.Mutex
	flows map[netip.AddrPort]*net.UDPConn
	next  [2]time.Time
	down  atomic.Int64
	up    atomic.Int64
	seen  func(b []byte, answer bool)
	drop  func(b []byte, answer bool) bool // what a firewall on the way refuses
	lines [2]chan delayed                  // keep the order, as a real path nearly does
	done  chan struct{}
}

type delayed struct {
	at    time.Time
	b     []byte
	write func([]byte)
}

func (p *path) deliver(line chan delayed) {
	for {
		select {
		case <-p.done:
			return
		case d := <-line:
			if w := time.Until(d.at); w > 0 {
				time.Sleep(w)
			}
			d.write(d.b)
		}
	}
}

func newPath(t testing.TB, server net.Addr, delay time.Duration, loss float64, opts ...func(*path)) *path {
	front, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)})
	if err != nil {
		t.Fatal(err)
	}
	setBuffers(front)
	p := &path{t: t, front: front, server: server, delay: delay, flows: map[netip.AddrPort]*net.UDPConn{}, queue: 60 * time.Millisecond, done: make(chan struct{})}
	for _, o := range opts {
		o(p)
	}
	for i := range p.lines {
		p.lines[i] = make(chan delayed, 1<<16)
		go p.deliver(p.lines[i])
	}
	p.loss.Store(uint64(loss * 1e6))
	t.Cleanup(func() {
		front.Close()
		close(p.done)
		p.forget()
	})
	go p.run()
	return p
}

// forget drops every mapping, as a NAT that restarts does.
func (p *path) forget() {
	p.mu.Lock()
	defer p.mu.Unlock()
	for k, c := range p.flows {
		c.Close()
		delete(p.flows, k)
	}
}

func (p *path) pass(b []byte, dir int, write func([]byte)) {
	if p.seen != nil {
		p.seen(b, dir == 1)
	}
	if p.drop != nil && p.drop(b, dir == 1) || mrand.Uint64N(1e6) < p.loss.Load() {
		return
	}
	wait := p.delay
	if p.rate > 0 {
		p.mu.Lock()
		now := time.Now()
		if p.next[dir].Before(now) {
			p.next[dir] = now
		}
		q := p.next[dir].Sub(now)
		if q > p.queue {
			p.mu.Unlock()
			return
		}
		p.next[dir] = p.next[dir].Add(time.Duration(len(b)+28) * time.Second / time.Duration(p.rate))
		p.mu.Unlock()
		wait += q
	}
	d := delayed{time.Now().Add(wait), bytes.Clone(b), write}
	if p.shuffle > 0 && mrand.Float64() < p.shuffle {
		time.AfterFunc(wait+p.delay/4, func() { write(d.b) })
		return
	}
	p.lines[dir] <- d
}

func (p *path) run() {
	buf := make([]byte, 65535)
	for {
		n, from, err := p.front.ReadFromUDPAddrPort(buf)
		if err != nil {
			return
		}
		p.up.Add(int64(n))
		p.mu.Lock()
		out := p.flows[from]
		if out == nil {
			out, err = net.DialUDP("udp4", nil, p.server.(*net.UDPAddr))
			if err != nil {
				p.mu.Unlock()
				return
			}
			setBuffers(out)
			p.flows[from] = out
			go func() {
				b := make([]byte, 65535)
				for {
					n, err := out.Read(b)
					if errors.Is(err, net.ErrClosed) {
						return
					}
					if err != nil {
						continue // "port unreachable": a real path goes on
					}
					p.down.Add(int64(n))
					p.pass(b[:n], 1, func(c []byte) { p.front.WriteToUDPAddrPort(c, from) })
				}
			}()
		}
		p.mu.Unlock()
		p.pass(buf[:n], 0, func(c []byte) { out.Write(c) })
	}
}

func (p *path) dial(context.Context) (net.Conn, error) {
	return net.DialUDP("udp4", nil, p.front.LocalAddr().(*net.UDPAddr))
}

func listen(t testing.TB, cfg Config) *Listener {
	pc, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)})
	if err != nil {
		t.Fatal(err)
	}
	cfg.Tune = bbr
	l, err := Listen(pc, cfg)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { l.Close() })
	return l
}

func serveEcho(l *Listener) {
	for {
		c, err := l.Accept()
		if err != nil {
			return
		}
		go func() {
			defer c.Close()
			io.Copy(c, c)
		}()
	}
}

func dial(t testing.TB, c *Client, p *path, cfg Config) net.Conn {
	ctx, cancel := context.WithTimeout(context.Background(), 20*time.Second)
	defer cancel()
	cfg.Tune = bbr
	conn, err := c.Dial(ctx, "server", cfg, p.dial)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { conn.Close() })
	return conn
}

func echoes(t testing.TB, c net.Conn, size int) {
	t.Helper()
	data := make([]byte, size)
	rand.Read(data)
	c.SetDeadline(time.Now().Add(60 * time.Second))
	go func() {
		c.Write(data)
		c.(interface{ CloseWrite() error }).CloseWrite()
	}()
	got, err := io.ReadAll(c)
	if err != nil {
		t.Fatalf("after %d of %d bytes: %v", len(got), size, err)
	}
	if !bytes.Equal(got, data) {
		t.Fatalf("got %d bytes that differ from the %d sent", len(got), size)
	}
}

func TestStreamsSurviveLossAndReordering(t *testing.T) {
	l := listen(t, Config{})
	go serveEcho(l)
	p := newPath(t, l.Addr(), 10*time.Millisecond, 0.05, func(p *path) { p.shuffle = 0.02 })
	var client Client
	var wg sync.WaitGroup
	for range 8 {
		c := dial(t, &client, p, Config{})
		wg.Add(1)
		go func() {
			defer wg.Done()
			echoes(t, c, 300<<10)
		}()
	}
	wg.Wait()
}

// The server's limits and logs go by the address a user comes from.
func TestAcceptedConnectionHasTheRealAddress(t *testing.T) {
	l := listen(t, Config{})
	var client Client
	conn, err := client.Dial(context.Background(), "k", Config{}, func(context.Context) (net.Conn, error) {
		return net.DialUDP("udp4", nil, l.Addr().(*net.UDPAddr))
	})
	if err != nil {
		t.Fatal(err)
	}
	defer conn.Close()
	conn.Write([]byte("x")) // a stream is there once it has data
	c, err := l.Accept()
	if err != nil {
		t.Fatal(err)
	}
	if c.RemoteAddr().String() != conn.LocalAddr().String() || c.RemoteAddr().Network() != "tcp" {
		t.Fatalf("remote address %v, want %v", c.RemoteAddr(), conn.LocalAddr())
	}
	if c.LocalAddr().String() != l.Addr().String() {
		t.Fatalf("local address %v, want %v", c.LocalAddr(), l.Addr())
	}
}

// A new NAT mapping gives the client a new address; the connection goes on.
func TestConnectionSurvivesANewAddress(t *testing.T) {
	l := listen(t, Config{})
	go serveEcho(l)
	p := newPath(t, l.Addr(), 0, 0)
	var client Client
	c := dial(t, &client, p, Config{})
	say := func(s string) {
		t.Helper()
		c.SetDeadline(time.Now().Add(20 * time.Second))
		if _, err := io.WriteString(c, s); err != nil {
			t.Fatal(err)
		}
		b := make([]byte, len(s))
		if _, err := io.ReadFull(c, b); err != nil || string(b) != s {
			t.Fatalf("%q, %v", b, err)
		}
	}
	say("before")
	p.forget()
	say("after")
}

// When the client's own socket stops working (its port is blocked, or the
// machine moved to another network), a new one takes its place.
func TestDeadPathIsReplaced(t *testing.T) {
	if testing.Short() {
		t.Skip("waits for the path to be given up")
	}
	l := listen(t, Config{})
	go serveEcho(l)
	var blocked atomic.Bool
	var dials atomic.Int32
	var client Client
	c, err := client.Dial(context.Background(), "k", Config{}, func(context.Context) (net.Conn, error) {
		u, err := net.DialUDP("udp4", nil, l.Addr().(*net.UDPAddr))
		if err != nil {
			return nil, err
		}
		if dials.Add(1) == 1 {
			return &blockable{u, &blocked}, nil
		}
		return u, nil
	})
	if err != nil {
		t.Fatal(err)
	}
	defer c.Close()
	b := make([]byte, 5)
	c.SetDeadline(time.Now().Add(40 * time.Second))
	for i, s := range []string{"first", "later"} {
		if i == 1 {
			blocked.Store(true)
		}
		io.WriteString(c, s)
		if _, err := io.ReadFull(c, b); err != nil || string(b) != s {
			t.Fatalf("%q, %v", b, err)
		}
	}
	if dials.Load() < 2 {
		t.Fatal("the socket was not replaced")
	}
}

type blockable struct {
	net.Conn
	blocked *atomic.Bool
}

func (b *blockable) Write(p []byte) (int, error) {
	if b.blocked.Load() {
		return len(p), nil
	}
	return b.Conn.Write(p)
}

// Every packet must read as DNS from end to end, fit the MTU, and every answer
// must carry the ID of a query that went up, almost always one not answered
// before.
func TestPacketsAreWellFormedDNS(t *testing.T) {
	const domain = "static.example.com"
	cfg := Config{Domain: domain, MTU: 1320}
	l := listen(t, cfg)
	go func() {
		c, err := l.Accept()
		if err != nil {
			return
		}
		c.Write(make([]byte, 8<<20))
		c.Close()
	}()
	var mu sync.Mutex
	asked := map[uint16]int{}
	answers, reused, zeros := 0, 0, 0
	seen := func(b []byte, answer bool) {
		mu.Lock()
		defer mu.Unlock()
		if len(b)+28 > 1320 {
			t.Errorf("a packet of %d bytes", len(b)+28)
		}
		id, qr, name, ok := parseDNS(b)
		if !ok || qr != answer || name != domain {
			t.Errorf("not well-formed DNS: qr=%v name=%q ok=%v", qr, name, ok)
		}
		if bytes.Contains(b, make([]byte, 64)) {
			zeros++
		}
		if !answer {
			asked[id]++
			return
		}
		answers++
		if asked[id] <= 0 {
			reused++
		} else {
			asked[id]--
		}
	}
	p := newPath(t, l.Addr(), 15*time.Millisecond, 0, func(p *path) { p.seen, p.rate = seen, 50e6/8 })

	var client Client
	c := dial(t, &client, p, cfg)
	c.Write([]byte("x"))
	if n, err := io.Copy(io.Discard, c); err != nil || n != 8<<20 {
		t.Fatalf("%d bytes, %v", n, err)
	}
	mu.Lock()
	defer mu.Unlock()
	if zeros > 0 {
		t.Errorf("%d packets carried a run of plain zeros", zeros)
	}
	t.Logf("%d answers, %d without a query of their own", answers, reused)
	if reused*10 > answers {
		t.Errorf("%d of %d answers had no query of their own", reused, answers)
	}
}

// parseDNS walks a message record by record and wants every byte used.
func parseDNS(b []byte) (id uint16, qr bool, name string, ok bool) {
	u16 := func(i int) int { return int(b[i])<<8 | int(b[i+1]) }
	if len(b) < 12 || u16(4) != 1 || u16(6) != 0 || u16(8) != 0 || u16(10) != 1 {
		return
	}
	id, qr = uint16(u16(0)), b[2]&0x80 != 0
	i := 12
	for i < len(b) && b[i] != 0 {
		n := int(b[i])
		if n > 63 || i+1+n > len(b) {
			return
		}
		if name != "" {
			name += "."
		}
		name += string(b[i+1 : i+1+n])
		i += 1 + n
	}
	i += 1 + 4
	if i+11 > len(b) || b[i] != 0 || u16(i+1) != 41 {
		return
	}
	rd := u16(i + 9)
	i += 11
	if i+rd != len(b) || u16(i) != 12 || u16(i+2) != rd-4 {
		return
	}
	return id, qr, name, true
}

// Nothing that is not Whisper with this domain gets an answer: the port is
// neither a resolver nor a scanner's find.
func TestStrangersGetNoAnswer(t *testing.T) {
	l := listen(t, Config{})
	c, err := net.DialUDP("udp4", nil, l.Addr().(*net.UDPAddr))
	if err != nil {
		t.Fatal(err)
	}
	defer c.Close()
	other, _ := newCodec("other.example.com")
	ours, _ := newCodec("")
	buf := make([]byte, 2048)
	junk := make([]byte, 1200)
	for _, b := range [][]byte{
		{}, {1}, make([]byte, 12), make([]byte, 600),
		bytes.Clone(other.seal(buf, head{id: 7}, false, junk)),
		bytes.Clone(ours.seal(buf, head{id: 7}, true, junk)),        // an answer
		bytes.Clone(ours.seal(buf, head{id: 7}, false, nil)),        // a spare query of nobody's
		bytes.Clone(ours.seal(buf, head{id: 7}, false, junk))[:600], // cut short
		bytes.Clone(ours.seal(buf, head{id: 7}, false, junk)),       // not QUIC
	} {
		c.Write(b)
	}
	c.SetReadDeadline(time.Now().Add(300 * time.Millisecond))
	if n, err := c.Read(buf); !errors.Is(err, context.DeadlineExceeded) && !isTimeout(err) {
		t.Fatalf("%d bytes came back, %v", n, err)
	}
}

func isTimeout(err error) bool {
	var ne net.Error
	return errors.As(err, &ne) && ne.Timeout()
}

func TestClosedListenerEndsItsConnections(t *testing.T) {
	l := listen(t, Config{})
	go serveEcho(l)
	p := newPath(t, l.Addr(), 0, 0)
	var client Client
	c := dial(t, &client, p, Config{})
	l.Close()
	if _, err := l.Accept(); !errors.Is(err, net.ErrClosed) {
		t.Fatalf("Accept after Close: %v", err)
	}
	pc, err := net.ListenPacket("udp4", l.Addr().String())
	if err != nil {
		t.Fatalf("the port is still taken: %v", err)
	}
	pc.Close()
	c.Close()
}

func TestConfigIsChecked(t *testing.T) {
	for _, c := range []Config{{Domain: "a..b"}, {Domain: "a b.com"}, {MTU: 200}, {MTU: 1250}, {MTU: 9000}, {PublicKey: "short"}, {PrivateKey: "short"}} {
		if c.Validate() == nil {
			t.Errorf("%+v was accepted", c)
		}
	}
	for _, c := range []Config{{}, {Domain: "WWW.Example.com."}, {MTU: 1500}} {
		if err := c.Validate(); err != nil {
			t.Errorf("%+v: %v", c, err)
		}
	}
}

// The two copies of this package (V2bX and v2rayN) must write the same bytes,
// which are also those of Exitnode's fakedns. If this fails after a change, the
// change breaks every client in use.
func TestWireFormatIsStable(t *testing.T) {
	cd, _ := newCodec("")
	frame := []byte("the frame, 0123456789")
	pkt := cd.seal(make([]byte, 2048), head{id: 0xbeef}, false, frame)
	const want = "beef010000010000000000010363646e06616b616d6169036e6574000001000100002904d0000000000019000c0015b403aa44cb05312f8cfe4748514b01c93ab49ea442"
	if got := hex.EncodeToString(pkt); got != want {
		t.Errorf("wire format changed: %s", got)
	}
	got, h, err := cd.open(pkt, false)
	if err != nil || h.id != 0xbeef || !bytes.Equal(got, frame) {
		t.Fatalf("%q %x %v", got, h, err)
	}
}

// Many short connections share one tunnel, and it ends once they are gone.
func TestConnectionsShareATunnel(t *testing.T) {
	l := listen(t, Config{})
	go serveEcho(l)
	p := newPath(t, l.Addr(), 5*time.Millisecond, 0)
	var client Client
	var wg sync.WaitGroup
	for range 200 {
		wg.Add(1)
		go func() {
			defer wg.Done()
			c := dial(t, &client, p, Config{})
			echoes(t, c, 2000)
			c.Close()
			c.Close()
		}()
	}
	wg.Wait()
	tn := client.tunnels["server"].tunnel
	tn.mu.Lock()
	defer tn.mu.Unlock()
	if tn.conns != 0 {
		t.Fatalf("%d connections counted after all were closed", tn.conns)
	}
	p.mu.Lock()
	defer p.mu.Unlock()
	if len(p.flows) != 1 {
		t.Fatalf("%d UDP flows", len(p.flows))
	}
}

// A server that restarts knows nothing of the old tunnel, whether it had the
// time to say so (a node that reloads) or not (one that was killed).
// A client that has the server's key talks to that server and no other.
func TestServerKeyIsChecked(t *testing.T) {
	private, stranger := NewPrivateKey(), NewPrivateKey()
	public, err := PublicKey(private)
	if err != nil {
		t.Fatal(err)
	}
	for name, tc := range map[string]struct {
		server, client string
		ok             bool
	}{
		"the server":          {private, public, true},
		"another server":      {stranger, public, false},
		"one without a key":   {"", public, false},
		"a client that skips": {private, "", true},
	} {
		t.Run(name, func(t *testing.T) {
			l := listen(t, Config{PrivateKey: tc.server})
			go serveEcho(l)
			p := newPath(t, l.Addr(), 0, 0)
			ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
			defer cancel()
			var client Client
			c, err := client.Dial(ctx, "k", Config{PublicKey: tc.client, Tune: bbr}, p.dial)
			if !tc.ok {
				if !errors.Is(err, errOtherServer) {
					t.Fatalf("got %v, want %v", err, errOtherServer)
				}
				return
			}
			if err != nil {
				t.Fatal(err)
			}
			defer c.Close()
			echoes(t, c, 100<<10)
		})
	}
	// Clients carry the key in their links: it must not change with the code.
	if k, err := PublicKey("AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8"); err != nil || k != "A6EHv_POEL4dcN0Y50vAmWfk1jCbpQ1fHdyGZBJVMbg" {
		t.Errorf("public key %s, %v", k, err)
	}
}

func TestServerRestart(t *testing.T) {
	for _, killed := range []bool{false, true} {
		t.Run(fmt.Sprintf("killed=%v", killed), func(t *testing.T) {
			if killed && testing.Short() {
				t.Skip("waits for the tunnel to be given up")
			}
			l := listen(t, Config{})
			go serveEcho(l)
			p := newPath(t, l.Addr(), 0, 0)
			var client Client
			old := dial(t, &client, p, Config{})
			old.Write([]byte("x"))
			io.ReadFull(old, make([]byte, 1))
			if killed {
				p.loss.Store(1e6) // its goodbye is not heard
			}
			l.Close()
			time.Sleep(50 * time.Millisecond)
			pc, err := net.ListenUDP("udp4", l.Addr().(*net.UDPAddr))
			if err != nil {
				t.Fatal(err)
			}
			l2, err := Listen(pc, Config{Tune: bbr})
			if err != nil {
				t.Fatal(err)
			}
			defer l2.Close()
			go serveEcho(l2)
			p.loss.Store(0)
			start := time.Now()
			if killed {
				time.Sleep(deadAfter + time.Second)
			}
			echoes(t, dial(t, &client, p, Config{}), 1000)
			old.SetReadDeadline(time.Now().Add(5 * time.Second))
			if _, err := old.Read(make([]byte, 1)); err == nil || isTimeout(err) && !errors.As(err, new(*quic.IdleTimeoutError)) {
				t.Fatalf("a connection of the old server hangs: %v", err)
			}
			t.Logf("back after %v", time.Since(start).Round(10*time.Millisecond))
		})
	}
}
