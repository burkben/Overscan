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
| Help & details | Setup help, installed version and any newer release, Response experiment, Strip calibration, Change bridge and Technical details. |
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

**Response experiment** offers Current (the earlier default), Direct and
Output-clocked (the default for TVs without a saved choice).
UP/DOWN highlights a mode, OK saves it and returns to the main menu, and BACK
cancels. The main menu shows the active mode. Changing it does not restart the
bridge session.

**Help & details → Strip calibration** displays steady identification colors on the strip and a
matching colored border on the screen. Face the TV normally. Move the entire
pattern with LEFT/RIGHT, reverse its direction when necessary, then select
individual numbered sections to fine-tune their positions. Match each numbered
screen marker to the center of that color's glow behind the TV. This accommodates
an uncut strip wrapping around the bottom with unequal ends. A section spanning
a corner still receives one blended color; the marker sets its sample center,
not a physical LED boundary. The screen and wall colors can differ in shade.

The starting positions use the room's selected fit. Saving without moving the
markers keeps the current mapping. After you adjust them, **Save alignment**
stores the new screen positions on this TV. **BACK** discards the edits. Both
return to Help & details with Strip calibration focused.

The control becomes available when the TV service finds one identifiable gradient
strip with two through seven channels in the selected area. While the screen is
open, calibration can light the strip even when normal sync is stopped. Leaving
the screen or losing the foreground connection restores the previous light state.

The TV remembers one profile for the matching area, strip and channel set.
Adjusted sections sample the chosen screen edge, including the bottom, regardless
of the strip's depth in the Hue room. Other lights keep their usual placement.
If the TV can't read a saved calibration, it uses the room fit and keeps the
bridge pairing and other valid settings.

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
