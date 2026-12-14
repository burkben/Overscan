# Install and pair Overscan

You need a compatible Samsung Tizen TV, a Hue Bridge and Entertainment-compatible
lights. Create an Entertainment area and position its lights in the Hue phone
app first. The TV, bridge and installation device should share the same network.
Only the TV and bridge are needed during playback.

Working sync has been tested on **two Samsung Frame TVs: a 2019 LS03R
(QN65LS03RAFXZA, Tizen 5.0) and a 2022 LS03B (QN65LS03BAFXZA, Tizen 6.5)**.
See the [tested-TV records and device checklist](TESTING.md) for the evidence and
remaining checks for each TV.

## Install with Apps2Samsung

1. Review the [1.2.10 prerelease notes](https://github.com/burkben/Overscan/releases/tag/v1.2.10),
   including the known Frame startup and Art Mode issues. Download
   [Overscan-1.2.10.tpk](https://github.com/burkben/Overscan/releases/download/v1.2.10/Overscan-1.2.10.tpk)
   and [SHA256SUMS](https://github.com/burkben/Overscan/releases/download/v1.2.10/SHA256SUMS)
   into the same folder. [Verify the checksum](BUILDING.md#build-the-installer)
   before installing. You can also [build Overscan](BUILDING.md) from source.
2. Download [Apps2Samsung from its official releases](https://github.com/Apps2Samsung/Apps2Samsung/releases)
   for your computer or Android device. This separate community tool handles
   TV discovery, signing and installation.
3. Enable the TV's Developer Mode using the
   [Apps2Samsung guide](https://github.com/Apps2Samsung/Apps2Samsung/wiki/FAQ#-how-to-enable-developer-mode-on-your-tv).
   Typically: open Apps, enter `12345`, enable Developer Mode, enter the
   installation device's local IP, then restart the TV as instructed. Use the
   installer device's address, not the bridge's address.
4. Open Apps2Samsung and select your TV. Choose a custom/local package and select
   a **copy** of `Overscan-1.2.10.tpk`. The tool supports `.tpk`. Show that file type
   in the picker if needed. Install it and follow any signing/account prompts.
   The current app requests public `internet`, `appmanager.launch` and `display` privileges;
   it does not request ContentAnalysis or partner privileges. Installation
   requirements can still vary with the TV and firmware.
5. Launch **Overscan** from the TV's Apps screen or Apps2Samsung's installed-apps
   list. Check **v1.2.10** on the welcome screen or in Help.

Apps2Samsung may clean up its input file while working. Keep your original
build and checksum outside its working copy. Use its
[documentation](https://github.com/Apps2Samsung/Apps2Samsung/wiki) for installer
settings and supported installation platforms.

## Pair on the TV

![Overscan pairing screen](images/pairing.png)

*Layout preview with a synthetic bridge address.*

1. Select **Find my bridge**, highlight the bridge and press **OK**.
2. Briefly press the round link button on the Hue Bridge, then select
   **Pair this TV**. The app waits up to 30 seconds. Retry if pairing did not
   finish; **BACK** cancels a pending attempt.
3. Choose the Entertainment area for this TV and press **OK**. If the list is
   empty, create an Entertainment area in the Hue phone app and select
   **Refresh rooms**. An ordinary Hue room is not an Entertainment area.
4. Select **Start sync & watch** to return to your program and start syncing.
   Pairing and room selection leave sync off until you start it.

Pairing is saved on this TV, including interrupted setup before room selection.
Overscan ships with no bridge address, application key or client key. There is
no laptop provisioning step and no Hue account password to enter on the remote.

If discovery finds nothing, choose **Enter bridge IP manually**. Find the
address in the Hue app's bridge settings. LEFT/RIGHT chooses a box; UP/DOWN
changes its number; number keys also work. OK advances to **Find this bridge**.

## Playback and changing settings

Reopening Overscan holds the current colors while you choose. **Resume & watch**
returns to playback. **Stop sync** releases the room according to
[Settings → When sync stops](tv-menu.md#when-sync-stops).
Open **Room** or **Color**, highlight
a choice and press OK to save. BACK cancels a picker; BACK from the main menu
returns to TV without changing whether sync is enabled.

**Settings → Resume on wake** restores a previously active session after
standby on TVs that report screen state. After a full restart, some models
need Overscan opened once. **Settings → Art Mode** offers an independent pause
for Frame owners. See [TV controls](tv-menu.md#art-mode).

[Home Assistant](home-assistant.md) is optional. **External access** stays
off until you open that page to pair a device. Pair only on a trusted network.

**Settings → Response experiment** chooses how the lights follow the picture.
**Output-clocked**, the default, smooths each light at a steady 25 Hz.
**Current**, the earlier response, and **Direct** remain for comparing delay and
smoothness; a TV that saved Current keeps it. The main menu shows which one is
active. **Fast (experimental)** follows small changes sooner and may show more
dark-scene noise. None of these modes increases source capture FPS.

**TVs sharing a bridge must take turns syncing.** Stop sync on the other TV or
app first. Overscan's area check helps detect a busy bridge but is not a lock
against another client starting simultaneously.

## Reset pairing or change bridge

Open **Help → Change bridge → Stop & reset pairing**. Keep current
pairing is focused first, and BACK cancels before confirmation.

Reset stops syncing, attempts the usual light restoration, and waits for its
workers to stop before forgetting this TV's pairing and room. Setup then opens
again. A failed stop or save keeps the old pairing and offers a retry. Other TVs,
Hue room definitions and the bridge itself are unchanged; the old authorization
entry is not deleted from the bridge. The color preference is retained.

## Updating and troubleshooting

- Install over the existing app using the same Apps2Samsung signing identity.
  Avoid uninstall/remove-old-version options if you want to retain pairing.
  A different author certificate can prevent an in-place update; keep your
  installer certificate backup private and follow Apps2Samsung's guidance.
- If the menu reports a version mismatch, or the TV service never answers
  after an update, [fully restart the TV](https://www.samsung.com/us/support/troubleshoot/TSG10002361/)
  and reopen Overscan. Standby and Art Mode can leave the previous service
  running. Pairing the Hue Bridge again won't replace the TV service.
- If the lights return to warm white or change twice, choose **Settings →
  When sync stops → Hue app** on the TV. In the Hue app, open **Settings →
  Entertainment areas → your TV area → When sync stops** and choose
  **Last on** to return to the previous light settings. With sync off,
  set your preferred white once before starting again. **Help → Technical
  details → Power & API → Last restore** shows the [bridge readings](tv-menu.md#technical-details).
  A lower number in kelvin means a warmer white.
- If the TV reboots or becomes unresponsive during a screen transition,
  stop sync when the TV is available and leave it off. Avoid repeating the
  transition to collect diagnostics. See [qualification status](TESTING.md).
- From 1.2.5, **Update available** beside Settings and Help means a newer
  release is ready in Apps2Samsung. Overscan checks GitHub for releases at most
  once a day while the menu is open; it cannot install them itself.
- If pairing or room listing fails, confirm network access and the Entertainment
  area in the Hue app. A changed bridge certificate requires resetting pairing;
  Overscan does not silently accept a changed certificate.
- **Capture unavailable** on the main menu means this TV's software offers
  neither the capture interface Overscan uses nor a color sampler it can use
  instead; sync cannot work on it. **No picture** means the TV is not sharing
  the current app or input. During protected video, and on a TV without the
  capture interface, Overscan follows the TV's own color sampler, so this
  appears only when the sampler is missing, refused or not answering. Try
  another app or input, and please report the TV model, Tizen version and
  source.
- Use **Help → Technical details** for connection, timing and error
  reports. Check screenshots/logs for private details before posting an issue.
