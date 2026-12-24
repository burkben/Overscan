# Overscan remote controls

These previews show the 1.2.10 menu with synthetic data. Actual TV rendering
can differ. The [device checklist](TESTING.md) covers power and Art Mode on
each TV model.

Home focus follows **Start → Stop (when shown) → Retry (when shown) → Room → Color → Brightness → Settings → Help**. BACK while sync is enabled says **TV · keeps syncing**. Browsing a picker does not save until OK.

**Settings → Alternative video capture** appears only on a TV where Overscan's usual screen capture library, or its capture entry point, did not load. It is off by default. Turn it on to try video frames instead. It has been tested on one TV, a 2025 S95F. There, menus and refused video use the color sampler. After a refusal or an unsupported format, Overscan checks for video again after two seconds. If the first video read after a service start ends the service, later starts leave the video reader alone and Timings says so; turning the switch off and on allows one more try.

**Technical details → Timings** shows which source and library supplied the latest usable picture and, where the switch is offered, its saved setting. When the alternative reader pauses in the menu or samples have stopped, the report labels the last source.

Arrow keys move focus. **OK** activates the highlighted control. Browsing a
choice does not change it until you confirm.

| Control | Action |
| --- | --- |
| Start sync & watch | Start syncing and return to your program after the TV service confirms. |
| Resume & watch | Release the menu's color hold and return to playback. |
| Art Mode settings | While artwork or a missing signal pauses sync, open the Art Mode choices. |
| Stop sync | Release the room using **When sync stops** and keep the menu open. |
| Room | Choose and confirm an Entertainment area from the paired bridge. |
| Color | Choose and confirm Average or experimental Dominant. |
| Brightness | Choose and confirm how bright the lights follow the picture: Dim, Standard, Bright, Brighter or Brightest. |
| Settings | Response experiment, External access, Resume on wake, Art Mode, When sync stops and, where offered, Alternative video capture. |
| Help | Setup help, installed version and any newer release, Technical details, Strip calibration and Change bridge. |
| Retry connection | Retry the TV service connection when it cannot be reached. |

**BACK** cancels an unconfirmed picker. From Technical details it returns to
Help. From a Settings page such as Art Mode or When sync stops it returns to Settings.
From Help or Settings it returns to the main menu. From the main menu it closes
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

**Settings → Response experiment** offers Current, Direct, Output-clocked
(the default) and Fast (experimental). Fast follows small changes sooner
and can show more dark-scene noise. Capture speed stays the same. Use the
arrows to highlight a mode. RIGHT reveals the fourth card. OK saves the
choice and BACK cancels. The main menu shows the active mode. Changing it
keeps the bridge session running.

## Strip calibration

**Help → Strip calibration** displays steady identification colors on the strip and a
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
return to Help with Strip calibration focused.

The control becomes available when the TV service finds one identifiable gradient
strip with two through seven channels in the selected area. While the screen is
open, calibration can light the strip even when normal sync is stopped. Leaving
the screen or losing the foreground connection ends the preview, and the lights
are handed back as [When sync stops](#when-sync-stops) says.

The TV remembers one profile for the matching area, strip and channel set.
Adjusted sections sample the chosen screen edge, including the bottom, regardless
of the strip's depth in the Hue room. Other lights keep their usual placement.
If the TV can't read a saved calibration, it uses the room fit and keeps the
bridge pairing and other valid settings.

## When sync stops

![When sync stops with Hue app selected](images/tv-after-sync.png)

To get back the white you had before sync, choose **Settings → When sync
stops → Hue app** on the TV. In the Hue app open **Settings → Entertainment
areas → your TV area → When sync stops**. Choose **Last on** or the option
for the previous state. If the lights are already warm, turn sync off and
set the white you want before starting a new session. A fixed scene or
white preset asks Hue to recall that setting each time.

| TV choice | What happens when the stream ends |
| --- | --- |
| **Automatic** (default) | Follow the enabled Hue stop setting if Overscan recognizes it for this area. Otherwise use the TV's saved settings. |
| **Hue app** | Release the lights to Hue. Overscan sends no restore or retry, even if it cannot read the area's stop setting. |
| **Overscan** | Restore the static settings the TV read before sync. An active Hue scene can compete with this choice and cause a second change. |

Press OK to save. This applies to the current session, including a stop
from Home Assistant, a pause for artwork, standby and a dropped stream.
Overscan never changes your Hue scenes or Entertainment area settings.
If the bridge is unreachable or the TV loses power, cleanup may be incomplete.

## TV power

When a running service sees the screen turn off, it releases the area using
**When sync stops**. It remembers whether sync was on.
A TV that never reports screen off may keep syncing in standby.

**Settings → Resume on wake** applies after sleep, a full restart or a service
restart. Press OK to change it. Off (the default) waits for you to open the
menu or send a paired Start request. On lets previously enabled sync resume
once Tizen starts the service and a fresh picture is available. A manual
Stop stays off either way. If the service is unreachable after power-on,
open Overscan and check [Power & API](#technical-details).

When an enabled session resumes after a pause for sleep or artwork, the
lights blend from their reported settings into the picture over about
1.5 seconds. Lights that were off start dark. Starting a new session with
**Start sync & watch** or the Home Assistant switch is immediate.

## Updates and preferences

When a newer release is ready, **Update available** appears beside Settings and
Help, and Help names the version. To update, reinstall Overscan for Hue with
Apps2Samsung; your pairing and settings are kept. Overscan cannot install
updates itself. While the menu is open it reads the release list on GitHub at
most once a day, and Technical details → Timings shows what it found.

Room, color, brightness, response, wake, Art Mode and When sync stops are saved separately on each TV. Changing rooms
releases the old room before starting the new one. TVs sharing a
bridge must take turns syncing.

## Art Mode

![Art Mode choices](images/tv-art-mode.png)

Open **Settings → Art Mode** on The Frame and choose an option with OK.

| Choice | What happens during artwork |
| --- | --- |
| **Keep syncing** | The default lets the lights follow artwork. Detection is off. |
| **Pause on TV** | The service checks whether Samsung's Art app is in the foreground. It releases the room until the TV reports that artwork has ended. This works without a paired device on supported firmware. |
| **Pause via API** | A [paired automation](home-assistant.md#optional-art-mode-signal) reports artwork. This choice waits for a new signal at startup and after each wake. |

After normal viewing, reopen **Art Mode** to see whether it was detected during this service
session. Some TVs hide the Art app. If it never registers, use the paired
option with a reliable artwork sensor or return to **Keep syncing**.

While artwork or a missing report holds sync, the main button opens
**Art Mode settings**. You can still choose **Stop sync** to stay off.

A still image or dim screen alone never triggers an Art Mode pause. Leaving
artwork resumes only an enabled session. A manual Stop stays off. A full
screen-off report always releases the lights and applies **Resume on wake**.
If the service is waiting for a signal that is no longer available, choose
**Keep syncing** to remove the Art Mode hold.

## External access

**External access** shows a six-character code, the TV's address and how to
register a device such as Home Assistant. The code works only while this page is
open. BACK returns to Settings and ends the code. The TV listens for these requests
only while this page is open or a device is registered. Use a trusted network.
LEFT or RIGHT selects a single registration or **All devices**. Press OK
to review the name. Confirm with RIGHT and OK or press BACK to cancel.
See the [local API](api.md) and [Home Assistant setup](home-assistant.md).

Use **Help → Change bridge → Stop & reset pairing** to run setup again.
The confirmation defaults to keeping the current pairing. Reset is described in
the [installation guide](INSTALL.md#reset-pairing-or-change-bridge).

## Technical details

In **Help → Technical details**, LEFT/RIGHT switches between Connection,
Timings, Messages and Power & API.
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

**Power & API** shows the current screen state, how often the screen has
turned off since launch, the wake preference, Art Mode and the service
uptime. Compare the service start time with the first menu request and the
saved sync state at launch. The report also includes the longest screen
capture call, API status and the sampler guard reset result.

**Last restore** appears after a session ends.

- **Hue app** shows how many lights the bridge could read. The temperatures
  before and after are for lit white lamps, with a range if they differed.
  A scene may intentionally change them. An automatic handoff also names
  the detected setting. If the read times out the TV reports that it sent
  no restore.
- **Overscan** shows how many bridge readings matched the saved settings.
  A white temperature example prioritizes a mismatch, then a retry.
  **Overscan (fallback)** means the Hue setting lookup was unavailable.

The numbers describe the bridge reading at that moment. For example,
2732 K is warmer than 5000 K. A match at 2732 K can still be the wrong
white for the room. `color` means a color reading without a white temperature.
The TV cannot measure the bulbs or detect every later scene change. A
power cut can prevent cleanup, and a service restart clears this report.

![Power and API report with synthetic data](images/tv-power-api.png)

Remove private details before including a report in an issue. See the
[device checklist](TESTING.md) for checks beyond basic remote navigation.
