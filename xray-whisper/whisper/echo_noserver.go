//go:build !linux

package whisper

import (
	"errors"
	"net"
	"net/netip"
)

// ListenEcho is for Linux: the system's own answers to pings have to be off.
func ListenEcho(netip.Addr, uint16) (net.PacketConn, error) {
	return nil, errors.New("echo: a server has to run Linux")
}
