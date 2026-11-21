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

The TV service answers HTTP on port 8765 of the local network, without
authentication. Any device on that network can read the sync state and the
Entertainment area name with `GET /status`, and start or stop sync with
`POST /start` and `POST /stop`. The API exposes no credentials or addresses and
cannot change the bridge pairing or settings. See [Local API](docs/api.md).

Use Help & details → Change bridge to forget the local pairing. That reset does
not remove the old authorization entry from the bridge. If a key was exposed,
also revoke the associated bridge authorization through the bridge's supported
management tools.

Before sharing screenshots or diagnostics, remove keys, IP addresses, device
identifiers and other private details. Keep Apps2Samsung certificate backups
private. The [source checker](tools/check_public_source.py) catches common
accidental additions; it does not replace a review of source, package contents
or release signing metadata.
