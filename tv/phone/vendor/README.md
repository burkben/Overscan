# js-sha256

The phone client uses the unmodified js-sha256 0.11.1 browser build by Chen, Yi-Cyuan under the MIT license for Overscan's SHA-256 HTTP Digest authentication. This supports the TV's local HTTP page without requiring Web Crypto's secure-context-only digest API.

| File | Exact upstream source | SHA-256 |
| --- | --- | --- |
| `sha256.min.js` | https://raw.githubusercontent.com/emn178/js-sha256/v0.11.1/build/sha256.min.js | `4b53da9acab6a5d4010107be2025002fe1a22da64804dd5200b46895cb899219` |
| [js-sha256.txt](../../ui/res/licenses/js-sha256.txt) | https://raw.githubusercontent.com/emn178/js-sha256/v0.11.1/LICENSE.txt | `0fea2e0cffe72ee17adc25c42e55daf5c87c6e9cd5b3362ee4213890bda0ee7c` |

All browser assets are served locally by the TV; the phone does not request these upstream URLs.
