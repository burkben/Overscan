# Build Overscan

The UI/service target the TV's `tizen50` .NET runtime and
the portable core targets `netstandard2.0`. The desktop tests target `net6.0`.

## Prerequisites

- A recent Git with SHA-256 repository support. This repository uses SHA-256;
  Git 2.50.1 is a tested version.
- [.NET SDK 6.0.428](https://dotnet.microsoft.com/en-us/download/dotnet/6.0),
  including its .NET 6 runtime. `global.json` selects this version for the
  `tizen50` build targets.
- Python 3.11 for the reference checks; Python 3.9 also matches the fixtures.
  Python 3.12+ changes floating-point summation and can change a golden
  packet at a rounding boundary, so use the documented interpreter.
- OpenSSL 3 for HTTPS/DTLS integration tests. On macOS, install it with
  `brew install openssl@3`; the system LibreSSL is insufficient. On Ubuntu 22.04,
  install the `openssl` and `python3-venv` packages if absent.
- Network access for the first NuGet and Python dependency restore.

.NET 6 is end-of-life. It is retained here for the known working build/test
toolchain; the app still runs against the TV's own runtime. Updating that
toolchain requires separate package and device verification.

The full package build is verified on Apple Silicon macOS. CI checks the source
on Ubuntu; an installer build succeeding on a host does not verify a TV model.

## Get the source and dependencies

```sh
git clone https://github.com/burkben/Overscan.git
cd Overscan
python3 -m venv .venv
source .venv/bin/activate
python3 -m pip install -r requirements-dev.txt
dotnet --version
```

The commands below assume the virtual environment is active and `dotnet` is on
PATH. On Windows, activate with `.venv\Scripts\Activate.ps1`; use the matching
Python executable. The package helper also accepts `--dotnet /path/to/dotnet`.
No TV, Hue Bridge or credentials are required to build/test.

## Run the checks

```sh
python3 tools/check_public_source.py
python3 tv/core.tests/generate_mapping_fixtures.py --check
python3 tv/core.tests/generate_native_fixtures.py --check
python3 tv/core.tests/generate_area_fixtures.py --check
python3 tv/core.tests/generate_pairing_fixtures.py --check
python3 tv/core.tests/generate_capture_fixtures.py --check
dotnet test tv/core.tests/Core.Tests.csproj
python3 -m unittest discover -s hue/tests
```

The C# suite uses the included Python mock bridge and a real OpenSSL DTLS peer
on localhost. Set `HUESYNC_PYTHON` to the virtual environment's Python executable
if the test process cannot find it. The Python integration tests skip when
OpenSSL 3 is missing; a release check must run them without skips.

Four fixture generators execute the Python reference implementation.
The capture generator executes a [frozen C# reference](../tv/core.tests/oracle/7.0.5/README.md)
and verifies its source hashes. Do not change fixtures to make new code pass.
Intermediate doubles allow the C# tests' existing absolute `1e-12` tolerance
across host math libraries. Source hashes and complete packet bytes remain exact.

## Build the installer

```sh
python3 tools/build_tv_package.py
```

Outputs:

- `dist-local/Overscan-1.2.10.tpk`
- `dist-local/SHA256SUMS`
- `dist-local/native-build.log` for local troubleshooting

The helper builds and signs the combined UI/service package, then checks its
manifests, launcher name, runtime dependencies, license notices and resources.
It rejects provisioning/signing-input/debug files and local home/checkout paths.
It also verifies that the packaged libraries load correctly on a runtime with
a preloaded JSON library. See [build internals](../tv/build/README.md) when
changing dependency or assembly settings.

The Tizen SDK uses its default signing certificates for this build. This is
an input for sideloading with Apps2Samsung, which handles the TV installation
and signing requirements. It is not a Samsung Store submission. Keep the same
installer signing identity for updates; see the [installation guide](INSTALL.md).
No personal certificate or Hue configuration is required by this builder.

Verify the checksum before passing the package to the installer:

```sh
cd dist-local
shasum -a 256 -c SHA256SUMS
```

On Linux, `sha256sum -c SHA256SUMS` is equivalent. The checksum applies to the
original build; an installer that re-signs the file changes its bytes. Give
Apps2Samsung a copy so its working-file cleanup cannot remove your original.

## Preview the menu

```sh
dotnet run --project tv/ui.preview/Ui.Preview.csproj -- dist-local/ui-preview
python3 tools/render_panel_preview.py dist-local/ui-preview --fonts tv/ui/res/fonts
```

Pass `--font /path/to/font.ttf` if the default desktop font is unavailable.
After changing rounded shapes, add `--assets tv/ui/res/panel` and review the
generated PNGs. The preview uses the same geometry as the native UI but cannot
emulate Tizen font layout or remote behavior. Check text layout and controls
on a TV using the [device checklist](TESTING.md).

The installer bundles nine static Sora, Instrument Sans and JetBrains Mono fonts, their OFL licenses, and generated panel images. Package checks compare all font, license, image and launcher-icon bytes against the source. `PanelRenderer.MotionEnabled` is the single switch for a static-motion device comparison.
