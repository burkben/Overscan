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

The bars are found by row brightness, and the picture area in use changes only
when a new reading repeats. A film's bars or a full picture, bright across the
width at their first and last rows, are taken on the second frame. A reading
with a soft edge, such as a picture that fades into black or a logo on a black
screen, must hold for a second and differ from the area in use by more than a
twelfth of the height. A side with no lit rows changes nothing. Before this,
the area followed every frame, and on a screen that fades into black at the top
the lights along that edge stepped several times a second.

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

Each streaming session owns its original area and light snapshot. The service
reads all area lights before writing anything. If a lamp is missing, has no
power state or is still streaming, startup waits and retries. Stop closes
DTLS and requests a stop for the original area. The TV uses the current
**When sync stops** preference when releasing the room.

In Automatic, the service reads `/clip/v2/resource/behavior_instance` over
the paired HTTPS connection after requesting stop. It looks for an enabled
Hue light state after streaming script targeting this Entertainment area
and recognizes previous state, scene, off and keep color. The lookup has
a 1.2 second budget. Overscan does not log, persist or edit the rules.
When no supported action is found or the lookup is unavailable, Automatic
falls back to the TV's snapshot. A bridge identity error halts the session.
Choosing Hue app or Overscan explicitly skips the lookup.

With Hue handling the lights, the TV never writes a snapshot or retries
after release. After 1.1 seconds, it reads lamp states for diagnostics
with a 1.2 second budget. A failed read cannot trigger a restore.

When Overscan restores the snapshot, off lamps receive only power and
transition duration. Lit lamps also receive brightness and, where available,
a gradient, a valid white temperature or XY color. These are static settings.
Overscan cannot restart a dynamic scene from a snapshot. With a 400 ms
transition, the service checks the bridge about 1.1 seconds
after the last write. It retries only a visible mismatch on a light outside
a stream, then checks that light again after 650 ms. The whole cleanup has a
ten-second budget. **Last restore** reports what the bridge returned. Actual
light output and later changes by another client can differ.

If a TV restore is incomplete, an automatic reconnect within 30 seconds can
reuse the original snapshot for the same area and set of light IDs. A manual
Stop, area switch, change of restore preference or standby clears that
in-memory copy. Reset waits for the old
workers to finish before forgetting pairing. Cleanup is best-effort if the
bridge is unreachable, and power loss cannot run it. Only one TV should sync
through a shared bridge at a time.

The service reads Tizen's display state (`Tizen.System.Display`, which needs
the public `display` privilege) from its change event, every two seconds,
and on each menu request. The display callback records the change and
queues work. A slow native read cannot hold the display callback lock.
An off/on pair keeps its off edge even if both events precede the worker.
New capture calls wait one second after off to on or dim to normal.
When the screen turns off, the session is cancelled
through the same path as Stop, so the area is stopped and the lights restored,
and capture pauses. The saved power setting is not touched; the session state
reads `standby`. With **Resume on wake** on (`tv.resume_on_wake`), the standby
ends when the screen is reported on again. Off, it ends at the first menu
request or local API start that arrives with the screen on. A menu request
that arrives while the screen is off never ends it, so a menu left open when
the TV was switched off cannot light the room. An unreported state is ignored. None of this starts the
service. If Tizen ends it in standby and does not relaunch it, open Overscan.

## Art Mode

`tv.art_mode_policy` is independent of `tv.resume_on_wake`. The default
(`sync`) leaves artwork syncing. For `tv`, the service uses Tizen's
[running application context](https://github.com/Samsung/TizenFX/blob/API5/src/Tizen.Applications.Common/Tizen.Applications/ApplicationRunningContext.cs)
for [Samsung's Art app ID](https://github.com/TheFab21/ha-samsungtv-smart/blob/master/custom_components/samsungtv_smart/const.py)
(`org.tizen.art-app`). Only a foreground report counts as artwork. A background
or terminated app counts as off. If the app disappears after being observed,
that also counts as off. An absent app that has never been seen and failed
queries give an unknown reading. Some firmware hides the app. The service
never enumerates other applications or sends the Art app a command.
Only a background poll queries the app manager. Polls cannot overlap.
At startup or wake, the TV choice waits for the first result. An unknown
result leaves a previous pause in place. A result that crossed a screen-off
event is discarded.

For `external`, a paired client reports the state through the same API.
This choice holds the room at startup and after sleep until a valid signal
arrives. Observations are in memory only. An unknown reading cannot release
an existing hold. A change of policy clears the old observation.

The sender and capture share a pause flag combining power and Art Mode.
Both holds must clear before capture resumes. The mailbox discards pictures
from before that point, including reads still in progress. A manual Stop
remains in effect across both transitions. An automatic return blends from
an approximation of the current lamp colors to the changing picture over
1.5 seconds, starting with the first packet. The sender applies a smoothstep
curve after brightness and color processing. A menu hold freezes the fade.
Unknown or off lamps start dark. Color is estimated per lamp, so several
channels on a gradient strip can share a starting color.

Before smoothing, every frame from either source passes a still-picture guard
(`StillPictureGuard`). Once the zone colors have stayed within 0.02 (sRGB) of
the previous frame for two seconds, a frame that differs is replaced by the
still picture, for at most two frames in a row; Dominant color gets the still
picture's palettes too. A third differing frame is followed and becomes the
new picture, and a gap of more than a second between frames starts the guard
again. Stable screen captures can slow to five reads per second. The first
different reading resumes regular pacing, even if the guard holds the change.
The guard was added for [a Frame whose light flashed in Art Mode](https://github.com/burkben/Overscan/issues/16). It does not determine whether Art Mode is active.

## Start at boot

The service manifest sets `on-boot` and `auto-restart`. Whether the service then
starts at boot depends on the TV. In tests of earlier builds of
[PR 9](https://github.com/burkben/Overscan/pull/9), a 2023 S90C (Tizen 9) ran it after a full
restart before anyone opened the menu. On a 2019 Frame (LS03R, Tizen 5.0) it
did not. The service and local API started once Overscan had been
opened after power-on. A 2022 Frame on Ethernet also failed to resume
reliably with 1.2.8. The first menu delay in 1.2.9 helps separate a service
already running in the background from one starting as the menu opens.
These flags are intended for the sideloaded package. On the S90C a
launch-on-event test alone did not start the service at boot.

Sync left on when the service starts, whether Tizen started it at boot,
auto-restart started it again after a crash, or the menu opened it, follows
**Resume on wake**. Off, the runtime starts in the same standby as after the
screen turns off, so a TV doesn't light the room on its own at power-on; the
first menu request with the screen on ends it. On, sync starts with the
service. The saved choice is not changed.

Screen and wake policy are applied before either worker starts. On TVs where
the color sampler is the picture source, the service waits until the menu
opens or sync is on and the initial eight-second hold expires. Loading it when the
menu opens lets the menu say before the first Start when the TV has no usable
sampler. One test start, made while the TV was still starting, ended the
service inside the sampler's first call. That left
the sampler's crash marker set, which disables the sampler for every later
start and survives updates. The marker is therefore cleared when the service
starts, at most once per boot. If the retried call ends the service again in
the same boot, the marker stays until the next boot, so auto-restart cannot
loop. A boot is recognized by the kernel's boot ID or, where that can't be
read, by the boot time worked out from `/proc/uptime` and the clock. If
neither can be read, the marker is left alone. Help → Technical details → Power & API shows
the result as `Sampler guard reset: …`.

## Local API

The service answers HTTP on port 8765 of the local network, or the next free
port up to 8774 if another app holds 8765 before any device is registered. `GET /v1/status` is
unauthenticated and read-only. A device registers with a six-character code that
Settings → External access shows only while that page is open, and gets its own
API key. The TV sends this key once, in the unencrypted registration reply.
`POST /v1/start`, `POST /v1/stop`, settings reads and writes, and Art Mode
reports use HTTP Digest (SHA-256) with the device name and key. Each change
fits in the signed request target. The TV keeps a separate Digest hash per
registration, so any one key can be revoked. The port opens only for a
registered device or while the External access page shows a code. A code
left by a menu that ended without closing the page closes the port when its
lease runs out. A failed listener retries while access is enabled. The TV and
API use one background Hue room refresh and one set of validated controls.
The menu stops resending settings and power once the request carrying them
has been acknowledged. Only the bundled UI can send menu commands and
receive the full Tizen AppControl reply. Other callers get an empty failure
if they requested a reply. See [Local API](api.md).

## Runtime compatibility

The UI/service target API 5. Core remains free of Tizen references. Json.NET is
renamed at build time to **TizenHueSync.Json** to prevent the platform's older
assembly satisfying an incompatible reference. Tests load the actual packaged
DLLs in both clean and older-JSON contexts. See [build internals](../tv/build/README.md).

App IDs, Preference keys and signing identity form the update and persistence
contracts. Keep them stable across Overscan releases so updates preserve pairing
and settings. Builds require only this repository and the documented toolchain.
