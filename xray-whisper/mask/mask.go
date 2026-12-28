// Package whisper is the "whisper" TCP mask: what would have been a TCP
// connection goes inside DNS-shaped UDP packets (common/whisper). The
// transport and what is above it - REALITY, TLS, Vision - do not notice.
//
//	"finalmask": {"tcp": [{"type": "whisper", "settings": {"domain": "cdn.akamai.net", "mtu": 1400, "key": "..."}}]}
//
// The "echo" mask is the same with pings in place of DNS:
//
//	"finalmask": {"tcp": [{"type": "echo", "settings": {"mtu": 1400, "key": "..."}}]}
//
// With the server's public key as "key", the tunnel itself is encrypted and
// authenticated, and VLESS needs no TLS or REALITY inside.
//
// Either replaces the TCP connection, so it has to be the first mask of the list.
package whisper

import (
	"context"
	"fmt"
	"net/netip"

	"github.com/apernet/quic-go"
	"github.com/xtls/xray-core/common/errors"
	"github.com/xtls/xray-core/common/net"
	tunnel "github.com/xtls/xray-core/common/whisper"
	"github.com/xtls/xray-core/transport/internet"
	"github.com/xtls/xray-core/transport/internet/hysteria/congestion"
	"github.com/xtls/xray-core/transport/internet/hysteria/congestion/bbr"
)

var client tunnel.Client

func (c *Config) options(port net.Port) tunnel.Config {
	return tunnel.Config{Echo: c.Echo, Port: uint16(port), Domain: c.Domain, MTU: int(c.Mtu), PublicKey: c.Key, Tune: func(q *quic.Conn) {
		congestion.UseBBR(q, bbr.ProfileStandard)
	}}
}

// Validate reports settings that cannot work, when the config is read.
func (c *Config) Validate() error { return c.options(0).Validate() }

// ReplacesTCP tells FinalMask to open no TCP connection for this mask.
func (c *Config) ReplacesTCP() {}

func (c *Config) WrapConnClient(ctx context.Context, conn net.Conn, dest *net.Destination, dialer *internet.MaskDialer) (net.Conn, error) {
	if conn != nil {
		return nil, errors.New("whisper has to be the first TCP mask")
	}
	server := *dest
	server.Network = net.Network_UDP
	// A tunnel belongs to one outbound: another may leave by another
	// interface or through another proxy.
	key := fmt.Sprintf("%p|%s", c, server)
	values := context.WithoutCancel(ctx)
	open := func(dctx context.Context) (net.Conn, error) {
		// The socket outlives this connection, and is replaced when the path
		// dies; what the dialer reads from the context stays the same.
		uctx, cancel := context.WithCancel(values)
		stop := context.AfterFunc(dctx, cancel)
		pc, addr, err := dialer.DialUDP(uctx, server)
		if !stop() && err == nil {
			_ = pc.Close()
			err = dctx.Err()
		}
		if err != nil {
			cancel()
			return nil, err
		}
		if c.Echo {
			// It was only for the address: names are looked up as for UDP.
			_ = pc.Close()
			cancel()
			return ping(dctx, addr, dialer)
		}
		return &socket{PacketConn: pc, addr: addr, cancel: cancel}, nil
	}
	out, err := client.Dial(ctx, key, c.options(server.Port), open)
	if err != nil {
		return nil, errors.New("whisper: failed to reach ", server).Base(err)
	}
	return out, nil
}

func ping(ctx context.Context, addr net.Addr, dialer *internet.MaskDialer) (net.Conn, error) {
	u, ok := addr.(*net.UDPAddr)
	if !ok {
		return nil, errors.New("echo: no address to ping: ", addr)
	}
	return tunnel.DialEcho(ctx, u.AddrPort(), tunnel.EchoOptions{Interface: dialer.Interface, Control: dialer.Control})
}

func (c *Config) WrapConnServer(_ context.Context, conn net.Conn) (net.Conn, error) { return conn, nil }

// Listen takes UDP on the port that l has, or pings for it, in its place.
func (c *Config) Listen(l net.Listener) (net.Listener, error) {
	addr, ok := l.Addr().(*net.TCPAddr)
	if !ok {
		return nil, errors.New("whisper needs a port, not ", l.Addr())
	}
	var pc net.PacketConn
	var err error
	if c.Echo {
		ip, _ := netip.AddrFromSlice(addr.IP)
		pc, err = tunnel.ListenEcho(ip, uint16(addr.Port))
	} else {
		pc, err = internet.ListenSystemUDP(context.Background(), &net.UDPAddr{IP: addr.IP, Port: addr.Port, Zone: addr.Zone}, nil)
	}
	if err != nil {
		return nil, err
	}
	w, err := tunnel.Listen(pc, c.options(net.Port(addr.Port)))
	if err != nil {
		_ = pc.Close()
		return nil, err
	}
	_ = l.Close()
	return w, nil
}

// socket is a packet connection with one peer, as a net.Conn.
type socket struct {
	net.PacketConn
	addr   net.Addr
	cancel context.CancelFunc
}

func (s *socket) Read(b []byte) (int, error) {
	n, _, err := s.PacketConn.ReadFrom(b)
	return n, err
}
func (s *socket) Write(b []byte) (int, error) { return s.PacketConn.WriteTo(b, s.addr) }
func (s *socket) RemoteAddr() net.Addr        { return s.addr }
func (s *socket) Close() error {
	err := s.PacketConn.Close()
	s.cancel()
	return err
}
