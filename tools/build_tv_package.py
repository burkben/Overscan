#!/usr/bin/env python3
"""Build and check an Overscan TV installer. Pairing happens on each TV.

Never reads laptop Hue settings or accepts a provisioning input. Generated
installers and build logs stay under ignored dist-local/.
"""

import argparse
import hashlib
import os
from pathlib import Path
import re
import shutil
import subprocess
import xml.etree.ElementTree as ET
import zipfile

ROOT = Path(__file__).resolve().parents[1]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dotnet", default=shutil.which("dotnet") or str(Path.home() / ".dotnet/dotnet"))
    parser.add_argument("--offline", action="store_true",
                        help="Use the cached SDK/dependencies without restoring packages.")
    parser.add_argument("--renderer-sandbox", action="store_true",
                        help="Build the development renderer sandbox instead of the normal menu. Never for release.")
    parser.add_argument("--capture-measurement", action="store_true",
                        help="Build the diagnostic capture-measurement service variant. Never for release.")
    parser.add_argument("--output-dir", type=Path,
                        help="Create a new directory inside dist-local; refuse to overwrite an earlier build.")
    args = parser.parse_args()
    if args.capture_measurement and args.renderer_sandbox:
        raise SystemExit("Build one development variant at a time.")
    if args.capture_measurement and not (ROOT / "tv/service/CaptureMeasurement.cs").is_file():
        raise SystemExit("This checkout does not contain the capture-measurement diagnostic source.")
    local = (ROOT / "dist-local").resolve()
    local.mkdir(exist_ok=True, mode=0o700)
    destination = local
    if args.output_dir is not None:
        destination = args.output_dir.resolve()
        if local not in destination.parents:
            raise SystemExit("Build output must be a new directory inside dist-local.")
    if subprocess.run(["git", "check-ignore", "--quiet", str(destination / "release.tpk")], cwd=ROOT).returncode:
        raise SystemExit("Build output must be gitignored.")
    if args.output_dir is not None:
        destination.mkdir(parents=True, exist_ok=False, mode=0o700)
    build_options = ["--no-restore"] if args.offline else []
    # Always explicit: a command-line property also overrides a stray
    # CaptureMeasurement environment variable in a normal build.
    ui_options = ["-p:RendererSandbox=" + ("true" if args.renderer_sandbox else "false"),
                  "-p:CaptureMeasurement=" + ("true" if args.capture_measurement else "false")]
    build_env = os.environ.copy()
    if args.offline:
        build_env.update(DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_SKIP_FIRST_TIME_EXPERIENCE="1",
                         DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="true")
        # MSBuild resolves NuGet SDKs even with --no-restore. Require the SDK
        # locally before starting it, rather than letting a missing SDK fetch.
        cache = Path(build_env.get("NUGET_PACKAGES", Path.home() / ".nuget/packages")).resolve()
        for project in ("tv/ui/Ui.csproj", "tv/service/Service.csproj"):
            sdk, version = ET.parse(ROOT / project).getroot().attrib["Sdk"].split("/")
            for name in ("Sdk.props", "Sdk.targets"):
                if not (cache / sdk.lower() / version / "Sdk" / name).is_file():
                    raise SystemExit("Offline build requires the cached " + sdk + "/" + version + " SDK.")
        build_env["NUGET_PACKAGES"] = str(cache)

    namespace = {"t": "http://tizen.org/ns/packages"}
    ui = ET.parse(ROOT / "tv/ui/tizen-manifest.xml").getroot()
    service = ET.parse(ROOT / "tv/service/tizen-manifest.xml").getroot()
    if ui.attrib["version"] != service.attrib["version"]:
        raise SystemExit("Bump both TV manifests to the same version before building.")
    protocol = (ROOT / "tv/shared/PanelProtocol.cs").read_text()
    protocol_version = re.search(r'const string Version = "([^"]+)";', protocol)
    if not protocol_version or protocol_version.group(1) != ui.attrib["version"]:
        raise SystemExit("Set PanelProtocol.Version to the version in both TV manifests.")
    if ui.attrib["package"] != "org.tizenhuesync.tv" or service.attrib["package"] != ui.attrib["package"]:
        raise SystemExit("Expected the new public app identity in both manifests.")
    package = ui.attrib["package"] + "-" + ui.attrib["version"] + ".tpk"
    log = destination / "native-build.log"
    with os.fdopen(os.open(log, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600), "w") as stream:
        result = subprocess.run([
            args.dotnet, "build", str(ROOT / "tv/ui/Ui.csproj"), "-c", "Release", "-t:Rebuild",
            "--nologo", "--verbosity", "minimal", "-m:1", "-p:UseSharedCompilation=false",
            "-p:HueProvisioningFile=",
        ] + build_options + ui_options, cwd=ROOT, env=build_env, stdout=stream, stderr=subprocess.STDOUT)
    if result.returncode:
        raise SystemExit("TV build failed; diagnostics are in " + str(log.relative_to(ROOT)) + ".")
    built = ROOT / "tv/ui/bin/Release/tizen50" / package
    with zipfile.ZipFile(built) as archive:
        names = archive.namelist()
        required = ("TizenHueSync.Core.dll", "BouncyCastle.Crypto.dll", "TizenHueSync.Json.dll")
        if any(not any(n.endswith("/" + dll) for n in names) for dll in required):
            raise SystemExit("The TV package is missing a core runtime dependency.")
        # Inspect the final archive, including stale SDK staging output.
        forbidden = ("provision", "secrets", "hue.json", ".pfx", ".p12", ".pem", ".key", ".pdb")
        if any(any(marker in name.lower() for marker in forbidden) for name in names):
            raise SystemExit("Refusing package: private configuration, signing input or debug data was included.")
        if "bin/Newtonsoft.Json.dll" in names:
            raise SystemExit("The package contains the unsafe platform Json.NET identity.")
        notices = {
            "res/licenses/Overscan.txt": ROOT / "LICENSE",
            "res/licenses/tizen-os-ambilight.txt": ROOT / "LICENSE.upstream",
            "res/licenses/Json.NET.txt": ROOT / "tv/ui/res/licenses/Json.NET.txt",
            "res/licenses/TizenAmbilight.txt": ROOT / "tv/ui/res/licenses/TizenAmbilight.txt",
            "res/licenses/BouncyCastle.txt": ROOT / "tv/ui/res/licenses/BouncyCastle.txt",
        }
        for family in ("Sora", "InstrumentSans", "JetBrainsMono"):
            name = "res/licenses/" + family + "-OFL.txt"
            notices[name] = ROOT / "tv/ui" / name
        fonts = {"res/fonts/" + p.name: p for p in (ROOT / "tv/ui/res/fonts").glob("*.ttf")}
        if len(fonts) != 9:
            raise SystemExit("Expected the nine reviewed static menu fonts.")
        resources = set(notices) | set(fonts)
        resources.update("res/panel/" + path.name for path in (ROOT / "tv/ui/res/panel").glob("*.png"))
        if any(name.startswith("res/") and not name.endswith("/") and name not in resources for name in names):
            raise SystemExit("The package contains an unreviewed private resource.")
        for name, source in {**notices, **fonts}.items():
            if name not in names or archive.read(name) != source.read_bytes():
                raise SystemExit("The package is missing a matching license notice: " + name)
        private_paths = [str(path).encode(encoding) for path in (ROOT, Path.home())
                         for encoding in ("utf-8", "utf-16-le", "utf-16-be")]
        for name in names:
            data = archive.read(name)
            if any(path in data for path in private_paths):
                raise SystemExit("The package exposes the builder's local path. Check Release PathMap settings.")
        for path in (ROOT / "tv/ui/res/panel").glob("*.png"):
            if archive.read("res/panel/" + path.name) != path.read_bytes():
                raise SystemExit("Packaged menu assets do not match the source.")
        for name in ("tizenhuesync.png", "overscan-wide.png"):
            expected = (ROOT / "tv/ui/shared/res" / name).read_bytes()
            if archive.read("shared/res/" + name) != expected:
                raise SystemExit("Packaged launcher icon does not match the source.")
        merged = ET.fromstring(archive.read("tizen-manifest.xml"))
        if merged.find("t:ui-application", namespace) is None or merged.find("t:service-application", namespace) is None:
            raise SystemExit("The package is missing its UI or service manifest.")
        background = merged.find("t:service-application", namespace)
        if any(background.get(attr) != "true" for attr in ("on-boot", "auto-restart")):
            raise SystemExit("The packaged service is missing a startup attribute.")
        if merged.attrib["version"] != ui.attrib["version"] or merged.attrib["package"] != ui.attrib["package"]:
            raise SystemExit("The package identity/version does not match the source.")
        if merged.find("t:ui-application/t:label", namespace).text != "Overscan":
            raise SystemExit("The packaged launcher is missing the Overscan name.")
        # The sandbox shares the app identity, so prove which entry point shipped.
        sandboxed = any(b"PanelSandboxApp\0" in archive.read(name) for name in names if name.endswith(".dll"))
        if sandboxed != args.renderer_sandbox:
            raise SystemExit("The packaged UI entry point does not match the requested build: "
                             + ("development sandbox found." if sandboxed else "sandbox missing."))
        # The diagnostic service shares the app identity and version too.
        measuring = any(b"CaptureMeasurement\0" in archive.read(name) for name in names if name.endswith(".dll"))
        if measuring != args.capture_measurement:
            raise SystemExit("The packaged service does not match the requested build: "
                             + ("capture measurement found." if measuring else "capture measurement missing."))
    # Load the actual packaged DLLs under a simulated older platform JSON.
    # This checker extracts only runtime assemblies, never device credentials.
    with log.open("a") as stream:
        result = subprocess.run([
            args.dotnet, "build", str(ROOT / "tv/package.checks/Package.Checks.csproj"),
            "-c", "Release", "--nologo", "--verbosity", "minimal", "-m:1", "-p:UseSharedCompilation=false",
        ] + build_options, cwd=ROOT, env=build_env, stdout=stream, stderr=subprocess.STDOUT)
        if result.returncode == 0:
            result = subprocess.run([
                args.dotnet, str(ROOT / "tv/package.checks/bin/Release/net6.0/Package.Checks.dll"), str(built),
            ], cwd=ROOT, env=build_env, stdout=stream, stderr=subprocess.STDOUT, timeout=30)
    if result.returncode:
        raise SystemExit("Packaged assembly load check failed; diagnostics are in " + str(log.relative_to(ROOT)) + ".")
    variant = "-renderer-sandbox" if args.renderer_sandbox else "-capture-measurement" if args.capture_measurement else ""
    target = destination / ("Overscan-" + ui.attrib["version"] + variant + ".tpk")
    shutil.copyfile(built, target)
    target.chmod(0o600)
    checksum = hashlib.sha256(target.read_bytes()).hexdigest() + "  " + target.name + "\n"
    sums = destination / "SHA256SUMS"
    with os.fdopen(os.open(sums, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600), "w") as stream:
        stream.write(checksum)
    print("Built credential-free package: " + str(target.relative_to(ROOT)))
    print("Download checksum: " + str(sums.relative_to(ROOT)))
    print("No Hue provisioning is bundled. No device was contacted or installation performed.")
    if args.capture_measurement:
        print("DIAGNOSTIC capture-measurement variant: same app identity and version as the normal package. Not a release.")


if __name__ == "__main__":
    main()
