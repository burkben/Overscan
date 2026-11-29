# Overscan remote controls

The 1.2.0 menu uses warm focus lighting, room maps when channel positions are available, held-color swatches, illustrated color/response choices and bundled fonts. Its installer is host-verified; device rendering and animation checks are pending. Layout previews use synthetic data.

Home focus follows **Start → Stop (when shown) → Retry (when shown) → Room → Color → Brightness → Help**. BACK while sync is enabled says **TV · keeps syncing**. Browsing a picker does not save until OK.

Under **Help & details → Response experiment**, choose Current, Direct, Output-clocked or **Fast (experimental)**. Output-clocked remains the default for TVs without a saved choice. Fast follows small changes sooner and may show more dark-scene noise; it does not increase source capture FPS. Three cards are visible; moving right reveals the fourth. Existing saved choices survive updates.


Arrow keys move focus. **OK** activates the highlighted control. Browsing a
choice does not change it until you confirm.

| Control | Action |
| --- | --- |
| Start sync & watch | Start syncing and return to your program after the TV service confirms. |
| Resume & watch | Release the menu's color hold and return to playback. |
| Stop sync | Stop syncing and restore the lights' previous settings; keep the menu open. |
| Room | Choose and confirm an Entertainment area from the paired bridge. |
| Color | Choose and confirm Average or experimental Dominant. |
| Brightness | Choose and confirm how bright the lights follow the picture: Dim, Standard, Bright, Brighter or Brightest. |
| Help & details | Setup help, installed version and any newer release, Response experiment, Change bridge and Technical details. |
| Retry connection | Retry the TV service connection when it cannot be reached. |

**BACK** cancels an unconfirmed picker. From Technical details it returns to Help;
from Help it returns to the main menu. From the main menu it closes Overscan and
releases the color hold, retaining whether sync was enabled or disabled.

Reopening Overscan pauses color changes while you choose. Start/Resume closes
only after the service confirms; a failed confirmation leaves the menu open
with a diagnostic. Stop may leave lamps on if that was their state before sync.

**Brightness** (new in 1.2.5) shows all five levels side by side. RIGHT or UP
moves to a brighter level and LEFT or DOWN to a dimmer one; OK saves and
returns to the main menu, and BACK cancels. Standard is the default and sends
the colors Overscan measures, as earlier versions did. Dim sends half the
light. Bright, Brighter and Brightest lift darker scenes by up to 4, 10 and 25
times and ease off as the picture gets brighter, so bright scenes barely
change and colors keep their hue. The bars on each card compare the picture
with the light for a dark, a medium and a bright scene. The strongest levels
can make flicker in dark scenes more visible. While sync is on, your lights
show the highlighted level on the scene the menu is holding, so you can compare
levels before saving; BACK returns them to the saved level. Changing the level
does not restart the bridge session.

## Phone controls

Open Overscan once on the TV to start its service and finish pairing. While the
TV is on, open `http://<TV-IP>:9080/` on a phone connected to the same home
network. Find the TV's IP address in its network settings. The phone page offers
Start/Stop sync, Average/Dominant color styles, the existing response modes, and
Dim, Standard, Bright, Brighter and Brightest brightness. Choices apply through
the same native controls and save on the TV. When sync is stopped, picture
choices are saved for the next session. A persistence warning means a restart
may lose the change.

On iPhone, open the page in Safari and choose Share → Add to Home Screen. On
Android, use the browser menu's Add to Home screen option. The shortcut connects
directly to the TV; it needs no computer or cloud account. If the TV's IP changes,
open its new address and replace the shortcut. The page is reachable while the
Overscan service is running; open Overscan on the TV if a restart stopped it.

The TV menu follows acknowledged phone choices instead of resending its old
selections. Pending TV choices still retry until acknowledged. Start confirms
color, response and brightness only when its request sends that choice, so a
newer phone choice does not prevent returning to playback. Acknowledged TV power
intent is retired too, so BACK preserves a later phone Start/Stop choice.

Phone Start preserves a foreground TV menu's picture hold: close the TV menu to
resume following the program. Stop uses the normal session cancellation and
light-restoration path. Its reply acknowledges the saved off choice; bridge
cleanup completes asynchronously. The phone page distinguishes enabled sync
from active streaming with a fresh picture.

Devices on the home network can use this local HTTP page without a password.
It exposes sync controls and status, never Hue credentials or bridge settings.
Host/Origin validation and a custom write header reject requests from other
websites; no cross-origin access is supplied. See [security](../SECURITY.md).

`GET /api/status` returns availability, brightness, color style, response mode,
saved enabled state, a streaming/picture indication, messages and offered choices.
Each POST accepts exactly one JSON field:

| Endpoint | Field |
| --- | --- |
| `/api/brightness` | `brightness`: one of the five offered level names |
| `/api/colour-mode` | `colour_mode`: `average` or `dominant` |
| `/api/response-mode` | `response_mode`: `current`, `direct`, `output-clocked` or `fast` |
| `/api/sync` | `enabled`: boolean |

Every write requires `Content-Type: application/json` and `X-Overscan-Control: 1`.
A response reports the applied value and any persistence warning. Writes return
503 while the TV is in standby, the runtime is unavailable or pairing is changing.
The page serializes writes, confirms selections from replies, and refreshes on
returning to the foreground. A lost reply leaves the change unconfirmed until
the next status read.

## Other TV controls

**Response experiment** offers Current (the earlier default), Direct and
Output-clocked (the default for TVs without a saved choice).
UP/DOWN highlights a mode, OK saves it and returns to the main menu, and BACK
cancels. The main menu shows the active mode. Changing it does not restart the
bridge session.

When a newer release is ready, **Update available** appears beside Help &
details, and Help & details names the version. To update, reinstall Overscan
for Hue with Apps2Samsung; your pairing and settings are kept. Overscan cannot
install updates itself. While the menu is open it reads the release list on
GitHub at most once a day, and Technical details → Timings shows what it found.

Room, color, brightness and response preferences are saved separately on each TV. Changing rooms
stops and restores the old room before starting the new one. TVs sharing a
bridge must take turns syncing.

Use **Help & details → Change bridge → Stop & reset pairing** to run setup again.
The confirmation defaults to keeping the current pairing. Reset is described in
the [installation guide](INSTALL.md#reset-pairing-or-change-bridge).

In **Technical details**, LEFT/RIGHT switches Connection, Timings and Messages.
Connection lists the saved color style, brightness level and response. Once a
frame has been captured, Timings says whether captured frames use the bottom
edge; they leave it out when the room has no light along it.
Once the TV's color sampler has been used, Timings also shows why (protected
video or no full-frame capture), the slots, block size and settle time the TV
reports for it, how many points it reads and whether the bottom edge is read. While
the sampler reports Game Mode (low input lag), Timings says so and how long
it waits before each read: at least 35 ms, meant to stop the flicker Game Mode
caused at the shorter wait.
Remove private details before including a report in an issue. See the
[device checklist](TESTING.md) for checks beyond basic remote navigation.
