# Licenses and third-party notices

Original Overscan code and documentation are provided under the [MIT license](LICENSE).
Existing upstream copyrights are retained. This file identifies the components
used by this source snapshot; each linked license governs its own component.

## Included source and installer libraries

| Component | Version / role | License and notice |
| --- | --- | --- |
| Overscan | Application, menu, native Hue client and reference tests | [MIT](LICENSE); also bundled as `res/licenses/Overscan.txt` |
| [tizen-os-ambilight](https://github.com/exzos28/tizen-os-ambilight) by exzos | Adapted capture research/code and its derivatives | [Original MIT notice](LICENSE.upstream); also bundled as `res/licenses/tizen-os-ambilight.txt` |
| [TizenAmbilight](https://github.com/RitwickVerma/TizenAmbilight) by Ritwick Verma | Adapted video capture interface used by the opt-in alternative video capture | [MIT notice](tv/ui/res/licenses/TizenAmbilight.txt); also bundled as `res/licenses/TizenAmbilight.txt` |
| [Json.NET](https://github.com/JamesNK/Newtonsoft.Json/tree/13.0.4) | 13.0.4, `netstandard2.0`, shipped as `TizenHueSync.Json.dll` | [MIT notice](tv/ui/res/licenses/Json.NET.txt) |
| [Bouncy Castle C#](https://github.com/bcgit/bc-csharp/tree/release-1.9.0) | Portable.BouncyCastle 1.9.0, shipped as `BouncyCastle.Crypto.dll` | [Bouncy Castle license](tv/ui/res/licenses/BouncyCastle.txt), a permissive MIT-style license |

Json.NET's assembly name and strong-name metadata are changed at build time to
avoid binding to the TV's older Newtonsoft.Json assembly. Its implementation,
namespaces, version and upstream copyright are preserved. The final TPK remains
signed. The package checker verifies all bundled license files and static font bytes against the source.

## Bundled menu fonts

Sora, Instrument Sans and JetBrains Mono are distributed under SIL Open Font License 1.1. Each ships static Regular, Medium and SemiBold TTFs; no variable font runtime is required. Pinned upstream file URLs and SHA-256 hashes are recorded in `tools/panel-fonts.json`.

| Font | Upstream | Bundled license |
| --- | --- | --- |
| Sora | https://github.com/sora-xor/sora-font | [OFL](tv/ui/res/licenses/Sora-OFL.txt) |
| Instrument Sans | https://github.com/Instrument/instrument-sans | [OFL](tv/ui/res/licenses/InstrumentSans-OFL.txt) |
| JetBrains Mono | https://github.com/JetBrains/JetBrainsMono | [OFL](tv/ui/res/licenses/JetBrainsMono-OFL.txt) |

The capture library is supplied by the TV firmware and loaded at runtime.
Overscan does not redistribute proprietary Samsung capture binaries.

## Build, test and installation tools

These are obtained separately by the developer or installer. Their binaries
are not distributed in the Overscan source snapshot or TV installer.

| Component | Selected version / use | License reference |
| --- | --- | --- |
| [Tizen.NET.Sdk](https://www.nuget.org/packages/Tizen.NET.Sdk/1.1.9) | 1.1.9, TPK build/signing | Apache-2.0, as declared by the NuGet package |
| [TizenFX / Tizen.NET reference packages](https://github.com/Samsung/TizenFX) | API 5 references selected by `tizen50` | Apache-2.0 |
| [.NET SDK](https://github.com/dotnet/sdk) | 6.0.428, compiler and desktop test host | MIT; SDK components include their own notices |
| [Mono.Cecil](https://github.com/jbevain/cecil/tree/0.11.6) | 0.11.6, private JSON assembly generation | MIT |
| [Microsoft.NET.Test.Sdk](https://www.nuget.org/packages/Microsoft.NET.Test.Sdk/17.3.2) | 17.3.2, test tooling | Microsoft .NET Library license (`LICENSE_NET.txt` in that package); component notices also apply |
| [xUnit.net](https://www.nuget.org/packages/xunit/2.4.2) | 2.4.2, test framework | Apache-2.0 |
| [xunit.runner.visualstudio](https://www.nuget.org/packages/xunit.runner.visualstudio/2.4.5) | 2.4.5, test adapter | MIT |
| [Json.NET 9](https://www.nuget.org/packages/Newtonsoft.Json/9.0.1) | 9.0.1, isolated legacy-loader test fixture only | MIT; never packaged for the TV |
| [Python](https://docs.python.org/3/license.html) | Reference client and test harness | Python Software Foundation license and included component notices |
| [cryptography](https://github.com/pyca/cryptography/tree/46.0.6) | 46.0.6, reference/test cryptography | Apache-2.0 OR BSD-3-Clause; downloaded wheels include additional notices |
| [OpenSSL](https://www.openssl.org/source/license.html) | OpenSSL 3, independent DTLS test peer | Apache-2.0 |
| [Pillow](https://github.com/python-pillow/Pillow/tree/11.3.0) | 11.3.0, optional preview rendering | HPND/PIL license and included component notices |
| [Apps2Samsung](https://github.com/Apps2Samsung/Apps2Samsung) | Recommended separate TV installer | [MIT](https://github.com/Apps2Samsung/Apps2Samsung/blob/beta/LICENSE); see its own notices |

Package managers also retrieve transitive build/test dependencies under their
own terms. Consult their package metadata and included notices when redistributing
those tools. This application license does not relicense external components.
