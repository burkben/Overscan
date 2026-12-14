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
device is registered or Settings → External access is open; otherwise nothing
listens. `GET /v1/status` needs no authentication. It returns the sync state and
the Entertainment area name, but no credentials or addresses, and changes
nothing. Starting or stopping sync, reading or changing settings, listing
rooms and reporting Art Mode all require a key. A device gets its key with
a code shown on the TV while Settings → External access is open. The initial
registration response sends the key over unencrypted HTTP. Only pair and use
the API on a trusted network. Keep the port off the public internet.
Later authenticated requests use HTTP Digest
(SHA-256) without sending the key again. The TV stores each
device's Digest hash, which can sign requests just like the key. Anyone who
can observe HTTP traffic may see the pairing key and later request paths or
responses. Every registered client can control all four API settings.
On the TV, use **Settings → External access** and LEFT or RIGHT to choose a
device to forget. You can also revoke all keys together. A name that is
already registered is refused, so a new registration can't take over an existing
device's name. See [Local API](docs/api.md).

**Pause on TV** checks the foreground state of Samsung's Art app on the TV.
**Pause via API** accepts Art Mode reports from paired clients. Only the TV
menu can select either source. No picture data is exposed by these endpoints.

While the menu is open, Overscan also reads this repository's list of releases
from GitHub, at most once a day, so it can say when a newer version is
available. That request carries nothing about you, your TV or your lights;
GitHub sees the TV's internet address, as any website would. Overscan cannot
install updates itself: reinstall it with Apps2Samsung.

Use **Help → Change bridge** to forget Hue pairing on the TV. This leaves API
registrations and the bridge's authorization entry intact. Before handing
the TV to someone else, forget all devices in **External access**, then reset
bridge pairing. If a Hue key was exposed, also revoke the associated bridge
authorization through the bridge's supported management tools.

Before sharing screenshots or diagnostics, remove keys, IP addresses, device
identifiers and other private details. Keep Apps2Samsung certificate backups
private. The [source checker](tools/check_public_source.py) catches common
accidental additions; it does not replace a review of source, package contents
or release signing metadata.
