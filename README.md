# Overscan

**Your Hue lights, in time with your TV. Free and open source.**

Overscan captures colours on a Samsung Tizen TV and streams them directly to a
Philips Hue Bridge. Once installed, everything runs on the TV: no sync box or
computer left running during playback.

![Overscan TV menu](docs/images/menu.png)

*Layout preview with synthetic room data. Actual TV rendering can differ.*

## Why I built this

I am a huge fan of Samsung The Frame series ov TVs.  I love the smart TV functionality 
but was frustrated by the requirement of using an HDMI Box.  I was overjoyed 
when I heard about the official app on the Tizen store.  Unfortunately the app is not
available for 2019 Frame TVs.  Every avenue I explored indicated that there was just
no service or API to call.  The thing is that the TV has [ACR](https://en.wikipedia.org/wiki/Automatic_content_recognition) so
I knew that it had some sort of method to do screen capture.  After a lot of trial, error,
and research, I was able to get a functional prototype. 
I hope you enjoy this as much as I do.  I still am not totally sold on how the colors work, 
and I only tested this with downlights, so I would love feedback and more test results from you.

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

**Working sync has been tested on two Samsung Frame TVs: a 2019 LS03R and a
2022 LS03B.** The documented 2019 baseline uses Tizen 5.0 and includes
built-in video and HDMI capture, Start/Resume, Stop, Room, Colour and BACK.
See the [tested-TV records and checklist](docs/TESTING.md) for model-specific
results and the remaining 1.0.2 pairing/reset and rendering checks.

Compatibility beyond those two TVs is unverified. The capture interface varies
by device, so installing successfully does not establish working video capture.
[Share a successful test or a problem on your TV](https://github.com/burkben/Overscan/issues/new?template=bug_report.yml)
to help expand the baseline.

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
