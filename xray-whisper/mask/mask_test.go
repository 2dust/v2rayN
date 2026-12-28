package whisper_test

import (
	"bytes"
	"context"
	"crypto/ecdh"
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/tls"
	"crypto/x509"
	"crypto/x509/pkix"
	"encoding/base64"
	"encoding/json"
	"fmt"
	"io"
	"math/big"
	"net"
	"net/netip"
	"strings"
	"sync/atomic"
	"testing"
	"time"

	xnet "github.com/xtls/xray-core/common/net"
	tunnel "github.com/xtls/xray-core/common/whisper"
	"github.com/xtls/xray-core/core"
	"github.com/xtls/xray-core/infra/conf"
	_ "github.com/xtls/xray-core/main/distro/all"
)

const uuid = "3b1f6c1e-5d7a-4c55-9b0e-6f2d7e8a9c10"

func instance(t *testing.T, raw string) *core.Instance {
	t.Helper()
	var c conf.Config
	if err := json.Unmarshal([]byte(raw), &c); err != nil {
		t.Fatal(err)
	}
	pb, err := c.Build()
	if err != nil {
		t.Fatal(err)
	}
	i, err := core.New(pb)
	if err != nil {
		t.Fatal(err)
	}
	if err := i.Start(); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { i.Close() })
	return i
}

func freePort(t *testing.T) int {
	l, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer l.Close()
	return l.Addr().(*net.TCPAddr).Port
}

func echo(t *testing.T) *net.TCPAddr {
	l, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { l.Close() })
	go func() {
		for {
			c, err := l.Accept()
			if err != nil {
				return
			}
			go func() { defer c.Close(); io.Copy(c, c) }()
		}
	}()
	return l.Addr().(*net.TCPAddr)
}

// site is the one REALITY borrows.
func site(t *testing.T) string {
	key, _ := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	tmpl := &x509.Certificate{SerialNumber: big.NewInt(1), Subject: pkix.Name{CommonName: "reality.test"}, DNSNames: []string{"reality.test"},
		NotBefore: time.Now().Add(-time.Hour), NotAfter: time.Now().Add(time.Hour)}
	der, err := x509.CreateCertificate(rand.Reader, tmpl, tmpl, key.Public(), key)
	if err != nil {
		t.Fatal(err)
	}
	l, err := tls.Listen("tcp", "127.0.0.1:0", &tls.Config{MinVersion: tls.VersionTLS13, Certificates: []tls.Certificate{{Certificate: [][]byte{der}, PrivateKey: key}}})
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { l.Close() })
	go func() {
		for {
			c, err := l.Accept()
			if err != nil {
				return
			}
			go func() { defer c.Close(); io.Copy(io.Discard, c) }()
		}
	}()
	return l.Addr().String()
}

// relay passes UDP to port and loses one packet in every `lose`.
func relay(t *testing.T, port int, lose int64) (int, *atomic.Int64) {
	in, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)})
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { in.Close() })
	in.SetReadBuffer(4 << 20)
	count := new(atomic.Int64)
	go func() {
		out := map[string]*net.UDPConn{}
		b := make([]byte, 4096)
		for {
			n, from, err := in.ReadFromUDP(b)
			if err != nil {
				for _, c := range out {
					c.Close()
				}
				return
			}
			c := out[from.String()]
			if c == nil {
				if c, err = net.DialUDP("udp4", nil, &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1), Port: port}); err != nil {
					return
				}
				c.SetReadBuffer(4 << 20)
				out[from.String()] = c
				go func() {
					b := make([]byte, 4096)
					for {
						n, err := c.Read(b)
						if err != nil {
							return
						}
						if count.Add(1)%lose != 0 {
							in.WriteToUDP(b[:n], from)
						}
					}
				}()
			}
			if count.Add(1)%lose != 0 {
				c.Write(b[:n])
			}
		}
	}()
	return in.LocalAddr().(*net.UDPAddr).Port, count
}

func pass(t *testing.T, client *core.Instance, to *net.TCPAddr, size int) {
	t.Helper()
	ctx, cancel := context.WithTimeout(context.Background(), 10*time.Second)
	defer cancel()
	c, err := core.Dial(ctx, client, xnet.TCPDestination(xnet.IPAddress(to.IP), xnet.Port(to.Port)))
	if err != nil {
		t.Fatal(err)
	}
	defer c.Close()
	data := make([]byte, size)
	rand.Read(data)
	c.SetDeadline(time.Now().Add(30 * time.Second))
	go c.Write(data)
	got := make([]byte, size)
	if n, err := io.ReadFull(c, got); err != nil {
		t.Fatalf("after %d of %d bytes: %v", n, size, err)
	}
	if !bytes.Equal(got, data) {
		t.Fatal("the bytes that came back differ")
	}
}

func TestVLESSThroughWhisper(t *testing.T) {
	key, err := ecdh.X25519().GenerateKey(rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	b64 := base64.RawURLEncoding.EncodeToString
	server := fmt.Sprintf(`"security":"reality","realitySettings":{"dest":%q,"serverNames":["reality.test"],"privateKey":%q,"shortIds":["0123abcd"]}`, site(t), b64(key.Bytes()))
	user := fmt.Sprintf(`"security":"reality","realitySettings":{"serverName":"reality.test","fingerprint":"chrome","password":%q,"shortId":"0123abcd"}`, b64(key.PublicKey().Bytes()))
	for _, tc := range []struct{ name, flow, server, client, mask, transport string }{
		{"REALITY with Vision", "xtls-rprx-vision", server, user, `{"type":"whisper"}`, `"network":"raw"`},
		{"own domain and MTU", "", server, user, `{"type":"whisper","settings":{"domain":"static.example.com","mtu":1350}}`, `"network":"raw"`},
		{"WebSocket inside", "", `"security":"none"`, `"security":"none"`, `{"type":"whisper"}`, `"network":"ws","wsSettings":{"path":"/x"}`},
	} {
		t.Run(tc.name, func(t *testing.T) {
			to, port := echo(t), freePort(t)
			instance(t, fmt.Sprintf(`{"log":{"loglevel":"none"},"inbounds":[{"listen":"127.0.0.1","port":%d,"protocol":"vless","settings":{"clients":[{"id":%q,"flow":%q}],"decryption":"none"},"streamSettings":{%s,%s,"finalmask":{"tcp":[%s]}}}],"outbounds":[{"protocol":"freedom","settings":{"finalRules":[{"action":"allow","ip":["127.0.0.0/8"]}]}}]}`,
				port, uuid, tc.flow, tc.transport, tc.server, tc.mask))
			if c, err := net.DialTimeout("tcp", fmt.Sprintf("127.0.0.1:%d", port), time.Second); err == nil {
				c.Close()
				t.Error("the port still takes TCP")
			}
			via, count := relay(t, port, 25) // 4 % lost
			client := instance(t, fmt.Sprintf(`{"log":{"loglevel":"none"},"outbounds":[{"protocol":"vless","settings":{"address":"127.0.0.1","port":%d,"id":%q,"encryption":"none","flow":%q},"streamSettings":{%s,%s,"finalmask":{"tcp":[%s]}}}]}`,
				via, uuid, tc.flow, tc.transport, tc.client, tc.mask))
			for range 5 {
				pass(t, client, to, 500<<10)
			}
			if count.Load() == 0 {
				t.Error("nothing went over UDP")
			}
		})
	}
}

// The same through pings, to a server found by its name.
func TestVLESSThroughEcho(t *testing.T) {
	pc, err := tunnel.ListenEcho(netip.Addr{}, 1)
	if err != nil {
		t.Skip(err) // needs root
	}
	pc.Close()
	to, port := echo(t), freePort(t)
	instance(t, fmt.Sprintf(`{"log":{"loglevel":"none"},"inbounds":[{"listen":"127.0.0.1","port":%d,"protocol":"vless","settings":{"clients":[{"id":%q}],"decryption":"none"},"streamSettings":{"network":"raw","finalmask":{"tcp":[{"type":"echo"}]}}}],"outbounds":[{"protocol":"freedom","settings":{"finalRules":[{"action":"allow","ip":["127.0.0.0/8"]}]}}]}`,
		port, uuid))
	for _, sockopt := range []string{`{}`, `{"interface":"lo"}`} {
		client := instance(t, fmt.Sprintf(`{"log":{"loglevel":"none"},"outbounds":[{"protocol":"vless","settings":{"address":"localhost","port":%d,"id":%q,"encryption":"none"},"streamSettings":{"network":"raw","sockopt":%s,"finalmask":{"tcp":[{"type":"echo"}]}}}]}`,
			port, uuid, sockopt))
		for range 3 {
			pass(t, client, to, 500<<10)
		}
	}
}

func TestSettingsAreChecked(t *testing.T) {
	for s, mask := range map[string]string{`{"mtu":900}`: "whisper", `{"domain":"a b"}`: "whisper", `{"mtu":901}`: "echo"} {
		var c conf.Config
		raw := fmt.Sprintf(`{"outbounds":[{"protocol":"freedom","streamSettings":{"finalmask":{"tcp":[{"type":%q,"settings":%s}]}}}]}`, mask, s)
		if err := json.Unmarshal([]byte(raw), &c); err != nil {
			t.Fatal(err)
		}
		if _, err := c.Build(); err == nil || !strings.Contains(err.Error(), "whisper") {
			t.Errorf("%s: %v", s, err)
		}
	}
}

// Xray refuses VLESS without TLS to a public address. Whisper with the
// server's key is as good as TLS; without it, it is not.
func TestKeyStandsInForTLS(t *testing.T) {
	for _, mask := range []string{"whisper", "echo"} {
		testKeyStandsInForTLS(t, mask)
	}
}

func testKeyStandsInForTLS(t *testing.T, mask string) {
	for settings, ok := range map[string]bool{
		`{"key":"A6EHv_POEL4dcN0Y50vAmWfk1jCbpQ1fHdyGZBJVMbg"}`: true,
		`{"key":"short"}`: false,
		`{}`:              false,
	} {
		var c conf.Config
		raw := fmt.Sprintf(`{"outbounds":[{"protocol":"vless","settings":{"address":"8.8.8.8","port":53,"id":%q,"encryption":"none"},"streamSettings":{"network":"raw","finalmask":{"tcp":[{"type":%q,"settings":%s}]}}}]}`, uuid, mask, settings)
		if err := json.Unmarshal([]byte(raw), &c); err != nil {
			t.Fatal(err)
		}
		if _, err := c.Build(); (err == nil) != ok {
			t.Errorf("%s %s: %v", mask, settings, err)
		}
	}
}
