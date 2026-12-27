# 1.2.11 qualification status

1.2.11 changes three things in 1.2.10. On TVs that use the color sampler, a
moving picture is read at one fixed spot per point again, after scrolling
thumbnails made the lights flash on an S95D ([issue 6](https://github.com/burkben/Overscan/issues/6)).
With screen capture, the picture area changes only when a new reading repeats,
after the lights stepped on a still screen that fades into black. And External
access moves to the next free port when another app holds 8765
([issue 19](https://github.com/burkben/Overscan/issues/19)). **The published
1.2.11 installer has not yet been installed on the maintainer's TVs.** The
checks below used test builds of the same source on the 2022 Frame (LS03B).

Color sampler: during a copy-protected film, Timings showed the sampler in use
with one spot per point while the picture moved, and the lights did not flash.
The first test build stepped dimmer once when a picture came to rest. The fade
back to the four-spot median was added for that and looked right on the same
film. Whites seemed slightly overemphasized, which has not been investigated.
The S95D that reported the flashing has not tried it.

Picture area: on an app's account screen, black at the top with a small logo,
the lights stepped several times a second with 1.2.10, at Standard and more
visibly at Brightest. Frames recorded on the TV showed the same picture from
one to the next while the detected top of the picture moved between rows 0 and
50 of 360. With the hold in a test build the stepping stopped. A later
adjustment, which ignores soft readings close to the area in use, was checked
only against the readings recorded on that screen. Not yet checked on a TV: a
film with black bars, a film that changes shape between scenes, and any other
model.

External access: with one device registered, the page stayed on port 8765 as
intended. The move to another port has host tests only. The 2025 TV from
issue 19 has not tried it.

Still to check on a TV: an in-place update from 1.2.10; a letterboxed film on
screen capture, where the top and bottom lights should follow the picture and
not the bars; the same account screen with the published installer; and
everything still listed for 1.2.10 below.

**1.2.10: prerelease. Frame startup and Art Mode stability remain under investigation.**
On a 2022 Frame (LS03B) with 1.2.8, the TV rebooted once on entry to Art Mode while
sync was active. A later pause and resume worked with the same options.
Keeping artwork syncing also worked, although one return to the picture
took about 30 seconds. The cause of the reboot and delay is unknown.
If a TV becomes unstable, stop sync as soon as practical and leave it off.
Do not repeat the incident for a report.

On that Frame, a full restart cleared a persistent TV service connection
message. The Home Assistant switch worked after pairing through HACS.
Neither standby nor a cold start reliably resumed sync with **Resume on
wake** on. A manual Start was needed. The service reported a start 28
seconds after boot and a first request from the menu. That alone does
not identify what launched the service. White lights also stayed warm
for more than ten seconds after sync ended or dropped.

On 1.2.9, entering artwork left the room warm after a brief return to cool
white. The bridge confirmed 4 of 4 lights after a retry. The TV showed
2732 K saved and 2732 K read for one example. The Hue area had a scene or
white preset selected for the end of sync. The result is consistent with
a TV retry overriding a Hue action. The source of the saved warm white
and the exact sequence on that bridge remain unknown.

**1.2.10 device follow-up.** The owner confirmed that the lights returned
to their original color after sync on both the 2019 Frame (LS03R) and
the 2022 Frame (LS03B). The report covers color recovery. The exact stop
method and settings for each TV were not recorded. Automatic detection,
power-on recovery and Art Mode stability remain separate checks.

**Host tests.** In a four-light simulation, Hue applied
5000 K after the TV had saved 2732 K. The old restore and retry overwrote
the cooler setting. With a recognized Hue action or an explicit **Hue app**
choice, the TV sent no lamp writes after release. A separate local bridge
test covered both a Hue scene and an unavailable stop setting over HTTPS
and DTLS.

The tests use a simulated display, Art
app and bridge. They cover listener opt-in, pairing, Digest, revocation, all
four settings, restoration, manual Stop, startup order and independent power
and Art Mode holds. A loopback run used the community integration's Python
client, aiohttp, HTTPX and the Home Assistant examples. With pairing open,
the simulated service also rejected unrelated and unidentified AppControl
callers without returning panel data. Full Home Assistant and native TV
behavior still need checks. Further cases cover a delayed Art app query,
a quick off/on pair, a 1.5 second fade, a bridge accepting a restore but
reporting warm white, missing lamps, a failed restore followed by a reconnect
and a second stream taking a light.

Earlier evidence is model-specific. The [S95H reporter](https://github.com/burkben/Overscan/issues/17#issuecomment-7617361396)
confirmed restoration and both wake preferences on 1.2.6. In
[PR 9](https://github.com/burkben/Overscan/pull/9), an S90C started the
service at boot. An earlier build on the [2019 Frame](https://github.com/burkben/Overscan/pull/9#issuecomment-7212014964)
needed the menu opened after a cold start. The [Frame Art Mode report](https://github.com/burkben/Overscan/issues/16#issuecomment-7581239562)
indicated that the earlier flash fix helped during artwork. That test did
not exercise this build's new pause setting.

## Checks remaining on both Frames

These are qualification goals on stable test hardware. Evaluate the 2019
LS03R and 2022 LS03B separately. Only one TV should
own the shared Hue Bridge at a time. Record model, firmware, source and
whether the Hue app can control the lights. Preserve pairing by updating in
place. Keep keys and pairing codes out of screenshots.

- [ ] First use ordinary playback with the TV set to **When sync stops →
      Hue app** and the Hue area set to **Last on**. With sync off, set a
      regular bulb to a known cool white and brightness, leave a
      second light off and start sync on ordinary video. Stop from the TV
      and separately from Home Assistant. Compare both lights after the
      transition and again after ten seconds. Record the **Last restore**
      handler, count and kelvin readings before another session or service
      restart. Check whether Automatic detects that same Hue setting.
      Compare with a static color and a gradient where available.
- [ ] With no registrations, verify sync and standby before opening External
      access. Verify the API stays closed. Open External access, leave it
      without pairing and check that the port closes.
- [ ] Start sync, use full standby and wake after a short pause and overnight.
      Test both **Resume on wake** choices. Check previous on and off lamp
      states, restoration time and whether the service survived.
- [ ] Test **Keep syncing** during artwork, then **Pause on TV**. Leave artwork
      up for at least ten seconds, return to TV and inspect **Settings → Art
      Mode** for detection. Pause a movie as a control. Check wake directly
      into artwork, manual Stop and transitions to full standby.
- [ ] Pair [Home Assistant](home-assistant.md). Read `/v1/status` before
      opening the menu after wake, then after a full restart. Record an
      unreachable service separately from `screen: off`. Compare service
      uptime and **Help → Technical details → Power & API**. Record the
      first menu delay and saved sync state at launch. Check the fade on an
      automatic return to video and confirm that a manual Stop stays off.
- [ ] Confirm that a TV Stop followed by remote Start survives BACK and
      vice versa. Change all four paired settings with the menu open, close
      it, and check the choices again after restarting. Check that changing
      rooms restores the first room and that selecting a room during standby
      never starts it.
- [ ] Select **Pause via API** with a verified artwork sensor. Check startup
      without a reading, on, unknown, off and the next wake. Confirm that
      Stop persists and a stale or missing reading cannot resume a paused room.
- [ ] With two registered clients, forget one and verify that the other
      remains paired. Forget all and leave the page. The port should close.

Earlier qualification notes below describe their respective builds.

# 1.2.7 qualification status

1.2.7 changes four things in 1.2.6. **Settings → Alternative video capture** is a new opt-in switch, offered only on a TV where the usual screen capture library did not load ([pull request 11](https://github.com/burkben/Overscan/pull/11)). A brief flash away from a still picture no longer reaches the lights, after a report of one light flashing in Art Mode ([issue 16](https://github.com/burkben/Overscan/issues/16)). Bright, Brighter and Brightest no longer lift the color of a nearly black region. And the color sampler reads each point at four spots and takes the median, so one small bright detail no longer colors a lamp; both of those follow the yellow lamp in [issue 6](https://github.com/burkben/Overscan/issues/6). **1.2.7 has not yet been installed on the maintainer's TVs.**

Alternative video capture: the contributor tested an earlier build of the change on a 2025 77-inch S95F (QE77S95FATXTK, Tizen 9, firmware 1310.2) with a Partner certificate; the [changelog](../CHANGELOG.md) has the measurements. Not yet tested: the switch and Timings wording as merged, stopping or updating during a read, HDR, a Public certificate, and any other TV.

Still picture, dark floor and sampler spots: host tests only. The Art Mode report has no diagnostics, so which reading went wrong on that TV is not known and whether the guard steadies it is not confirmed. The dark-floor levels have not been tuned against lamps. How the four-spot sampler looks on moving video on a TV has not been checked, and whether either change settles the yellow lamp is not known.

Still to check on a TV: the Art Mode item in the checklist below; on a TV that uses the color sampler, that the lights look steady on normal video and that Timings shows `4 spots each`; the brighter levels on a dark scene; an in-place update from 1.2.6; and everything still listed for 1.2.6 below.

# 1.2.6 qualification status

1.2.6 changes two things in 1.2.5. Overscan now releases the lights when the TV's screen turns off, with a **Resume on wake** switch under Settings that decides whether sync starts again by itself when the screen comes back ([issue 17](https://github.com/burkben/Overscan/issues/17), [issue 6](https://github.com/burkben/Overscan/issues/6)). And with Game Mode on, the color sampler waits at least 35 ms per read ([pull request 10](https://github.com/burkben/Overscan/pull/10)). **1.2.6 has not yet been installed on the maintainer's TVs.**

Screen off: host tests cover what the service does with a screen report: release on off, no change to the saved on/off choice, resume or wait on wake, and no resume from a menu request while the screen is off. Reading the screen state itself uses Tizen's display API and cannot run on a laptop. Not yet checked on any TV: whether each model reports the screen turning off, how quickly, whether the service is still running to receive it, and what a Frame reports in Art Mode. A TV that does not report its screen state behaves as 1.2.5 did, and Technical details → Timings says so on a `TV screen:` line. The app asks for one more public privilege, `display`; installing with it has not been tried on a TV.

Game Mode: the contributor tested the 35 ms wait on a 2023 S90C (TQ55S90CATXXC, Tizen 9, firmware 2220) with a PS5; the [changelog](../CHANGELOG.md) has the measurements. Other TVs have not been checked.

Still to check on a TV: the four screen-off items in the checklist below, on a TV that keeps the service running in standby and on one that ends it; an in-place update from 1.2.5; and everything still listed for 1.2.5 below.

# 1.2.5 qualification status

1.2.5 changes three things in 1.2.4. It adds a Brightness setting with five levels on the main menu, screen capture now leaves the bottom edge out of the mapping when the room has no light along it, as the color sampler already did, and the menu says when a newer release is available. On November 21 the maintainer installed a 1.2.5 candidate on both Frames, the 2019 LS03R (Tizen 5.0) and the 2022 LS03B (Tizen 6.5): the brightness levels worked, and the bottom-edge change appeared to. Choosing a level in the menu changed nothing until the menu closed, because the menu holds the lights, so the picker now shows the highlighted level on the held lights. Later that day, with 1.2.5 on the 2019 Frame, the preview worked, and Technical details → Timings showed the update check reaching GitHub. Neither has been tried on the 2022 Frame. **The full device checklist has not been run.**

Brightness: Standard, the default, leaves the colors alone. Host tests compare its packets byte for byte with the Python reference, so the setting changes nothing until another level is chosen. Dim halves the light, and Bright, Brighter and Brightest lift darker scenes by up to 4, 10 and 25 times. The lift factors were chosen without lamps to look at and are expected to need tuning by eye.

Bottom edge: this does change the default look, on TVs that use screen capture, for rooms with no light along the bottom edge, including both of the maintainer's Frames if their rooms have none. Lights at the bottom corners stop mixing in the bottom of the picture, which is what lit a gradient strip's lower ends white under subtitles in [issue 8](https://github.com/burkben/Overscan/issues/8), and lights behind the viewer follow the top of their column instead of its top and bottom. Host tests cover the room decision and the mapping. The capture loop's own call cannot run on a laptop. The reporter's Technical details screenshots from 1.2.4 show no color-sampler line and seven channels, so that TV, a 2020 Q60T on Tizen 5.5, uses screen capture in a room with only the strip: the case this change covers. On November 22 they installed the released 1.2.5 and reported that subtitles no longer light the strip, that Timings shows the bottom edge left out, and that they like the brightness settings. That is a community report, not a maintainer check; which brightness level they use was not stated.

Update notice: while the menu is open, the TV reads this repository's release list from GitHub at most once a day. Host tests cover which release it announces, when, and what happens when GitHub cannot be reached, with GitHub replaced by a stand-in. The 2019 Frame (Tizen 5.0) reached GitHub over HTTPS with 1.2.5; other TVs, including the 2022 Frame, have not been checked. Technical details → Timings shows the result. A failed check changes nothing else on screen.

Still to check on a TV: on the 2022 Frame, Technical details → Timings reports an update-check result rather than a failure, and the held lights change as you move between levels in the picker; on both Frames, BACK in the picker returns the lights to the saved level; dark scenes at Brighter and Brightest for flicker; the level survives a restart and an in-place update from 1.2.4; subtitles in a dark scene with a gradient strip on the maintainer's TVs (the Q60T reporter confirmed it on theirs); how rooms without a bottom light look compared with 1.2.4; and everything still listed for 1.2.4 below.

# 1.2.4 qualification status

1.2.4 changes two things in 1.2.3. The color sampler skips the bottom edge when no light in the room uses it, and the stretch fit is framed on a gradient strip around the TV when the room has one. Both were contributed in [pull request 4](https://github.com/burkben/Overscan/pull/4) and [pull request 5](https://github.com/burkben/Overscan/pull/5). The sampler change applies only to the color sampler, used during copy-protected video and on TVs without the capture library. The stretch-fit change applies to every TV whose room has such a strip, whichever picture source it uses. **1.2.4 has not yet been installed on the maintainer's TVs.** The contributor tested both changes on a 2023 S90C (TQ55S90CATXXC, Tizen 9, firmware 2220), using the TV's color sampler. They also compared the strip framing with Samsung's Hue Sync app on that TV, using a gradient strip around the TV and a Hue Go beside it. The maintainer's follow-up, which judges each light on its own when choosing the frame, has host tests only. 1.2.4 has not been tried on the 2024 Q60D from the [Tizen 9 issue](https://github.com/burkben/Overscan/issues/1), where the released 1.2.3 was reported working; its color-sampler-only path is the one the bottom-edge skip changes. On November 18 a reporter found the released 1.2.4 working on a 2020 Q60T (GQ75Q60TGUXZG, Tizen 5.5, firmware T-NKLDEUC-2743.0), the first report of 1.2.4 on a TV that uses screen capture: the lights followed every HDMI input, including 4K HDR sources, and satellite TV, with a Play gradient strip around the TV ([issue 8](https://github.com/burkben/Overscan/issues/8)). Subtitles in dark scenes lit the strip's lower ends, which 1.2.5 changes. Still to check: copy-protected video and a room with a gradient strip on the Frames, the Q60D, and the release checklist below. The 1.2.3 and earlier status below still applies.

# 1.2.3 qualification status

1.2.3 lets a TV without the screen-capture library sync through its color sampler alone, and changes nothing for TVs that have the library. **1.2.3 has had a smoke test on both of the maintainer's TVs and is not yet fully verified.** By November 15, 2026 the maintainer had installed it on the 2022 Frame LS03B (Tizen 6.5) and the 2019 Frame LS03R (Tizen 5.0). On both, the lights followed YouTube, an HDMI source (a PC or a Switch), Netflix and Disney+. Both TVs have the capture library, so neither exercises the new sampler-only path. The change was contributed in [pull request 3](https://github.com/burkben/Overscan/pull/3) by the reporter of the [Tizen 9 issue](https://github.com/burkben/Overscan/issues/1), who tested it on a 2024 Q60D (Tizen 9, firmware T-NKLDDEUC-0090-2140.2) installed through Apps2Samsung with a Public certificate. There 1.2.2 showed **Capture unavailable**; with the change Start, Stop and reconnection worked and the colors followed Netflix and YouTube. That test used a simulated Hue bridge, not Hue lights, and predates the maintainer's follow-up, which reports **No picture** when the sampler stops answering and adds host tests. The Q60D's sampler has 2 slots and a 40 ms settle time, which the contributor estimates gives about 6 color updates a second. On November 15, 2026 the reporter installed the released 1.2.3, which includes the follow-up, on the Q60D and reported that everything works, then closed the issue. The report does not say whether Hue lights were used; their earlier tests used a simulated bridge because they have no Hue lights. Still to check: the Q60D with Hue lights and the release checklist below. The 1.2.2, 1.2.1 and 1.2.0 status below still applies.

# 1.2.2 qualification status

1.2.2 adds a fallback for copy-protected video to 1.2.1 and changes nothing else in capture, color, response or pairing. When a TV refuses screen capture as protected, the lights follow the TV's own color sampler until capture is allowed again. **1.2.2 has had a smoke test on two TVs and is not yet fully verified.** On November 13, 2026 the maintainer installed it on the 2022 Frame LS03B (Tizen 6.5) and the 2019 Frame LS03R (Tizen 5.0). On both, the lights followed Netflix and Disney+, and the menu did not report **No picture** when opened afterwards. The 2022 Frame had been refusing screen capture during Netflix; earlier the same day a diagnostic build of the fallback, based on 1.2.0, followed Netflix and an HDR10+ title on Disney+ there, with a sampler pass every 81 ms (about 12 updates a second) and no failed calls. The 2019 Frame already synced Netflix through normal capture with 1.2.0, and which source it used with 1.2.2 was not recorded. Still to check: whether other models offer the sampler, such as the 2021 QE55Q80A in the [Netflix report](https://github.com/burkben/Overscan/issues/2), and the release checklist below, which has not been run for 1.2.2. The 1.2.1 and 1.2.0 status below still applies.

# 1.2.1 qualification status

1.2.1 adds capture-status messages to 1.2.0 and changes nothing else in capture, color, response or pairing. Its package, shared core, navigation and previews are host-checked. **1.2.1 has not yet been installed on a TV.** A community tester reported 1.2.0 working on a 2021 QE55Q80A over HDMI, with Netflix dropping out after a short time ([report](https://github.com/burkben/Overscan/issues/2)); a 2024 Tizen 9 Q60D has no usable capture interface ([report](https://github.com/burkben/Overscan/issues/1)). The 1.2.0 status below still applies.

# 1.2.0 qualification status

The 1.2.0 native package, shared core, navigation and rendered previews are host-checked. **1.2.0 has had one smoke test on a TV and is not yet verified.** On October 26, 2026 the maintainer installed it on the 2019 Frame LS03R (Tizen 5.0): the app launched, the menus displayed and sync ran during Netflix playback. None of the checks below has been completed. On November 13, 2026 the maintainer ran 1.2.0 on the 2022 LS03B (Tizen 6.5) while investigating a Netflix dropout: the TV refused screen capture during Netflix and the lights faded out, which the 1.2.2 fallback above addresses. No other 1.2.0 check was recorded on that TV. Earlier model results below remain historical evidence, not a 1.2.0 pass.

Before a release, verify on the 2019 Frame and newer Frame:

- Text, focus rings, image tints and room maps; inspect the centered square icon in Smart Hub.
- Start/Resume confirmation, Stop and restoration, BACK in every picker, every response mode, room switching and failure recovery.
- Pairing, manual IP, timeout, cancellation, Change bridge and failed-reset preservation.
- Menu motion on/off, repeated open/close, foreground/background transitions, source changes, standby and a long playback soak.
- Existing saved settings and Output-clocked default; compare Fast on small changes, dark noise, fades and cuts.

Any device fault blocks the release. Installer build success and desktop previews do not establish native rendering or optical response.

---

# Compatibility and release checks

## Tested TVs

The maintainer has tested working native TV-to-Hue sync on **two Samsung Frame
TVs**. The table records each physical TV separately so compatibility information
can grow with model-specific reports. Compatibility depends on the TV, firmware and
video input.

| TV | Model / generation | Tizen | Recorded result |
| --- | --- | --- | --- |
| Frame 1 | QN65LS03RAFXZA / LS03R, 2019 | 5.0 | Working native sync; confirmed controls and video inputs below. |
| Frame 2 | QN65LS03BAFXZA / LS03B, 2022 | 6.5 | Working native sync. |

Exact app versions for these reports and TV firmware versions were not recorded.
Use the checklist below to record results for each TV and Overscan release.

Samsung lists QN65LS03BAFXZA in its
[2022 Frame specification sheet](https://image-us.samsung.com/SamsungUS/samsungbusiness/tv-ci-resources/2022-the-frame-spec-sheet/2022_The_Frame_Spec_Sheet.pdf).

## What has been established

On the **2019 Samsung Frame LS03R with Tizen 5.0**, capture worked with a built-in
video app and an HDMI source. The tester confirmed
Start/Resume, Stop, Room/Color selection and BACK, and described turn-off as
graceful. Average versus Dominant preference remains under evaluation.

Setup has also been tried on the TV. That 1.1.2 build still needed the
full pairing/reset, persistence and rendering checks listed below.

**Response experiment.** On the same 2019 Frame, the maintainer ran a prerelease
with the same capture and response code as 1.1.2. With Average and Current, the
lights followed the picture without persistent green output or unusual
flicker; Stop sync worked, and streaming apps played normally afterwards. With
Average and Output-clocked, the maintainer saw less visible stepping and found
the response time acceptable.

A later 1.1.2 candidate, identical to this release except that Current was
still the default and some menu wording and spelling differed, was then installed in place on the same TV. Saved pairing
and settings were kept, the menu looked as before, Stop sync worked, and
Netflix and Jellyfin played normally afterwards. The maintainer again preferred
Output-clocked, so 1.1.2 makes it the default for TVs without a saved choice.
These are subjective observations from one TV, not latency measurements or a
long soak. Dark scenes, slow fades, fast cuts and movement have not been
compared separately.

Compatibility beyond these two TVs is unverified. Successful
installation, desktop tests or a layout preview do not establish capture or
remote behavior on a particular TV. Please report specific tests rather than
describing a model as universally supported.

## Device checklist

Record results separately for each TV and app version. Mark checks you have not
run as **not tested**. Stop sync on any other device using the same Hue Bridge
before starting; the TVs must take turns.

- [ ] Launcher/menu show Overscan and the expected version.
- [ ] Welcome, bridge-button, room and error-screen headings render in full.
- [ ] First-run discovery and manual IP entry find the intended bridge.
- [ ] Link-button timeout, retry and BACK cancellation work.
- [ ] Pairing, room, color, brightness and response survive a full app/TV
      restart and an in-place update.
- [ ] Start/Resume returns to playback; reopening the menu holds colors.
- [ ] Brightness saves Dim, Standard, Bright, Brighter and Brightest; the main
      menu shows the selection after reopening. A TV updated from 1.2.4 starts
      on Standard. While sync is on, moving between levels changes the held
      lights at once, and BACK returns them to the saved level.
- [ ] With the same scene, each brightness level is visibly brighter than the
      one before. Note dark-scene flicker at Brighter and Brightest, and
      whether Standard is as bright as 1.2.4.
- [ ] In a room with no light along the bottom edge, such as a TV gradient
      strip, subtitles in a dark scene do not light the strip's lower ends, and
      Technical details → Timings says the bottom edge is left out. In a room
      with a light along the bottom edge, that light still follows it.
- [ ] After opening the menu with internet access, Technical details → Timings
      says the update check is up to date or names a newer version, not a
      failure. Without internet access the menu works as before. Once a newer
      release has been out for three hours, **Update available** appears beside
      Settings and Help, and Help names it.
- [ ] Response experiment saves Current, Direct, Output-clocked and Fast; the main
      menu shows the selection after reopening.
- [ ] A TV updated from 1.0.2 starts with Output-clocked; a TV that saved
      Current keeps it.
- [ ] With the same scene and settings, note visible stepping, delay and
      dark-scene flicker for each response mode.
- [ ] On a Frame, leave sync on in Art Mode for a minute. Note whether any
      light flashes, and what Technical details → Timings shows on a
      `Still picture:` line afterwards (no line means nothing was held back).
      Pause a video for a few seconds and resume: note whether the lights
      pick the picture back up without a visible wait.
- [ ] With sync on, turn the TV off with the remote. Note how long the lights
      take to return to their previous settings, and that the Hue app can then
      control them. Turn the TV on: with Resume on wake off, the lights stay
      released until Overscan is opened, and Start/Resume brings sync back.
- [ ] Set **Settings → Resume on wake** to On and repeat. Sync starts
      again by itself after the screen comes back; note how long it takes, or
      that Overscan had to be opened (the TV ended the service in standby).
- [ ] Turn the TV off with the Overscan menu open. The lights are released and
      stay released while the screen is off.
- [ ] Technical details → Power & API shows a `TV screen:` line. Record it with
      the screen on and after a standby, and on a Frame what happens to the
      lights and that line in Art Mode.
- [ ] Stop restores both previously-off and previously-on lights appropriately.
- [ ] Reset during playback finishes cleanup and returns to setup.
- [ ] Pair again to the same bridge and, when available, another bridge.
- [ ] A second TV retains its own pairing and room; the TVs take turns syncing.
- [ ] Extended playback, bridge restart, network interruption and different
      video inputs behave acceptably.

Record TV model/year, firmware/Tizen version, app version and the exact tests
performed. Include SDR/HDR, video source and light models for color reports.
Keep serial numbers, DUIDs and credentials private.

## Share a TV test result

[Open a TV compatibility report](https://github.com/burkben/Overscan/issues/new?template=bug_report.yml).
Successful tests are useful too. Submit one report per TV, with its model/year,
firmware/Tizen version, app version and the checklist items you tried. Identify
each built-in app or HDMI source tested and whether the lights followed it.
Installing or opening the menu alone does not establish working capture.

For Average/Dominant feedback, describe the scene, SDR/HDR if known, light
models, the Brightness level, color accuracy, brightness and responsiveness. A preference for one
style is useful feedback even when both work. Screenshots are optional; remove
network addresses and other private details before sharing them.

## Before publishing an installer

Run the [build checks](BUILDING.md), including all fixture generators, C# and
Python suites with OpenSSL integration enabled, and the package checker. Review
the public source and final TPK, including resource contents and certificate
metadata, for private information. Use synthetic preview images only.

Keep all project/upstream/library notices. Verify a fresh checkout builds
without device configuration or a pre-existing local build cache.
Package checks cover the private JSON loader, both app manifests, resource
identity, license text and absence of provisioning/debug/signing-input files.

Publish the tested TPK with its `SHA256SUMS`, version, installation guide and
specific validation limits. Label an incompletely evaluated installer as a
prerelease. A Git hash format and an installer checksum are separate concerns.
