# Paired phone-control qualification

This candidate builds on the paired local API: the phone page and its settings
use that listener and its existing registration and Digest authentication.
Phone control uses the API branch's capture and startup behavior.

Host checks must exercise the closed port before opt-in, temporary pairing-page
access, registered-device access after restart, and closing after forgetting all
devices. Check every settings route with unauthenticated, wrong-key, replayed,
valid and malformed requests, plus existing Home Assistant Start/Stop behavior.
Verify intensity persistence, TV-menu acknowledgements, and shared/excluded light
restoration across area changes and failures.

Browser checks use the real local API and pairing implementation. Cover wrong
and expired codes, duplicate names, successful pairing, remembered credentials
after reload, all controls, revoked credentials, offline recovery without
replaying writes, narrow layouts, and locally bundled assets. Verify both
Chromium and WebKit where available. Desktop WebKit is not iPhone Safari.

Device qualification remains pending for this exact package: check installation,
pairing and remembered access from Safari and its home-screen shortcut, controls
while viewing HDMI and built-in apps, standby/wake, restart, area transitions,
and light restoration. In overlapping Entertainment areas, watch the shared
strip for a flash and check that the excluded lamp returns to its previous state.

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
      Help & details, and Help & details names it.
- [ ] Response experiment saves Current, Direct, Output-clocked and Fast; the main
      menu shows the selection after reopening.
- [ ] A TV updated from 1.0.2 starts with Output-clocked; a TV that saved
      Current keeps it.
- [ ] With the same scene and settings, note visible stepping, delay and
      dark-scene flicker for each response mode.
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
