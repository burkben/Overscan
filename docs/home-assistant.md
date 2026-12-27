# Use Overscan with Home Assistant

The TV does the picture capture and controls the Hue Bridge. Home Assistant
can switch sync on or off and adjust its settings over the local network.
You can use **Resume on wake** and **Pause on TV** without Home Assistant.

## Install the Home Assistant integration first

The `.tpk` installs Overscan on the TV. Home Assistant needs
[NullScope's community integration](https://github.com/NullScope/overscan-homeassistant#install)
before **Overscan** appears under **Add integration**. It requires Home
Assistant 2025.2 or later. Install it once per Home Assistant instance.

### HACS in the sidebar

If you see **HACS** in the sidebar and no Marketplace in Settings, start here.

1. Open **HACS → ⋮ → Custom repositories**.
2. Paste `https://github.com/NullScope/overscan-homeassistant`, choose
   **Integration** as the type and select **Add**.
3. Close the dialog, find **Overscan** in HACS and select **Download**.
4. Restart Home Assistant, then [add the TV](#pair-the-community-integration).

See the [HACS custom repository guide](https://www.hacs.xyz/docs/faq/custom_repositories/)
for help with the dialog.

### Home Assistant 2026.11 or newer

1. [Open Overscan in Marketplace](https://my.home-assistant.io/redirect/marketplace_repository/?owner=NullScope&repository=overscan-homeassistant&category=integration)
   or go to **Settings → Marketplace → Add from link**.
2. If prompted, connect GitHub and paste the following repository URL.

   ```text
   https://github.com/NullScope/overscan-homeassistant
   ```

3. Choose **Integration** if asked for a type. Select **Add**, open
   **Overscan** and select **Install**. Adding the repository alone leaves
   the integration uninstalled.
4. Restart Home Assistant, then [pair the TV](#pair-the-community-integration).

See [Marketplace custom repositories](https://www.home-assistant.io/integrations/marketplace/#custom-repositories)
for GitHub connection help.

### Manual installation

If you prefer to install it manually, copy the repository's
[`custom_components/overscan` directory](https://github.com/NullScope/overscan-homeassistant/tree/main/custom_components/overscan)
into the `custom_components` folder in your Home Assistant configuration
directory. Check that `custom_components/overscan/manifest.json` exists
directly under that configuration directory, then restart Home Assistant.

## Pair the community integration

1. Install an Overscan build with the [local API](api.md) and finish Hue setup.
   Keep the TV and Home Assistant on the same trusted network. Reserve the
   TV's address in your router if possible.
2. On the TV, open **Overscan → Settings → External access**. Keep the code on screen.
   Registration returns the device key once over unencrypted HTTP. Keep the
   page, code and key private.
3. [Start Overscan setup](https://my.home-assistant.io/redirect/config_flow_start/?domain=overscan)
   or open **Settings → Devices & services → Add integration → Overscan** in
   Home Assistant. Enter the TV's address and the six-character code.
   Keep the device name **Home Assistant** for this connection.
4. Check that the TV says **Registered Home Assistant**. Press BACK to leave
   the pairing page. Use the integration's switch to start and stop sync.

## Use the switch

Open **Settings → Devices & services → Overscan** and select your TV's
device. Leave the TV menu so Overscan can see the picture. Turn **Sync**
on to follow the screen, or off to release the room. The TV's
[When sync stops](tv-menu.md#when-sync-stops) choice also applies here.
If Hue already handles the lights, you can select **Hue app** on the TV.
No extra Home Assistant action is needed to recall the scene.
An explicit Stop stays off until you start again. The switch is off during
standby even when the TV remembers that sync was enabled.

For a dashboard, add **Sync**, **State** and **Service started** to an
[Entities card](https://www.home-assistant.io/dashboards/entities/).
The integration normally polls every ten seconds. To diagnose a missed
wake, check the card after the TV reconnects and before opening Overscan.

| What you see | What to check |
| --- | --- |
| Unavailable | Home Assistant can't reach the TV service. Verify the address and network. The Sync switch cannot launch a service that isn't running. |
| Standby | Check **Screen**, the wake preference and Art Mode. The service is reachable. |
| Off | The saved switch is off. Use **Sync** to start again. |
| Streaming | Check **Receiving picture** and the selected Entertainment area if the lights are still. |

**Service started** helps tell whether the service survived sleep. On the
TV, **Help → Technical details → Power & API** also shows the first menu
request, saved startup choice and last restoration result.

## Optional settings selectors

The [settings package](../examples/home-assistant/overscan_settings.yaml)
adds brightness, color, response and room selectors. It also supplies a REST
sensor for wake and Art Mode diagnostics. The package is an example for one
TV. It can run alongside the community integration or on its own.

1. Open **External access** again. Register a separate client named
   **HA settings**. Replace the sample IP address and code in this command.

   ```sh
   curl -sS -H 'Content-Type: application/json' \
     --data '{"code":"K7Q2MX","name":"HA settings"}' \
     http://192.0.2.40:8765/v1/register
   ```

2. Save the returned `api_key` in Home Assistant's `secrets.yaml`. Leave
   the TV's pairing page. Do not share the key or the registration response.

   ```yaml
   overscan_settings_key: "replace-with-the-returned-key"
   ```

3. Save [overscan_settings.yaml](../examples/home-assistant/overscan_settings.yaml)
   under your Home Assistant configuration's `packages/` directory. Replace
   **every** occurrence of `192.0.2.40` with your TV's address.
4. If you already use [packages](https://www.home-assistant.io/docs/configuration/packages/),
   follow your existing layout. Otherwise add the following to
   `configuration.yaml`. Merge it into any existing `homeassistant` block.

   ```yaml
   homeassistant:
     packages: !include_dir_named packages
   ```

5. Check the configuration and restart Home Assistant. Look for
   `sensor.overscan_api_settings` and four Overscan selectors. If the sensor
   has a different entity ID, update references in both examples.

The sensor polls every 15 seconds. A room list can take another poll to appear.
Room labels include IDs so rooms with identical names remain distinct. Changing
rooms restores the old room before starting the new one. The other selectors
update the active stream in place. Settings changes never start a stopped TV.

For an automation, call the [REST command](https://www.home-assistant.io/integrations/rest_command/)
directly. For example, this action sets Bright.

```yaml
action: rest_command.overscan_set
data:
  setting: brightness
  value: bright
```

## Optional Art Mode signal

Try **Settings → Art Mode → Pause on TV** first. Switch the Frame to artwork,
wait a few seconds, return to ordinary viewing and reopen that page. It shows
whether Overscan actually saw Art Mode during this service session.

If the TV hides its Art app, a Home Assistant entity that independently
tracks artwork can supply the signal. It must say **on** during artwork and
**off** during ordinary viewing. A TV power switch, a paused movie and a
still image cannot distinguish those states.

1. Verify the entity in Home Assistant while switching between TV and artwork.
   If your integration supplies a text attribute, you can use a
   [template binary sensor](https://www.home-assistant.io/integrations/template/).
   This example assumes an `art_mode_status` attribute that uses `on` and
   `off`. Replace the entity ID with yours. Missing data stays unavailable.

   ```yaml
   template:
     - binary_sensor:
         - name: Frame Art Mode
           availability: "{{ state_attr('media_player.the_frame', 'art_mode_status') in ['on', 'off'] }}"
           state: "{{ is_state_attr('media_player.the_frame', 'art_mode_status', 'on') }}"
   ```

2. In addition to the settings package, install
   [overscan_art_mode.yaml](../examples/home-assistant/overscan_art_mode.yaml).
   Replace the TV address and `binary_sensor.frame_art_mode` with your values.
   Check the configuration and restart Home Assistant.
3. On the TV choose **Settings → Art Mode → Pause via API**. The automation
   reports the sensor when it changes and checks for missed updates every
   15 seconds. It skips missing readings and TVs reporting screen off.
4. Confirm that the lights release during artwork and resume during viewing.
   Test a manual Stop as well. The automation reports the picture state
   without changing the saved sync switch.

**Pause via API** waits for a fresh report at startup and after wake.
If Home Assistant or the sensor is unavailable, switch to **Keep syncing**
or **Pause on TV** from the TV menu. To resume automatically after full
standby, also enable **Resume on wake**. An API report cannot start a stopped
session or override a screen-off hold.

## Troubleshooting

- **Overscan missing from Add integration**. Check that
  [installation](#install-the-home-assistant-integration-first) finished in
  Marketplace or HACS. Restart Home Assistant and refresh the browser.
  If it is still missing, check **Settings → System → Logs** for `overscan`
  before troubleshooting the TV connection.
- **No reply after power-on**. On some models Tizen starts the service only
  after you open Overscan. Check the TV's address and the port in
  **Help → Technical details → Power & API**. A closed port cannot wake the TV.
- **`Received HTTP/0.9 when not allowed`, or a TLS or certificate error**.
  Another app on the TV answers on port 8765; the SmartThings hub does on some
  sets. See [When another app uses port 8765](api.md#when-another-app-uses-port-8765).
- **401 or a missing key**. On the TV, open **External access**. Use LEFT or
  RIGHT to choose the affected registration by name, press OK and confirm
  **Forget device**. Pair that client again. The other clients keep their keys.
- **409 on Start**. Check Hue setup, the selected room, screen power, Art Mode
  and any capture or bridge error in Help. A paused room can still have
  `enabled: true`. See the [API reference](api.md) for each state.
- **Room selector unavailable**. Check the Hue Bridge and open **Room** on the
  TV to refresh the list. Other settings remain usable during a room refresh.
