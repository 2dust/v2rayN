package whisper

import (
	"context"
	"encoding/binary"
	"errors"
	"flag"
	"fmt"
	"io"
	"net"
	"net/netip"
	"os"
	"os/exec"
	"os/user"
	"strings"
	"testing"
	"time"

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

	t.Run("alone", func(t *testing.T) { t.Log(windowsClient(t)) })
	t.Run("a user without rights", func(t *testing.T) {
		const script = `
$name = 'echotest'; $dir = 'C:\Users\Public\echotest'
$secret = [Guid]::NewGuid().ToString() + 'aA1!'
$pass = ConvertTo-SecureString $secret -AsPlainText -Force
New-LocalUser -Name $name -Password $pass | Out-Null
Add-LocalGroupMember -Group 'Users' -Member $name -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $dir | Out-Null
Copy-Item $env:ECHO_SELF "$dir\t.exe"
$cred = New-Object System.Management.Automation.PSCredential("$env:COMPUTERNAME\$name", $pass)
$p = Start-Process "$dir\t.exe" -ArgumentList '-test.run','^TestEchoWindowsClient$','-test.v','-echo-client' -Credential $cred -WorkingDirectory $dir -Wait -PassThru -RedirectStandardOutput "$dir\out.txt" -RedirectStandardError "$dir\err.txt"
Get-Content "$dir\out.txt","$dir\err.txt"
Remove-LocalUser $name
exit $p.ExitCode`
		cmd := exec.Command("pwsh", "-NoProfile", "-Command", script)
		cmd.Env = append(os.Environ(), "ECHO_SELF="+os.Args[0])
		out, err := cmd.CombinedOutput()
		t.Logf("%s", out)
		if err != nil || !strings.Contains(string(out), "administrator: false") {
			t.Fatal(err)
		}
	})
	t.Run("past a TUN", func(t *testing.T) {
		if got := aroundTUN(netip.MustParseAddr("10.97.0.9")); got != nil {
			t.Errorf("without a TUN, by %v", got)
		}
		tun := newAdapter(t, "singbox_tun", "10.98.0.1")
		if _, err := tun.StartSession(1 << 20); err != nil { // without one it has no link
			t.Fatal(err)
		}
		run(t, "netsh", "interface", "ipv4", "add", "route", "10.97.0.0/25", "singbox_tun", "metric=0", "store=active")
		for end := time.Now().Add(20 * time.Second); ; time.Sleep(200 * time.Millisecond) {
			got := aroundTUN(netip.MustParseAddr("10.97.0.9"))
			if got != nil && got.Name == "echo_test" {
				break
			}
			if time.Now().After(end) {
				t.Fatalf("with a TUN in the way, by %v\n%s", got, run(t, "route", "print", "-4"))
			}
		}
		t.Log(windowsClient(t))
	})
}

var echoClientOnly = flag.Bool("echo-client", false, "be the client of TestEchoOnWindows")

func TestEchoWindowsClient(t *testing.T) {
	if !*echoClientOnly {
		t.Skip("the other test runs this")
	}
	who, _ := user.Current()
	t.Logf("user %s, administrator: %v", who.Username, windows.GetCurrentProcessToken().IsElevated() || isAdmin())
	t.Log(windowsClient(t))
}

func windowsClient(t *testing.T) string {
	t.Helper()
	var client Client
	ctx, cancel := context.WithTimeout(context.Background(), time.Minute)
	defer cancel()
	open := func(ctx context.Context) (net.Conn, error) {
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
