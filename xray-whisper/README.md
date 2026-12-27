# Xray with Whisper

The Xray that this fork of v2rayN ships: XTLS/Xray-core at the release named in
`build.sh`, plus one TCP mask, `whisper`. It carries a RAW connection, with
REALITY, TLS and Vision inside it, in UDP packets that read as DNS queries and
answers. The server is the `whisper` branch of the V2bX fork
(`docs/whisper.md` there). Stock Xray and sing-box cannot connect to it.

```json
"finalmask": { "tcp": [ { "type": "whisper", "settings": { "domain": "cdn.akamai.net", "mtu": 1400, "key": "..." } } ] }
```

`domain` must be the server's. `key` is the server's public key: with it, the
tunnel is encrypted and authenticated, and VLESS needs no TLS or REALITY
inside. All settings are optional, but plain VLESS to a public address is
refused without the key.

| | |
| --- | --- |
| `whisper/` | The tunnel. A copy of V2bX's `common/whisper`: change both together, the workflow compares them. |
| `mask/` | The Xray mask around it. Goes to `transport/internet/finalmask/whisper`. |
| `xray.patch` | Lets a mask make the connection itself, registers this one, and allows plain VLESS through it when the key is set. |
| `build.sh` | `build.sh test`, `build.sh windows/amd64 OUT` |

To move to a newer Xray, change `ref` and `commit` in `build.sh` and run
`build.sh test`.

## In v2rayN

- Share link (`V2bX whisper` on the server prints the last part):
  `vless://UUID@SERVER:53?type=tcp&security=none&encryption=none&headerType=whisper&host=cdn.akamai.net&path=PUBLIC_KEY#name`
- By hand: network `raw`, header type `whisper`, the domain in the host field
  (empty for the default) and the server's public key in the path field.
- A link may carry the mask itself in `fm` instead, URL-encoded.
- The node's core must be Xray.
- In TUN mode the core's own packets to port 53 are let out instead of being
  answered as DNS.
- Xray is not offered in "check update": the official one has no Whisper.
- "Tcping" fails for these nodes, since the port takes no TCP. Use the real
  delay test.

Xray-core is under the MPL-2.0, and so is this folder.
