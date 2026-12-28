package whisper

import (
	"encoding/binary"
	"errors"
	"fmt"
	"math/rand/v2"
	"net"
	"net/netip"
	"os"
	"sync"
	"syscall"
	"time"
)

// Echo is the other dress of the tunnel: ICMP echo messages - pings - in place
// of DNS over UDP, for networks that leave those alone. It is Exitnode's Echo
// transport. What is inside, and how lost packets are repaired, is the same.
//
// A client's packet is an echo request and the server's is the reply to one of
// them, with its identifier and number, so that NATs let it home. ICMP has no
// ports; what tells the nodes of one server apart is a port number that only
// goes into the scrambling.
//
// Wire format of one message, IPv4 only:
//
//	ICMP header (8): type 8 or 0, code 0, checksum, identifier, number
//	nonce (4): random; what follows is scrambled with it, the port and the
//	           direction
//	tag (4), flow (4), stock (2), frame
//
// An ordinary ping passes for one of ours by the tag once in 4 billion. The
// flow stands for a UDP source port: the client draws one for each socket. The
// ICMP identifier cannot, as Windows gives all programs the same one, and it
// may change on the way.
//
// Windows, and strict firewalls, take one reply for each request and drop any
// other. So the server sends when it has a request to answer, and waits a
// moment when it has none. Each reply says how many it has left, and the
// client keeps enough of them there for the download to double within a round
// trip (stock.go).
const (
	icmpEchoReply   = 0
	icmpEchoRequest = 8
	icmpHeaderLen   = 8

	echoTag      = 0x4563686f // "Echo"
	echoOverhead = icmpHeaderLen + 4 + 4 + 4 + 2
)

var errNoIPv4 = errors.New("echo: only servers with an IPv4 address can be reached")

type echoDress struct{ port uint16 }

func (e echoDress) overhead() int { return echoOverhead }

func (e echoDress) seed(nonce uint32, answer bool) uint64 {
	s := uint64(nonce)<<32 | uint64(e.port)<<8 | 1
	if answer {
		s |= 2
	}
	return s * 0x9e3779b97f4a7c15
}

func (e echoDress) seal(out []byte, h head, answer bool, frame []byte) []byte {
	out[0], out[1], out[2], out[3] = icmpEchoRequest, 0, 0, 0
	if answer {
		out[0] = icmpEchoReply
	}
	binary.BigEndian.PutUint32(out[4:8], h.id)
	nonce := rand.Uint32()
	binary.BigEndian.PutUint32(out[8:12], nonce)
	binary.BigEndian.PutUint32(out[12:16], echoTag)
	binary.BigEndian.PutUint32(out[16:20], h.flow)
	binary.BigEndian.PutUint16(out[20:22], h.stock)
	n := echoOverhead + copy(out[echoOverhead:], frame)
	mask(out[12:n], e.seed(nonce, answer))
	binary.BigEndian.PutUint16(out[2:4], icmpChecksum(out[:n]))
	return out[:n]
}

func (e echoDress) open(pkt []byte, answer bool) (frame []byte, h head, err error) {
	if !e.ours(pkt, answer) {
		return nil, h, errNotWhisper
	}
	mask(pkt[12:], e.seed(binary.BigEndian.Uint32(pkt[8:12]), answer))
	h = head{binary.BigEndian.Uint32(pkt[4:8]), binary.BigEndian.Uint32(pkt[16:20]), binary.BigEndian.Uint16(pkt[20:22])}
	return pkt[echoOverhead:], h, nil
}

// ours tells a message of this node's tunnels, without changing it.
func (e echoDress) ours(pkt []byte, answer bool) bool {
	want := byte(icmpEchoRequest)
	if answer {
		want = icmpEchoReply
	}
	if len(pkt) < echoOverhead || pkt[0] != want || pkt[1] != 0 {
		return false
	}
	var head [8]byte
	copy(head[:], pkt[12:20])
	mask(head[:], e.seed(binary.BigEndian.Uint32(pkt[8:12]), answer))
	return binary.BigEndian.Uint32(head[:4]) == echoTag
}

// icmpChecksum of a message whose own checksum field is zero.
func icmpChecksum(b []byte) uint16 {
	var s uint64
	for ; len(b) >= 4; b = b[4:] {
		s += uint64(binary.BigEndian.Uint32(b))
	}
	if len(b) >= 2 {
		s += uint64(binary.BigEndian.Uint16(b)) << 16
		b = b[2:]
	}
	if len(b) == 1 {
		s += uint64(b[0]) << 24
	}
	s = s>>32 + s&0xffffffff
	s = s>>32 + s&0xffffffff
	s = s>>16 + s&0xffff
	s = s>>16 + s&0xffff
	return ^uint16(s)
}

// echoAddr is where a message came from and which of the server's addresses it
// was sent to: the reply has to come from that one.
type echoAddr struct{ from, to netip.Addr }

func (a *echoAddr) Network() string { return "icmp" }
func (a *echoAddr) String() string  { return a.from.String() }

// echoPeer is a client as QUIC sees it.
type echoPeer struct {
	ip   netip.Addr
	flow uint32
	name string
}

func newEchoPeer(ip netip.Addr, flow uint32) *echoPeer {
	return &echoPeer{ip, flow, fmt.Sprintf("%s#%08x", ip, flow)}
}

func (a *echoPeer) Network() string { return "icmp" }
func (a *echoPeer) String() string  { return a.name }

// echoIO reads and writes ICMP messages: the raw socket of a server.
type echoIO interface {
	// read returns the next echo request and its addresses. It aliases b.
	read(b []byte) (msg []byte, from, to netip.Addr, err error)
	write(msg []byte, from, to netip.Addr) error
	Close() error
}

// echoHub is the one reader of a server's echo requests, which hands each node
// its own. The system's answers to pings are turned off for it, as they would
// send every client its upload back in place of an answer; so it answers the
// ordinary ones itself.
type echoHub struct {
	io     echoIO
	mu     sync.RWMutex
	nodes  map[echoNode]*echoSocket
	closed bool

	tokens float64 // the ordinary pings that may be answered now
	last   time.Time
}

// echoNode tells the nodes of a server apart; the zero address stands for all.
type echoNode struct {
	addr netip.Addr
	port uint16
}

// Ordinary pings answered a second, so that a flood is not returned in full.
const pingAnswers = 1000

func newEchoHub(io echoIO) *echoHub {
	h := &echoHub{io: io, nodes: make(map[echoNode]*echoSocket), last: time.Now()}
	go h.run()
	return h
}

func (h *echoHub) run() {
	buf := make([]byte, 1<<16)
	for {
		msg, from, to, err := h.io.read(buf)
		if err != nil {
			h.mu.RLock()
			closed := h.closed
			h.mu.RUnlock()
			if closed || errors.Is(err, net.ErrClosed) {
				return
			}
			time.Sleep(50 * time.Millisecond)
			continue
		}
		if len(msg) < icmpHeaderLen || msg[0] != icmpEchoRequest {
			continue
		}
		if s := h.owner(msg, to); s != nil {
			s.put(msg, from, to)
			continue
		}
		h.answerPing(msg, from, to)
	}
}

func (h *echoHub) owner(msg []byte, to netip.Addr) *echoSocket {
	if len(msg) > packetSize {
		return nil
	}
	h.mu.RLock()
	defer h.mu.RUnlock()
	for k, s := range h.nodes {
		if (!k.addr.IsValid() || k.addr == to) && s.dress.ours(msg, false) {
			return s
		}
	}
	return nil
}

func (h *echoHub) answerPing(msg []byte, from, to netip.Addr) {
	if to.IsMulticast() || to == netip.AddrFrom4([4]byte{255, 255, 255, 255}) {
		return
	}
	now := time.Now()
	h.tokens = min(pingAnswers, h.tokens+now.Sub(h.last).Seconds()*pingAnswers)
	h.last = now
	if h.tokens < 1 {
		return
	}
	h.tokens--
	msg[0], msg[2], msg[3] = icmpEchoReply, 0, 0
	binary.BigEndian.PutUint16(msg[2:4], icmpChecksum(msg))
	// Not from a broadcast address: the system refuses that.
	_ = h.io.write(msg, to, from)
}

func (h *echoHub) open(node echoNode) (*echoSocket, error) {
	h.mu.Lock()
	defer h.mu.Unlock()
	for k := range h.nodes {
		if k.port == node.port && (k.addr == node.addr || !k.addr.IsValid() || !node.addr.IsValid()) {
			return nil, errors.New("echo: another node of this server has the same port")
		}
	}
	s := &echoSocket{hub: h, node: node, dress: echoDress{node.port}, in: make(chan echoPacket, 4096), done: make(chan struct{}), stop: make(chan struct{}, 1)}
	h.nodes[node] = s
	return s, nil
}

// echoSocket is one node's share of the hub, as a packet connection.
type echoSocket struct {
	hub   *echoHub
	node  echoNode
	dress echoDress
	in    chan echoPacket
	done  chan struct{}
	once  sync.Once
	free  func(*echoSocket) // gives up the hub when it was the last

	// QUIC sets a deadline for one thing only, to have ReadFrom return at once.
	stop chan struct{}
}

type echoPacket struct {
	packet
	addr *echoAddr
}

func (s *echoSocket) put(msg []byte, from, to netip.Addr) {
	buf := packetPool.Get().(*[packetSize]byte)
	p := echoPacket{packet{buf, copy(buf[:], msg)}, &echoAddr{from, to}}
	select {
	case s.in <- p:
	default: // as a full socket buffer does
		packetPool.Put(buf)
	}
}

func (s *echoSocket) ReadFrom(b []byte) (int, net.Addr, error) {
	select {
	case p := <-s.in:
		n := copy(b, p.buf[:p.n])
		packetPool.Put(p.buf)
		return n, p.addr, nil
	case <-s.stop:
		return 0, nil, os.ErrDeadlineExceeded
	case <-s.done:
		return 0, nil, net.ErrClosed
	}
}

func (s *echoSocket) WriteTo(b []byte, addr net.Addr) (int, error) {
	a, ok := addr.(*echoAddr)
	if !ok {
		return 0, errNoIPv4
	}
	select {
	case <-s.done:
		return 0, net.ErrClosed
	default:
	}
	return len(b), s.hub.io.write(b, a.to, a.from)
}

func (s *echoSocket) Close() error {
	s.once.Do(func() {
		close(s.done)
		s.hub.mu.Lock()
		delete(s.hub.nodes, s.node)
		s.hub.mu.Unlock()
		if s.free != nil {
			s.free(s)
		}
	})
	return nil
}

func (s *echoSocket) LocalAddr() net.Addr {
	ip := net.IPv4zero
	if s.node.addr.IsValid() {
		ip = s.node.addr.AsSlice()
	}
	return &net.UDPAddr{IP: ip, Port: int(s.node.port)}
}

func (s *echoSocket) SetReadDeadline(t time.Time) error {
	if !t.IsZero() && !t.After(time.Now()) {
		select {
		case s.stop <- struct{}{}:
		default:
		}
	}
	return nil
}
func (s *echoSocket) SetDeadline(t time.Time) error    { return s.SetReadDeadline(t) }
func (s *echoSocket) SetWriteDeadline(time.Time) error { return nil }

// EchoOptions are for the client's ICMP socket.
type EchoOptions struct {
	// Interface is the network interface to leave by; "" = the system's choice.
	Interface string
	// Control is called with the socket before it is used, as net.Dialer's.
	// Windows has no socket to give it.
	Control func(network, address string, c syscall.RawConn) error
}

// echoServer returns what is taken for the server's address: ICMP has no port.
func echoServer(server netip.AddrPort) (netip.AddrPort, error) {
	ip := server.Addr().Unmap()
	if !ip.Is4() {
		return server, errNoIPv4
	}
	return netip.AddrPortFrom(ip, server.Port()), nil
}

// v2rayN's TUN adapters. Unlike UDP, pings that these take in do not come out
// again towards the server, so Echo has to go past them.
var tunNames = []string{"singbox_tun", "xray_tun"}
