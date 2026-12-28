package whisper

import (
	"context"
	"encoding/binary"
	"errors"
	"fmt"
	"io"
	"net"
	"net/netip"
	"os"
	"os/exec"
	"runtime"
	"strings"
	"sync/atomic"
	"syscall"
	"testing"
	"time"
	"unsafe"

	"golang.org/x/sys/windows"
	"golang.zx2c4.com/wintun"
)

// Echo through Windows' own ICMP. The server is this process, behind a virtual
// network adapter: Windows routes the pings into it, and what comes out of it
// is taken for the network. Needs an administrator and wintun.dll beside the
// test program: ECHO_WINTUN=1.

const (
	winServer = "10.97.0.9:53"
	winSource = "10.97.0.1"
)

// adapter is the network with a server in it, as an echoIO.
type adapter struct {
	session wintun.Session
	late    chan lateMessage // to the client, after a delay
}

type lateMessage struct {
	at  time.Time
	pkt []byte
}

func newAdapter(t *testing.T, name string, address string) *wintun.Adapter {
	t.Helper()
	a, err := wintun.CreateAdapter(name, "Echo test", nil)
	if err != nil {
		t.Fatal(name, err)
	}
	t.Cleanup(func() { a.Close() })
	run(t, "netsh", "interface", "ipv4", "set", "address", "name="+name, "static", address, "255.255.255.0")
	return a
}

func run(t *testing.T, name string, args ...string) string {
	t.Helper()
	out, err := exec.Command(name, args...).CombinedOutput()
	if err != nil {
		t.Fatalf("%s %v: %v\n%s", name, args, err, out)
	}
	return string(out)
}

func (a *adapter) read(b []byte) ([]byte, netip.Addr, netip.Addr, error) {
	var none netip.Addr
	for {
		p, err := a.session.ReceivePacket()
		if errors.Is(err, windows.ERROR_NO_MORE_ITEMS) {
			_, _ = windows.WaitForSingleObject(a.session.ReadWaitEvent(), 1000)
			continue
		}
		if err != nil {
			return nil, none, none, net.ErrClosed
		}
		n := copy(b, p)
		a.session.ReleaseReceivePacket(p)
		if n < 28 || b[0]>>4 != 4 || b[9] != 1 {
			continue
		}
		h := int(b[0]&15) * 4
		return b[h:n], netip.AddrFrom4([4]byte(b[12:16])), netip.AddrFrom4([4]byte(b[16:20])), nil
	}
}

func (a *adapter) write(msg []byte, from, to netip.Addr) error {
	pkt := make([]byte, 20+len(msg))
	pkt[0], pkt[8], pkt[9] = 0x45, 64, 1
	binary.BigEndian.PutUint16(pkt[2:4], uint16(len(pkt)))
	src, dst := from.As4(), to.As4()
	copy(pkt[12:16], src[:])
	copy(pkt[16:20], dst[:])
	binary.BigEndian.PutUint16(pkt[10:12], icmpChecksum(pkt[:20]))
	copy(pkt[20:], msg)
	select {
	case a.late <- lateMessage{time.Now().Add(winDelay), pkt}:
	default:
	}
	return nil
}

const winDelay = 40 * time.Millisecond

func (a *adapter) deliver() {
	for m := range a.late {
		if d := time.Until(m.at); d > 0 {
			time.Sleep(d)
		}
		p, err := a.session.AllocateSendPacket(len(m.pkt))
		if err != nil {
			continue
		}
		copy(p, m.pkt)
		a.session.SendPacket(p)
	}
}

func (a *adapter) Close() error { return nil }

func TestEchoOnWindows(t *testing.T) {
	if os.Getenv("ECHO_WINTUN") == "" {
		t.Skip("set ECHO_WINTUN=1")
	}
	outside := newAdapter(t, "echo_test", winSource)
	session, err := outside.StartSession(8 << 20)
	if err != nil {
		t.Fatal(err)
	}
	network := &adapter{session: session, late: make(chan lateMessage, 1<<16)}
	go network.deliver()
	h := newEchoHub(network)
	l := listenEcho(t, h, Config{Port: 53})
	go serveWindows(l)

	// Windows takes a moment to have a new address ready.
	for end := time.Now().Add(20 * time.Second); ; time.Sleep(500 * time.Millisecond) {
		out, err := exec.Command("ping", "-n", "1", "-w", "1000", "10.97.0.9").CombinedOutput()
		if err == nil && strings.Contains(string(out), "TTL=") {
			t.Logf("an ordinary ping is answered")
			break
		}
		if time.Now().After(end) {
			t.Fatalf("no answer to a ping: %v\n%s", err, out)
		}
	}
	t.Log(run(t, "netsh", "advfirewall", "show", "allprofiles", "state"))

	bench(t)
	t.Run("raw", func(t *testing.T) { useRaw = true; defer func() { useRaw = false }(); t.Log(windowsClient(t)) })
	t.Run("alone", func(t *testing.T) { t.Log(windowsClient(t)) })
	t.Run("without an administrator", func(t *testing.T) {
		token := plainUser(t)
		cmd := exec.Command(os.Args[0], "-test.run", "^TestEchoWindowsClient$", "-test.v")
		cmd.Env = append(os.Environ(), "ECHO_CLIENT=1")
		cmd.SysProcAttr = &syscall.SysProcAttr{Token: syscall.Token(token)}
		out, err := cmd.CombinedOutput()
		t.Logf("%s", out)
		if err != nil || !strings.Contains(string(out), "administrator: false") {
			t.Fatal(err)
		}
	})
	t.Run("past a TUN", func(t *testing.T) {
		if got := aroundTUN(netip.MustParseAddr("10.97.0.9")); got.IsValid() {
			t.Errorf("without a TUN, a source of %v", got)
		}
		tun := newAdapter(t, "singbox_tun", "10.98.0.1")
		if _, err := tun.StartSession(1 << 20); err != nil { // without one it has no link
			t.Fatal(err)
		}
		run(t, "netsh", "interface", "ipv4", "add", "route", "10.97.0.0/25", "singbox_tun", "metric=0", "store=active")
		for end := time.Now().Add(20 * time.Second); ; time.Sleep(200 * time.Millisecond) {
			got := aroundTUN(netip.MustParseAddr("10.97.0.9"))
			if got.String() == winSource {
				break
			}
			if time.Now().After(end) {
				t.Fatalf("with a TUN in the way, a source of %v\n%s", got, run(t, "route", "print", "-4"))
			}
		}
		t.Log(windowsClient(t))
	})

	for end := time.Now().Add(5 * time.Second); ; time.Sleep(100 * time.Millisecond) {
		pings.RLock()
		n := len(pings.pingers)
		for _, c := range pings.pingers {
			t.Log("flying", c.flying)
		}
		pings.RUnlock()
		if n == 0 {
			break
		}
		if time.Now().After(end) {
			t.Fatalf("%d threads are left", n)
		}
	}
}

func TestEchoWindowsClient(t *testing.T) {
	if os.Getenv("ECHO_CLIENT") == "" {
		t.Skip("the other test runs this")
	}
	bench(t)
	func() {
		c, err := dialRawTest()
		t.Log("raw as a plain user:", err)
		if err == nil {
			c.Close()
			useRaw = true
			defer func() { useRaw = false }()
			t.Log(windowsClient(t))
		}
	}()
	t.Logf("administrator: %v", windows.GetCurrentProcessToken().IsElevated() && isAdmin())
	t.Log(windowsClient(t))
}

func windowsClient(t *testing.T) string {
	t.Helper()
	var client Client
	ctx, cancel := context.WithTimeout(context.Background(), 15*time.Second)
	defer cancel()
	open := func(ctx context.Context) (net.Conn, error) {
		if useRaw {
			return dialRawTest()
		}
		return DialEcho(ctx, netip.MustParseAddrPort(winServer), EchoOptions{})
	}
	cfg := Config{Echo: true, Port: 53, Tune: bbr}
	start := time.Now()
	c, err := client.Dial(ctx, "k", cfg, open)
	if err != nil {
		t.Fatal(err)
	}
	opened := time.Since(start)
	if _, err := c.Write([]byte("e")); err != nil {
		t.Fatal(err)
	}
	if _, err := io.ReadFull(c, make([]byte, 1)); err != nil {
		t.Fatal(err)
	}
	echoes(t, c, 1<<20)
	c.Close()

	line := fmt.Sprintf("opened in %v;", opened.Round(time.Millisecond))
	for _, d := range []struct {
		name string
		mode byte
	}{{"down", 'd'}, {"up", 'u'}} {
		for i := range dbg {
			dbg[i].Store(0)
		}
		c, err := client.Dial(ctx, "k", cfg, open)
		if err != nil {
			t.Fatal(err)
		}
		const size = 100 << 20
		c.SetDeadline(time.Now().Add(60 * time.Second))
		c.Write([]byte{d.mode})
		start := time.Now()
		if d.mode == 'd' {
			_, err = io.CopyN(io.Discard, c, size)
		} else {
			b := make([]byte, 64<<10)
			for range size / len(b) {
				if _, err = c.Write(b); err != nil {
					break
				}
			}
			c.(interface{ CloseWrite() error }).CloseWrite()
			io.ReadAll(c) // the other end closes when it has all
		}
		if err != nil {
			t.Fatal(d.name, err)
		}
		line += fmt.Sprintf(" %.0f Mbit/s %s;", size*8/1e6/time.Since(start).Seconds(), d.name)
		t.Logf("%s: requests %d of %v, immediate %d, called back %d of %v, refused %d, timeouts %d", d.name, dbg[0].Load(), time.Duration(dbg[1].Load()/max(1, dbg[0].Load())), dbg[2].Load(), dbg[3].Load(), time.Duration(dbg[4].Load()/max(1, dbg[3].Load())), dbg[5].Load(), dbg[6].Load())
		c.Close()
	}
	client.tunnels["k"].tunnel.close()
	return line + fmt.Sprintf(" a round trip of %v", winDelay)
}

// serveWindows returns what it gets, sends without end or only takes, as the
// first byte says.
func serveWindows(l *Listener) {
	for {
		c, err := l.Accept()
		if err != nil {
			return
		}
		go func() {
			defer c.Close()
			first := make([]byte, 1)
			if _, err := io.ReadFull(c, first); err != nil {
				return
			}
			switch first[0] {
			case 'd':
				b := make([]byte, 64<<10)
				for {
					if _, err := c.Write(b); err != nil {
						return
					}
				}
			case 'u':
				io.Copy(io.Discard, c)
			default:
				c.Write(first)
				io.Copy(c, c)
			}
		}()
	}
}

func isAdmin() bool {
	sid, err := windows.CreateWellKnownSid(windows.WinBuiltinAdministratorsSid)
	if err != nil {
		return false
	}
	ok, err := windows.Token(0).IsMember(sid)
	return err == nil && ok
}

// plainUser returns this user's token without the administrator's rights, as
// programs get it that are started without elevation.
func plainUser(t *testing.T) windows.Token {
	t.Helper()
	const luaToken = 4
	var token, plain windows.Token
	if err := windows.OpenProcessToken(windows.CurrentProcess(), windows.TOKEN_ALL_ACCESS, &token); err != nil {
		t.Fatal(err)
	}
	defer token.Close()
	r, _, err := windows.NewLazySystemDLL("advapi32.dll").NewProc("CreateRestrictedToken").Call(
		uintptr(token), luaToken, 0, 0, 0, 0, 0, 0, uintptr(unsafe.Pointer(&plain)))
	if r == 0 {
		t.Fatal(err)
	}
	t.Cleanup(func() { plain.Close() })
	return plain
}

var useRaw bool

type rawTest struct{ net.Conn }

func (c rawTest) Read(b []byte) (int, error) {
	n, err := c.Conn.Read(b)
	if err != nil || n == 0 {
		return n, err
	}
	return copy(b, b[min(int(b[0]&15)*4, n):n]), nil
}
func (c rawTest) RemoteAddr() net.Addr {
	return net.UDPAddrFromAddrPort(netip.MustParseAddrPort(winServer))
}

func dialRawTest() (net.Conn, error) {
	c, err := net.Dial("ip4:icmp", "10.97.0.9")
	if err != nil {
		return nil, err
	}
	setBuffers(c)
	return rawTest{c}, nil
}

// What a request costs, by how many are in the air on how many handles.
func bench(t *testing.T) {
	for _, handles := range []int{1, 16, 128} {
		for _, size := range []int{40, 1350} {
			done := make(chan string)
			go func() {
				runtime.LockOSThread() // and never unlock: APCs may come late
				var h []uintptr
				for range handles {
					f, _, _ := icmpCreateFile.Call()
					h = append(h, f)
				}
				m, _ := windows.VirtualAlloc(0, 8000*2048, windows.MEM_COMMIT|windows.MEM_RESERVE, windows.PAGE_READWRITE)
				data := make([]byte, size)
				line := ""
				for i := 0; i < 8000; {
					start := time.Now()
					for range 1000 {
						icmpSendEcho2Ex.Call(h[i%handles], 0, benchDone, 0, 0, uintptr(asDWORD(netip.MustParseAddr("10.97.0.200"))),
							uintptr(unsafe.Pointer(&data[0])), uintptr(size), 0, m+uintptr(i)*2048, 2048, 2500)
						i++
					}
					line += fmt.Sprintf(" %d:%.1f", i, float64(time.Since(start).Microseconds())/1000)
				}
				before := benchCount.Load()
				start := time.Now()
				for benchCount.Load()-before < 8000 && time.Since(start) < 12*time.Second {
					waitForSingleObject.Call(uintptr(windows.CurrentProcess()), 100, 1)
				}
				done <- fmt.Sprintf("%d handles, %d bytes: microseconds each%s; %d ended after %v", handles, size, line, benchCount.Load()-before, time.Since(start).Round(time.Millisecond))
			}()
			t.Log(<-done)
		}
	}
	if c, err := dialRawTest(); err == nil {
		b := make([]byte, 1350)
		start := time.Now()
		for range 20000 {
			c.Write(echoDress{1}.seal(make([]byte, 2048), head{}, false, b[:1300]))
		}
		t.Logf("raw socket: %.1f microseconds each", float64(time.Since(start).Microseconds())/20000)
		c.Close()
	}
}

var benchCount atomic.Int64
var benchDone = windows.NewCallback(func(_, _, _ uintptr) uintptr { benchCount.Add(1); return 0 })
