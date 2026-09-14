# Overscan

**Your Hue lights, in time with your TV. Free and open source.**

Overscan captures colours on a Samsung Tizen TV and streams them directly to a
Philips Hue Bridge. Once installed, everything runs on the TV: no sync box or
computer left running during playback.

![Overscan TV menu](docs/images/menu.png)

*Layout preview with synthetic room data. Actual TV rendering can differ.*

## What it does

- Pairs with your Hue Bridge on first launch and remembers the room on each TV.
- Starts or resumes syncing with one remote action.
- Restores the lights' previous settings when you stop.
- Offers Average colour blending and an experimental Dominant colour style.
- Lets you change bridges or rerun pairing from Help & details.

## Try it

This is the **1.0.2 source preview**. Build an installer using the
[build guide](docs/BUILDING.md), then follow the [installation and pairing
guide](docs/INSTALL.md). Downloadable installers will be listed under
[Releases](https://github.com/burkben/Overscan/releases) when available.

You'll need a Samsung Tizen TV, a Hue Bridge, and Entertainment-compatible Hue
lights arranged in an Entertainment area using the Hue phone app. The TV and
bridge must be on the same network. TVs sharing one bridge must take turns
syncing.

**Tested baseline: 2019 Samsung Frame LS03R, Tizen 5.0.** Capture and the everyday
Start/Resume, Stop, Room, Colour and BACK controls have been tested on that TV,
including video from built-in apps and an HDMI source. Other models and firmware
are unverified. First-run pairing/reset, persistence and the latest heading
layout have a [device checklist](docs/TESTING.md) still to complete. This project
depends on a device-specific capture interface, so installing successfully does
not establish that a TV can capture video.

[Remote controls](docs/tv-menu.md) · [Colour styles](docs/colour-comparison.md) ·
[How it works](docs/architecture-native-tv.md) · [Contributing](CONTRIBUTING.md)

## Standing on the shoulders of giants

**A particular thank-you to [Apps2Samsung](https://github.com/Apps2Samsung/Apps2Samsung)**
and its maintainers and contributors. Their work on TV discovery, signing and
sideloading made getting this app onto a real Samsung TV practical. It is our
recommended installation tool.

Overscan also builds on [exzos's tizen-os-ambilight research and code](https://github.com/exzos28/tizen-os-ambilight),
the Samsung/Tizen .NET ecosystem, Bouncy Castle, Json.NET and the wider open-source
community. See [Acknowledgements](ACKNOWLEDGEMENTS.md) for the people and projects
behind it.

## License

Overscan is [MIT-licensed](LICENSE). Adapted upstream code retains its
[original MIT notice](LICENSE.upstream); bundled libraries retain their own
[license notices](THIRD_PARTY_NOTICES.md). Overscan is an independent community
project, unaffiliated with Samsung or Signify/Philips Hue.
