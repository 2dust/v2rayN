package whisper

import "time"

// credits remembers the queries of one client that have had no answer yet.
// Every packet sent to the client goes out as the answer to one of them, like
// real lookups: carrier NATs and DNS inspection may let one answer per query
// through, and drop a second one with the same transaction ID.
//
// The newest is used first. A stock of spare queries is a queue, and answering
// from its old end would mean every answer carried a query about to be
// forgotten on the way. The client keeps the stock filled (see client.go).
// With none left the newest ID is used again: still correct on a lenient
// network, and no worse on a strict one.
//
// For Echo a query is an echo request, and its ID is the ICMP identifier and
// number together: the reply must have both.
//
// Taken from Exitnode's relay (server/credits.go).
type credits struct {
	q    []credit // a ring; its length is a power of two
	head int      // index of the oldest
	n    int
	last uint32 // the newest query's ID
}

type credit struct {
	id uint32
	at uint32 // milliseconds; wraps
}

// stale: the difference is signed, as now may have been read before at.
func (c credit) stale(now uint32) bool { return int32(now-c.at) > creditMaxAge }

const (
	creditCap     = 256
	echoCreditCap = 4096 // stock.go
	// A query older than this is not answered any more: strict firewalls
	// forget an unanswered lookup after a couple of seconds.
	creditMaxAge = 1500
)

func millis(t time.Time) uint32 { return uint32(t.UnixMilli()) }

// add remembers a query; limit is the most to remember.
func (c *credits) add(id uint32, now uint32, limit int) {
	c.last = id
	if c.n == len(c.q) {
		if c.n < limit {
			q := make([]credit, max(16, 2*c.n))
			for i := range c.n {
				q[i] = c.q[(c.head+i)&(c.n-1)]
			}
			c.q, c.head = q, 0
		} else {
			c.head = (c.head + 1) & (len(c.q) - 1)
			c.n--
		}
	}
	c.q[(c.head+c.n)&(len(c.q)-1)] = credit{id, now}
	c.n++
}

// take returns the ID for the next answer; fresh says that its query has had
// none yet.
func (c *credits) take(now uint32) (id uint32, fresh bool) {
	if c.n > 0 {
		e := c.q[(c.head+c.n-1)&(len(c.q)-1)]
		c.n--
		if !e.stale(now) {
			return e.id, true
		}
		c.n = 0 // the others are older still
	}
	return c.last, false
}

// left is how many queries can still be answered.
func (c *credits) left(now uint32) int {
	for c.n > 0 && c.q[c.head].stale(now) {
		c.head = (c.head + 1) & (len(c.q) - 1)
		c.n--
	}
	return c.n
}
