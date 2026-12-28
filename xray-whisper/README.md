# Xray with Whisper and Echo

The Xray that this fork of v2rayN ships: XTLS/Xray-core at the release named in
`build.sh`, plus two TCP masks. Both carry a RAW connection, with REALITY, TLS
and Vision inside it: `whisper` in UDP packets that read as DNS queries and
answers, `echo` in pings (ICMP echo requests and replies). The server is a V2bX
that has them; the `whisper` branch of the V2bX fork has Whisper only. Stock
Xray and sing-box cannot connect to it.

```json
"finalmask": { "tcp": [ { "type": "whisper", "settings": { "domain": "cdn.akamai.net", "mtu": 1400, "key": "..." } } ] }
"finalmask": { "tcp": [ { "type": "echo", "settings": { "mtu": 1400, "key": "..." } } ] }
```

`domain` must be the server's. `key` is the server's public key: with it, the
tunnel is encrypted and authenticated, and VLESS needs no TLS or REALITY
inside. All settings are optional, but plain VLESS to a public address is
refused without the key.

| | |
| --- | --- |
| `whisper/` | The tunnel. A copy of `common/whisper` of V2bX, whose format it has to keep: the workflow connects it to the V2bX fork. |
| `mask/` | The Xray mask around it. Goes to `transport/internet/finalmask/whisper`. |
| `xray.patch` | Lets a mask make the connection itself, registers this one, and allows plain VLESS through it when the key is set. |
| `build.sh` | `build.sh test`, `build.sh windows/amd64 OUT` |

To move to a newer Xray, change `ref` and `commit` in `build.sh` and run
`build.sh test`.

## Echo

- IPv4 only. ICMP has no ports: the port of the server only tells its nodes
  apart, and has to be the one of the node.
- No administrator is needed. Windows opens raw ICMP sockets for every user,
  and its firewall lets the replies in; other firewalls may not. On Linux it is
  a ping socket, which distributions allow every user
  (`net.ipv4.ping_group_range`), or else a raw socket, as root.
- Strict firewalls let one reply for each ping through. The client therefore
  sends about as many small pings as it receives packets, and a download costs
  about 3 % of its size in upload.
- In TUN mode, pings that the TUN takes in do not come out towards the server.
  Echo goes past the adapters named `singbox_tun` and `xray_tun`.

## In v2rayN

- Share link (`V2bX whisper` on the server prints the last part):
  `vless://UUID@SERVER:53?type=tcp&security=none&encryption=none&headerType=whisper&host=cdn.akamai.net&path=PUBLIC_KEY#name`
  For Echo: `headerType=echo&path=PUBLIC_KEY`, and no host.
- By hand: network `raw`, header type `whisper` or `echo`, the domain in the host field
  (Whisper; empty for the default) and the server's public key in the path field.
- A link may carry the mask itself in `fm` instead, URL-encoded.
- The node's core must be Xray.
- In TUN mode the core's own packets to port 53 are let out instead of being
  answered as DNS.
- Xray is not offered in "check update": the official one has no Whisper.
- "Tcping" fails for these nodes, since the port takes no TCP. Use the real
  delay test.

Xray-core is under the MPL-2.0, and so is this folder.
