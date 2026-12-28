//go:build linux || windows

package whisper

import (
	"net"
	"net/netip"
)

// echoClient is a client's ICMP socket. A Linux ping socket gets its own
// identifier from the kernel, which sees to the checksum too.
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

// rawClient reads messages without the IP header that a raw socket shows.
type rawClient struct{ *net.IPConn }

func (c rawClient) Read(b []byte) (int, error) {
	n, err := c.IPConn.Read(b)
	if err != nil || n == 0 {
		return n, err
	}
	return copy(b, b[min(int(b[0]&15)*4, n):n]), nil
}
