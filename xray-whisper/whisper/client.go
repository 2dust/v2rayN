package whisper

import (
	"context"
	"crypto/ed25519"
	"crypto/tls"
	"errors"
	"math/rand/v2"
	"net"
	"sync"
	"sync/atomic"
	"time"

	"github.com/apernet/quic-go"
)

const (
	// The client keeps spare queries at the server, so that each answer has a
	// query of its own when more comes down than goes up: these many, and
	// more on a fast download, enough for the answers of spareTime.
	minSpare  = 8
	maxSpare  = 200
	spareTime = 25 * time.Millisecond
	// With nothing coming in for this long, though the server answers a ping
	// every pingEvery, the path or the tunnel is taken for dead: a new socket
	// (a new source port) is tried for the connections in it, and new
	// connections get a new tunnel.
	deadAfter = 5 * time.Second

	tickEvery = 100 * time.Millisecond
	// A tunnel without connections is kept this long for the next one.
	tunnelIdle = 30 * time.Second
)

// DialFunc opens the UDP socket to the server: a connected net.Conn. For Echo
// it is DialEcho that opens one.
type DialFunc func(ctx context.Context) (net.Conn, error)

// Client keeps one tunnel per server, which all connections to it share.
type Client struct {
	mu      sync.Mutex
	tunnels map[string]*slot
}

// slot is where the connections to one server wait for each other: the first
// opens the tunnel, the others use it.
type slot struct {
	sem    chan struct{} // held while a tunnel is being opened
	tunnel *tunnel
}

// Dial opens a connection through the tunnel named key, opening the tunnel
// with dial first when there is none. dial is used again, for the life of the
// tunnel, whenever the path has to be replaced; its context then is not ctx.
func (c *Client) Dial(ctx context.Context, key string, cfg Config, dial DialFunc) (net.Conn, error) {
	c.mu.Lock()
	if c.tunnels == nil {
		c.tunnels = make(map[string]*slot)
	}
	s := c.tunnels[key]
	if s == nil {
		s = &slot{sem: make(chan struct{}, 1)}
		c.tunnels[key] = s
	}
	c.mu.Unlock()

	// A second try covers a tunnel that ended without this end knowing.
	for try := 0; ; try++ {
		select {
		case s.sem <- struct{}{}:
		case <-ctx.Done():
			return nil, ctx.Err()
		}
		t := s.tunnel
		if t == nil || !t.acquire() {
			fresh, err := newTunnel(ctx, cfg, dial)
			if err != nil {
				<-s.sem
				return nil, err
			}
			if t != nil && t.pc.silent() {
				// The server answers, but not in this tunnel: it has restarted.
				// End the connections in it now, so that what uses them can
				// open new ones, rather than when they time out.
				go t.close()
			}
			t = fresh
			s.tunnel = t
		}
		<-s.sem
		stream, err := t.quic.OpenStreamSync(ctx)
		if err == nil {
			return &Conn{Stream: stream, local: tcpAddr(t.pc.LocalAddr()), remote: tcpAddr(t.pc.server), closed: t.release}, nil
		}
		t.release()
		if ctx.Err() != nil || try > 0 {
			return nil, err
		}
		t.close()
	}
}

// tunnel is one QUIC connection to a server.
type tunnel struct {
	pc        *clientConn
	transport *quic.Transport
	quic      *quic.Conn

	mu       sync.Mutex
	conns    int
	idleFrom time.Time
	ended    bool
}

func newTunnel(ctx context.Context, cfg Config, dial DialFunc) (*tunnel, error) {
	d, size, err := cfg.check()
	if err != nil {
		return nil, err
	}
	u, err := dial(ctx)
	if err != nil {
		return nil, err
	}
	setBuffers(u)
	pc := &clientConn{dress: d, dial: dial, server: u.RemoteAddr(), done: make(chan struct{}), in: make(chan packet, 1024)}
	pc.got.Store(time.Now().UnixNano())
	pc.want.Store(minSpare)
	if cfg.Echo {
		pc.stock = &stock{rtt: 300 * time.Millisecond}
	}
	pc.use(u)
	tr := &quic.Transport{Conn: pc}
	start := time.Now()
	q, err := tr.Dial(ctx, pc.server, &tls.Config{
		InsecureSkipVerify: true, // the key is checked instead
		VerifyConnection:   cfg.verify,
		NextProtos:         []string{alpn},
		ServerName:         "localhost",
		MinVersion:         tls.VersionTLS13,
	}, quicConfig(size))
	if err != nil {
		// The socket first: the transport waits for its reader.
		_ = pc.Close()
		_ = tr.Close()
		return nil, err
	}
	if pc.stock != nil {
		pc.stock.mu.Lock()
		pc.stock.rtt = time.Since(start)
		pc.stock.mu.Unlock()
	}
	if cfg.Tune != nil {
		cfg.Tune(q)
	}
	t := &tunnel{pc: pc, transport: tr, quic: q, conns: 1}
	go t.keep()
	return t, nil
}

var errOtherServer = errors.New("whisper: the server has another key than the one expected of it")

// verify checks that the server has the key this client expects. TLS has made
// sure by then that it has the private one of the certificate it shows.
func (c Config) verify(cs tls.ConnectionState) error {
	if c.PublicKey == "" {
		return nil
	}
	want, err := parseKey(c.PublicKey)
	if err != nil {
		return err
	}
	if len(cs.PeerCertificates) > 0 {
		if key, ok := cs.PeerCertificates[0].PublicKey.(ed25519.PublicKey); ok && key.Equal(ed25519.PublicKey(want)) {
			return nil
		}
	}
	return errOtherServer
}

func (t *tunnel) acquire() bool {
	t.mu.Lock()
	defer t.mu.Unlock()
	if t.ended || t.pc.silent() || t.quic.Context().Err() != nil {
		return false
	}
	t.conns++
	return true
}

func (t *tunnel) release() {
	t.mu.Lock()
	t.conns--
	t.idleFrom = time.Now()
	t.mu.Unlock()
}

// keep replaces a dead path and ends the tunnel when it is over or idle.
func (t *tunnel) keep() {
	tick := time.NewTicker(tickEvery)
	defer tick.Stop()
	var replaced time.Time
	for {
		select {
		case <-t.quic.Context().Done():
			t.close()
			return
		case <-tick.C:
		}
		t.mu.Lock()
		busy := t.conns > 0
		if t.conns == 0 && time.Since(t.idleFrom) > tunnelIdle {
			t.ended = true
			t.mu.Unlock()
			t.close()
			return
		}
		t.mu.Unlock()
		t.pc.tick(busy)
		if t.pc.silent() && time.Since(replaced) >= deadAfter {
			replaced = time.Now()
			go t.pc.replace()
		}
	}
}

func (t *tunnel) close() {
	t.mu.Lock()
	t.ended = true
	t.mu.Unlock()
	_ = t.quic.CloseWithError(0, "")
	_ = t.pc.Close()
	_ = t.transport.Close()
}

// clientConn is the path to the server as QUIC sees it. The socket under it
// may be replaced; QUIC does not notice, and the server follows.
type clientConn struct {
	dress  dress
	dial   DialFunc
	server net.Addr
	stock  *stock // Echo's; nil for Whisper, which has spare

	mu     sync.Mutex
	sock   *socket
	closed bool
	done   chan struct{}
	in     chan packet
	got    atomic.Int64 // unixnano of the last packet received
	count  atomic.Int32 // packets received since the last tick
	want   atomic.Int32 // the spare queries to keep at the server

	deadline atomic.Pointer[time.Time]
}

// socket is a UDP socket and the estimate of the queries sent on it that the
// server has not answered.
type socket struct {
	net.Conn
	spare atomic.Int32
	flow  uint32        // Echo: names the socket to the server
	seq   atomic.Uint32 // Echo: the number of the last request
}

type packet struct {
	buf *[packetSize]byte
	n   int
}

func (c *clientConn) use(u net.Conn) bool {
	s := &socket{Conn: u, flow: rand.Uint32()}
	c.mu.Lock()
	if c.closed {
		c.mu.Unlock()
		_ = u.Close()
		return false
	}
	old := c.sock
	c.sock = s
	c.mu.Unlock()
	if old != nil {
		_ = old.Close()
	}
	go c.read(s)
	return true
}

func (c *clientConn) current() *socket {
	c.mu.Lock()
	defer c.mu.Unlock()
	return c.sock
}

func (c *clientConn) replace() {
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	u, err := c.dial(ctx)
	if err != nil {
		return
	}
	setBuffers(u)
	c.use(u)
}

func (c *clientConn) read(s *socket) {
	for {
		buf := packetPool.Get().(*[packetSize]byte)
		n, err := s.Read(buf[:])
		if err != nil {
			packetPool.Put(buf)
			if c.current() != s || errors.Is(err, net.ErrClosed) {
				return
			}
			select {
			case <-c.done:
				return
			case <-time.After(50 * time.Millisecond):
				// "Port unreachable" and the like. If it lasts, keep sees that
				// nothing comes in and has the socket replaced.
				continue
			}
		}
		frame, h, err := c.dress.open(buf[:n], true)
		if err != nil || len(frame) == 0 || c.stock != nil && h.flow != s.flow {
			packetPool.Put(buf)
			continue
		}
		c.got.Store(time.Now().UnixNano())
		c.count.Add(1)
		if c.stock != nil {
			for range c.stock.reply(time.Now(), int(h.stock)) {
				c.query(s, nil)
			}
		} else {
			c.topUp(s)
		}
		p := packet{buf, copy(buf[:], frame)}
		select {
		case c.in <- p:
		case <-c.done:
			return
		}
	}
}

// topUp runs for every packet received: it has used up one query. When the
// stock at the server runs low, it sends empty ones, at most two at a time.
func (c *clientConn) topUp(s *socket) {
	n := s.spare.Add(-1)
	if n < 0 {
		s.spare.Store(0)
		n = 0
	}
	for want, i := c.want.Load(), 0; i < 2 && n < want; i++ {
		c.query(s, nil)
		n++
	}
}

// tick runs every tickEvery; busy says that connections are open. Queries that
// the server has not used within a second or two are of no use to it any more,
// so the estimate of what is in stock shrinks at that rate; and the stock to
// keep follows the download.
func (c *clientConn) tick(busy bool) {
	s := c.current()
	if c.stock != nil {
		if busy {
			for range c.stock.poll(time.Now()) {
				c.query(s, nil)
			}
		}
		return
	}
	n := s.spare.Load()
	s.spare.Store(n - n/10)
	rate := int32(int64(c.count.Swap(0)) * int64(spareTime) / int64(tickEvery))
	c.want.Store(min(max(rate, minSpare), maxSpare))
}

// silent reports that nothing has come in for deadAfter.
func (c *clientConn) silent() bool {
	return time.Since(time.Unix(0, c.got.Load())) >= deadAfter
}

func (c *clientConn) query(s *socket, frame []byte) {
	buf := packetPool.Get().(*[packetSize]byte)
	h := head{id: uint32(newID())}
	first := false
	if c.stock != nil {
		c.stock.request(time.Now())
		seq := s.seq.Add(1)
		first = seq == 1
		h = head{id: s.flow<<16 | seq&0xffff, flow: s.flow}
	} else {
		s.spare.Add(1)
	}
	// An error here is a lost packet, or a path that keep will replace.
	_, _ = s.Write(c.dress.seal(buf[:], h, false, frame))
	packetPool.Put(buf)
	if first { // the server's handshake takes several answers
		for range echoPollBusy {
			c.query(s, nil)
		}
	}
}

func (c *clientConn) WriteTo(b []byte, _ net.Addr) (int, error) {
	select {
	case <-c.done:
		return 0, net.ErrClosed
	default:
	}
	if len(b)+c.dress.overhead() <= packetSize {
		c.query(c.current(), b)
	}
	return len(b), nil
}

func (c *clientConn) ReadFrom(b []byte) (int, net.Addr, error) {
	var expired <-chan time.Time
	if d := c.deadline.Load(); d != nil && !d.IsZero() {
		t := time.NewTimer(time.Until(*d))
		defer t.Stop()
		expired = t.C
	}
	select {
	case p := <-c.in:
		n := copy(b, p.buf[:p.n])
		packetPool.Put(p.buf)
		return n, c.server, nil
	case <-expired:
		return 0, nil, context.DeadlineExceeded
	case <-c.done:
		return 0, nil, net.ErrClosed
	}
}

func (c *clientConn) Close() error {
	c.mu.Lock()
	defer c.mu.Unlock()
	if !c.closed {
		c.closed = true
		close(c.done)
		_ = c.sock.Close()
	}
	return nil
}

func (c *clientConn) LocalAddr() net.Addr               { return c.current().LocalAddr() }
func (c *clientConn) SetReadDeadline(t time.Time) error { c.deadline.Store(&t); return nil }
func (c *clientConn) SetWriteDeadline(time.Time) error  { return nil }
func (c *clientConn) SetDeadline(t time.Time) error     { return c.SetReadDeadline(t) }
