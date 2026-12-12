# Standing on the shoulders of giants

Overscan exists because people shared their tools, research and code.

## Apps2Samsung

Our particular thanks go to the maintainers and contributors of
[Apps2Samsung](https://github.com/Apps2Samsung/Apps2Samsung). Their work makes
device discovery, certificates and sideloading accessible, and gave this
project a practical way to install and test on a real Samsung TV.

Overscan's installation guide points to Apps2Samsung for that work. It is a
separate project, not bundled into Overscan. Please support its maintainers,
credit their work, and send installer-specific reports to their
[issue tracker](https://github.com/Apps2Samsung/Apps2Samsung/issues).

## The capture work that started this

[tizen-os-ambilight](https://github.com/exzos28/tizen-os-ambilight), by **exzos
(@exzos28)**, provided the original capture research and code from which this
project's experiments grew. Overscan developed a working capture path for the
2019 Frame and moved Hue streaming onto the TV. The original MIT copyright
notice is preserved in [LICENSE.upstream](LICENSE.upstream) and in the installer.

[TizenAmbilight](https://github.com/RitwickVerma/TizenAmbilight), by **Ritwick
Verma (@RitwickVerma)**, documented the video capture interface that the opt-in
alternative video capture is adapted from. Its MIT copyright notice is preserved
in [tv/ui/res/licenses/TizenAmbilight.txt](tv/ui/res/licenses/TizenAmbilight.txt)
and in the installer.

## Libraries, platform and tools

- [Samsung/TizenFX](https://github.com/Samsung/TizenFX) and
  [Tizen.NET](https://github.com/Samsung/Tizen.NET): the APIs and build tools
  behind the native service and remote-controlled menu.
- [Bouncy Castle](https://github.com/bcgit/bc-csharp): the managed cryptography
  and DTLS implementation that made native Hue Entertainment streaming possible.
- [Json.NET](https://github.com/JamesNK/Newtonsoft.Json), by James Newton-King
  and contributors: bridge/configuration JSON parsing. Overscan preserves its
  implementation under a private assembly name for compatibility with older TVs.
- [Mono.Cecil](https://github.com/jbevain/cecil): the build-time assembly tooling
  used for that compatibility fix.
- [Python](https://www.python.org), [cryptography](https://cryptography.io),
  [OpenSSL](https://www.openssl.org), [.NET](https://github.com/dotnet),
  [xUnit.net](https://github.com/xunit/xunit), and
  [Pillow](https://python-pillow.github.io): reference behavior, independent
  protocol tests and layout previews.
- [Philips Hue's developer documentation](https://developers.meethue.com/develop/get-started-2/)
  and the community's published protocol research.

Thank you also to everyone who tests on real TVs and reports model, firmware,
remote and color behavior. That evidence is what turns a promising build
into something other people can use.

Attribution does not imply that these projects endorse or support Overscan.
Their licensing details are recorded in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
