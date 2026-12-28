package whisper

import (
	"crypto/ed25519"
	"crypto/rand"
	"encoding/base64"
	"errors"
	"net/url"
	"strings"
)

// A key names a server. The server has the private one, its clients the public
// one, both as 43 characters of base64url.

// NewPrivateKey makes a private key.
func NewPrivateKey() string {
	seed := make([]byte, ed25519.SeedSize)
	rand.Read(seed) // never fails
	return base64.RawURLEncoding.EncodeToString(seed)
}

// PublicKey returns the public key of a private one.
func PublicKey(private string) (string, error) {
	seed, err := parseKey(private)
	if err != nil {
		return "", err
	}
	return base64.RawURLEncoding.EncodeToString(ed25519.NewKeyFromSeed(seed)[ed25519.SeedSize:]), nil
}

// LinkParams returns what a share link has to say about a server, in the query
// parameters v2rayN's fork reads.
func LinkParams(domain, public string) string {
	if domain == "" {
		domain = DefaultDomain
	}
	return "headerType=whisper&host=" + url.QueryEscape(domain) + "&path=" + public
}

// EchoLinkParams is LinkParams for a server reached through Echo.
func EchoLinkParams(public string) string { return "headerType=echo&path=" + public }

func parseKey(s string) ([]byte, error) {
	b, err := base64.RawURLEncoding.DecodeString(strings.TrimSpace(s))
	if err != nil || len(b) != 32 {
		return nil, errors.New("whisper: a key is 43 characters of base64url")
	}
	return b, nil
}
