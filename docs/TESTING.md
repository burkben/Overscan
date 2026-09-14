# Compatibility and release checks

## Tested TVs

The maintainer has tested working native TV-to-Hue sync on **two Samsung Frame
TVs**. The table records each physical TV separately so the baseline can grow
with model-specific reports. Compatibility depends on the TV, firmware and
video input.

| TV | Model / generation | Tizen | Recorded result |
| --- | --- | --- | --- |
| Frame 1 | QN65LS03RAFXZA / LS03R, 2019 | 5.0 | Working native sync; detailed development baseline below. |
| Frame 2 | QN65LS03BAFXZA / LS03B, 2022 | Not recorded | Working native sync across multiple development builds; exact versions and individual test results are not recorded here. |

The maintainer reports testing many development builds, likely beginning with
the 7.0 series, but does not recall the exact versions tested on each TV.
That starting point is approximate. Firmware versions have not been recorded;
the second TV's installed Tizen version is also unknown. The Overscan 1.0.2
checks below remain open until tested.

Samsung lists QN65LS03BAFXZA in its
[2022 Frame specification sheet](https://image-us.samsung.com/SamsungUS/samsungbusiness/tv-ci-resources/2022-the-frame-spec-sheet/2022_The_Frame_Spec_Sheet.pdf).

## What has been established

The development baseline runs on a **2019 Samsung Frame LS03R with Tizen 5.0**.
Capture worked with a built-in video app and an HDMI source. The tester confirmed
Start/Resume, Stop, Room/Colour selection and BACK, and described turn-off as
graceful. Average versus Dominant preference remains under evaluation.

The setup flow has been tried on the TV and received positive feedback, with a
reported heading-clipping problem. Version 1.0.1 split large headings into
separate labels; 1.0.2 adds Overscan branding. The revised rendering and the full
pairing/reset checklist below have not yet been confirmed on the device.

Compatibility beyond these two TVs is unverified. Successful
installation, desktop tests or a layout preview do not establish capture or
remote behaviour on a particular TV. Please report specific tests rather than
describing a model as universally supported.

## Device checklist

Record results separately for each TV and app version. Mark checks you have not
run as **not tested**. Stop sync on any other device using the same Hue Bridge
before starting; the TVs must take turns.

- [ ] Launcher/menu show Overscan and the expected version.
- [ ] Welcome, bridge-button, room and error-screen headings render in full.
- [ ] First-run discovery and manual IP entry find the intended bridge.
- [ ] Link-button timeout, retry and BACK cancellation work.
- [ ] Pairing and room selection survive a full app/TV restart and an update.
- [ ] Start/Resume returns to playback; reopening the menu holds colours.
- [ ] Stop restores both previously-off and previously-on lights appropriately.
- [ ] Reset during playback finishes cleanup and returns to setup.
- [ ] Pair again to the same bridge and, when available, another bridge.
- [ ] A second TV retains its own pairing and room; the TVs take turns syncing.
- [ ] Extended playback, bridge restart, network interruption and different
      video inputs behave acceptably.

Record TV model/year, firmware/Tizen version, app version and the exact tests
performed. Include SDR/HDR, video source and light models for colour reports.
Keep serial numbers, DUIDs and credentials private.

## Share a TV test result

[Open a TV compatibility report](https://github.com/burkben/Overscan/issues/new?template=bug_report.yml).
Successful tests are useful too. Submit one report per TV, with its model/year,
firmware/Tizen version, app version and the checklist items you tried. Identify
each built-in app or HDMI source tested and whether the lights followed it.
Installing or opening the menu alone does not establish working capture.

For Average/Dominant feedback, describe the scene, SDR/HDR if known, light
models, colour accuracy, brightness and responsiveness. A preference for one
style is useful feedback even when both work. Screenshots are optional; remove
network addresses and other private details before sharing them.

## Before publishing an installer

Run the [build checks](BUILDING.md), including all fixture generators, C# and
Python suites with OpenSSL integration enabled, and the package checker. Review
the public source and final TPK, including resource contents and certificate
metadata, for private information. Use synthetic preview images only.

Keep all project/upstream/library notices. Verify the public checkout builds
without any private history, configuration or local build cache dependency.
Package checks cover the private JSON loader, both app manifests, resource
identity, license text and absence of provisioning/debug/signing-input files.

Publish the tested TPK with its `SHA256SUMS`, version, installation guide and
specific validation limits. Label an incompletely evaluated installer as a
prerelease. A Git hash format and an installer checksum are separate concerns.
