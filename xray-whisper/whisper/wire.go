package whisper

import (
	"encoding/binary"
	"errors"
	"math/rand/v2"
	"strings"
)

// Wire format of one packet, query and answer alike. It is the current format
// of Exitnode's fakedns package:
//
//	DNS header (12, QDCOUNT=1, ARCOUNT=1)
//	question: <domain> A IN
//	additional: EDNS(0) OPT record (UDP size 1232) holding one Padding
//	            option (RFC 7830) whose bytes are the frame, scrambled
//
// Every byte is accounted for, so the packet parses as well-formed DNS. An
// answer carries the transaction ID of a query, with the QR bit set. An empty
// frame is a spare query: one more answer that the server may send.
const (
	dnsHeaderLen = 12
	qtypeA       = 1
	qclassIN     = 1
	typeOPT      = 41
	optPad       = 12
	ednsSize     = 1232
	optLen       = 1 + 2 + 2 + 4 + 2 + 2 + 2
)

// DefaultDomain is the name every query asks for, unless configured.
const DefaultDomain = "cdn.akamai.net"

var errNotWhisper = errors.New("whisper: not one of ours")

// dress is what the packets of a tunnel look like from outside.
type dress interface {
	// overhead is what a packet adds to a frame.
	overhead() int
	// seal writes the packet that carries frame into out and returns it.
	seal(out []byte, h head, answer bool, frame []byte) []byte
	// open checks a packet and returns what seal was given. The frame aliases
	// pkt, which is unscrambled in place.
	open(pkt []byte, answer bool) (frame []byte, h head, err error)
}

// head is what a packet says besides its frame.
type head struct {
	id uint32 // what an answer has in common with its query
	// Echo only:
	flow  uint32 // the client's socket, which UDP tells by its port
	stock uint16 // in an answer: the queries left at the server
}

// codec wraps and unwraps frames for one domain: the dress of Whisper.
type codec struct {
	question []byte // the encoded name, TYPE and CLASS
}

func newCodec(domain string) (*codec, error) {
	domain = strings.TrimSuffix(strings.TrimSpace(domain), ".")
	if domain == "" {
		domain = DefaultDomain
	}
	var q []byte
	for _, label := range strings.Split(domain, ".") {
		if label == "" || len(label) > 63 {
			return nil, errors.New("whisper: bad domain " + domain)
		}
		for i := 0; i < len(label); i++ {
			c := label[i]
			if !(c == '-' || c == '_' || c >= '0' && c <= '9' || c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z') {
				return nil, errors.New("whisper: bad domain " + domain)
			}
		}
		q = append(append(q, byte(len(label))), strings.ToLower(label)...)
	}
	q = append(q, 0)
	q = binary.BigEndian.AppendUint16(q, qtypeA)
	q = binary.BigEndian.AppendUint16(q, qclassIN)
	return &codec{question: q}, nil
}

func (c *codec) overhead() int { return dnsHeaderLen + len(c.question) + optLen }

func (c *codec) seal(out []byte, h head, answer bool, frame []byte) []byte {
	id := uint16(h.id) // the transaction ID
	binary.BigEndian.PutUint16(out[0:2], id)
	if answer {
		out[2], out[3] = 0x81, 0x80 // QR, RD, RA
	} else {
		out[2], out[3] = 0x01, 0x00 // RD
	}
	binary.BigEndian.PutUint32(out[4:8], 1<<16) // QDCOUNT=1, ANCOUNT=0
	binary.BigEndian.PutUint32(out[8:12], 1)    // NSCOUNT=0, ARCOUNT=1
	n := dnsHeaderLen + copy(out[dnsHeaderLen:], c.question)
	o := out[n:]
	o[0] = 0 // the root name
	binary.BigEndian.PutUint16(o[1:3], typeOPT)
	binary.BigEndian.PutUint16(o[3:5], ednsSize)
	binary.BigEndian.PutUint32(o[5:9], 0)
	binary.BigEndian.PutUint16(o[9:11], uint16(4+len(frame)))
	binary.BigEndian.PutUint16(o[11:13], optPad)
	binary.BigEndian.PutUint16(o[13:15], uint16(len(frame)))
	n += optLen + copy(o[optLen:], frame)
	scramble(o[optLen:optLen+len(frame)], id)
	return out[:n]
}

func (c *codec) open(pkt []byte, answer bool) (frame []byte, h head, err error) {
	end := dnsHeaderLen + len(c.question)
	if len(pkt) < end+optLen || (pkt[2]&0x80 != 0) != answer ||
		binary.BigEndian.Uint16(pkt[4:6]) != 1 || binary.BigEndian.Uint16(pkt[10:12]) != 1 ||
		string(pkt[dnsHeaderLen:end]) != string(c.question) {
		return nil, h, errNotWhisper
	}
	o := pkt[end:]
	n := int(binary.BigEndian.Uint16(o[13:15]))
	if o[0] != 0 || binary.BigEndian.Uint16(o[1:3]) != typeOPT || binary.BigEndian.Uint16(o[11:13]) != optPad ||
		int(binary.BigEndian.Uint16(o[9:11])) != 4+n || len(o) != optLen+n {
		return nil, h, errNotWhisper
	}
	id := binary.BigEndian.Uint16(pkt[0:2])
	frame = o[optLen:]
	scramble(frame, id)
	return frame, head{id: uint32(id)}, nil
}

// scramble XORs b with a keystream drawn from the transaction ID (its own
// inverse), as Exitnode's fakedns does. It hides the bytes from pattern
// matching; it is not encryption.
func scramble(b []byte, id uint16) {
	mask(b, uint64(id)*0x9e3779b97f4a7c15^0x45786974_6e6f6465) // "Exitnode"
}

// mask XORs b with the keystream (splitmix64) that s starts.
func mask(b []byte, s uint64) {
	next := func() uint64 {
		s += 0x9e3779b97f4a7c15
		z := s
		z = (z ^ z>>30) * 0xbf58476d1ce4e5b9
		z = (z ^ z>>27) * 0x94d049bb133111eb
		return z ^ z>>31
	}
	for ; len(b) >= 8; b = b[8:] {
		binary.LittleEndian.PutUint64(b, binary.LittleEndian.Uint64(b)^next())
	}
	if len(b) > 0 {
		z := next()
		for i := range b {
			b[i] ^= byte(z)
			z >>= 8
		}
	}
}

func newID() uint16 { return uint16(rand.Uint32()) }
