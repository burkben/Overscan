# Overscan remote controls

The 1.2.0 menu uses warm focus lighting, room maps when channel positions are available, held-color swatches, illustrated color/response choices and bundled fonts. Its installer is host-verified; device rendering and animation checks are pending. Layout previews use synthetic data.

Home focus follows **Start → Stop (when shown) → Retry (when shown) → Room → Color → Help**. BACK while sync is enabled says **TV · keeps syncing**. Browsing a picker does not save until OK.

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
| Help & details | Setup help, installed version, Technical details, Change bridge, Response experiment and Home automation. |
| Retry connection | Retry the TV service connection when it cannot be reached. |

**BACK** cancels an unconfirmed picker. From Technical details it returns to Help;
from Help it returns to the main menu. From the main menu it closes Overscan and
releases the color hold, retaining whether sync was enabled or disabled.

Reopening Overscan pauses color changes while you choose. Start/Resume closes
only after the service confirms; a failed confirmation leaves the menu open
with a diagnostic. Stop may leave lamps on if that was their state before sync.

**Response experiment** offers Current (the earlier default), Direct and
Output-clocked (the default for TVs without a saved choice).
UP/DOWN highlights a mode, OK saves it and returns to the main menu, and BACK
cancels. The main menu shows the active mode. Changing it does not restart the
bridge session.

Room, color and response preferences are saved separately on each TV. Changing rooms
stops and restores the old room before starting the new one. TVs sharing a
bridge must take turns syncing.

**Home automation** shows a six-character code, the TV's address and how to
register a device such as Home Assistant. The code works only while this page is
open. BACK returns to Help and ends the code. **Forget devices** removes every
registered device after a confirmation that defaults to keeping them. See the
[local API](api.md).

Use **Help & details → Change bridge → Stop & reset pairing** to run setup again.
The confirmation defaults to keeping the current pairing. Reset is described in
the [installation guide](INSTALL.md#reset-pairing-or-change-bridge).

In **Technical details**, LEFT/RIGHT switches Connection, Timings and Messages.
Once the TV's color sampler has been used, Timings also shows why (protected
video or no full-frame capture), the slots, block size and settle time the TV
reports for it, how many points it reads and whether the bottom edge is read.
Remove private details before including a report in an issue. See the
[device checklist](TESTING.md) for checks beyond basic remote navigation.
