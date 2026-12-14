# Local API

Overscan's TV service answers HTTP requests on port 8765 of the local network.
Home Assistant or another app can use it to read the sync state and to start or
stop sync while another input or app is on screen. Whether the service starts at
boot depends on the TV. Where it does, the API answers before anyone opens the
menu; where it doesn't, the API answers once Overscan has been opened after
power-on (see [Start at boot](architecture-native-tv.md#start-at-boot)). When
the service starts, sync left on waits in `standby` until the menu opens or
`/v1/start` is sent, unless **Settings → Resume on wake** is on.

The port is open only while it is in use: while at least one device is
registered, or while **Settings → External access** is open. On a TV that has
never registered a device, nothing listens on port 8765 until that page is
opened, and the port closes again when the page closes. Forgetting all devices
closes it once the page is left.

| Request | Authentication | Does |
| --- | --- | --- |
| `GET /v1/status` | No | Reads the sync state |
| `POST /v1/register` | The code on the TV | Gives a device its API key |
| `POST /v1/start` | Digest: name and API key | Turns sync on |
| `POST /v1/stop` | Digest: name and API key | Turns sync off |

Every endpoint is under `/v1`; the paths without it answer 404. Every reply is
JSON. Errors look like `{"error": "…"}`.

The TV answers one request at a time. A request may have up to 8 KB of headers
and a 4 KB body, and must arrive within 5 seconds; otherwise the TV closes the
connection without replying.

## Status

```sh
curl http://<tv-address>:8765/v1/status
```

```json
{"app":"Overscan","version":"x.y.z","state":"off","enabled":false,"receiving":false,"area":"Living room","screen":"on","service_uptime_seconds":24}
```

| Field | Meaning |
| --- | --- |
| `state` | The service state: for example `setup`, `off`, `standby`, `waiting`, `connecting`, `streaming`, `restoring`, `retrying` or `error` |
| `enabled` | Whether sync is switched on |
| `receiving` | Whether recent picture colors are arriving |
| `area` | The Entertainment area's name |
| `screen` | `on`, `dim` or `off` from Tizen's display state, or `unknown` where the TV doesn't report it |
| `service_uptime_seconds` | How long the service has been running |

Only `GET` is answered. Status needs no key, never changes anything and
contains no credentials or addresses.

## Register a device

![External access page layout](images/tv-external-access.png)

1. On the TV, open Overscan → **Settings → External access**. The page shows
   a six-character code and the TV's address.
2. While the page is open, send the code and a name for the device:

   ```sh
   curl -X POST http://<tv-address>:8765/v1/register \
     -H 'Content-Type: application/json' \
     -d '{"code": "K7Q2MX", "name": "Home Assistant"}'
   ```

   ```json
   {"username":"Home Assistant","api_key":"q3Jx…"}
   ```

3. Keep the `username` and `api_key`. The TV shows **Registered Home Assistant**.

The code:

- uses letters and digits, without `0`, `O`, `1` and `I`, and ignores case.
- works only while the page is open. Leaving the page with BACK, or leaving
  or closing the app, ends it at once. While the page is open, the menu's
  status polls, every two seconds, keep it alive. If the menu stops without
  saying so, for example because it crashed, the code expires six seconds
  after the last poll. Without that limit, a code left behind by a crashed
  menu would stay valid while no longer on screen, possibly for days. An
  automation could then keep guessing codes until one worked.
- registers one device. The page then shows a new code for the next device.
- is replaced after five wrong attempts.

Wrong or expired codes get 403. The name becomes the device's username: 1 to 64
printable ASCII characters, without `"`, `\` or `:`. Any other name gets 400,
and so does a name already registered, ignoring case. Neither uses up the code,
so the device can try again with another name. The name is checked only after
the code, so registered names can't be discovered without it.

Each device gets its own 256-bit key. Keys survive updates and restarts.

## Forget devices

**Forget devices** on the External access page removes every registered device.
Their keys stop working at once, and each device must register again with a new
code. The button is disabled while no device is registered. OK asks to confirm.
**Keep devices** is focused first; move RIGHT to **Forget all** and press OK.
BACK cancels and leaves the code on screen.

Removing or replacing a single device's key is not possible. To give a device a
new key under the same name, forget all devices and register them again.

## Start and stop

`/v1/start` and `/v1/stop` use HTTP Digest authentication (RFC 7616) with
SHA-256. The username is the registered name and the password is the API key.
The first request gets 401 with a challenge, and the client sends it again
signed. The key itself is never sent.

```sh
curl --digest -u 'Home Assistant:<api_key>' -X POST http://<tv-address>:8765/v1/start
curl --digest -u 'Home Assistant:<api_key>' -X POST http://<tv-address>:8765/v1/stop
```

```json
{"enabled":true}
```

| Status | Meaning |
| --- | --- |
| 200 | Done. Sync then connects as it does from the menu; `/v1/status` shows its progress. While the Overscan menu is open on the TV, it holds the lights, so they follow the picture only once the menu closes |
| 401 | Not signed, or a wrong username or key. `stale=true` in the challenge means the nonce expired or was already used: sign again with the new one |
| 409 | Not possible now: setup isn't finished, no room is chosen, the TV can't be captured, or (for `/v1/start`) the screen is off |

`/v1/start` is refused while the TV's screen is off, so an automation can't
light the room for a TV in standby. With the screen on, it ends a `standby`
left from when the TV turned off or the service started, as opening the menu
does. `/v1/stop` always works. Where the TV doesn't report its screen state
(`"screen":"unknown"`), `/v1/start` isn't refused for it.

The TV offers one challenge: `realm="Overscan"`, `qop="auth"`,
`algorithm=SHA-256`. Each nonce lasts five minutes and accepts each request
counter (`nc`) once, so a captured request can't be replayed.

Clients that support SHA-256 Digest include Home Assistant (`httpx`), Python
`requests`, .NET's `HttpClient` and curl on Linux and macOS. curl on Windows,
both the built-in one and Git's, hands Digest to Windows, which has no SHA-256
Digest; it fails with `SEC_E_QOP_NOT_SUPPORTED`. Clients that only do MD5,
such as Python's `urllib`, cannot sign in either.

## Home Assistant

```yaml
rest_command:
  overscan_start:
    url: http://<tv-address>:8765/v1/start
    method: POST
    authentication: digest
    username: Home Assistant
    password: !secret overscan_api_key
  overscan_stop:
    url: http://<tv-address>:8765/v1/stop
    method: POST
    authentication: digest
    username: Home Assistant
    password: !secret overscan_api_key

sensor:
  - platform: rest
    name: Overscan sync
    resource: http://<tv-address>:8765/v1/status
    value_template: "{{ value_json.state }}"
    json_attributes: [enabled, receiving, area]
```

In `secrets.yaml`, `overscan_api_key: "<api_key>"`. An automation can then call
`rest_command.overscan_start` when the TV switches to an HDMI input.

## Security

The API uses plain HTTP on the local network. Anyone who can reach the TV can
read `/v1/status`. Digest keeps the key off the network, and nonces can't be
reused, but the traffic itself is not encrypted. Someone who can read it sees
which requests were sent. Someone who can also alter traffic between your device
and the TV could change a request in transit. Use the API on a network you
trust.

To check Digest responses, the TV stores each device's name and
SHA-256(name:Overscan:key), not the key. That hash is enough to sign requests
for that device. Help →
Technical details → Timings shows a line with the port and how many devices
are registered.

## Tested

The status endpoint was tested on a 2023 S90C (Tizen 9), connected by Ethernet,
and the start at boot also on a 2019 Frame (LS03R, Tizen 5.0):

| Check | TV | Result |
| --- | --- | --- |
| Reply with the menu open, after it closes, with sync on and off, on an HDMI input, in a TV app | S90C | Works |
| Reply in standby and after waking | S90C | Works |
| Reply after a power cut, before opening Overscan | S90C | Works |
| Reply after a power cut, before opening Overscan, with launch-on-event instead of on-boot | S90C | No reply |
| Reply after a power cut, before opening Overscan | 2019 Frame | No reply |

Registering a device and starting and stopping sync over the API have also been
tested on a TV. The automated tests sign requests with .NET's own Digest client
and check the hashing against RFC 7616's SHA-256 example.
