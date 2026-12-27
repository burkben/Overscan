# Overscan

**Your Philips Hue lights, in time with your Samsung TV. Free and open source.**

Overscan is Ambilight-style Hue sync for Samsung Tizen TVs, including The
Frame. It captures colors from the picture on the TV and streams them directly
to a Philips Hue Bridge. Once installed, everything runs on the TV: no Hue Sync
Box, HDMI box or computer left running during playback.

![Overscan TV menu](docs/images/menu.png)

*Layout preview with synthetic room data. Actual TV rendering can differ.*

## Why I built this

I am a huge fan of Samsung The Frame series TVs.  I am also a big fan of Hue lights.  I love the smart TV functionality
on Frame TVs but was frustrated by the requirement of using a an HDMI Box to connect with Hue Lights.  I was overjoyed
when I heard about the official Hue app on the Tizen store.  Unfortunately the app is not
available for 2019 Frame TVs.  Every avenue I explored indicated that there was just
no service or API to call.  The thing is that the TV has [ACR](https://en.wikipedia.org/wiki/Automatic_content_recognition) so
I knew that it had some sort of method to do screen capture.  After a lot of trial, error,
and research, I was able to get a functional prototype.
I hope you enjoy this as much as I do.  I still am not totally sold on how the colors work,
and I only tested this with downlights, so I would love feedback and more test results from you.

## What it does

- Pairs with your Hue Bridge on first launch and remembers the room on each TV.
- Starts or resumes syncing with one remote action.
- Lets Hue apply your Entertainment area's stop setting or restores saved
  light settings from the TV. Choose [When sync stops](docs/tv-menu.md#when-sync-stops).
- Releases the lights when the TV's screen turns off, so they can be used from
  the Hue app while the TV is off. **Settings → Resume on wake** lets a
  previously active session fade back in when the service and screen return.
- On The Frame, **Settings → Art Mode** can pause sync during artwork.
  Overscan keeps syncing artwork by default. Detection varies with firmware.
- Offers opt-in [Home Assistant control](docs/home-assistant.md) and a
  [local API](docs/api.md) for sync, brightness, color, response and room.
- Offers Average color blending and an experimental Dominant color style.
- Has a Brightness setting, from Dim to Brightest, for how strongly the lights
  follow the picture.
- Includes a response setting for comparing how quickly and how smoothly the
  lights follow the picture. Output-clocked is the default.
- Lets you change bridges or rerun pairing from Help.

## TV power and Home Assistant

Power and local Art Mode detection work with external access off. A manual Stop
stays off. Tizen decides whether the service starts after a full restart.
Some TVs need you to open Overscan again. If the lights stay off, check
the saved sync state under **Help → Technical details → Power & API**.

For Home Assistant, first [install @NullScope's community integration](docs/home-assistant.md#install-the-home-assistant-integration-first)
through Marketplace or HACS and restart Home Assistant. Then open
**Settings → External access** on the TV and choose **Overscan** under
**Add integration** in Home Assistant. Pair on a trusted network.
Registration sends a new key over unencrypted HTTP.
The [setup guide](docs/home-assistant.md) includes optional settings selectors
and an Art Mode fallback for TVs that hide the Art app.

## Try it

**[Overscan 1.2.11](https://github.com/burkben/Overscan/releases/tag/v1.2.11) is a prerelease.** It addresses flashing lights
with the color sampler, stepping lights on some still screens and an External
access port that another app holds. The [changelog](CHANGELOG.md) says what has
been checked on a TV. With 1.2.10, the original light color returned
after sync on both the 2019 and 2022 Frames. A 2022 Frame running 1.2.8
rebooted once while switching to Art Mode. Power-on recovery and Art Mode
stability still need [device verification](docs/TESTING.md).
If your TV becomes unstable, stop sync and leave it off.

[Download the TV installer](https://github.com/burkben/Overscan/releases/download/v1.2.11/Overscan-1.2.11.tpk)
and [SHA256SUMS](https://github.com/burkben/Overscan/releases/download/v1.2.11/SHA256SUMS).
Follow the [installation and pairing guide](docs/INSTALL.md) to install a
copy with Apps2Samsung. To build from source, see the [build guide](docs/BUILDING.md).

You'll need a Samsung Tizen TV, a Hue Bridge, and Entertainment-compatible Hue
lights arranged in an Entertainment area using the Hue phone app. The TV and
bridge must be on the same network. TVs sharing one bridge must take turns
syncing.

**Working sync has been tested on two Samsung Frame TVs: a 2019 LS03R and a
2022 LS03B.** On the 2019 Frame (Tizen 5.0), confirmed tests include
built-in video and HDMI capture, Start/Resume, Stop, Room, Color and BACK.
See the [tested-TV records and checklist](docs/TESTING.md) for model-specific
results and the checks still needed for 1.2.x.

Compatibility beyond those two TVs has not been verified by the maintainer.
The capture interface varies
by device, so installing successfully does not establish working video capture.
A [2024 Tizen 9 TV has been reported](https://github.com/burkben/Overscan/issues/1)
without the capture interface. From 1.2.3 Overscan follows that TV's color
sampler instead, and on November 15 its reporter confirmed that the 1.2.3
release works there. Their earlier tests used a simulated bridge rather than
Hue lights. On a TV with neither, the menu says capture is unavailable.
[Share a successful test or a problem on your TV](https://github.com/burkben/Overscan/issues/new?template=bug_report.yml)
to help expand the baseline.

[Remote controls](docs/tv-menu.md) · [Color styles](docs/colour-comparison.md) ·
[How it works](docs/architecture-native-tv.md) · [Contributing](CONTRIBUTING.md)

## Standing on the shoulders of giants

**A particular thank-you to [Apps2Samsung](https://github.com/Apps2Samsung/Apps2Samsung)**
and its maintainers and contributors. Their work on TV discovery, signing and
sideloading made getting this app onto a real Samsung TV practical. It is our
recommended installation tool.

Overscan also builds on [exzos's tizen-os-ambilight research and code](https://github.com/exzos28/tizen-os-ambilight),
the Samsung/Tizen .NET ecosystem, Bouncy Castle, Json.NET and the wider open-source
community. See [Acknowledgments](ACKNOWLEDGEMENTS.md) for the people and projects
behind it.

## Support Overscan

Overscan is free, with no ads. If it has made your living room a little better,
you can [donate through PayPal](https://www.paypal.com/donate/?business=DAABJ7R4P22CC&no_recurring=0&currency_code=USD)
toward the TVs and lights I test it on. Donating is optional and doesn't unlock
anything.

## License

Overscan is [MIT-licensed](LICENSE). Adapted upstream code retains its
[original MIT notice](LICENSE.upstream); bundled libraries retain their own
[license notices](THIRD_PARTY_NOTICES.md). Overscan is an independent community
project, unaffiliated with Samsung or Signify/Philips Hue.
