package whisper

import (
	"context"
	"errors"
	"net"
	"net/netip"
	"os"
	"testing"
	"time"
)

func TestBestRoute(t *testing.T) {
	const table = `Iface	Destination	Gateway 	Flags	RefCnt	Use	Metric	Mask		MTU	Window	IRTT
singbox_tun	00000000	00000000	0001	0	0	0	00000000	0	0	0
wlan0	00000000	0101A8C0	0003	0	0	600	00000000	0	0	0
eth0	00000000	0102A8C0	0003	0	0	100	00000000	0	0	0
wlan0	0001A8C0	00000000	0001	0	0	600	00FFFFFF	0	0	0
`
	for ip, want := range map[string]string{"203.0.113.9": "eth0", "192.168.1.7": "wlan0"} {
		if got := bestRoute(table, netip.MustParseAddr(ip)); got != want {
			t.Errorf("%s leaves by %q, not %q", ip, got, want)
		}
	}
}

// The real sockets: a server and a client on this machine.
func TestEchoOverRealSockets(t *testing.T) {
	if os.Getuid() != 0 {
		t.Skip("needs root")
	}
	kernel := func() string { b, _ := os.ReadFile(echoIgnoreFile); return string(b) }
	before := kernel()
	pc, err := ListenEcho(netip.Addr{}, 53)
	if err != nil {
		t.Skip(err)
	}
	cfg := Config{Echo: true, Port: 53, Tune: bbr}
	l, err := Listen(pc, cfg)
	if err != nil {
		t.Fatal(err)
	}
	defer l.Close()
	go serveEcho(l)
	if kernel() != "1\n" {
		t.Error("the system still answers pings")
	}
	server := netip.MustParseAddrPort("127.0.0.2:53")
	for name, open := range map[string]DialFunc{
		"auto": func(ctx context.Context) (net.Conn, error) { return DialEcho(ctx, server, EchoOptions{}) },
		"raw": func(ctx context.Context) (net.Conn, error) {
			c, err := dialRaw(ctx, server, EchoOptions{})
			if err != nil {
				return nil, err
			}
			return &echoClient{c, server}, nil
		},
		"ping socket": func(ctx context.Context) (net.Conn, error) {
			c, err := dialPing(server, EchoOptions{})
			if err != nil {
				return nil, err
			}
			return &echoClient{c, server}, nil
		},
	} {
		t.Run(name, func(t *testing.T) {
			ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
			defer cancel()
			c, err := new(Client).Dial(ctx, "k", cfg, open)
			if errors.Is(err, os.ErrPermission) {
				t.Skip(err)
			}
			if err != nil {
				t.Fatal(err)
			}
			defer c.Close()
			echoes(t, c, 4<<20)
		})
	}
	l.Close()
	if kernel() != before {
		t.Errorf("the system's setting was %q and is %q", before, kernel())
	}
}
