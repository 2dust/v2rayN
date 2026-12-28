package whisper

import (
	"errors"
	"net"
	"sync"
	"time"

	"github.com/apernet/quic-go"
)

const (
	// DefaultMTU is the largest IP packet Whisper puts on the network. Below
	// 1500 on purpose: mobile carriers and tunnels on the way take some.
	DefaultMTU = 1400
	MaxMTU     = 1500

	alpn = "whisper/1"

	// NATs give UDP to port 53 very short timeouts: a lookup is over in a
	// moment. While a tunnel is open, something goes out this often.
	pingEvery = 2 * time.Second
	// A tunnel whose other end is silent for this long is over.
	idleTimeout = 30 * time.Second

	// Windows for 400 Mbit/s at a 160 ms round trip. They are reached only by
	// a connection that is that fast.
	streamWindow = 8 << 20
	tunnelWindow = 20 << 20

	// Connections one client may have open at a time.
	maxStreams = 4096

	socketBuffer = 4 << 20
	packetSize   = 2048
)

// Config is what the two ends of a tunnel must know. The domain must be the
// same on both.
type Config struct {
	Domain string // the name the queries ask for; "" = DefaultDomain
	MTU    int    // the largest IP packet to put on the network; 0 = DefaultMTU

	// Echo dresses the packets as pings instead of DNS (echo.go). There is no
	// domain then. Port tells the nodes of a server apart and must be the same
	// on both ends.
	Echo bool
	Port uint16

	// PrivateKey is the server's key; "" = a new one at each start, which
	// clients cannot check.
	PrivateKey string
	// PublicKey is the key the client expects of the server; "" = any. Without
	// it, what runs inside has to settle who the server is.
	PublicKey string

	// Tune, if set, is called with each QUIC connection before it carries
	// anything. It is there to set the congestion control: quic-go's own is
	// not made for paths that lose packets.
	Tune func(*quic.Conn)
}

// check returns the dress and the largest QUIC packet.
func (c Config) check() (dress, uint16, error) {
	var d dress = echoDress{c.Port}
	headers := 20 // IPv4's; ICMP's is the dress's own
	if !c.Echo {
		cd, err := newCodec(c.Domain)
		if err != nil {
			return nil, 0, err
		}
		// The outer headers are counted for IPv6.
		d, headers = cd, 40+8
	}
	for _, k := range []string{c.PrivateKey, c.PublicKey} {
		if k != "" {
			if _, err := parseKey(k); err != nil {
				return nil, 0, err
			}
		}
	}
	mtu := c.MTU
	if mtu == 0 {
		mtu = DefaultMTU
	}
	size := mtu - headers - d.overhead()
	if mtu > MaxMTU || size < 1200 { // QUIC takes no less
		return nil, 0, errors.New("whisper: the mtu must be between 1300 and 1500, and more than 1300 with a long domain")
	}
	return d, uint16(size), nil
}

// Validate reports whether a configuration can be used.
func (c Config) Validate() error { _, _, err := c.check(); return err }

func quicConfig(size uint16) *quic.Config {
	return &quic.Config{
		HandshakeIdleTimeout:           8 * time.Second,
		MaxIdleTimeout:                 idleTimeout,
		KeepAlivePeriod:                pingEvery,
		InitialPacketSize:              size,
		DisablePathMTUDiscovery:        true, // the size is the configured one
		InitialStreamReceiveWindow:     1 << 20,
		MaxStreamReceiveWindow:         streamWindow,
		InitialConnectionReceiveWindow: 2 << 20,
		MaxConnectionReceiveWindow:     tunnelWindow,
		MaxIncomingStreams:             maxStreams,
		MaxIncomingUniStreams:          -1,
	}
}

func setBuffers(c any) {
	if b, ok := c.(interface {
		SetReadBuffer(int) error
		SetWriteBuffer(int) error
	}); ok {
		// Best effort: the system may allow less.
		_ = b.SetReadBuffer(socketBuffer)
		_ = b.SetWriteBuffer(socketBuffer)
	}
}

// Buffers are reused: one is needed for every packet sent.
var packetPool = sync.Pool{New: func() any { return new([packetSize]byte) }}

// Conn is one stream, under the addresses of the network it crosses.
type Conn struct {
	*quic.Stream
	local, remote net.Addr
	closed        func() // client only
	once          sync.Once
}

func (c *Conn) LocalAddr() net.Addr  { return c.local }
func (c *Conn) RemoteAddr() net.Addr { return c.remote }

// CloseWrite ends this side's data; the other's still comes.
func (c *Conn) CloseWrite() error { return c.Stream.Close() }

// Close ends both directions. What was written before is still delivered.
func (c *Conn) Close() error {
	c.Stream.CancelRead(0)
	err := c.Stream.Close()
	if c.closed != nil {
		c.once.Do(c.closed)
	}
	return err
}

// tcpAddr gives a UDP address the type that callers expect of a stream.
func tcpAddr(a net.Addr) net.Addr {
	if e, ok := a.(*echoPeer); ok {
		return &net.TCPAddr{IP: e.ip.AsSlice(), Port: int(uint16(e.flow))}
	}
	if u, ok := a.(*net.UDPAddr); ok {
		ip := u.IP
		if v4 := ip.To4(); v4 != nil {
			ip = v4
		}
		return &net.TCPAddr{IP: ip, Port: u.Port, Zone: u.Zone}
	}
	return a
}
