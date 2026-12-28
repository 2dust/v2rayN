package whisper

import (
	"bytes"
	"context"
	"encoding/binary"
	"errors"
	"fmt"
	"net"
	"net/netip"
	"os"
	"strings"
	"sync"
	"syscall"
	"unsafe"

	"golang.org/x/sys/unix"
)

const echoIgnoreFile = "/proc/sys/net/ipv4/icmp_echo_ignore_all"

var hub struct {
	sync.Mutex
	*echoHub
	users int
}

// ListenEcho takes the server's pings for one node: those to addr (the zero
// Addr stands for every address) with the node's port. All nodes of the
// process share one raw socket. It needs root, or CAP_NET_RAW and a writable
// echoIgnoreFile.
func ListenEcho(addr netip.Addr, port uint16) (net.PacketConn, error) {
	if addr = addr.Unmap(); addr.IsUnspecified() {
		addr = netip.Addr{}
	}
	if addr.IsValid() && !addr.Is4() {
		return nil, errNoIPv4
	}
	hub.Lock()
	defer hub.Unlock()
	if hub.echoHub == nil {
		io, err := newRawEcho()
		if err != nil {
			return nil, err
		}
		hub.echoHub = newEchoHub(io)
	}
	s, err := hub.open(echoNode{addr, port})
	if err != nil {
		return nil, err // another node has it, and with it the hub
	}
	hub.users++
	s.free = func(*echoSocket) {
		hub.Lock()
		defer hub.Unlock()
		if hub.users--; hub.users > 0 {
			return
		}
		hub.echoHub.mu.Lock()
		hub.echoHub.closed = true
		hub.echoHub.mu.Unlock()
		_ = hub.echoHub.io.Close()
		hub.echoHub = nil
	}
	return s, nil
}

// rawEcho is a raw ICMP socket.
type rawEcho struct {
	*net.IPConn
	restore []byte // what to put back into echoIgnoreFile
	oob     sync.Pool
}

func newRawEcho() (*rawEcho, error) {
	c, err := net.ListenIP("ip4:icmp", &net.IPAddr{IP: net.IPv4zero})
	if err != nil {
		return nil, fmt.Errorf("echo: a raw ICMP socket needs root or CAP_NET_RAW: %w", err)
	}
	r := &rawEcho{IPConn: c}
	r.oob.New = func() any { return new([unix.SizeofCmsghdr + unix.SizeofInet4Pktinfo + 8]byte) }
	raw, err := c.SyscallConn()
	if err == nil {
		// Only echo requests, and room for all clients' bursts.
		err = filterICMP(raw, icmpEchoRequest)
		_ = raw.Control(func(fd uintptr) {
			if unix.SetsockoptInt(int(fd), unix.SOL_SOCKET, unix.SO_RCVBUFFORCE, 2*socketBuffer) != nil {
				_ = unix.SetsockoptInt(int(fd), unix.SOL_SOCKET, unix.SO_RCVBUF, 2*socketBuffer)
			}
			if unix.SetsockoptInt(int(fd), unix.SOL_SOCKET, unix.SO_SNDBUFFORCE, socketBuffer) != nil {
				_ = unix.SetsockoptInt(int(fd), unix.SOL_SOCKET, unix.SO_SNDBUF, socketBuffer)
			}
		})
	}
	if err == nil {
		r.restore, err = ignoreEcho()
	}
	if err != nil {
		_ = c.Close()
		return nil, err
	}
	return r, nil
}

// ignoreEcho keeps the system from answering pings, and returns what to write
// back in the end, if anything.
func ignoreEcho() ([]byte, error) {
	before, err := os.ReadFile(echoIgnoreFile)
	if err == nil {
		if before = bytes.TrimSpace(before); string(before) == "1" {
			return nil, nil
		}
		if err = os.WriteFile(echoIgnoreFile, []byte("1"), 0o644); err == nil {
			return before, nil
		}
	}
	return nil, fmt.Errorf("echo: the system answers pings itself and that cannot be turned off here; "+
		"run \"sysctl -w net.ipv4.icmp_echo_ignore_all=1\" (in Docker: --sysctl net.ipv4.icmp_echo_ignore_all=1): %w", err)
}

// filterICMP has the kernel drop every other type of message. It answers for
// nothing: hub and client look at the type again.
func filterICMP(c syscall.RawConn, typ uint) error {
	const icmpFilter = 1 // ICMP_FILTER, at SOL_RAW
	var opt error
	err := c.Control(func(fd uintptr) {
		opt = unix.SetsockoptInt(int(fd), unix.SOL_RAW, icmpFilter, int(int32(^(uint32(1) << typ))))
	})
	return errors.Join(err, opt)
}

func (r *rawEcho) read(b []byte) ([]byte, netip.Addr, netip.Addr, error) {
	var none netip.Addr
	for {
		n, _, _, _, err := r.IPConn.ReadMsgIP(b, nil)
		if err != nil {
			return nil, none, none, err
		}
		if n < 20 || b[0]>>4 != 4 {
			continue
		}
		h := int(b[0]&15) * 4
		if h < 20 || n < h+icmpHeaderLen {
			continue
		}
		return b[h:n], netip.AddrFrom4([4]byte(b[12:16])), netip.AddrFrom4([4]byte(b[16:20])), nil
	}
}

func (r *rawEcho) write(msg []byte, from, to netip.Addr) error {
	oob := r.oob.Get().(*[unix.SizeofCmsghdr + unix.SizeofInet4Pktinfo + 8]byte)
	defer r.oob.Put(oob)
	h := (*unix.Cmsghdr)(unsafe.Pointer(&oob[0]))
	h.Level, h.Type = unix.IPPROTO_IP, unix.IP_PKTINFO
	h.SetLen(unix.CmsgLen(unix.SizeofInet4Pktinfo))
	info := (*unix.Inet4Pktinfo)(unsafe.Pointer(&oob[unix.CmsgLen(0)]))
	*info = unix.Inet4Pktinfo{Spec_dst: from.As4()}
	ip := to.As4()
	_, _, err := r.IPConn.WriteMsgIP(msg, oob[:unix.CmsgSpace(unix.SizeofInet4Pktinfo)], &net.IPAddr{IP: ip[:]})
	return err
}

func (r *rawEcho) Close() error {
	err := r.IPConn.Close()
	if r.restore != nil {
		err = errors.Join(err, os.WriteFile(echoIgnoreFile, r.restore, 0o644))
	}
	return err
}

// DialEcho opens the client's ICMP socket to a server. Its port is not on the
// network: it is what Config.Port has to be. Any user may open a "ping
// socket" where net.ipv4.ping_group_range allows it, as distributions and
// Android set it; elsewhere it takes a raw one, and root.
func DialEcho(ctx context.Context, server netip.AddrPort, opt EchoOptions) (net.Conn, error) {
	server, err := echoServer(server)
	if err != nil {
		return nil, err
	}
	c, err := dialPing(server, opt)
	if err != nil {
		raw, rawErr := dialRaw(ctx, server, opt)
		if rawErr != nil {
			return nil, fmt.Errorf("echo: no ICMP socket: %w; raw: %w. "+
				"Run \"sysctl -w net.ipv4.ping_group_range='0 2147483647'\" to allow pings without root", err, rawErr)
		}
		c = raw
	}
	return &echoClient{Conn: c, server: server}, nil
}

func dialPing(server netip.AddrPort, opt EchoOptions) (net.Conn, error) {
	fd, err := unix.Socket(unix.AF_INET, unix.SOCK_DGRAM|unix.SOCK_CLOEXEC|unix.SOCK_NONBLOCK, unix.IPPROTO_ICMP)
	if err != nil {
		return nil, os.NewSyscallError("socket", err)
	}
	f := os.NewFile(uintptr(fd), "ping")
	defer f.Close() // FileConn duplicates it
	raw, err := f.SyscallConn()
	if err != nil {
		return nil, err
	}
	if err := opt.control("udp4", server, raw); err != nil {
		return nil, err
	}
	if err := unix.Connect(fd, &unix.SockaddrInet4{Addr: server.Addr().As4()}); err != nil {
		return nil, os.NewSyscallError("connect", err)
	}
	return net.FileConn(f)
}

func dialRaw(ctx context.Context, server netip.AddrPort, opt EchoOptions) (net.Conn, error) {
	d := net.Dialer{Control: func(_, _ string, c syscall.RawConn) error {
		if err := filterICMP(c, icmpEchoReply); err != nil {
			return err
		}
		return opt.control("udp4", server, c)
	}}
	c, err := d.DialContext(ctx, "ip4:icmp", server.Addr().String())
	if err != nil {
		return nil, err
	}
	return rawClient{c.(*net.IPConn)}, nil
}

// rawClient reads messages without the IP header that a raw socket shows.
type rawClient struct{ *net.IPConn }

func (c rawClient) Read(b []byte) (int, error) {
	n, err := c.IPConn.Read(b)
	if err != nil || n == 0 {
		return n, err
	}
	return copy(b, b[min(int(b[0]&15)*4, n):n]), nil
}

// control prepares a socket: the caller's settings, and the interface.
func (o EchoOptions) control(network string, server netip.AddrPort, c syscall.RawConn) error {
	if o.Control != nil {
		if err := o.Control(network, server.String(), c); err != nil {
			return err
		}
	}
	name, must := o.Interface, true
	if name == "" {
		name, must = aroundTUN(server.Addr()), false
	}
	if name == "" {
		return nil
	}
	var opt error
	err := errors.Join(c.Control(func(fd uintptr) { opt = unix.BindToDevice(int(fd), name) }), opt)
	if !must {
		return nil // an old kernel wants root for that
	}
	return err
}

// aroundTUN returns the interface that leads to an address when a TUN of
// tunNames is there. sing-box's has a routing table of its own and leaves the
// main one, which this reads, as it was.
func aroundTUN(ip netip.Addr) string {
	present := false
	for _, n := range tunNames {
		if _, err := os.Stat("/sys/class/net/" + n); err == nil {
			present = true
		}
	}
	if !present {
		return ""
	}
	table, err := os.ReadFile("/proc/net/route")
	if err != nil {
		return ""
	}
	return bestRoute(string(table), ip)
}

func bestRoute(table string, ip netip.Addr) string {
	a := ip.As4()
	dst := binary.NativeEndian.Uint32(a[:]) // as the file has them
	best, bits, metric := "", -1, uint32(0)
lines:
	for _, line := range strings.Split(table, "\n")[1:] {
		var name string
		var to, gw, mask, m uint32
		var flags uint32
		var ref, use int
		if n, _ := fmt.Sscanf(line, "%s %x %x %x %d %d %d %x", &name, &to, &gw, &flags, &ref, &use, &m, &mask); n != 8 {
			continue
		}
		if dst&mask != to {
			continue
		}
		for _, t := range tunNames {
			if name == t {
				continue lines
			}
		}
		ones := 0
		for v := mask; v != 0; v &= v - 1 {
			ones++
		}
		if ones > bits || ones == bits && m < metric {
			best, bits, metric = name, ones, m
		}
	}
	return best
}

// echoClient is a client's ICMP socket. A ping socket gets its own identifier
// from the kernel, which sees to the checksum too.
type echoClient struct {
	net.Conn
	server netip.AddrPort
}

func (c *echoClient) RemoteAddr() net.Addr { return net.UDPAddrFromAddrPort(c.server) }

func (c *echoClient) SetReadBuffer(n int) error {
	return c.Conn.(interface{ SetReadBuffer(int) error }).SetReadBuffer(n)
}
func (c *echoClient) SetWriteBuffer(n int) error {
	return c.Conn.(interface{ SetWriteBuffer(int) error }).SetWriteBuffer(n)
}
