//go:build !linux && !windows

package whisper

import (
	"context"
	"errors"
	"net"
	"net/netip"
)

var errNoEcho = errors.New("echo: not on this system yet")

// DialEcho is for Linux, Android and Windows.
func DialEcho(context.Context, netip.AddrPort, EchoOptions) (net.Conn, error) {
	return nil, errNoEcho
}
