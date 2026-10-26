# Average and Dominant colors

Open **Color**, highlight a style and press **OK** to save it for this TV.
Select **Resume & watch** to compare while the program is playing. The menu
holds the current colors while you choose.

| Style | Behavior |
| --- | --- |
| **Average** — default | Blends nearby colors for a softer look. |
| **Dominant** — experimental | Chooses a stronger local hue from the sampled picture. Can keep separate colors more distinct in mixed scenes. |

Neither is declared the best style. Feedback from real footage and different
light arrangements is welcome. Replay the same colorful scene, a mixed-color
scene, a dark scene and a neutral/white scene. Note color separation, locality
and flicker when competing colors are nearly equal. Keep the source, picture
mode and light arrangement the same between comparisons.

Overscan samples a border of the picture; it does not average the whole screen.
The light positions in the Hue Entertainment area affect which zones each lamp
follows. Back-of-room lights blend a screen column without using height.

## Implementation and limits

Average combines capture-side salience, linear-light averaging, gamut mapping
and temporal smoothing. Its mapping and encoded packets are checked against
the Python reference. Capture output is checked against a frozen C# sampler
included with the tests. See the [reference fixtures](../tv/core.tests/fixtures/README.md).

Dominant pools 24 hue buckets plus a neutral bucket across each light's region.
Neighboring buckets are combined; near-black/low-saturation samples are handled
separately. A competing hue must exceed the retained hue's weight by 15% before
taking over. Brightness is capped by the region's average luminance.

The styles share the same capture regions, conversion, gamut treatment,
65–160 ms response constants and sender timing. Changing style does not restart
the streaming connection.

Capture currently assumes limited-range BT.601 conversion and a Hue Gamut C
triangle. That is not proof of calibrated SDR/HDR color or every lamp's gamut.
Known-patch measurements and more device feedback are needed before changing
those assumptions. Desktop tests establish behavior and regressions, not how
the colors look in a particular room.
