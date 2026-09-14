# Contributing to Overscan

TV compatibility reports, installation improvements, bug fixes and colour
feedback are welcome. Please check existing issues and describe the behaviour
you want to change before starting a large redesign.

Follow the [build guide](docs/BUILDING.md) for dependencies, tests and packaging.
Keep each pull request focused and explain what changed and how it was checked.
If a change has been tested on a TV, include the model, firmware and specific
behaviour tested; passing desktop tests is not a device result.

## Development boundaries

- Keep `tv/core` on `netstandard2.0` with no Tizen dependencies.
- The unchanged Python code is the oracle for ported behaviour. Generate
  fixtures by executing it; do not hand-edit expected output to match a change.
- Keep the private `TizenHueSync.Json` assembly identity. The TV's own
  Newtonsoft.Json can otherwise prevent startup.
- Retain app IDs, Preference keys and signing identity when preserving updates.
  User-visible branding is Overscan; existing internal identifiers are intentional.
- Use synthetic data in tests, previews and examples. Do not commit bridge
  credentials, personal logs, signing keys or generated installers.
- Bump both TV manifests and `PanelProtocol.Version` together for a device build.
- Run the source check, fixture checks, C#/Python tests and package checker before
  a release. Keep test integration traffic on localhost. Real TVs sharing one
  Hue Bridge must take turns syncing.

## Credits and licensing

Keep upstream copyright/license notices and identify third-party code you add.
Update [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) when changing dependencies.
Contributions are made under the project's MIT license unless explicitly
identified otherwise; do not submit code you lack permission to contribute.

For security-sensitive reports, use [SECURITY.md](SECURITY.md). Installer-specific
problems may belong in [Apps2Samsung](https://github.com/Apps2Samsung/Apps2Samsung/issues);
include the installer version and TV model there, with private data removed.
