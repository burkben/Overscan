# Average and Dominant colours

Open **Colour**, highlight a style and press **OK** to save it for this TV.
Select **Resume & watch** to compare while the programme is playing. The menu
holds the current colours while you choose.

| Style | Behaviour |
| --- | --- |
| **Average** — default | Blends nearby colours for a softer look. Matches the established capture/mapping baseline. |
| **Dominant** — experimental | Chooses a stronger local hue from the sampled picture. Can keep separate colours more distinct in mixed scenes. |

Neither is declared the best style. Feedback from real footage and different
light arrangements is welcome. Replay the same colourful scene, a mixed-colour
scene, a dark scene and a neutral/white scene. Note colour separation, locality
and flicker when competing colours are nearly equal. Keep the source, picture
mode and light arrangement the same between comparisons.

Overscan samples a border of the picture; it does not average the whole screen.
The light positions in the Hue Entertainment area affect which zones each lamp
follows. Back-of-room lights blend a screen column without using height.

## Implementation and limits

Average combines capture-side salience, linear-light averaging, gamut mapping
and temporal smoothing. Its mapping and encoded packets are checked against
Python; capture output is checked against the included frozen 7.0.5 C# sampler.
The source oracle and fixture hashes make this repeatable without old Git history.

Dominant pools 24 hue buckets plus a neutral bucket across each light's region.
Neighbouring buckets are combined; near-black/low-saturation samples are handled
separately. A competing hue must exceed the retained hue's weight by 15% before
taking over. Brightness is capped by the region's average luminance.

The styles share the same capture regions, conversion, gamut treatment,
65–160 ms response constants and sender timing. Changing style does not restart
the streaming connection.

Capture currently assumes limited-range BT.601 conversion and a Hue Gamut C
triangle. That is not proof of calibrated SDR/HDR colour or every lamp's gamut.
Known-patch measurements and more device feedback are needed before changing
those assumptions. Desktop tests establish behaviour and regressions, not how
the colours look in a particular room.
