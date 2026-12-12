# Native TV architecture

Overscan runs capture and Hue Entertainment streaming inside one Tizen .NET
service. A separate NUI application provides the remote-controlled menu.

```mermaid
flowchart LR
    Menu[Overscan menu] -->|AppControl| Runtime[TV service]
    Capture[Native video capture] --> Slot[Latest frame]
    Slot --> Mapping[Color and light mapping]
    Mapping --> Sender[DTLS sender]
    Runtime --> Capture
    Runtime --> Sender
    Runtime -->|Pinned HTTPS| Bridge[Hue Bridge]
    Sender -->|HueStream| Bridge
```

## Source layout

| Directory | Responsibility |
| --- | --- |
| `tv/core` | Tizen-independent `netstandard2.0` bridge client, pairing, mapping, sender and session ownership |
| `tv/service` | Tizen Preference, background workers and device capture |
| `tv/ui` | NUI launcher and renderer |
| `tv/shared` | Menu scene, remote navigation and AppControl protocol |
| `tv/core.tests` | Unit/integration tests, synthetic fixtures and frozen capture oracle |
| `tv/ui.preview` | Exports shared layout geometry for desktop inspection |
| `tv/build`, `tv/package.checks` | Private JSON assembly generation and packaged startup verification |
| `hue` | Unchanged Python reference client, fixtures' oracle and mock bridge |

## Capture and color

The tested 2019 Frame path loads the TV's `libsec-video-capture.so.0` and captures
640×360 NV12 frames. Overscan samples 50 perimeter zones, excludes detected top/
bottom black bars and uses the outer 12% of the remaining picture. It keeps only
the latest frame rather than queuing old pictures.

Average blends linear-light colors, gamut maps and smooths them. Dominant uses
local hue distributions to choose a stronger color. Each Hue channel combines
zones according to its configured light position. New setup uses the tested
stretch mapping preset, sigma 0.45 and Average. See [color styles](colour-comparison.md).

The Brightness setting acts last, on the color about to be sent. Standard, the
default, sends it unchanged. Dim scales it to half in linear light. Bright,
Brighter and Brightest apply a lift L of 4, 10 or 25: a light's strongest
component p becomes p·L / (1 + (L−1)·p), and the other two components are
scaled by the same factor. A color near black is multiplied by almost L and a
color at full strength not at all, so nothing clips, hue and saturation are
kept, and black stays black. Smoothing runs on the unlifted colors, and the
idle fade is applied after the lift. While the menu holds the lights, the
brightness picker shows the held scene at the highlighted level; nothing is
saved until OK. The factors live in `tv/core/Brightness.cs` and have not yet
been tuned against real lights.

The stretch fit maps a box of light positions onto the screen. When the area has
a light with several channels that by itself spans both width and height, such
as a gradient strip around the TV, that light's channels are the box: the strip
fills the screen edge to edge, and every other light is placed relative to it
and held at the screen edge when it sits outside. Each light is judged on its
own, so rows and columns of segments (a light tube, gradient floor lamps either
side of the TV) never form the box, even together. Without a light that spans
both, the box is all lights, as in the Python reference.

Holding lights at the edge of the strip matches Samsung's own Hue Sync app. With
a gradient strip around a 2023 S90C and a Hue Go beside the TV, the Hue app was
checked against a full-screen test pattern: lights outside the strip took the
color of the strip's nearest edge, not of a point further out.

Captures that report an error or an unexpected size or format are skipped
without analysis, so the previous frame ages and fades normally.

The TV's color sampler, used during protected video and where the capture
library is missing, reads a ring of 16 points and interpolates them onto the
edge zones. It skips the bottom edge when the room has no light along it. Once a
sync session has read the room, each light's nearest zone is found with the
same distance the mapping uses (after the stretch fit). If none of them is a
bottom zone other than the two corner zones, the 5 ring points on the bottom are
not read, leaving 11, and the side zones are not blended across the gap. Those
frames are marked as having no bottom edge and the mapping is rebuilt without
it, so lights near the bottom corners follow the lowest side zones. A TV
gradient strip (three segments along the top, two down each side) needs no
bottom edge. Until the room is known, all 16 points are read.

Screen capture always reads the whole frame, bottom edge included. From 1.2.5
it asks the same question of the room and, when no light sits along the bottom
edge, publishes its frames marked the same way, so the mapping leaves that edge
out for both picture sources. Before 1.2.5 a captured frame's bottom edge was
blended into every light near it: with a TV gradient strip placed as a bridge
reported one, 61% of a lower end's color came from the bottom edge, and white
subtitles in a dark scene lifted it from sRGB 10 to between 42 and 78. Lights behind the viewer,
which follow a whole column and ignore height, likewise follow the top of
their column rather than its top and bottom when the bottom edge is left out.
A room with a light along the bottom edge is mapped as before.

The sender has a 25 Hz cap. The default Output-clocked response smooths each
light's target and advances it at a steady 25 Hz; smoothing between captures
does not create new captured frames. Current, the earlier default, sends fresh
captures as they arrive, with 5 Hz keepalives; the cap is not a claim of 25
unique captured frames per second. Direct sends unsmoothed colors on Current's
schedule. Capture support and color conversion can vary by TV/firmware.

## Update notice

While the menu is open, the service reads this repository's release list from
GitHub at most once a day, or an hour after a failed attempt, and tells the menu
about a newer release. It picks the release the Apps2Samsung catalog installs:
the newest stable release with an `Overscan-*.tpk` installer, or the newest
prerelease while there is no stable one. A release counts once it is three
hours old by GitHub's clock, after the catalog's two-hourly sync has had time to
take it. The request carries only a generic `User-Agent`. The app cannot install
packages itself; Apps2Samsung re-signs each release for the TV it installs on.

## Pairing, ownership and shutdown

Setup discovers a bridge, pairs through the physical link button and saves the
credentials and Entertainment area in this TV's Preference data. An incomplete
pairing survives app restart. Capture/streaming workers start only after setup
has a complete pairing and area. Sync stays off until Start.

Authenticated HTTPS connections verify the bridge's subject identity and
certificate fingerprint. A first pin is saved before acceptance; pin changes
fail closed. Discovery probes carry no credentials. Pairing requests are bounded,
idempotent by request ID, and associated with a context so stale controls cannot
cross a reset.

Opening the menu renews a temporary color hold. Start/Resume sends the desired
power, selected settings and hold release together, then closes when the local
service confirms. BACK from the main menu releases the hold while retaining the
requested power state.

Each streaming session owns its original area and snapshot of the lights. Stop
closes DTLS, stops the area and attempts to restore those settings. Reset waits
for the old workers to finish before forgetting pairing; failure retains the
old data. Cleanup is best-effort if the bridge is unreachable, and power loss
cannot run it. Only one TV should sync through a shared bridge at a time.

The service reads Tizen's display state (`Tizen.System.Display`, which needs
the public `display` privilege): from its change event, every five seconds,
and on each menu request. When the screen turns off, the session is cancelled
through the same path as Stop, so the area is stopped and the lights restored,
and capture pauses. The saved power setting is not touched; the session state
reads `standby`. With **Resume on wake** on (`tv.resume_on_wake`), the standby
ends when the screen is reported on again. Off, it ends at the first menu
request that arrives with the screen on. A menu request that arrives while the
screen is off never ends it, so a menu left open when the TV was switched off
cannot light the room. An unreported state is ignored. None of this starts the
service: a TV that ends it in standby resumes only once Overscan is opened.

Before smoothing, every frame from either source passes a still-picture guard
(`StillPictureGuard`). Once the zone colors have stayed within 0.02 (sRGB) of
the previous frame for two seconds, a frame that differs is replaced by the
still picture, for at most two frames in a row; Dominant color gets the still
picture's palettes too. A third differing frame is followed and becomes the
new picture, and a gap of more than a second between frames starts the guard
again. It was added for a Frame whose light flashed in Art Mode (issue 16) and
has not been run on a TV.

## Start at boot

The service manifest sets `on-boot` and `auto-restart`. Whether the service then
starts at boot depends on the TV. On a 2023 S90C (Tizen 9) it runs after a full
restart before anyone opens the menu. On a 2019 Frame (LS03R, Tizen 5.0) it
doesn't, and the service, with the local API, starts once Overscan has been
opened after power-on.
Samsung's store rejects these attributes; a sideloaded install accepts them.
Tizen's launch-on-event cannot start an app at boot.

When Tizen starts the service at boot, sync left on in an earlier boot stays
off, so a TV never starts lighting the room on its own at power-on; the menu or
the local API turns it on. When the menu starts the service, sync keeps its
saved value, as it does on TVs where the service doesn't start at boot. Each
save with sync on notes the boot (the boot ID, or else the boot time), so when
auto-restart starts the service again after a crash, sync that was turned on in
the same boot stays on. Who started the service is known only from its first
launch request, so sync left on in an earlier boot is held off until that
request arrives, and resumes only if it came from the menu.

On TVs where the color sampler is the picture source, the service waits until
the menu opens or sync is on before calling the sampler. Loading it when the
menu opens lets the menu say before the first Start when the TV has no usable
sampler. One test start, made while the TV was still starting, ended the
service inside the sampler's first call. That left
the sampler's crash marker set, which disables the sampler for every later
start and survives updates. The marker is therefore cleared when the service
starts, at most once per boot. If the retried call ends the service again in
the same boot, the marker stays until the next boot, so auto-restart cannot
loop. A boot is recognized by the kernel's boot ID or, where that can't be
read, by the boot time worked out from `/proc/uptime` and the clock. If
neither can be read, the marker is left alone. Help & details shows the result
as `Sampler guard reset: …`.

## Local API

The service answers HTTP on port 8765 of the local network. `GET /v1/status` is
unauthenticated and read-only. A device registers with a six-character code that
Help & details → Home automation shows only while that page is open, and gets
its own API key. `POST /v1/start` and `POST /v1/stop` need HTTP Digest
(SHA-256) with the name as the username and the key as the password, so the key
never crosses the network. The TV stores the Digest hash, not the key. The port is open only
while a device is registered or the Home automation page shows a code; a code
left by a menu that ended without closing the page closes the port when its
lease runs out. See [Local API](api.md).

## Runtime compatibility

The UI/service target API 5. Core remains free of Tizen references. Json.NET is
renamed at build time to **TizenHueSync.Json** to prevent the platform's older
assembly satisfying an incompatible reference. Tests load the actual packaged
DLLs in both clean and older-JSON contexts. See [build internals](../tv/build/README.md).

App IDs, Preference keys and signing identity form the update and persistence
contracts. Keep them stable across Overscan releases so updates preserve pairing
and settings. Builds require only this repository and the documented toolchain.
