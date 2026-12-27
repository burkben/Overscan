# Changelog

## 1.2.11 — Prerelease

[Download and installation notes](https://github.com/burkben/Overscan/releases/tag/v1.2.11)

Checked on a 2022 Frame, in test builds of this source: the color sampler
change during a copy-protected film, and External access staying on 8765 with
a device registered. The still account screen below stopped stepping in a test
build; a later adjustment for soft edges was checked only against the readings
recorded on that screen. Not yet checked on a TV: this installer, a film with
black bars after the picture-area change, the move to another port, and the
color sampler change on the S95D that reported the flashing.

- On TVs that use the color sampler, a moving picture is read at one fixed
  spot per point again, as before 1.2.7. Scrolling a page of thumbnails made
  the lights flash on an S95D with 1.2.10 ([#6](https://github.com/burkben/Overscan/issues/6)):
  each point moved between its four spots while the picture changed, and showed
  a different spot's detail at every visit. The four spots and their median
  come back once the picture has held still for about a second, as a fade over
  about two seconds, so a small badge on a still menu is left out as before.
  Timings says how often the single spot is in use.
- With screen capture, the lights no longer step several times a second on a
  still screen that fades into black at the top or bottom. On an app's account
  screen on a 2022 Frame, black at the top with a small logo, the detected top
  of the picture moved between row 0 and row 50 of 360 from frame to frame, and
  the strip read for the top edge moved on and off the logo. The picture area
  now changes only when a new reading repeats: on the second frame for a film's
  bars or a full picture, after a second for a soft edge. The reading itself is
  unchanged, so that screen's lights still show only what its edges hold.
- External access moves to the next free port, up to 8774, when another app
  already answers on 8765, and the pairing page shows the port in use. The
  SmartThings hub held 8765 on a 2025 TV ([#19](https://github.com/burkben/Overscan/issues/19)).
  The port is remembered, and it never moves while a device is registered.

## 1.2.10 — Prerelease

[Download and installation notes](https://github.com/burkben/Overscan/releases/tag/v1.2.10)

This is the first public installer since 1.2.7. It includes the paired
[Home Assistant API](docs/home-assistant.md), [Art Mode choices](docs/tv-menu.md#art-mode)
and gentle wake fade from the two test builds below.

- [Settings → When sync stops](docs/tv-menu.md#when-sync-stops) lets Hue
  handle the lights after a stop, standby, Art Mode pause or interrupted
  stream. Automatic follows a recognized stop setting for the current Hue
  area. Choose **Hue app** to prevent any TV restore or retry, or
  **Overscan** to use the TV's saved settings.
- **Last restore** identifies who handled the lights. A Hue handoff shows
  readings before and after sync, including the range for multiple white
  bulbs. The original color returned on the 2019 and 2022 Frames.
  [Startup and Art Mode stability](docs/TESTING.md) still need verification.

## 1.2.9 — Private test build

- Before sync, Overscan waits for a snapshot of every light in the area.
  On Stop or an interrupted session, it restores power, brightness and
  supported colors, white temperatures and gradients. It checks the result
  with the Hue Bridge and retries a mismatched light once. A short automatic
  reconnect can reuse the original snapshot if cleanup failed.
- Automatic returns from Art Mode or sleep fade into the live picture over
  about 1.5 seconds. A new manual start remains immediate.
- Art Mode checks run in the background. Screen changes can pause capture
  without waiting for the Art app. Stable pictures use fewer capture calls.
- The menu identifies a service timeout or version mismatch.
  **Help → Technical details → Power & API** shows launch timing, saved
  sync, the longest screen capture call and the last restoration result.
- [Device verification is pending](docs/TESTING.md). The cause of a reboot
  seen on the 2022 Frame with 1.2.8 is unknown.

## 1.2.8 — Private test build

- The TV can start its background service at boot on supported firmware.
  **Resume on wake** controls whether previously enabled sync resumes
  automatically. A manual Stop persists. On standby, the service releases
  the room and waits for a fresh picture before starting again.
- **Settings → Art Mode** keeps syncing artwork by default. Frame owners
  can choose to pause from a TV signal or from a paired automation.
  The menu records whether it saw Art Mode during the current session.
- **Settings → External access** pairs Home Assistant and other local clients.
  The TV opens a single local HTTP port while pairing or while a device is
  registered. You can forget one device or all of them.
  Thanks to @NullScope for the API, boot support and menu work in
  [pull request 9](https://github.com/burkben/Overscan/pull/9) and the
  [community Home Assistant integration](https://github.com/NullScope/overscan-homeassistant).
- The [versioned API](docs/api.md) supports authenticated sync commands,
  brightness, color, response and Entertainment area selection. Room lists
  and settings require a key. See the [Home Assistant examples](docs/home-assistant.md).
  The TV menu retires confirmed commands so closing it preserves newer
  client changes. Thanks to @printharsh for the settings proposal and
  power acknowledgement in [pull request 15](https://github.com/burkben/Overscan/pull/15).
- [Host checks and remaining device tests](docs/TESTING.md) cover both
  wake settings, Art Mode, setup, permissions and credential removal.

## 1.2.7 — Prerelease

- **Help & details → Alternative video capture** is a new switch, off by
  default, including after an update. It is offered only on a TV where the
  usual screen capture library or its capture entry point did not load, which
  until now meant the color sampler was the only source. With the switch on,
  Overscan reads 960×540 video frames through `secvideo_api_capture_video_main`
  in `libvideo-capture`. Menus, refused reads and unsupported formats use the
  color sampler, and video is tried again after two seconds. Contributed by
  @galenthas ([pull request 11](https://github.com/burkben/Overscan/pull/11));
  the capture interface is adapted from Ritwick Verma's MIT-licensed
  [TizenAmbilight](https://github.com/RitwickVerma/TizenAmbilight), whose
  notice ships in the installer.
- It has been tested on one TV: a 2025 77-inch S95F (QE77S95FATXTK, Tizen 9,
  firmware 1310.2) with a Partner certificate, on an earlier build of this
  change. There the TV's YouTube app gave 960×540 frames, and Apple TV over HDMI
  was refused and followed the color sampler. Over 20 seconds, video frames
  gave 20.1 fresh samples a second against 15.9 from the color sampler, with a
  median of 50.5 ms against 82.9 ms from the start of a read to the first Hue
  send ([issue 7](https://github.com/burkben/Overscan/issues/7)). These are
  software timings. Not yet tested: the switch and Timings wording as merged,
  stopping or updating during a read, HDR, a Public certificate, and any other
  TV.
- The first video read after each service start is made under a stored marker.
  If that read ends the service, later starts leave the video reader alone and
  **Technical details → Timings** says so. Turning the switch off and on allows
  one more try.
- **Technical details → Timings** names the source and library that supplied the
  latest usable picture: standard screen capture, alternative video frames or
  the color sampler.
- A brief flash away from a still picture no longer reaches the lights. On a
  Frame in Art Mode (TQ55LS03HAUXXC, [issue 16](https://github.com/burkben/Overscan/issues/16)),
  one light flashed blue for about a tenth of a second, two or three times a
  second, over artwork that did not change and held no such blue. Once the
  picture has been unchanged for two seconds, a frame that differs from it is
  held back, for at most two frames in a row. If the picture is then back as
  it was, the lights never saw the flash; if it still differs, it is a real
  change and the lights follow it. A moving picture is not affected. The first
  change after a still picture (leaving a pause, a menu or Art Mode) reaches
  the lights two frames late, about 0.15 s with screen capture.
  **Technical details → Timings** counts the flashes held back on a
  `Still picture:` line.
- Host-tested only, and written from the report's video. It is not known
  which reading went wrong on that TV, so whether this steadies it is not
  yet confirmed.
- Bright, Brighter and Brightest no longer lift the color of a nearly black
  region. Before the lift, a color whose strongest component is below sRGB
  level 20 (of 255) loses part of its color, and all of it below level 3,
  keeping its luminance. Those are the levels the Hue Sync desktop app was
  found to use for the same purpose. Standard and Dim are unchanged. This
  follows a report in [issue 6](https://github.com/burkben/Overscan/issues/6)
  of a lamp lit yellow beside a black part of the picture, on Bright with the
  Dominant color style, where Samsung's Hue Sync app left it unlit. Host tests
  only: it has not been on a TV, the levels have not been tuned against lamps,
  and whether it settles that report is not known.
- The color sampler no longer reads each sample point at one fixed spot. Each
  visit reads the next of four spots spread over the stretch of edge the point
  stands for, and the point's color is the median of the four. Before, a small
  bright detail that happened to sit under a spot colored about a fifth of
  that edge. In [issue 6](https://github.com/burkben/Overscan/issues/6) an
  S95D, which uses only the color sampler, lit the left of the room yellow on
  a dark menu; judging by the photos, one spot sat on a small yellow rating
  badge. The number of reads per frame is the same.
- When the picture changes sharply, each point goes back to its latest read
  alone, so cuts are followed as fast as before. A slow change is followed
  about two visits later than before. Host-tested only: on a still picture
  the colors hold steady, but how this looks on moving video on a TV has not
  been checked.
- This does not affect TVs that use screen capture. The Color setting still
  has no effect while the color sampler is the picture source.
- **Technical details → Timings** shows the spots per point, for example
  `11 points, 4 spots each, bottom edge not read`.

## 1.2.6 — Prerelease (not yet installed on a TV)

- Overscan now releases the lights when the TV's screen turns off. Before,
  sync kept the Entertainment area for as long as its service stayed running,
  so the lights could not be controlled from the Hue app or a switch while
  the TV was off. Asked for in [issue 17](https://github.com/burkben/Overscan/issues/17).
  The lights go back to what they were before sync, as they do on Stop, and
  the TV stops reading the picture until sync starts again.
- New **Resume on wake** switch under **Help & details**, off by default. Off,
  sync stays released after the TV turns back on until you open Overscan,
  which is also when it started again on TVs that end the service in standby.
  On, sync starts again by itself when the screen comes back, as asked in
  [issue 6](https://github.com/burkben/Overscan/issues/6). It can only do that
  while the TV keeps Overscan's service running through standby; a TV that
  ends it still needs Overscan opened once. Stop still means stop: the screen
  never changes whether sync is on.
- Overscan asks for one more public privilege, `display`, to read whether the
  screen is on. A TV that does not report it behaves as before, and
  **Technical details → Timings** says so on a `TV screen:` line.
- Host-tested only. Not yet run on a TV: whether each model reports the screen
  turning off, how quickly, and what a Frame reports in Art Mode.
- With Game Mode on, the color sampler gives each sample point at least 35 ms
  to settle before reading it, instead of the time the TV reports. Game Mode is
  read from a fourth value in each sampler reading (`lowInputLagOnOff`).
  Outside Game Mode nothing changes, and a TV that reports a longer time keeps
  it. In Game Mode the lights update less often: with 2 slots, about 7 times a
  second instead of about 12.
- On a 2023 S90C (TQ55S90CATXXC, Tizen 9, firmware 2220), which uses only the
  color sampler and reports 20 ms, the lights flickered constantly with a PS5
  in Game Mode and behaved normally with Game Mode off. With 35 ms they were
  steady, and at 20 ms the flicker came back. Another project on the same
  interface had measured stale readings at 20 ms and steady ones at 35 ms on an
  S90C showing a PS5 ([exzos28/tizen-os-ambilight pull request
  33](https://github.com/exzos28/tizen-os-ambilight/pull/33)). In Ratchet &
  Clank: Rift Apart at 120 Hz with VRR off, 20 ms gave no flicker. That fits
  Game Mode needing about two frames before a reading is ready instead of one:
  33.3 ms at 60 Hz, 16.7 ms at 120 Hz. 35 ms covers 60 Hz and above, which is
  everything a PS5 sends.
- **Technical details → Timings** says when the color sampler sees Game Mode
  and how long it waits per read.

## 1.2.5 — Prerelease (smoke-tested; full device checklist pending)

- New **Brightness** setting on the main menu, with five levels: Dim,
  Standard, Bright, Brighter and Brightest. Standard is the default and leaves
  the colors alone, so the setting changes nothing until another level is
  chosen. Requested in [issue 6](https://github.com/burkben/Overscan/issues/6),
  where the lights looked much dimmer than with Samsung's Hue Sync app.
- Dim sends half the light. Bright, Brighter and Brightest lift darker scenes
  by up to 4, 10 and 25 times in linear light and ease that lift off as the
  picture gets brighter, so bright scenes barely change and nothing clips. Hue
  and saturation are kept, black stays black, and the lights still fade out
  when the picture stops. A stronger lift also amplifies dark-scene noise.
- The picker shows all five levels at once. RIGHT or UP is brighter, OK saves,
  and BACK cancels. While sync is on, the lights show the highlighted level on
  the scene the menu is holding, so levels can be compared before saving. The
  level is saved on each TV, takes effect without restarting the bridge
  session, and survives updates and Change bridge. **Technical details →
  Connection** reports it.
- Screen capture now leaves the bottom edge out of the mapping when the room
  has no light along it, as the color sampler has done since 1.2.4. A TV
  gradient strip's lower ends then follow the lowest side zones instead of
  mixing in the bottom of the picture, so subtitles no longer light them white
  in dark scenes, as reported in
  [issue 8](https://github.com/burkben/Overscan/issues/8). In a host estimate
  using the positions a bridge reported for such a strip, a subtitle line
  lifted those ends from sRGB 10 to between 42 and 78; with the change they
  stay at 10.
- That changes the look of any room without a light along the bottom edge on a
  TV that uses screen capture. Lights at the bottom corners no longer pick up
  the bottom edge's colors, and lights behind the viewer follow the top of
  their column instead of its top and bottom. A room with a light along the
  bottom edge is mapped as before. Both picture sources now map the same
  zones, so the mapping is no longer rebuilt when a TV changes from one to the
  other as copy-protected video starts or ends.
- **Technical details → Timings** says whether captured frames use the bottom
  edge.
- The menu says when a newer release is ready to install. **Update available**
  appears beside Help & details, and Help & details names the version and says
  to reinstall Overscan for Hue with Apps2Samsung, which keeps pairing and
  settings. While the menu is open, the TV reads this repository's release list
  from GitHub at most once a day; nothing else is sent (see
  [Security and privacy](SECURITY.md)). It announces the release Apps2Samsung
  would install, once that release is three hours old. **Technical details →
  Timings** shows what the last check found. Overscan cannot install updates
  itself, and only versions from 1.2.5 on can show the notice.
- On November 21, 2026 the maintainer installed a 1.2.5 candidate on both
  Frames, the 2019 LS03R (Tizen 5.0) and the 2022 LS03B (Tizen 6.5): the
  brightness levels worked, and the bottom-edge change appeared to.
  Choosing a level in the menu changed nothing until the menu closed, which led
  to the preview described above. Later that day, with 1.2.5 on the 2019
  Frame, the update check reached GitHub and the brightness preview worked.
  Neither has been tried on the 2022 Frame. The lift factors were chosen
  without lamps to look at and may still be tuned. The full device checklist
  has not been run.
- On November 22, 2026 the reporter of
  [issue 8](https://github.com/burkben/Overscan/issues/8) installed the
  released 1.2.5 on their 2020 Q60T (Tizen 5.5, screen capture, gradient
  strip): subtitles no longer light the strip's lower ends, and Timings shows
  the bottom edge left out.

## 1.2.4 — Prerelease (not yet installed on the maintainer's TVs)

Contributed by @NullScope in [#4](https://github.com/burkben/Overscan/pull/4)
and [#5](https://github.com/burkben/Overscan/pull/5).

- The color sampler, used during protected video and on TVs without the
  screen-capture library, skips the bottom edge when the room has no light
  along it, as with a TV gradient strip. It then reads 11 of its 16 points, so
  each frame takes fewer reads, and lights near the bottom corners follow the
  lowest side zones. Screen capture always reads the bottom.
- **Technical details → Timings** shows the color sampler's report once it has
  been used: why it is used, the slots, block size and settle time the TV
  reports, the number of points and whether the bottom edge is read.
- The stretch fit frames the screen on a gradient strip around the TV when the
  room has one, and places other lights relative to it. A lamp beside the TV,
  such as a Hue Go on the floor to its left, no longer pulls the strip's
  lower-left segment onto the bottom edge or shifts its top segments, and the
  color sampler can skip the bottom edge in such a room. Only a light that
  spans both width and height by itself counts as a strip around the TV, so
  rooms with gradient floor lamps or a light tube keep the previous fit. This
  applies to screen capture as well as the color sampler.
- The contributor tested these changes on a 2023 S90C (Tizen 9), using the
  TV's color sampler, and checked the strip framing against Samsung's Hue
  Sync app. The maintainer's follow-up, which judges
  each light on its own, has host tests only. 1.2.4 has not yet been installed
  on the maintainer's Frames.
- On November 18, 2026 a reporter found the released 1.2.4 working on a 2020
  Q60T (Tizen 5.5), which uses screen capture: the lights followed every HDMI
  input, including 4K HDR sources, and satellite TV, with a Play gradient strip
  around the TV ([issue 8](https://github.com/burkben/Overscan/issues/8)).
  Subtitles in dark scenes lit the strip's lower ends; 1.2.5 changes that.

## 1.2.3 — Prerelease (smoke-tested; full device checklist pending)

- TVs without the screen-capture library can now sync. Where the library is
  missing, as on the 2024 Q60D with Tizen 9 that showed **Capture unavailable**
  in 1.2.2, Overscan follows the TV's own color sampler as its only picture
  source. Contributed by @mduygu in
  [#3](https://github.com/burkben/Overscan/pull/3).
- On such a TV colors come from up to 16 sample points around the picture edge
  and refresh more slowly than screen capture: about 6 times a second on the
  Q60D, by the contributor's estimate.
- **Capture unavailable** now means the TV offers neither the capture library
  nor a usable color sampler. If the sampler stops answering, Home shows **No
  picture**.
- The contributor tested on a Q60D against a simulated Hue bridge: Start, Stop
  and reconnection worked and the colors followed Netflix and YouTube. It has
  not been tried with Hue lights. TVs that have the capture library, including
  both Frames, run the same capture code as 1.2.2.
- On November 15, 2026 the reporter installed the released 1.2.3 on the Q60D
  and reported that everything works
  ([issue 1](https://github.com/burkben/Overscan/issues/1)). The report does not say whether
  Hue lights were used; their earlier tests used a simulated bridge because
  they have no Hue lights.
- By November 15, 2026 the maintainer had installed 1.2.3 on the 2022 Frame
  LS03B (Tizen 6.5) and the 2019 Frame LS03R (Tizen 5.0). On both, the lights
  followed YouTube, an HDMI source (a PC or a Switch), Netflix and Disney+.
  The full device checklist has not been run.

## 1.2.2 — Prerelease (smoke-tested; full device checklist pending)

- Sync now continues during copy-protected video on TVs that refuse screen
  capture for it. While the TV refuses the full picture, Overscan follows the
  TV's own color sampler: a ring of up to 16 small sample points around the
  picture edge, blended across the edge zones. Colors are coarser than normal
  capture. Overscan asks for the full picture again every two seconds and
  returns to it as soon as the TV allows. Previously the lights faded out, for
  example during Netflix on a 2022 Frame.
- **No picture** now appears only when neither source gives a picture, for
  example on a TV without the color sampler. Such a TV behaves as in 1.2.1.
- On November 13, 2026 the maintainer installed 1.2.2 on a 2022 Frame LS03B
  (Tizen 6.5), which refuses screen capture during Netflix, and on a 2019 Frame
  LS03R (Tizen 5.0). On both, the lights followed Netflix and Disney+ and the
  menu did not report **No picture**. No other model has been tried, and the
  full device checklist has not been run.
- Normal capture, color analysis, pacing, response modes, pairing and saved
  settings are unchanged from 1.2.1.

## 1.2.1 — Prerelease (device verification pending)

- The menu now says when a TV cannot be captured. If the TV's software does not
  offer the capture interface Overscan uses, Home shows **Capture unavailable**,
  Start is disabled and **Help & details → Technical details → Messages**
  explains why. Previously sync appeared to start and the lights did nothing.
- While sync is on, a program that the TV refuses to share or returns as an
  empty picture for five seconds is reported as **No picture** when the menu is
  opened, instead of the lights fading out without explanation. This can happen
  with protected video on some TVs.
- Capture, color analysis, pacing, response modes, pairing and saved settings
  are unchanged from 1.2.0. 1.2.1 itself has not yet been installed on a TV.

## 1.2.0 — Source preview (device verification pending)

- Lighting-themed native menu across Home, all pickers, Help, technical reports and pairing/reset. Warm focus rings, illustrated settings, remote-key hints, and motion that stops when the panel is hidden.
- Bundled static Sora, Instrument Sans and JetBrains Mono fonts with OFL notices. New centered square launcher icon and wide alternative.
- Anonymous room layout/light counts and held/sent light-color previews, with fallback for older services.
- Home focus follows Start, Stop, Retry, Room, Color, Help; paused BACK explicitly keeps syncing.
- Optional Fast response profile, alongside Current, Direct and the Output-clocked default. Existing settings are preserved. No increase in source capture FPS is claimed.
- Package checks verify fonts, icons, licenses and images. Host tests and previews pass; physical TV rendering, motion and lifecycle checks remain pending.

## 1.1.2 — Source preview (prerelease candidate)

- Response setting in **Help & details → Response experiment**.
  **Output-clocked** applies one adaptive response per light and advances it at
  a steady 25 Hz. It is now the default for TVs without a saved choice.
  **Current**, the earlier response, stays available, and a TV that already
  saved it keeps it. **Direct** sends captured colors without temporal
  smoothing. The choice is saved on each TV and shown on the main menu.
- Native captures that report an error, an unexpected size or an unexpected
  format are skipped instead of analyzed or sent to the lights. Diagnostic logs report capture, copy, analysis and publication
  timings separately.
- Color analysis converts sRGB to linear light with a lookup table. Tested
  color outputs are unchanged.
- Menu renderer groundwork for a planned redesign: images, translucent colors,
  tints and font selection. The current menu's layout is unchanged in
  previews; TV rendering still needs checking.
- The menu and guides use US English spelling ("Color", "program"). Saved
  settings are unaffected.
- The package builder verifies that the normal menu, not a development
  preview, is the packaged entry point.

The maintainer's 2019 Frame ran a prerelease with the same capture and response
code. 1.1.2 itself has not yet been installed on a TV. See
[tested TVs and release checks](docs/TESTING.md).

## 1.0.2 — Initial public source preview

- Native screen capture and Hue Entertainment streaming on Samsung Tizen TVs.
- First-run bridge pairing, room selection and settings saved on each TV.
- Remote controls for starting/resuming sync, stopping and restoring the lights,
  choosing a room or color style, and resetting pairing.
- Average color blending and an experimental Dominant color style.
- Setup help and connection diagnostics on the TV.
- Source, reference fixtures, automated checks and a package builder with
  SHA-256 checksums.
- Build/install guides, Apps2Samsung acknowledgments and project, upstream
  and library license notices.

See [tested TVs and release checks](docs/TESTING.md) for the current validation
status.
