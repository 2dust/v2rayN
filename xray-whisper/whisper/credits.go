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
// Taken from Exitnode's relay (server/credits.go).
type credits struct {
	id   [creditCap]uint16
	at   [creditCap]int64 // unixnano
	head int              // index of the oldest
	n    int
	last uint16 // the newest query's ID
}

const (
	creditCap = 256
	// A query older than this is not answered any more: strict firewalls
	// forget an unanswered lookup after a couple of seconds.
	creditMaxAge = int64(1500 * time.Millisecond)
)

func (c *credits) add(id uint16, now int64) {
	c.last = id
	if c.n == creditCap {
		c.head = (c.head + 1) % creditCap
		c.n--
	}
	i := (c.head + c.n) % creditCap
	c.id[i], c.at[i] = id, now
	c.n++
}

// take returns the ID for the next answer.
func (c *credits) take(now int64) uint16 {
	if c.n > 0 {
		i := (c.head + c.n - 1) % creditCap
		c.n--
		if now-c.at[i] <= creditMaxAge {
			return c.id[i]
		}
		c.n = 0 // the others are older still
	}
	return c.last
}
