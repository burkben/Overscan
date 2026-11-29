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

While its TV service runs, Overscan serves phone controls over HTTP on port 9080.
Any device that can reach that port can read sync status and change brightness,
color style, response or sync on/off without a password. The API exposes no Hue
credentials, pairing, reset or room selection. Use it on a trusted home network;
do not forward the port to the internet. HTTP does not encrypt these controls.
Literal local Host validation, same-origin checks, a custom mutation header and
no CORS support prevent ordinary cross-origin browser requests; they do not
authenticate other devices on the network. Requests have size/time bounds and
the page loads its assets directly from the TV.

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
