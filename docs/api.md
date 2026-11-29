# Local API

Overscan's TV service answers HTTP requests on port 8765 of the local network.
Home Assistant or another app can use it to read the sync state and to start or
stop sync while another input or app is on screen. The service starts at boot,
so the API answers before anyone opens the menu (see
[Start at boot](architecture-native-tv.md#start-at-boot)). When the service
starts at boot, sync is off until the menu or `/start` turns it on.

The port is open only while it is in use: while at least one device is
registered, or while the TV’s phone pairing screen is open. On a TV that
has never registered a device, nothing listens on port 8765 until that page is
opened, and the port closes again when the page closes. Forgetting all devices
closes it once the page is left.

| Request | Authentication | Does |
| --- | --- | --- |
| `GET /status` | No | Reads the sync state |
| `POST /register` | The code on the TV | Gives a device its API key |
| `POST /start` | Digest: name and API key | Turns sync on |
| `POST /stop` | Digest: name and API key | Turns sync off |

API replies use JSON. The phone page and its assets use their own content types. Errors look like `{"error": "…"}`.

The TV answers one request at a time. A request may have up to 8 KB of headers
and a 4 KB body, and must arrive within 5 seconds; otherwise the TV closes the
connection without replying.

## Phone controls

The same opt-in listener serves a phone page at `http://<tv-address>:8765/`.
Installing or updating Overscan does not open this port for a TV with no
registered devices. Choose **Phone control** on the TV’s main menu. On your
phone, open the displayed address and enter the code. When the TV confirms
your device name, **Back to TV** is selected. Press **OK** or **Back** once
to watch again. Your phone can keep controlling sync while you watch.

Before registration, **Back** returns to the menu you came from. The same
pairing screen also opens from **Help & details → Home automation**.
The phone stores its device credential in this browser's local storage. Keep
browser storage enabled; clearing it requires pairing again under a new name,
or forgetting the registered devices on the TV first. A home-screen shortcut
uses the same local page. No Home Assistant, computer, account or cloud service
is required.

The page uses `/register`, public `/status`, and Digest-authenticated controls
on this listener. There is no second phone server or unauthenticated control
route. After pairing, remote access remains enabled across service restarts;
**Forget devices** and leaving the pairing screen closes it again. A device's
revoked credential is refused on its next control request. If all devices were
forgotten, open the TV's pairing page to make the page available again.

The page exposes Start/Stop, the existing color and response modes, an intensity
slider, five brightness presets, and Entertainment area selection. The slider's
0–100 positions are not percentages of the lamps' physical brightness: 0 sends
black, 20/40/60/80/100 select Dim/Standard/Bright/Brighter/Brightest, and positions
between them interpolate the existing scale and lift. Stop releases the lights;
an intensity of zero leaves sync enabled. A custom value is saved in the existing
brightness preference and appears in the TV menu.

Use two Entertainment areas to optionally include a room lamp: one containing
the strip and one containing the strip plus the lamp. Changing areas restores
excluded lights to their previous state, retains shared lights without an
intermediate restoration, and snapshots only newly included lights. A later
Stop restores the original state of the remaining lights. Selecting an area
while stopped keeps sync stopped. Area changes briefly reconnect the stream.

| Request | JSON body | Authentication |
| --- | --- | --- |
| `POST /brightness` | `{"brightness":"dim"}` | Digest |
| `POST /intensity` | `{"intensity":15}` | Digest |
| `POST /colour-mode` | `{"colour_mode":"average"}` | Digest |
| `POST /response-mode` | `{"response_mode":"output-clocked"}` | Digest |
| `POST /area` | `{"area_id":"<id from status>"}` | Digest |

Each settings request accepts exactly one listed field and returns the current
status. Invalid choices return 400; unavailable setup or a screen reported off
returns 409. Existing `/start` and `/stop` responses and authentication stay the
same. `/status` retains its original fields and adds control availability,
messages, selected settings, intensity limits, available choices, and areas.
Status is read-only and remains public while the listener is open. The phone
confirms settings through returned state and does not replay a failed change
after reconnection. An open TV menu retains its picture hold; close it to resume
picture-following output. Phone controls do not change the boot policy below.

The JavaScript SHA-256 implementation is bundled locally for browsers that do
not provide Web Crypto on an HTTP address. Pairing and all assets stay on the
local network. HTTP is not encrypted: the initial registration response carries
the device key, and Digest authenticates later requests without providing TLS
or protecting request bodies from an attacker who can modify network traffic.
Use a trusted home network. See [security and privacy](../SECURITY.md).

## Status

```sh
curl http://<tv-address>:8765/status
```

```json
{"app":"Overscan","version":"x.y.z","state":"off","enabled":false,"receiving":false,"area":"Living room","screen":"on","service_uptime_seconds":24}
```

| Field | Meaning |
| --- | --- |
| `state` | The service state: for example `setup`, `off`, `waiting`, `connecting`, `streaming`, `restoring`, `retrying` or `error` |
| `enabled` | Whether sync is switched on |
| `receiving` | Whether recent picture colors are arriving |
| `area` | The Entertainment area's name |
| `screen` | `on`, `dim` or `off` from Tizen's display state, or `unknown` where the TV doesn't report it |
| `service_uptime_seconds` | How long the service has been running |

Only `GET` is answered. Status needs no key, never changes anything and
contains no credentials or addresses.

## Register a device

1. On the TV, open Overscan → **Phone control**. The page
   shows a six-character code and the TV's address.
2. While the page is open, send the code and a name for the device:

   ```sh
   curl -X POST http://<tv-address>:8765/register \
     -H 'Content-Type: application/json' \
     -d '{"code": "K7Q2MX", "name": "Home Assistant"}'
   ```

   ```json
   {"username":"Home Assistant","api_key":"q3Jx…"}
   ```

3. Keep the `username` and `api_key`. The TV confirms that **Home Assistant** is paired.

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

Select **Forget devices** on the pairing screen to remove every registered device.
Their keys stop working at once, and each device must register again with a new
code. The button is disabled while no device is registered. OK asks to confirm.
**Keep devices** is focused first; move RIGHT to **Forget all** and press OK.
BACK cancels and leaves the code on screen.

Removing or replacing a single device's key is not possible. To give a device a
new key under the same name, forget all devices and register them again.

## Start and stop

`/start` and `/stop` use HTTP Digest authentication (RFC 7616) with SHA-256.
The username is the registered name and the password is the API key. The first
request gets 401 with a challenge, and the client sends it again signed. The key
itself is never sent.

```sh
curl --digest -u 'Home Assistant:<api_key>' -X POST http://<tv-address>:8765/start
curl --digest -u 'Home Assistant:<api_key>' -X POST http://<tv-address>:8765/stop
```

```json
{"enabled":true}
```

| Status | Meaning |
| --- | --- |
| 200 | Done. Sync then connects as it does from the menu; `/status` shows its progress |
| 401 | Not signed, or a wrong username or key. `stale=true` in the challenge means the nonce expired or was already used: sign again with the new one |
| 409 | Not possible now: setup isn't finished, no room is chosen, the TV can't be captured, or (for `/start`) the screen is off |

`/start` is refused while the TV's screen is off, so an automation can't light
the room for a TV in standby. `/stop` always works. Where the TV doesn't report
its screen state (`"screen":"unknown"`), `/start` isn't refused for it.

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
    url: http://<tv-address>:8765/start
    method: POST
    authentication: digest
    username: Home Assistant
    password: !secret overscan_api_key
  overscan_stop:
    url: http://<tv-address>:8765/stop
    method: POST
    authentication: digest
    username: Home Assistant
    password: !secret overscan_api_key

sensor:
  - platform: rest
    name: Overscan sync
    resource: http://<tv-address>:8765/status
    value_template: "{{ value_json.state }}"
    json_attributes: [enabled, receiving, area]
```

In `secrets.yaml`, `overscan_api_key: "<api_key>"`. An automation can then call
`rest_command.overscan_start` when the TV switches to an HDMI input.

## Security

The API uses plain HTTP on the local network. Anyone who can reach the TV can
read `/status`. The initial registration response contains the device key. Later requests use
Digest with replay protection. Someone who can read it sees
which requests were sent. Someone who can also alter traffic between your device
and the TV could change a request in transit. Use the API on a network you
trust.

To check Digest responses, the TV stores each device's name and
SHA-256(name:Overscan:key), not the key. That hash is enough to sign requests
for that device. Help & details →
Technical details → Timings shows a line with the port and how many devices
are registered.

## Tested

The status endpoint and the start at boot were tested on one TV, connected by
Ethernet:

| Check | Result |
| --- | --- |
| Reply with the menu open, after it closes, with sync on and off, on an HDMI input, in a TV app | Works |
| Reply in standby and after waking | Works |
| Reply after a power cut, before opening Overscan | Works |
| Same, with launch-on-event only and no on-boot | No reply |

Registering a device and starting and stopping sync over the API have also been
tested on a TV. The automated tests sign requests with .NET's own Digest client
and check the hashing against RFC 7616's SHA-256 example.
