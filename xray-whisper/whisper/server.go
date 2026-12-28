package whisper

import (
	"context"
	"crypto/ed25519"
	"crypto/rand"
	"crypto/tls"
	"crypto/x509"
	"crypto/x509/pkix"
	"math/big"
	"net"
	"net/netip"
	"sync"
	"sync/atomic"
	"time"

	"github.com/apernet/quic-go"
)

// Listener accepts the connections that arrive through Whisper on one UDP
// socket, or through Echo. Packets of any other kind are not answered here.
type Listener struct {
	transport *quic.Transport
	quic      *quic.Listener
	conns     chan net.Conn
	ctx       context.Context
	cancel    context.CancelFunc
	tune      func(*quic.Conn)
	addr      net.Addr
	pc        *serverConn
	once      sync.Once

	mu      sync.Mutex
	tunnels map[*quic.Conn]struct{}
}

// Listen serves Whisper on pc, which it owns once it has returned a Listener.
// For Echo, pc has to come from ListenEcho.
func Listen(pc net.PacketConn, cfg Config) (*Listener, error) {
	d, size, err := cfg.check()
	if err != nil {
		return nil, err
	}
	cert, err := certificate(cfg.PrivateKey)
	if err != nil {
		return nil, err
	}
	setBuffers(pc)
	sc := &serverConn{PacketConn: pc, dress: d, echo: cfg.Echo, peers: make(map[peerKey]*peer), done: make(chan struct{})}
	tr := &quic.Transport{Conn: sc}
	ln, err := tr.Listen(&tls.Config{
		Certificates: []tls.Certificate{cert},
		NextProtos:   []string{alpn},
		MinVersion:   tls.VersionTLS13,
	}, quicConfig(size))
	if err != nil {
		return nil, err
	}
	l := &Listener{transport: tr, quic: ln, conns: make(chan net.Conn), tune: cfg.Tune, addr: pc.LocalAddr(), pc: sc, tunnels: make(map[*quic.Conn]struct{})}
	l.ctx, l.cancel = context.WithCancel(context.Background())
	go sc.sweep()
	go l.accept()
	return l, nil
}

func (l *Listener) accept() {
	for {
		c, err := l.quic.Accept(l.ctx)
		if err != nil {
			return
		}
		if l.tune != nil {
			l.tune(c)
		}
		l.mu.Lock()
		if l.tunnels == nil { // closed meanwhile
			l.mu.Unlock()
			_ = c.CloseWithError(0, "")
			return
		}
		l.tunnels[c] = struct{}{}
		l.mu.Unlock()
		go func() {
			l.streams(c)
			<-c.Context().Done()
			l.mu.Lock()
			delete(l.tunnels, c)
			l.mu.Unlock()
		}()
	}
}

func (l *Listener) streams(c *quic.Conn) {
	for {
		s, err := c.AcceptStream(l.ctx)
		if err != nil {
			return
		}
		// The address is read for each stream: a client may have moved.
		conn := &Conn{Stream: s, local: tcpAddr(l.addr), remote: tcpAddr(c.RemoteAddr())}
		select {
		case l.conns <- conn:
		case <-l.ctx.Done():
			return
		}
	}
}

// Accept waits for the next connection. Its remote address is the client's.
func (l *Listener) Accept() (net.Conn, error) {
	select {
	case c := <-l.conns:
		return c, nil
	case <-l.ctx.Done():
		return nil, net.ErrClosed
	}
}

// Addr is the UDP socket's address, or what stands for it with Echo.
func (l *Listener) Addr() net.Addr { return l.addr }

// Close stops listening and ends every connection. The clients are told, so a
// node that restarts with new settings has them back at once.
func (l *Listener) Close() error {
	l.once.Do(func() {
		l.cancel()
		_ = l.quic.Close()
		l.mu.Lock()
		tunnels := l.tunnels
		l.tunnels = nil
		l.mu.Unlock()
		// Each waits for what it has queued to go out; not one after the other,
		// and with Echo not for pings to answer.
		l.pc.closing.Store(true)
		var wg sync.WaitGroup
		for c := range tunnels {
			wg.Add(1)
			go func() {
				defer wg.Done()
				_ = c.CloseWithError(0, "")
			}()
		}
		wg.Wait()
		_ = l.transport.Close()
		close(l.pc.done)
		_ = l.pc.PacketConn.Close()
	})
	return nil
}

// certificate makes the one QUIC needs. Clients look at its key and nothing
// else, so it says nothing.
func certificate(private string) (tls.Certificate, error) {
	if private == "" {
		private = NewPrivateKey()
	}
	seed, err := parseKey(private)
	if err != nil {
		return tls.Certificate{}, err
	}
	key := ed25519.NewKeyFromSeed(seed)
	t := &x509.Certificate{
		SerialNumber: big.NewInt(1),
		Subject:      pkix.Name{CommonName: "localhost"},
		NotBefore:    time.Now().Add(-24 * time.Hour),
		NotAfter:     time.Now().Add(100 * 365 * 24 * time.Hour),
	}
	der, err := x509.CreateCertificate(rand.Reader, t, t, key.Public(), key)
	if err != nil {
		return tls.Certificate{}, err
	}
	return tls.Certificate{Certificate: [][]byte{der}, PrivateKey: key}, nil
}

// serverConn is the socket as QUIC sees it: Whisper's dress comes off what is
// read and goes on what is written, each answer to a query of that client's.
type serverConn struct {
	net.PacketConn
	dress dress
	echo  bool
	// Set when the listener closes: nothing waits any more.
	closing atomic.Bool

	mu    sync.RWMutex
	peers map[peerKey]*peer
	done  chan struct{}
}

// peerKey is a client's socket: its address, and with Echo its flow, as ICMP
// has no ports.
type peerKey struct {
	addr netip.AddrPort
	flow uint32
}

type peer struct {
	mu      sync.Mutex
	credits credits
	seen    int64    // unixnano
	addr    net.Addr // the client, as QUIC and those above see it
	to      net.Addr // the client, for the socket below

	// Echo: an answer that waits for a request.
	waiting bool
	more    *sync.Cond
}

const (
	peerIdle = 2 * idleTimeout
	// maxPeers bounds what a flood from made-up addresses can take.
	maxPeers = 1 << 16
)

// keyOf takes the address of a packet, or the one QUIC was given for it.
func keyOf(a net.Addr, flow uint32) (peerKey, bool) {
	switch a := a.(type) {
	case *net.UDPAddr:
		ap := a.AddrPort()
		return peerKey{addr: netip.AddrPortFrom(ap.Addr().Unmap(), ap.Port())}, true
	case *echoAddr:
		return peerKey{netip.AddrPortFrom(a.from, 0), flow}, true
	case *echoPeer:
		return peerKey{netip.AddrPortFrom(a.ip, 0), a.flow}, true
	}
	return peerKey{}, false
}

func (c *serverConn) ReadFrom(b []byte) (int, net.Addr, error) {
	for {
		n, addr, err := c.PacketConn.ReadFrom(b)
		if err != nil {
			return 0, addr, err
		}
		frame, h, err := c.dress.open(b[:n], false)
		if err != nil {
			continue
		}
		k, ok := keyOf(addr, h.flow)
		if !ok {
			continue
		}
		c.mu.RLock()
		p := c.peers[k]
		c.mu.RUnlock()
		if p == nil {
			if len(frame) == 0 {
				continue
			}
			c.mu.Lock()
			if p = c.peers[k]; p == nil {
				if len(c.peers) >= maxPeers {
					c.mu.Unlock()
					continue
				}
				p = &peer{addr: addr}
				p.more = sync.NewCond(&p.mu)
				if e, ok := addr.(*echoAddr); ok {
					p.addr = newEchoPeer(e.from, h.flow)
				}
				c.peers[k] = p
			}
			c.mu.Unlock()
		}
		now, limit := time.Now(), creditCap
		if c.echo {
			limit = echoCreditCap
		}
		p.mu.Lock()
		p.seen = now.UnixNano()
		p.credits.add(h.id, millis(now), limit)
		p.to = addr
		if p.waiting {
			p.more.Signal()
		}
		p.mu.Unlock()
		if len(frame) == 0 {
			continue
		}
		return copy(b, frame), p.addr, nil
	}
}

func (c *serverConn) WriteTo(b []byte, addr net.Addr) (int, error) {
	k, ok := keyOf(addr, 0)
	if !ok || len(b)+c.dress.overhead() > packetSize {
		return len(b), nil
	}
	c.mu.RLock()
	p := c.peers[k]
	c.mu.RUnlock()
	if p == nil {
		return len(b), nil // forgotten: there is no query to answer
	}
	h := head{flow: k.flow}
	p.mu.Lock()
	now := millis(time.Now())
	id, fresh := p.credits.take(now)
	if !fresh && c.echo && !c.closing.Load() {
		id = p.wait()
	}
	h.id = id
	if c.echo {
		h.stock = uint16(p.credits.left(now))
	}
	to := p.to
	p.mu.Unlock()
	buf := packetPool.Get().(*[packetSize]byte)
	_, err := c.PacketConn.WriteTo(c.dress.seal(buf[:], h, true, b), to)
	packetPool.Put(buf)
	return len(b), err
}

// echoWait is how long an answer waits for a request that it can answer. Each
// QUIC connection sends from a goroutine of its own, so it holds up this
// client's packets only, and QUIC slows down as for a full link.
const echoWait = 50 * time.Millisecond

// wait returns the ID for an answer when there was no fresh one, with p.mu
// held. In the end the last request is answered once more: many networks let
// that through.
func (p *peer) wait() uint32 {
	if p.waiting { // not from two goroutines
		return p.credits.last
	}
	p.waiting = true
	over := false
	t := time.AfterFunc(echoWait, func() {
		p.mu.Lock()
		over = true
		p.more.Signal()
		p.mu.Unlock()
	})
	defer t.Stop()
	for {
		p.more.Wait()
		if id, fresh := p.credits.take(millis(time.Now())); fresh || over {
			p.waiting = false
			return id
		}
	}
}

func (c *serverConn) sweep() {
	t := time.NewTicker(peerIdle / 4)
	defer t.Stop()
	for {
		select {
		case <-c.done:
			return
		case <-t.C:
		}
		old := time.Now().Add(-peerIdle).UnixNano()
		c.mu.Lock()
		for a, p := range c.peers {
			p.mu.Lock()
			idle := p.seen < old
			p.mu.Unlock()
			if idle {
				delete(c.peers, a)
			}
		}
		c.mu.Unlock()
	}
}
