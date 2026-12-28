package whisper

import (
	"context"
	"encoding/binary"
	"errors"
	"fmt"
	"net"
	"net/netip"
	"os"
	"runtime"
	"slices"
	"sync"
	"sync/atomic"
	"time"
	"unsafe"

	"golang.org/x/sys/windows"
)

// On Windows pings go through the IP Helper API, as ping.exe's do. Unlike a raw
// socket it needs no administrator and no firewall rule. It hands over one
// reply for each request, within a time to be named.

var (
	iphlpapi            = windows.NewLazySystemDLL("iphlpapi.dll")
	icmpCreateFile      = iphlpapi.NewProc("IcmpCreateFile")
	icmpCloseHandle     = iphlpapi.NewProc("IcmpCloseHandle")
	icmpSendEcho2Ex     = iphlpapi.NewProc("IcmpSendEcho2Ex")
	icmpParseReplies    = iphlpapi.NewProc("IcmpParseReplies")
	getIPForwardTable   = iphlpapi.NewProc("GetIpForwardTable")
	getBestRoute        = iphlpapi.NewProc("GetBestRoute")
	kernel32            = windows.NewLazySystemDLL("kernel32.dll")
	waitForSingleObject = kernel32.NewProc("WaitForSingleObjectEx")
)

const (
	// How long Windows waits for the reply to a request: what the server still
	// answers (creditMaxAge), and a round trip.
	pingTimeout = 2500 * time.Millisecond
	// The most requests in the air at a time.
	pingsAtOnce = 32768
	// The most that wait to be sent, as in a socket's buffer.
	pingQueue = 2048

	// An icmpReply, the data, an ICMP error (8) and an IO_STATUS_BLOCK (16).
	replyBuffer = 2048
)

// icmpReply is ICMP_ECHO_REPLY.
type icmpReply struct {
	addr, status, roundTrip uint32
	size, reserved          uint16
	data                    uintptr
	ttl, tos, flags, optLen uint8
	opt                     uintptr
}

// DialEcho starts pinging a server. Its port is not on the network: it is what
// Config.Port has to be.
func DialEcho(_ context.Context, server netip.AddrPort, opt EchoOptions) (net.Conn, error) {
	server, err := echoServer(server)
	if err != nil {
		return nil, err
	}
	var source netip.Addr // none: Windows chooses
	if opt.Interface != "" {
		i, err := net.InterfaceByName(opt.Interface)
		if err == nil {
			source, err = addressOf(i)
		}
		if err != nil {
			return nil, fmt.Errorf("echo: interface %s: %w", opt.Interface, err)
		}
	} else {
		source = aroundTUN(server.Addr())
	}
	c := &pinger{
		server: server, source: source,
		out: make(chan packet, pingQueue), in: make(chan packet, pingQueue),
		done: make(chan struct{}),
	}
	if c.wake, err = windows.CreateEvent(nil, 0, 0, nil); err != nil {
		return nil, os.NewSyscallError("CreateEvent", err)
	}
	started := make(chan error)
	go c.run(started)
	if err := <-started; err != nil {
		return nil, err
	}
	return c, nil
}

// pinger is a client's ICMP "socket". One thread sends the requests and has
// their replies called into it while it waits (APCs).
type pinger struct {
	server netip.AddrPort
	source netip.Addr
	out    chan packet
	in     chan packet
	done   chan struct{}
	once   sync.Once

	wakeMu sync.Mutex
	wake   windows.Handle // 0 once run has ended

	// Of the thread alone:
	file   uintptr
	slots  []pingSlot
	free   []uint32
	memory []uintptr
	flying int
}

// pingSlot is a request in the air. Windows writes the reply into buf, which
// is not Go's memory.
type pingSlot struct{ buf uintptr }

// The pingers by the number that the callback is given: Windows must not hold
// a Go pointer.
var pings struct {
	sync.RWMutex
	pingers map[uintptr]*pinger
	last    uintptr
}

func (c *pinger) run(started chan<- error) {
	// Requests are bound to the thread that sent them.
	runtime.LockOSThread()
	defer runtime.UnlockOSThread()
	defer func() {
		c.wakeMu.Lock()
		_ = windows.CloseHandle(c.wake)
		c.wake = 0
		c.wakeMu.Unlock()
	}()
	file, _, err := icmpCreateFile.Call()
	if windows.Handle(file) == windows.InvalidHandle || file == 0 {
		started <- os.NewSyscallError("IcmpCreateFile", err)
		return
	}
	c.file = file

	pings.Lock()
	if pings.pingers == nil {
		pings.pingers = make(map[uintptr]*pinger)
	}
	for ok := true; ok; _, ok = pings.pingers[pings.last] {
		pings.last = (pings.last + 1) & 0xffff
	}
	name := pings.last
	pings.pingers[name] = c
	pings.Unlock()
	started <- nil

	open, end := true, time.Time{}
	for open || c.flying > 0 && time.Now().Before(end) {
		// Everything that is there to send, then the replies that have come.
	send:
		for range 256 {
			select {
			case p := <-c.out:
				if open {
					c.send(name, p.buf[:p.n])
				}
				packetPool.Put(p.buf)
			default:
				break send
			}
		}
		timeout := uint32(windows.INFINITE)
		if len(c.out) > 0 {
			timeout = 0
		} else if !open {
			timeout = 100
		}
		_, _, _ = waitForSingleObject.Call(uintptr(c.wake), uintptr(timeout), 1)
		select {
		case <-c.done:
			if open { // the replies on their way still need their buffers
				open, end = false, time.Now().Add(2*pingTimeout)
			}
		default:
		}
	}
	_, _, _ = icmpCloseHandle.Call(c.file)
	pings.Lock()
	delete(pings.pingers, name)
	pings.Unlock()
	if c.flying == 0 {
		for _, m := range c.memory {
			_ = windows.VirtualFree(m, 0, windows.MEM_RELEASE)
		}
	}
}

// slot takes a buffer for a request, and makes more when there are none.
func (c *pinger) slot() (uint32, bool) {
	if len(c.free) == 0 {
		const batch = 128
		if len(c.slots) >= pingsAtOnce {
			return 0, false
		}
		m, err := windows.VirtualAlloc(0, batch*replyBuffer, windows.MEM_COMMIT|windows.MEM_RESERVE, windows.PAGE_READWRITE)
		if err != nil {
			return 0, false
		}
		c.memory = append(c.memory, m)
		for i := range uintptr(batch) {
			c.free = append(c.free, uint32(len(c.slots)))
			c.slots = append(c.slots, pingSlot{buf: m + i*replyBuffer})
		}
	}
	n := c.free[len(c.free)-1]
	c.free = c.free[:len(c.free)-1]
	return n, true
}

// send makes a request of an ICMP message. Windows writes the header.
func (c *pinger) send(name uintptr, msg []byte) {
	n, ok := c.slot()
	if !ok {
		return // lost, as in a full socket buffer
	}
	data := msg[icmpHeaderLen:]
	var from uint32
	if c.source.IsValid() {
		from = asDWORD(c.source)
	}
	t0 := time.Now()
	r, _, err := icmpSendEcho2Ex.Call(c.file, 0, pingReplied, name<<16|uintptr(n),
		uintptr(from), uintptr(asDWORD(c.server.Addr())),
		uintptr(unsafe.Pointer(&data[0])), uintptr(len(data)), 0,
		c.slots[n].buf, replyBuffer, uintptr(pingTimeout.Milliseconds()))
	runtime.KeepAlive(msg)
	dbg[0].Add(1)
	dbg[1].Add(int64(time.Since(t0)))
	if r != 0 {
		dbg[2].Add(1)
	}
	if r != 0 || errors.Is(err, windows.ERROR_IO_PENDING) {
		c.flying++
		return
	}
	dbg[5].Add(1)
	if dbg[5].Load() < 5 {
		println("send:", err.Error())
	}
	c.free = append(c.free, n)
}

var dbg [8]atomic.Int64

// pingReplied is called by the thread of the request, within its wait: with
// the reply, or because there was none in time.
var pingReplied = windows.NewCallback(func(context, _, _ uintptr) uintptr {
	pings.RLock()
	c := pings.pingers[context>>16]
	pings.RUnlock()
	if c != nil {
		c.replied(uint32(context & 0xffff))
	}
	return 0
})

func (c *pinger) replied(n uint32) {
	c.flying--
	dbg[3].Add(1)
	t0 := time.Now()
	defer func() { dbg[4].Add(int64(time.Since(t0))) }()
	defer func() { c.free = append(c.free, n) }()
	buf := c.slots[n].buf
	if r, _, _ := icmpParseReplies.Call(buf, replyBuffer); r == 0 {
		return
	}
	r := (*icmpReply)(ptr(buf))
	size := int(r.size)
	if r.status != 0 {
		dbg[6].Add(1)
	}
	if r.status != 0 || size+icmpHeaderLen > packetSize || r.data < buf || r.data+uintptr(size) > buf+replyBuffer {
		return
	}
	p := packet{packetPool.Get().(*[packetSize]byte), icmpHeaderLen + size}
	clear(p.buf[:icmpHeaderLen]) // type 0, a reply
	copy(p.buf[icmpHeaderLen:], unsafe.Slice((*byte)(ptr(r.data)), size))
	select {
	case c.in <- p:
	default:
		packetPool.Put(p.buf)
	}
}

// ptr is for memory that is not Go's.
func ptr(p uintptr) unsafe.Pointer { return *(*unsafe.Pointer)(unsafe.Pointer(&p)) }

func (c *pinger) Read(b []byte) (int, error) {
	select {
	case p := <-c.in:
		n := copy(b, p.buf[:p.n])
		packetPool.Put(p.buf)
		return n, nil
	case <-c.done:
		return 0, net.ErrClosed
	}
}

func (c *pinger) Write(b []byte) (int, error) {
	if len(b) <= icmpHeaderLen || len(b) > packetSize {
		return 0, errors.New("echo: bad message")
	}
	p := packet{buf: packetPool.Get().(*[packetSize]byte)}
	p.n = copy(p.buf[:], b)
	select {
	case <-c.done:
		packetPool.Put(p.buf)
		return 0, net.ErrClosed
	case c.out <- p:
	}
	c.stir()
	return len(b), nil
}

func (c *pinger) stir() {
	c.wakeMu.Lock()
	if c.wake != 0 {
		_ = windows.SetEvent(c.wake)
	}
	c.wakeMu.Unlock()
}

func (c *pinger) Close() error {
	c.once.Do(func() {
		close(c.done)
		c.stir()
	})
	return nil
}

func (c *pinger) LocalAddr() net.Addr {
	if c.source.IsValid() {
		return net.UDPAddrFromAddrPort(netip.AddrPortFrom(c.source, 0))
	}
	return &net.UDPAddr{IP: net.IPv4zero}
}
func (c *pinger) RemoteAddr() net.Addr             { return net.UDPAddrFromAddrPort(c.server) }
func (c *pinger) SetDeadline(time.Time) error      { return nil }
func (c *pinger) SetReadDeadline(time.Time) error  { return nil }
func (c *pinger) SetWriteDeadline(time.Time) error { return nil }

// asDWORD gives an address the way the IP Helper API has it: its bytes in
// order in memory.
func asDWORD(a netip.Addr) uint32 {
	b := a.As4()
	return binary.LittleEndian.Uint32(b[:])
}

func addressOf(i *net.Interface) (netip.Addr, error) {
	addrs, err := i.Addrs()
	if err != nil {
		return netip.Addr{}, err
	}
	for _, a := range addrs {
		if p, ok := a.(*net.IPNet); ok && p.IP.To4() != nil && !p.IP.IsLinkLocalUnicast() {
			ip, _ := netip.AddrFromSlice(p.IP.To4())
			return ip, nil
		}
	}
	return netip.Addr{}, errNoIPv4
}

// forwardRow is MIB_IPFORWARDROW. Addresses are as asDWORD has them.
type forwardRow struct {
	dest, mask, policy, nextHop, index, kind, proto, age, nextAS uint32
	metric                                                       [5]uint32 // the interface's included
}

// aroundTUN returns the address to send from when Windows would send to an
// address by a TUN of tunNames: that of the best interface but those. A sender's
// address decides the interface.
func aroundTUN(ip netip.Addr) netip.Addr {
	var none netip.Addr
	tuns := map[uint32]bool{}
	for _, name := range tunNames {
		if i, err := net.InterfaceByName(name); err == nil {
			tuns[uint32(i.Index)] = true
		}
	}
	if len(tuns) == 0 {
		return none
	}
	dst := asDWORD(ip)
	var best forwardRow
	if r, _, _ := getBestRoute.Call(uintptr(dst), 0, uintptr(unsafe.Pointer(&best))); r == 0 && !tuns[best.index] {
		return none
	}
	var rows []forwardRow
	for size := uint32(1 << 15); ; {
		buf := make([]uint32, size/4+1)
		r, _, _ := getIPForwardTable.Call(uintptr(unsafe.Pointer(&buf[0])), uintptr(unsafe.Pointer(&size)), 0)
		if windows.Errno(r) == windows.ERROR_INSUFFICIENT_BUFFER {
			continue
		}
		if r != 0 {
			return none
		}
		rows = slices.Clone(unsafe.Slice((*forwardRow)(unsafe.Pointer(&buf[1])), buf[0]))
		break
	}
	rows = slices.DeleteFunc(rows, func(r forwardRow) bool { return tuns[r.index] || dst&r.mask != r.dest })
	slices.SortStableFunc(rows, func(a, b forwardRow) int {
		if a.mask != b.mask { // the longer one first
			if binary.BigEndian.Uint32(le(a.mask)) > binary.BigEndian.Uint32(le(b.mask)) {
				return -1
			}
			return 1
		}
		return int(int64(a.metric[0]) - int64(b.metric[0]))
	})
	for _, r := range rows {
		if i, err := net.InterfaceByIndex(int(r.index)); err == nil {
			if a, err := addressOf(i); err == nil {
				return a
			}
		}
	}
	return none
}

func le(v uint32) []byte { return binary.LittleEndian.AppendUint32(nil, v) }
