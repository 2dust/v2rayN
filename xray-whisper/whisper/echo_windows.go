package whisper

import (
	"cmp"
	"context"
	"encoding/binary"
	"fmt"
	"net"
	"net/netip"
	"slices"
	"syscall"
	"unsafe"

	"golang.org/x/sys/windows"
)

// On Windows, Echo uses a raw ICMP socket. That one kind is open to every user,
// not to administrators only, and the firewall lets the replies in. The system's
// ping API (IcmpSendEcho2Ex) was tried: with thousands of pings in the air it
// takes 0.1 to 0.2 ms for each, which is 40 to 70 Mbit/s.

var (
	iphlpapi          = windows.NewLazySystemDLL("iphlpapi.dll")
	getIPForwardTable = iphlpapi.NewProc("GetIpForwardTable")
	getBestRoute      = iphlpapi.NewProc("GetBestRoute")
)

const ipUnicastIf = 31 // IP_UNICAST_IF

// DialEcho opens the client's ICMP socket to a server. Its port is not on the
// network: it is what Config.Port has to be.
func DialEcho(ctx context.Context, server netip.AddrPort, opt EchoOptions) (net.Conn, error) {
	server, err := echoServer(server)
	if err != nil {
		return nil, err
	}
	d := net.Dialer{Control: func(_, _ string, c syscall.RawConn) error {
		if opt.Control == nil {
			return nil
		}
		return opt.Control("udp4", server.String(), c)
	}}
	i, err := echoInterface(server.Addr(), opt.Interface)
	if err != nil {
		return nil, err
	}
	if i != nil {
		source, err := addressOf(i)
		if err != nil {
			return nil, fmt.Errorf("echo: interface %s: %w", i.Name, err)
		}
		// Windows sends by the interface that has the sender's address.
		d.LocalAddr = &net.IPAddr{IP: source}
		prepare := d.Control
		d.Control = func(network, address string, c syscall.RawConn) error {
			if err := prepare(network, address, c); err != nil {
				return err
			}
			return c.Control(func(fd uintptr) {
				var index [4]byte // in network order
				binary.BigEndian.PutUint32(index[:], uint32(i.Index))
				_ = windows.SetsockoptInt(windows.Handle(fd), windows.IPPROTO_IP, ipUnicastIf, int(binary.NativeEndian.Uint32(index[:])))
			})
		}
	}
	c, err := d.DialContext(ctx, "ip4:icmp", server.Addr().String())
	if err != nil {
		return nil, fmt.Errorf("echo: no ICMP socket: %w", err)
	}
	return &echoClient{Conn: rawClient{c.(*net.IPConn)}, server: server}, nil
}

// echoInterface returns the interface to leave by; nil is Windows' choice.
func echoInterface(server netip.Addr, name string) (*net.Interface, error) {
	if name == "" {
		return aroundTUN(server), nil
	}
	i, err := net.InterfaceByName(name)
	if err != nil {
		return nil, fmt.Errorf("echo: interface %s: %w", name, err)
	}
	return i, nil
}

func addressOf(i *net.Interface) (net.IP, error) {
	addrs, err := i.Addrs()
	if err != nil {
		return nil, err
	}
	for _, a := range addrs {
		if p, ok := a.(*net.IPNet); ok && p.IP.To4() != nil && !p.IP.IsLinkLocalUnicast() {
			return p.IP.To4(), nil
		}
	}
	return nil, errNoIPv4
}

// forwardRow is MIB_IPFORWARDROW. Addresses have their bytes in order in
// memory.
type forwardRow struct {
	dest, mask, policy, nextHop, index, kind, proto, age, nextAS uint32
	metric                                                       [5]uint32 // the interface's included
}

// aroundTUN returns the best interface to an address but the TUNs of tunNames,
// when Windows would send there by one of them, and nil otherwise.
func aroundTUN(ip netip.Addr) *net.Interface {
	tuns := map[uint32]bool{}
	for _, name := range tunNames {
		if i, err := net.InterfaceByName(name); err == nil {
			tuns[uint32(i.Index)] = true
		}
	}
	if len(tuns) == 0 {
		return nil
	}
	a := ip.As4()
	dst := binary.NativeEndian.Uint32(a[:])
	var best forwardRow
	if r, _, _ := getBestRoute.Call(uintptr(dst), 0, uintptr(unsafe.Pointer(&best))); r == 0 && !tuns[best.index] {
		return nil
	}
	rows := slices.DeleteFunc(forwardTable(), func(r forwardRow) bool { return tuns[r.index] || dst&r.mask != r.dest })
	slices.SortStableFunc(rows, func(a, b forwardRow) int {
		// The longer mask first, then the smaller metric.
		return cmp.Or(cmp.Compare(prefixLen(b.mask), prefixLen(a.mask)), cmp.Compare(a.metric[0], b.metric[0]))
	})
	for _, r := range rows {
		if i, err := net.InterfaceByIndex(int(r.index)); err == nil {
			if _, err := addressOf(i); err == nil {
				return i
			}
		}
	}
	return nil
}

func prefixLen(mask uint32) int {
	n := 0
	for ; mask != 0; mask &= mask - 1 {
		n++
	}
	return n
}

func forwardTable() []forwardRow {
	size := uint32(1 << 15)
	for range 5 { // it may grow between the calls
		buf := make([]uint32, size/4+1)
		switch r, _, _ := getIPForwardTable.Call(uintptr(unsafe.Pointer(&buf[0])), uintptr(unsafe.Pointer(&size)), 0); windows.Errno(r) {
		case windows.ERROR_SUCCESS:
			return slices.Clone(unsafe.Slice((*forwardRow)(unsafe.Pointer(&buf[1])), buf[0]))
		case windows.ERROR_INSUFFICIENT_BUFFER:
		default:
			return nil
		}
	}
	return nil
}
