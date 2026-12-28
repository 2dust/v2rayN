package whisper

import (
	"bytes"
	"context"
	"encoding/binary"
	"errors"
	"io"
	"net"
	"net/netip"
	"sync"
	"testing"
	"time"
)

// echoOverUDP lets the tests' UDP path carry ICMP messages to a server: the
// port that the path sends from stands for the client's IP address.
type echoOverUDP struct{ *net.UDPConn }

var echoServerIP = netip.MustParseAddr("192.0.2.1")

func (e echoOverUDP) read(b []byte) ([]byte, netip.Addr, netip.Addr, error) {
	n, from, err := e.ReadFromUDPAddrPort(b)
	if err != nil {
		return nil, netip.Addr{}, netip.Addr{}, err
	}
	return b[:n], netip.AddrFrom4([4]byte{10, 0, byte(from.Port() >> 8), byte(from.Port())}), echoServerIP, nil
}

func (e echoOverUDP) write(msg []byte, from, to netip.Addr) error {
	if from != echoServerIP {
		return errors.New("not from the address that was pinged")
	}
	a := to.As4()
	_, err := e.WriteToUDPAddrPort(msg, netip.AddrPortFrom(netip.AddrFrom4([4]byte{127, 0, 0, 1}), uint16(a[2])<<8|uint16(a[3])))
	return err
}

func newTestHub(t testing.TB) (*echoHub, net.Addr) {
	u, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)})
	if err != nil {
		t.Fatal(err)
	}
	setBuffers(u)
	t.Cleanup(func() { u.Close() })
	return newEchoHub(echoOverUDP{u}), u.LocalAddr()
}

func listenEcho(t testing.TB, h *echoHub, cfg Config) *Listener {
	s, err := h.open(echoNode{port: cfg.Port})
	if err != nil {
		t.Fatal(err)
	}
	cfg.Echo, cfg.Tune = true, bbr
	l, err := Listen(s, cfg)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { l.Close() })
	return l
}

// oneReply drops every reply but the first to a request, as strict firewalls
// and Windows do.
func oneReply() func(b []byte, answer bool) bool {
	var mu sync.Mutex
	open := map[uint32]bool{}
	return func(b []byte, answer bool) bool {
		id := binary.BigEndian.Uint32(b[4:8])
		mu.Lock()
		defer mu.Unlock()
		if !answer {
			open[id] = true
			return false
		}
		ok := open[id]
		delete(open, id)
		return !ok
	}
}

func TestEchoSurvivesLossAndOneReplyPerRequest(t *testing.T) {
	h, addr := newTestHub(t)
	cfg := Config{Port: 53}
	go serveEcho(listenEcho(t, h, cfg))
	p := newPath(t, addr, 15*time.Millisecond, 0.02, func(p *path) {
		p.shuffle = 0.02
		drop := oneReply()
		p.drop = func(b []byte, answer bool) bool {
			if typ := map[bool]byte{false: icmpEchoRequest, true: icmpEchoReply}[answer]; b[0] != typ || b[1] != 0 {
				t.Errorf("type %d code %d, answer: %v", b[0], b[1], answer)
			}
			if c := bytes.Clone(b); true {
				c[2], c[3] = 0, 0
				if icmpChecksum(c) != binary.BigEndian.Uint16(b[2:4]) {
					t.Error("bad checksum")
				}
			}
			if len(b)+20 > DefaultMTU {
				t.Errorf("a packet of %d bytes", len(b)+20)
			}
			return drop(b, answer)
		}
	})
	cfg.Echo = true
	var client Client
	var wg sync.WaitGroup
	for range 8 {
		c := dial(t, &client, p, cfg)
		wg.Add(1)
		go func() {
			defer wg.Done()
			echoes(t, c, 1<<20)
		}()
	}
	wg.Wait()
}

// After a silence the server speaks first. It then needs a request that is
// still fresh, or a strict firewall drops what it sends.
func TestEchoServerCanSpeakAfterASilence(t *testing.T) {
	h, addr := newTestHub(t)
	cfg := Config{Port: 53}
	l := listenEcho(t, h, cfg)
	var mu sync.Mutex
	asked := map[uint32]time.Time{}
	p := newPath(t, addr, 20*time.Millisecond, 0, func(p *path) {
		p.drop = func(b []byte, answer bool) bool {
			id := binary.BigEndian.Uint32(b[4:8])
			mu.Lock()
			defer mu.Unlock()
			if !answer {
				asked[id] = time.Now()
				return false
			}
			at, ok := asked[id]
			delete(asked, id)
			return !ok || time.Since(at) > 2*time.Second
		}
	})
	cfg.Echo = true
	c := dial(t, new(Client), p, cfg)
	c.Write([]byte("x"))
	s, err := l.Accept()
	if err != nil {
		t.Fatal(err)
	}
	b := make([]byte, 1)
	io.ReadFull(s, b)
	for range 4 {
		time.Sleep(1700 * time.Millisecond)
		start := time.Now()
		s.Write(b)
		c.SetReadDeadline(time.Now().Add(5 * time.Second))
		if _, err := io.ReadFull(c, b); err != nil {
			t.Fatal(err)
		}
		if d := time.Since(start); d > 150*time.Millisecond {
			t.Errorf("a word from the server took %v on a path of 20 ms", d)
		}
	}
}

func TestEchoConnectionSurvivesANewSocket(t *testing.T) {
	h, addr := newTestHub(t)
	cfg := Config{Port: 7}
	go serveEcho(listenEcho(t, h, cfg))
	p := newPath(t, addr, 5*time.Millisecond, 0)
	cfg.Echo = true
	var client Client
	c := dial(t, &client, p, cfg)
	b := make([]byte, 4)
	for i := range 3 {
		if i > 0 { // another address at the server, and another flow
			p.forget()
			client.tunnels["server"].tunnel.pc.replace()
		}
		c.Write([]byte("word"))
		c.SetReadDeadline(time.Now().Add(10 * time.Second))
		if _, err := io.ReadFull(c, b); err != nil {
			t.Fatal(i, err)
		}
	}
}

// Two nodes of one server and an ordinary ping, all to the same address.
func TestEchoNodesAndPingsAreToldApart(t *testing.T) {
	h, addr := newTestHub(t)
	for port, word := range map[uint16]string{53: "a", 443: "b"} {
		l := listenEcho(t, h, Config{Port: port})
		go func() {
			for {
				c, err := l.Accept()
				if err != nil {
					return
				}
				if a, ok := c.RemoteAddr().(*net.TCPAddr); !ok || a.IP[0] != 10 {
					t.Errorf("the client's address is %v", c.RemoteAddr())
				}
				io.WriteString(c, word)
			}
		}()
	}
	if _, err := h.open(echoNode{port: 53}); err == nil {
		t.Error("two nodes have the same port")
	}
	p := newPath(t, addr, time.Millisecond, 0)
	for port, word := range map[uint16]string{53: "a", 443: "b"} {
		c := dial(t, new(Client), p, Config{Echo: true, Port: port})
		c.Write([]byte("x"))
		b := make([]byte, 1)
		c.SetReadDeadline(time.Now().Add(5 * time.Second))
		if _, err := io.ReadFull(c, b); err != nil || string(b) != word {
			t.Errorf("port %d: %q %v", port, b, err)
		}
	}

	c, _ := p.dial(context.Background())
	defer c.Close()
	nobodys := echoDress{99}.seal(make([]byte, packetSize), head{id: 5, flow: 6}, false, []byte("x"))
	for _, data := range [][]byte{[]byte("abcdefghijklmnopqrstuvwabcdefghi"), nil, make([]byte, 5000), nobodys[8:]} {
		ping := append([]byte{icmpEchoRequest, 0, 0, 0, 0, 1, 0, 9}, data...)
		binary.BigEndian.PutUint16(ping[2:4], icmpChecksum(ping))
		c.Write(ping)
		b := make([]byte, 1<<16)
		c.SetReadDeadline(time.Now().Add(2 * time.Second))
		n, err := c.Read(b)
		if err != nil || b[0] != icmpEchoReply || !bytes.Equal(b[4:n], ping[4:]) || icmpChecksum(b[:n]) != 0 {
			t.Errorf("a ping with %d bytes: %d bytes back, %v", len(data), n, err)
		}
	}
}

func TestEchoFormatIsStable(t *testing.T) {
	d := echoDress{53}
	frame := []byte("the frame, 0123456789")
	want := head{0x0102beef, 0xcafe0001, 7}
	pkt := d.seal(make([]byte, packetSize), want, false, frame)
	for port := range uint16(200) {
		if (echoDress{port}).ours(pkt, false) != (port == 53) {
			t.Errorf("port %d", port)
		}
	}
	if d.ours(pkt, true) {
		t.Error("a request passes for a reply")
	}
	// A system that still answers pings itself sends the request back.
	back := bytes.Clone(pkt)
	back[0] = icmpEchoReply
	if d.ours(back, true) {
		t.Error("a returned request passes for a reply of the server")
	}
	got, h, err := d.open(pkt, false)
	if err != nil || h != want || !bytes.Equal(got, frame) {
		t.Fatalf("%q %x %v", got, h, err)
	}
	fixed := []byte{8, 0, 0, 0, 0, 1, 0, 2, 0xde, 0xad, 0xbe, 0xef, 0x45, 0x63, 0x68, 0x6f, 0, 0, 0, 1, 0, 0, 'o', 'k'}
	mask(fixed[12:], d.seed(0xdeadbeef, false))
	if want := [4]byte{0x44, 0x56, 0x73, 0x71}; [4]byte(fixed[12:16]) != want {
		t.Errorf("wire format changed: %x", fixed[12:16])
	}
}

func TestICMPChecksum(t *testing.T) {
	slow := func(b []byte) uint16 {
		var s uint32
		for i := 0; i < len(b); i += 2 {
			v := uint32(b[i]) << 8
			if i+1 < len(b) {
				v |= uint32(b[i+1])
			}
			s += v
			s = s>>16 + s&0xffff
		}
		return ^uint16(s)
	}
	b := bytes.Repeat([]byte{0xff, 0xfe, 0x80, 1, 7}, 300)
	for n := range b {
		if got, want := icmpChecksum(b[:n]), slow(b[:n]); got != want {
			t.Fatalf("%d bytes: %04x, not %04x", n, got, want)
		}
	}
}

func TestEchoRefusesIPv6(t *testing.T) {
	if _, err := DialEcho(context.Background(), netip.MustParseAddrPort("[2001:db8::1]:53"), EchoOptions{}); !errors.Is(err, errNoIPv4) {
		t.Error(err)
	}
}

// Many clients in the middle of a download must not hold up a server that
// stops.
func TestEchoServerStopsAtOnce(t *testing.T) {
	h, addr := newTestHub(t)
	cfg := Config{Port: 53}
	l := listenEcho(t, h, cfg)
	go func() {
		for {
			c, err := l.Accept()
			if err != nil {
				return
			}
			go c.Write(make([]byte, 64<<20))
		}
	}()
	// Few pings get through, so that the server waits for them.
	p := newPath(t, addr, 5*time.Millisecond, 0)
	cfg.Echo = true
	for range 60 {
		c := dial(t, new(Client), p, cfg)
		c.Write([]byte("x"))
	}
	p.loss.Store(900e3)
	time.Sleep(500 * time.Millisecond)
	start := time.Now()
	l.Close()
	if d := time.Since(start); d > time.Second {
		t.Errorf("closing took %v", d)
	}
}
