# First-run pairing and reset — 1.2.0

The lighting-themed setup uses illustrated steps, a bridge-button ripple and an
explicit reset confirmation. Heading lines have separate native labels with
vertical headroom to guard against the clipping seen in 1.0.0. Desktop previews
cannot establish the native result: the full 1.2.0 device checklist is pending.

The installer contains no Hue bridge address, application key, client key or
provisioning resource. Pairing and preferences stay on each TV across updates.

## Install and pair

1. Create an Entertainment area and position its compatible lights in the Hue
   phone app. Put the TV and bridge on the same network.
2. Install a **copy** of `Overscan-1.2.3.tpk`. Apps2Samsung may delete
   the file it installs. This is a new app identity, separate from the private
   `org.tizenhuesync.ambilight` 7.x app. Stop sync in the old app first and launch **Overscan**. Check
   **v1.2.3** on the new app's welcome screen or under Help & details.
   Updating an existing 1.0 installation keeps the same app identity and saved
   pairing; uninstalling is unnecessary.
3. Choose **Find my bridge**, then highlight your bridge and press OK. Search
   uses local mDNS plus Hue's discovery service. If it finds nothing, choose
   **Enter bridge IP manually**; the Hue app's bridge settings show the address.
   LEFT/RIGHT moves between address boxes, UP/DOWN changes a number, and number
   keys also work. OK advances to **Find this bridge**.
4. Briefly press the round link button on the bridge, then choose **Pair this
   TV**. The app waits up to 30 seconds, with a retry if the button wasn't
   pressed in time. BACK cancels a pending search or pairing attempt.
5. Choose a room and press OK. If there are none, create an Entertainment area
   in the Hue phone app and choose **Refresh rooms**. Pairing is already saved;
   restarting the app at this point resumes room selection.
6. Choose **Start sync & watch**. Setup itself leaves syncing off.

![First-run welcome layout](images/tv-pairing-1.2.0.png)

![Link-button pairing layout](images/tv-pairing-button-1.2.0.png)

*Shared native layout with synthetic data; not a screenshot from a TV.*

The link-button flow and discovery choices follow [Hue's getting-started
guide](https://developers.meethue.com/develop/get-started-2/). The Entertainment
pairing request includes `generateclientkey: true`, as in the unchanged Python
client. No Hue account password or credentials need to be typed on the remote.

## Change bridge or rerun pairing

Open **Help & details → Change bridge**. **Keep current pairing** is focused
first. Choose **Stop & reset pairing** to confirm.

![Reset confirmation layout](images/tv-reset-pairing-1.2.0.png)

Reset stops the current session using the existing DTLS close, area-stop and
light-restoration path, and waits for the capture and sender workers to finish.
It then clears this TV's saved bridge identity, certificate pin, credentials
and area, and opens setup again. The color-mode preference is retained. The
Hue bridge itself is not factory-reset; other TVs and Hue room definitions are
not changed. The old app authorization entry is not deleted from the bridge.

If a worker has not stopped within the bounded wait, the old pairing is kept
and a retry screen prevents Start from acting on that cancelled worker. If the
reset cannot be saved, the old pairing is retained with sync off. Closing the
menu after the reset worker starts lets cleanup finish in the background.
Restoration remains best-effort when the bridge or lights cannot be reached,
as with the existing Stop function; reset waits for cleanup attempts, not for
an unreachable lamp to acknowledge restoration.

After a successful reset, app restarts remain unpaired. A public installer
never imports a packaged seed, so updating cannot restore a forgotten pairing.
Each TV stores its own pairing and area. TVs sharing a Hue Bridge must take
turns syncing, including the old 7.x and new 1.0 apps on the same TV.

## Verification

The host suites cover pinned HTTPS pairing, cancellation and late replies,
no rooms, failed saves, reset ordering, preserved pairing on failed cleanup,
remote navigation and dependency loading. The 1.2.0 build checks exact resource
and license bytes and rejects provisioning, signing inputs and debug files.

Before a release, verify first-run discovery/manual IP, link-button timeout and
retry, room selection, restart persistence, Start/Resume/Stop/BACK, reset during
playback and pairing again. A second TV must retain its own settings. Device
networking, Preference, AppControl, capture shutdown, native font layout and
motion remain unverified for 1.2.0. See [the device checklist](TESTING.md).
