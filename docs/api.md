# Local API

Overscan's TV service answers HTTP requests on port 8765 of the local network,
or on the next free port up to 8774 when [another app has 8765](#when-another-app-uses-port-8765).
[Home Assistant](home-assistant.md) or another paired client can read
settings, adjust sync and select a room while another input or app is on screen. Whether the service starts at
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
| `POST /v1/start` | Digest | Turns sync on |
| `POST /v1/stop` | Digest | Turns sync off |
| `GET /v1/settings` | Digest | Reads settings, choices, rooms and Art Mode |
| `POST /v1/settings/{field}/{value}` | Digest | Changes one setting |
| `POST /v1/art-mode/{state}` | Digest | Reports artwork when the TV owner selected **Pause via API** |

### When another app uses port 8765

On some TVs another app already answers on port 8765. The TV's SmartThings hub
did on a 2025 set: `curl` reported `Received HTTP/0.9 when not allowed`, because
the hub answers in TLS. From the release after 1.2.10, if 8765 is taken when
**Settings → External access** opens and no device is registered, Overscan
listens on the next free port up to 8774. The address on that page and the
`API:` line under **Help → Technical details → Power & API** show the port in
use. Use it in place of 8765 in the examples below. The TV remembers it. While
a device is registered the port does not move, since that device knows only the
one it paired on; a busy port is retried and reported on the `API:` line.

Every endpoint is under `/v1`. Paths without it answer 404. Every reply is
JSON. Errors look like `{"error": "…"}`.

The TV answers one request at a time. A request may have up to 8 KB of headers
and a 4 KB body. If a request takes longer than 5 seconds the TV closes the
connection without replying.

Replace `192.0.2.40` in the examples with the address displayed by the TV.
Use the name and key of your own registration with each Digest request.

## Status

```sh
curl http://192.0.2.40:8765/v1/status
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
contains no credentials, room lists or control choices. A response with
`enabled: true` and `state: standby` means the TV remembers your choice and
has released the room. Look for `state: streaming` to confirm a live session.
See the authenticated settings response for the Art Mode signal.

## Register a device

![External access page layout](images/tv-external-access.png)

1. On the TV, open Overscan → **Settings → External access**. The page shows
   a six-character code and the TV's address.
2. While the page is open, send the code and a name for the device:

   ```sh
   curl -X POST http://192.0.2.40:8765/v1/register \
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

In **Settings → External access**, use LEFT or RIGHT to select a name.
Press OK, check the full name, then move RIGHT and confirm **Forget device**.
The other keys still work. To revoke every key, choose **All devices** and
confirm **Forget all**. Both confirmations start on the safe choice. BACK
cancels. After removing the last device, leave External access to close the port.

A forgotten device needs a new code and key. Its name is available again.
Only the TV can list registrations or forget a device.

## Start and stop

`/v1/start` and `/v1/stop` use HTTP Digest authentication (RFC 7616) with
SHA-256. The username is the registered name and the password is the API key.
The first request gets 401 with a challenge, and the client sends it again
signed. These requests do not send the key again. The curl examples prompt
for the API key so it can stay out of shell history.

```sh
curl --digest --user 'Home Assistant' -X POST http://192.0.2.40:8765/v1/start
curl --digest --user 'Home Assistant' -X POST http://192.0.2.40:8765/v1/stop
```

```json
{"enabled":true}
```

| Status | Meaning |
| --- | --- |
| 200 | Done. Sync then connects as it does from the menu; `/v1/status` shows its progress. While the Overscan menu is open on the TV, it holds the lights, so they follow the picture only once the menu closes |
| 401 | Not signed, or a wrong username or key. `stale=true` in the challenge means the nonce expired or was already used: sign again with the new one |
| 409 | Finish setup first. Start also requires a room, a working sender and available capture. Start is refused during screen off, an Art Mode pause or a wait for a fresh external signal. |

`/v1/start` is refused while the TV's screen is off, so an automation can't
light the room for a TV in standby. With the screen on, it ends a `standby`
left from when the TV turned off or the service started, as opening the menu
does. Once setup is complete, `/v1/stop` also works with the screen off or during an Art Mode pause.
An `unknown` screen reading leaves the last known power state in effect.
After an off report, Start waits for an on or dim reading. On TVs that
never report power, Start is available if the other checks pass.

The TV offers one challenge: `realm="Overscan"`, `qop="auth"`,
`algorithm=SHA-256`. Each nonce lasts five minutes and accepts each request
counter (`nc`) once, so a captured request can't be replayed.

Use a client with SHA-256 Digest support. The examples use curl. The
community integration implements Digest itself.

## Settings

```sh
curl --digest --user 'HA settings' http://192.0.2.40:8765/v1/settings
```

A paired response for a TV with a single room looks like this.

```json
{
  "brightness": "standard",
  "colour_mode": "average",
  "response_mode": "output-clocked",
  "area_id": "00000000-0000-0000-0000-000000000001",
  "areas": [{"id":"00000000-0000-0000-0000-000000000001","name":"Living room"}],
  "areas_state": "ready",
  "choices": {
    "brightness": ["dim","standard","bright","brighter","brightest"],
    "colour_mode": ["average","dominant"],
    "response_mode": ["current","direct","output-clocked","fast"]
  },
  "resume_on_wake": true,
  "screen": "on",
  "art_mode_policy": "tv",
  "art_mode": "off",
  "art_seen": true,
  "art_paused": false
}
```

Use a value from `choices` for the three picture settings. For `area_id`,
choose an ID from `areas` on this TV. Room names can repeat. The list contains
only names and IDs. A background refresh verifies the paired bridge and reads
available rooms without taking control of the lights. After 60 seconds the
next request starts a refresh. The previous list stays usable during that
read. A failure hides the list and delays retries for 10 seconds. With the
screen off the API uses the cache without contacting the bridge.

- `ready` means the list can be used.
- `loading` means a read is in progress without a usable list. Poll again before changing rooms.
- `unavailable` means the list could not be read, the bridge has no usable
  rooms or the TV went to sleep before it had a list. Check the bridge and
  refresh **Room** on the TV.

Send one setting per POST. Put the entire change in the path because Digest
with `qop=auth` signs the method and request target. Settings and Art Mode
requests accept no body or query string.

```sh
curl --digest --user 'HA settings' -X POST http://192.0.2.40:8765/v1/settings/brightness/bright
curl --digest --user 'HA settings' -X POST http://192.0.2.40:8765/v1/settings/colour_mode/dominant
curl --digest --user 'HA settings' -X POST http://192.0.2.40:8765/v1/settings/response_mode/direct
curl --digest --user 'HA settings' -X POST http://192.0.2.40:8765/v1/settings/area_id/00000000-0000-0000-0000-000000000001
```

A successful change returns the field and its value, such as
`{"brightness":"bright","saved":true}`. A live picture setting can take
effect with `saved:false` if TV storage failed. Retry to save it. A room
change that cannot be saved fails with 409 and keeps the old room. During
sync, the service restores the old room before starting the new one.
Changing any setting leaves the power switch and standby policy alone.

Invalid values or fields return 400. Setup in progress, an unavailable
room and a first room read still in progress return 409. Resume on wake, Art Mode policy,
capture options, bridge pairing and key management are TV-only choices.

## Art Mode reports

`art_mode_policy` is `sync` for **Keep syncing** (default), `tv` for
**Pause on TV**, or `external` for **Pause via API**. The current signal
`art_mode` is `on`, `off` or `unknown`. `art_seen` records whether this
source detected artwork during the current service session. Switching
sources clears it. `art_paused` indicates a hold on capture and streaming.

Only when **Pause via API** is selected, a paired client can report a signal
from an independent sensor. This endpoint never switches the TV into or out
of Art Mode.

```sh
curl --digest --user 'HA settings' -X POST http://192.0.2.40:8765/v1/art-mode/on
curl --digest --user 'HA settings' -X POST http://192.0.2.40:8765/v1/art-mode/off
```

- `on` releases the lights. A successful reply is `{"art_mode":"on","art_paused":true}`.
- `off` releases the Art Mode hold. The saved power switch and wake policy still apply.
- `unknown` keeps the previous hold. Report only confirmed viewing as `off`.

After startup and each screen-off cycle this source waits for a fresh reading.
A report gets 409 while the screen is off or when another source is selected.
Send the current reading again when the TV wakes. Use a single source per TV.
See [Home Assistant setup and example packages](home-assistant.md).

## Security

Pair and use the API only on a trusted local network. It uses plain HTTP.
The initial `/v1/register` response contains the API key in clear text.
Subsequent authenticated requests use Digest without sending the key again.
Anyone who can reach the TV can read `/v1/status`. Others who can observe
network traffic may see pairing data and requests. Someone able to change
traffic in transit could also modify requests.

To check Digest responses, the TV stores each device's name and
SHA-256(name:Overscan:key), not the key. That hash is enough to sign requests
for that device. Help →
Technical details → Power & API shows a line with the port and how many devices
are registered.

## Tested

Earlier builds of [pull request 9](https://github.com/burkben/Overscan/pull/9) were tested on a 2023 S90C (Tizen 9), connected by Ethernet,
with startup also checked on a 2019 Frame (LS03R, Tizen 5.0):

| Check | TV | Result |
| --- | --- | --- |
| Reply with the menu open, after it closes, with sync on and off, on an HDMI input, in a TV app | S90C | Works |
| Reply in standby and after waking | S90C | Works |
| Reply after a power cut, before opening Overscan | S90C | Works |
| Reply after a power cut, before opening Overscan, with launch-on-event instead of on-boot | S90C | No reply |
| Reply after a power cut, before opening Overscan | 2019 Frame | No reply |

The Home Assistant community integration paired with 1.2.8 on a 2022 Frame
(LS03B) and its Sync switch worked. The additional settings and Art Mode
routes have host coverage only. The automated tests sign requests with .NET's own Digest client
and check the hashing against RFC 7616's SHA-256 example.
