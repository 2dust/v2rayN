# Xray with Whisper

The Xray that this fork of v2rayN ships: XTLS/Xray-core at the release named in
`build.sh`, plus one TCP mask, `whisper`. It carries a RAW connection, with
REALITY, TLS and Vision inside it, in UDP packets that read as DNS queries and
answers. The server is the `whisper` branch of the V2bX fork
(`docs/whisper.md` there). Stock Xray and sing-box cannot connect to it.

```json
"finalmask": { "tcp": [ { "type": "whisper", "settings": { "domain": "cdn.akamai.net", "mtu": 1400 } } ] }
```

`domain` must be the server's; both settings are optional.

| | |
| --- | --- |
| `whisper/` | The tunnel. A copy of V2bX's `common/whisper`: change both together, the workflow compares them. |
| `mask/` | The Xray mask around it. Goes to `transport/internet/finalmask/whisper`. |
| `xray.patch` | Lets a mask make the connection itself, and registers this one. |
| `build.sh` | `build.sh test`, `build.sh windows/amd64 OUT` |

To move to a newer Xray, change `ref` and `commit` in `build.sh` and run
`build.sh test`.

## In v2rayN

- A share link carries the mask in `fm`, URL-encoded:
  `...?type=tcp&security=reality&...&fm=%7B%22tcp%22%3A%5B%7B%22type%22%3A%22whisper%22%7D%5D%7D`
- By hand: network `raw`, header type `whisper`, and in the host field the
  domain, empty for the default.
- The node's core must be Xray.
- In TUN mode the core's own packets to port 53 are let out instead of being
  answered as DNS.
- Xray is not offered in "check update": the official one has no Whisper.
- "Tcping" fails for these nodes, since the port takes no TCP. Use the real
  delay test.

Xray-core is under the MPL-2.0, and so is this folder.
