// Package whisper carries stream connections inside DNS-shaped UDP packets:
// the Whisper transport of Exitnode, made to sit under a stream protocol such
// as VLESS.
//
// Whisper itself only dresses single packets. It has no order and resends
// nothing, which was enough for Exitnode, where the packets were TCP segments
// of the user's own machine and that machine's TCP repaired the losses. VLESS
// ends the user's TCP connection at the client and sends only its bytes, so
// something between the two ends has to repair them again:
//
//	VLESS (REALITY, Vision ...) over what looks like a TCP connection
//	a QUIC stream: order, resending, BBR congestion control
//	Whisper: a DNS query going up, its answer coming down
//	UDP
//
// All connections to a server share one QUIC connection, a stream each, so a
// new one costs no handshake of its own at this layer, and a lost packet holds
// up only the streams it had data of.
//
// A userspace TCP (gVisor's) was tried in place of QUIC. It has no BBR: at a
// 100 ms round trip and 1 % loss it carried 1-2 Mbit/s of a 100 Mbit/s path.
//
// QUIC's own TLS encrypts all of it. A client that has the server's public key
// (Config.PublicKey) also knows by it that nobody sits in between, and then
// needs no REALITY or TLS inside: that saves a handshake per connection. A
// client without the key is safe only from someone who reads along, and has to
// settle who the server is by what runs inside.
//
// The packets can also be dressed as pings: echo.go.
//
// v2rayN's Xray build carries a copy of this package (xray-whisper/whisper in
// that repository). The two ends must agree on the wire format and on the ALPN
// below: change both together.
package whisper
