package whisper

import (
	"sync"
	"time"
)

// stock is the client's side of Echo's bookkeeping: when to send empty
// requests, so that the server never runs out of requests to answer.
//
// What the server says it has left is a round trip old by the time a request
// sent now gets there. Until then it receives what this end has sent within
// the last round trip, and uses about as many as it did in the one before.
type stock struct {
	mu        sync.Mutex
	rtt       time.Duration
	sent, got tally
	left      int       // what the server had, by its last answer
	answered  time.Time // when that came in
	asked     time.Time // when the last request went out
}

const (
	echoMinStock = 16
	// Requests sent for one reply. Three let the server speed up as fast as BBR
	// tries to.
	echoMaxPerReply = 3

	// While connections are open the server always has a few fresh requests, so
	// that it can speak first. More of them soon after something came in.
	echoPollEvery = 500 * time.Millisecond
	echoPollIdle  = 2
	echoPollBusy  = 8
	echoBusyFor   = 5 * time.Second
)

func (s *stock) request(now time.Time) {
	s.mu.Lock()
	s.sent.add(now)
	s.asked = now
	s.mu.Unlock()
}

// reply notes an answer and returns how many empty requests to send for it.
func (s *stock) reply(now time.Time, left int) int {
	s.mu.Lock()
	defer s.mu.Unlock()
	s.got.add(now)
	s.left, s.answered = left, now
	got := s.got.within(now, s.rtt)
	want := min(2*got+echoMinStock, echoCreditCap+got) - left - s.sent.within(now, s.rtt)
	return min(max(want, 0), echoMaxPerReply)
}

// poll returns how many empty requests to send after a silence.
func (s *stock) poll(now time.Time) int {
	s.mu.Lock()
	defer s.mu.Unlock()
	switch {
	case now.Sub(s.asked) < echoPollEvery:
		return 0
	case now.Sub(s.answered) < echoBusyFor:
		return echoPollBusy
	}
	return echoPollIdle
}

// tally counts events of the last second or so.
type tally struct {
	n  [128]int32
	at int64 // the slot of the last event
}

const tallySlot = 10 * time.Millisecond

func (t *tally) turn(now time.Time) {
	slot := now.UnixNano() / int64(tallySlot)
	if slot-t.at >= int64(len(t.n)) {
		t.n, t.at = [128]int32{}, slot
	}
	for t.at < slot {
		t.at++
		t.n[t.at&127] = 0
	}
}

func (t *tally) add(now time.Time) {
	t.turn(now)
	t.n[t.at&127]++
}

func (t *tally) within(now time.Time, d time.Duration) int {
	t.turn(now)
	sum := 0
	for i := range min(int64(d/tallySlot)+1, int64(len(t.n))) {
		sum += int(t.n[(t.at-i)&127])
	}
	return sum
}
