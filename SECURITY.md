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

The TV service answers HTTP on port 8765 of the local network, but only while a
device is registered or Help & details → Home automation is open; otherwise
nothing listens. `GET /v1/status` needs no authentication. It returns the sync
state and the Entertainment area name, but no credentials or addresses, and
changes nothing. Starting and stopping sync needs an API key. A device gets its
key with a code shown on the TV while Help & details → Home automation is open.
Requests are signed with HTTP Digest (SHA-256), so the key isn't sent and a
captured request can't be replayed. The traffic is still unencrypted HTTP. The
TV stores each device's Digest hash, which can sign requests just like the key.
Help & details → Home automation → Forget devices removes every registered
device. A name that is already registered is refused, so a new registration
can't take over an existing device's name. See [Local API](docs/api.md).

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
