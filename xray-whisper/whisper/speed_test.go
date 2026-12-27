package whisper

import (
	"fmt"
	"io"
	"os"
	"testing"
	"time"
)

// How fast one download is over a bad path. Not a pass-or-fail matter:
// WHISPER_SPEED=1 go test -run TestSpeed -v
func TestSpeed(t *testing.T) {
	if os.Getenv("WHISPER_SPEED") == "" {
		t.Skip("set WHISPER_SPEED=1")
	}
	for _, loss := range []float64{0, 0.005, 0.01, 0.02, 0.05, 0.10} {
		t.Run(fmt.Sprintf("50ms-each-way-loss-%g%%", loss*100), func(t *testing.T) {
			l := listen(t, Config{})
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
			p := newPath(t, l.Addr(), 50*time.Millisecond, loss, func(p *path) { p.rate = 100e6 / 8 })
			var client Client
			c := dial(t, &client, p, Config{})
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
