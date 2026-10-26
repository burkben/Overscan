# Changelog

## 1.2.0 — Source preview (device verification pending)

- Lighting-themed native menu across Home, all pickers, Help, technical reports and pairing/reset. Warm focus rings, illustrated settings, remote-key hints, and motion that stops when the panel is hidden.
- Bundled static Sora, Instrument Sans and JetBrains Mono fonts with OFL notices. New centered square launcher icon and wide alternative.
- Anonymous room layout/light counts and held/sent light-color previews, with fallback for older services.
- Home focus follows Start, Stop, Retry, Room, Color, Help; paused BACK explicitly keeps syncing.
- Optional Fast response profile, alongside Current, Direct and the Output-clocked default. Existing settings are preserved. No increase in source capture FPS is claimed.
- Package checks verify fonts, icons, licenses and images. Host tests and previews pass; physical TV rendering, motion and lifecycle checks remain pending.

## 1.1.2 — Source preview (prerelease candidate)

- Response setting in **Help & details → Response experiment**.
  **Output-clocked** applies one adaptive response per light and advances it at
  a steady 25 Hz. It is now the default for TVs without a saved choice.
  **Current**, the earlier response, stays available, and a TV that already
  saved it keeps it. **Direct** sends captured colors without temporal
  smoothing. The choice is saved on each TV and shown on the main menu.
- Native captures that report an error, an unexpected size or an unexpected
  format are skipped instead of analyzed or sent to the lights. Diagnostic logs report capture, copy, analysis and publication
  timings separately.
- Color analysis converts sRGB to linear light with a lookup table. Tested
  color outputs are unchanged.
- Menu renderer groundwork for a planned redesign: images, translucent colors,
  tints and font selection. The current menu's layout is unchanged in
  previews; TV rendering still needs checking.
- The menu and guides use US English spelling ("Color", "program"). Saved
  settings are unaffected.
- The package builder verifies that the normal menu, not a development
  preview, is the packaged entry point.

The maintainer's 2019 Frame ran a prerelease with the same capture and response
code. 1.1.2 itself has not yet been installed on a TV. See
[tested TVs and release checks](docs/TESTING.md).

## 1.0.2 — Initial public source preview

- Native screen capture and Hue Entertainment streaming on Samsung Tizen TVs.
- First-run bridge pairing, room selection and settings saved on each TV.
- Remote controls for starting/resuming sync, stopping and restoring the lights,
  choosing a room or color style, and resetting pairing.
- Average color blending and an experimental Dominant color style.
- Setup help and connection diagnostics on the TV.
- Source, reference fixtures, automated checks and a package builder with
  SHA-256 checksums.
- Build/install guides, Apps2Samsung acknowledgments and project, upstream
  and library license notices.

See [tested TVs and release checks](docs/TESTING.md) for the current validation
status.
