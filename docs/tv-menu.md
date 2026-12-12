# Overscan remote controls

The 1.2.0 menu uses warm focus lighting, room maps when channel positions are available, held-color swatches, illustrated color/response choices and bundled fonts. Its installer is host-verified; device rendering and animation checks are pending. Layout previews use synthetic data.

Home focus follows **Start → Stop (when shown) → Retry (when shown) → Room → Color → Brightness → Settings → Help**. BACK while sync is enabled says **TV · keeps syncing**. Browsing a picker does not save until OK.

**Settings → Alternative video capture** appears only on a TV where Overscan's usual screen capture library, or its capture entry point, did not load. It is off by default. Turn it on to try video frames instead. It has been tested on one TV, a 2025 S95F. There, menus and refused video use the color sampler. After a refusal or an unsupported format, Overscan checks for video again after two seconds. If the first video read after a service start ends the service, later starts leave the video reader alone and Timings says so; turning the switch off and on allows one more try.

**Technical details → Timings** shows which source and library supplied the latest usable picture and, where the switch is offered, its saved setting. When the alternative reader pauses in the menu or samples have stopped, the report labels the last source.

Under **Settings → Response experiment**, choose Current, Direct, Output-clocked or **Fast (experimental)**. Output-clocked remains the default for TVs without a saved choice. Fast follows small changes sooner and may show more dark-scene noise; it does not increase source capture FPS. Three cards are visible; moving right reveals the fourth. Existing saved choices survive updates.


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
| Settings | Response experiment, External access, the Resume on wake switch and, where offered, the Alternative video capture switch. |
| Help | Setup help, installed version and any newer release, Technical details and Change bridge. |
| Retry connection | Retry the TV service connection when it cannot be reached. |

**BACK** cancels an unconfirmed picker. From Technical details it returns to
Help; from Response experiment or External access it returns to Settings; from
Help or Settings it returns to the main menu. From the main menu it closes
Overscan and releases the color hold, retaining whether sync was enabled or
disabled.

![Settings page layout](images/tv-settings.png)

![Help page layout](images/tv-help.png)

Reopening Overscan pauses color changes while you choose. Start/Resume closes
only after the service confirms; a failed confirmation leaves the menu open
with a diagnostic. Stop may leave lamps on if that was their state before sync.

**Brightness** (new in 1.2.5) shows all five levels side by side. RIGHT or UP
moves to a brighter level and LEFT or DOWN to a dimmer one; OK saves and
returns to the main menu, and BACK cancels. Standard is the default and sends
the colors Overscan measures, as earlier versions did. Dim sends half the
light. Bright, Brighter and Brightest lift darker scenes by up to 4, 10 and 25
times and ease off as the picture gets brighter, so bright scenes barely
change and colors keep their hue. A nearly black part of the picture is lifted
as grey, so a small colored detail in it does not color the light. The bars on each card compare the picture
with the light for a dark, a medium and a bright scene. The strongest levels
can make flicker in dark scenes more visible. While sync is on, your lights
show the highlighted level on the scene the menu is holding, so you can compare
levels before saving; BACK returns them to the saved level. Changing the level
does not restart the bridge session.

**Settings → Response experiment** offers Current (the earlier default), Direct
and Output-clocked (the default for TVs without a saved choice). UP/DOWN
highlights a mode, OK saves it and returns to the main menu, and BACK cancels.
The main menu shows the active mode. Changing it does not restart the bridge
session.

When the TV's screen turns off, Overscan releases the lights and restores their
previous settings, as Stop does, so they can be used from the Hue app while the
TV is off. Whether sync is on is not changed. **Settings → Resume on wake**
decides what happens when the TV turns back on. Off (the default), sync starts
again the next time you open Overscan. On, it starts again by itself when the
screen comes back. OK on the switch flips it; it is saved at once. Resume on
wake needs the TV to keep Overscan's service running in standby, which depends
on the TV; where it does not, open Overscan once after turning the TV on. A TV
that does not report its screen state keeps syncing while it is off, as earlier
versions did.

The same switch decides what happens when Overscan's service starts: at
power-on on TVs that start it then, or after it ended. Off, sync that was on
waits until you open Overscan; on, it starts with the service.

When a newer release is ready, **Update available** appears beside Settings and
Help, and Help names the version. To update, reinstall Overscan for Hue with
Apps2Samsung; your pairing and settings are kept. Overscan cannot install
updates itself. While the menu is open it reads the release list on GitHub at
most once a day, and Technical details → Timings shows what it found.

Room, color, brightness, response and resume-on-wake preferences are saved separately on each TV. Changing rooms
stops and restores the old room before starting the new one. TVs sharing a
bridge must take turns syncing.

**External access** shows a six-character code, the TV's address and how to
register a device such as Home Assistant. The code works only while this page is
open. BACK returns to Settings and ends the code. The TV listens for these requests
only while this page is open or a device is registered. **Forget devices**
removes every registered device after a confirmation that defaults to keeping
them. See the [local API](api.md).

Use **Help → Change bridge → Stop & reset pairing** to run setup again.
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
Once a brief flash away from a still picture has been held back from the
lights, Timings shows a `Still picture:` line with how many.

Timings also has a `TV screen:` line: the state the TV reports, how often the
screen has turned off since the service started, or that this TV does not
report it.
Remove private details before including a report in an issue. See the
[device checklist](TESTING.md) for checks beyond basic remote navigation.
