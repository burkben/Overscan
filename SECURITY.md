# Security and privacy

Report vulnerabilities using GitHub's private **Report a vulnerability** option
on this repository's Security tab. Do not post credentials or a sensitive
proof of concept in a public issue. This is a volunteer project; response times
are not guaranteed.

Overscan stores bridge credentials and a certificate pin in this TV's app data
through Tizen Preference. Do not treat that storage as a separately encrypted
secret vault. The installer contains no user's Hue pairing information.

Authenticated bridge connections check the bridge identity and certificate pin.
Initial discovery is unauthenticated; pairing should be done on a trusted local
network. The app uses Hue's discovery service as a fallback and contacts the
bridge directly for pairing, room selection and streaming. It does not send
video frames to an external service or include analytics.

The phone page shares the local API's HTTP port 8765. Selecting **Phone control** on the TV’s main menu, or **Home automation** in
Help & details, starts the listener and shows a pairing code. The
port stays open while a device is registered or the TV shows the pairing page.
Use **Forget devices** and leave the page to close the port.

Pair on a trusted home network. The registration response carries the new device
key over plain HTTP. The phone keeps it in this browser's local storage. Protect
that browser profile. The TV stores a Digest hash that can sign requests for
the device. Starting or stopping sync and changing any setting require SHA-256
Digest authentication. HTTP traffic, including the page, scripts and request
bodies, is visible to anyone able to intercept that connection.

While the port is open, anyone on the network can read the sync status and the
available Entertainment areas. A local device needs the code on the TV to
register. The TV refuses names already in use. **Forget devices** revokes all
registered devices. See the [local API guide](docs/api.md).

While the menu is open, Overscan also reads this repository's list of releases
from GitHub, at most once a day, so it can say when a newer version is
available. That request carries nothing about you, your TV or your lights;
GitHub sees the TV's internet address, as any website would. Overscan cannot
install updates itself: reinstall it with Apps2Samsung.

Use Help & details → Change bridge to forget the local pairing. That reset does
not remove the old authorization entry from the bridge. If a key was exposed,
also revoke the associated bridge authorization through the bridge's supported
management tools.

Before sharing screenshots or diagnostics, remove keys, IP addresses, device
identifiers and other private details. Keep Apps2Samsung certificate backups
private. The [source checker](tools/check_public_source.py) catches common
accidental additions; it does not replace a review of source, package contents
or release signing metadata.
