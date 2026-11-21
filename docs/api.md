# Local API

Overscan's TV service answers HTTP requests on port 8765 of the local network.
Home Assistant or another app can use it to read the sync state and to start or
stop sync while another input or app is on screen. The service starts at boot,
so the API answers before anyone opens the menu (see
[Start at boot](architecture-native-tv.md#start-at-boot)).

| Request | Does |
| --- | --- |
| `GET /status` | Reads the sync state |
| `POST /start` | Turns sync on |
| `POST /stop` | Turns sync off |

There is no authentication: any device on the local network can use the API.
Every reply is JSON. Errors look like `{"error": "…"}`.

## Status

```sh
curl http://<tv-address>:8765/status
```

```json
{"app":"Overscan","version":"1.2.4","state":"off","enabled":false,"receiving":false,"area":"Living room","service_uptime_seconds":24,"started_seconds_after_boot":72,"first_launched_by":"system"}
```

| Field | Meaning |
| --- | --- |
| `state` | The service state: for example `setup`, `off`, `waiting`, `connecting`, `streaming`, `restoring`, `retrying` or `error` |
| `enabled` | Whether sync is switched on |
| `receiving` | Whether recent picture colors are arriving |
| `area` | The Entertainment area's name |
| `service_uptime_seconds` | How long the service has been running |
| `started_seconds_after_boot` | How long the TV had been up when the service started |
| `first_launched_by` | `system` for a start at boot, `org.tizenhuesync.tv.ui` for the menu |

Only `GET` is answered. Status never changes anything and contains no
credentials or addresses.

## Start and stop

```sh
curl -X POST http://<tv-address>:8765/start
curl -X POST http://<tv-address>:8765/stop
```

```json
{"enabled":true}
```

| Status | Meaning |
| --- | --- |
| 200 | Done. Sync then connects as it does from the menu; `/status` shows its progress |
| 409 | Not possible now: setup isn't finished, no room is chosen, or the TV can't be captured |

## Home Assistant

```yaml
rest_command:
  overscan_start:
    url: http://<tv-address>:8765/start
    method: POST
  overscan_stop:
    url: http://<tv-address>:8765/stop
    method: POST

sensor:
  - platform: rest
    name: Overscan sync
    resource: http://<tv-address>:8765/status
    value_template: "{{ value_json.state }}"
    json_attributes: [enabled, receiving, area]
```

An automation can then call `rest_command.overscan_start` when the TV switches
to an HDMI input.

## Security

The API uses plain HTTP without authentication, like many local-only smart-home
devices. Anyone who can reach the TV on the network can read `/status` and start
or stop sync. The API can't read or change the Hue Bridge pairing, settings or
anything else. Use it only on a network you trust. Help & details → Technical
details → Timings shows the port the API listens on.

## Tested

The status endpoint and the start at boot were tested on one TV, connected by
Ethernet:

| Check | Result |
| --- | --- |
| Reply with the menu open, after it closes, with sync on and off, on an HDMI input, in a TV app | Works |
| Reply in standby and after waking | Works |
| Reply after a power cut, before opening Overscan | Works (`first_launched_by: "system"`) |
| Same, with launch-on-event only and no on-boot | No reply |

Starting and stopping sync over the API have also been tested on a TV.
