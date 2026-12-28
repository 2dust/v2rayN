package whisper

import (
	"fmt"
	"io"
	"net"
	"os"
	"testing"
	"time"
)

// How fast one download is over a bad path. Not a pass-or-fail matter:
// WHISPER_SPEED=1 (or echo, with one reply for each ping) go test -run TestSpeed -v
func TestSpeed(t *testing.T) {
	if os.Getenv("WHISPER_SPEED") == "" {
		t.Skip("set WHISPER_SPEED=1")
	}
	echo := os.Getenv("WHISPER_SPEED") == "echo"
	for _, loss := range []float64{0, 0.005, 0.01, 0.02, 0.05, 0.10} {
		t.Run(fmt.Sprintf("50ms-each-way-loss-%g%%", loss*100), func(t *testing.T) {
			cfg, l, addr := Config{}, (*Listener)(nil), net.Addr(nil)
			if echo {
				cfg = Config{Echo: true, Port: 53}
				var h *echoHub
				h, addr = newTestHub(t)
				l = listenEcho(t, h, cfg)
			} else {
				l = listen(t, cfg)
				addr = l.Addr()
			}
			go func() {
				for {
					c, err := l.Accept()
					if err != nil {
						return
					}
					go func() {
						b := make([]byte, 64<<10)
						for {
							if _, err := c.Write(b); err != nil {
								return
							}
						}
					}()
				}
			}()
			p := newPath(t, addr, 50*time.Millisecond, loss, func(p *path) {
				p.rate = 100e6 / 8
				if echo {
					p.drop = oneReply()
				}
			})
			var client Client
			c := dial(t, &client, p, cfg)
			c.Write([]byte("x"))
			c.SetReadDeadline(time.Now().Add(3 * time.Second))
			io.Copy(io.Discard, c)
			c.SetReadDeadline(time.Now().Add(10 * time.Second))
			start := time.Now()
			n, _ := io.Copy(io.Discard, c)
			t.Logf("%.1f Mbit/s (link 100)", float64(n)*8/1e6/time.Since(start).Seconds())
		})
	}
}
