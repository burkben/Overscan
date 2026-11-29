    (() => {
      'use strict';
      const groups = [
        { element: document.getElementById('areas'), field: 'area_id', list: 'areas', path: '/area', allowEmpty: true },
        { element: document.getElementById('levels'), field: 'brightness', list: 'levels', path: '/brightness' },
        { element: document.getElementById('colours'), field: 'colour_mode', list: 'colour_modes', path: '/colour-mode' },
        { element: document.getElementById('responses'), field: 'response_mode', list: 'response_modes', path: '/response-mode' }
      ];
      const power = document.getElementById('power');
      const responseSummary = document.getElementById('response-summary');
      const message = document.getElementById('message');
      const status = document.getElementById('status');
      const connection = document.getElementById('connection');
      const retry = document.getElementById('retry');
      const auth = new OverscanAuth.Client();
      const pairing = document.getElementById('pairing');
      const controls = document.getElementById('controls');
      const pairedHint = document.getElementById('paired-hint');
      const pairForm = document.getElementById('pair-form');
      const pairCode = document.getElementById('pair-code');
      const pairName = document.getElementById('pair-name');
      const pairSubmit = document.getElementById('pair-submit');
      const pairMessage = document.getElementById('pair-message');
      const areasMessage = document.getElementById('areas-message');
      const intensity = document.getElementById('intensity');
      const intensityValue = document.getElementById('intensity-value');
      const intensityNote = document.getElementById('intensity-note');
      const standardMarker = document.getElementById('standard-marker');
      let state = null;
      let connected = false;
      let active = null;
      let pollTimer = null;
      let refreshAfter = false;
      let mounted = true;
      let dragging = false;
      let draftIntensity = null;
      let queuedIntensity = null;

      function pairingView(text = '', justPaired = false) {
        pairedHint.hidden = !justPaired;
        pairing.hidden = auth.paired;
        controls.hidden = !auth.paired;
        document.getElementById('page-title').textContent = auth.paired ? 'Your TV lights' : 'Pair your phone';
        pairMessage.textContent = text;
      }

      function tell(text, error = false) {
        message.textContent = text;
        message.dataset.error = String(error);
      }
      function stopPoll() {
        if (pollTimer !== null) clearTimeout(pollTimer);
        pollTimer = null;
      }
      function schedule() {
        stopPoll();
        if (mounted && !document.hidden && auth.paired) pollTimer = setTimeout(() => request(), 5000);
      }
      function updateControls() {
        const disabled = Boolean(active) || dragging || !connected || !state || !state.available;
        for (const group of groups) {
          group.element.setAttribute('aria-busy', String(Boolean(active)));
          for (const button of group.element.querySelectorAll('button')) {
            button.disabled = disabled;
            button.setAttribute('aria-pressed', String(Boolean(state && state[group.field] === button.dataset.value)));
            button.querySelector('.selected').textContent = connected ? 'Selected' : 'Last known';
          }
        }
        power.disabled = disabled;
        power.setAttribute('aria-pressed', String(Boolean(state && state.enabled)));
        power.textContent = state && state.enabled ? 'Stop sync' : 'Start sync';
        retry.disabled = Boolean(active);
        pairSubmit.disabled = pairCode.disabled = pairName.disabled = Boolean(active);
        intensity.disabled = !connected || !state || !state.available || Boolean(active && active.sending);
        renderIntensity();
      }
      function renderIntensity() {
        if (!state || state.intensity === null) {
          intensityValue.textContent = '—';
          return;
        }
        intensity.min = state.intensity_min;
        intensity.max = state.intensity_max;
        intensity.step = state.intensity_step;
        const pending = queuedIntensity !== null || Boolean(active && active.change && active.change.field === 'intensity');
        const shown = draftIntensity !== null && (dragging || pending) ? draftIntensity : state.intensity;
        intensity.value = String(shown);
        intensityValue.textContent = shown + ' / ' + state.intensity_max;
        intensity.setAttribute('aria-valuetext', 'Intensity ' + shown + ' of ' + state.intensity_max);
        intensityNote.textContent = dragging ? 'Release to save this intensity.' : pending ? 'Saving intensity…'
          : !connected ? 'Last confirmed intensity.' : 'Current intensity. Presets are shortcuts below.';
        const standard = state.levels.find(level => level.value === 'standard');
        standardMarker.hidden = !standard;
        if (standard) standardMarker.style.left = ((standard.intensity - state.intensity_min)
          / (state.intensity_max - state.intensity_min) * 100) + '%';
      }
      function validChoices(choices, allowEmpty) {
        return Array.isArray(choices) && (allowEmpty || choices.length > 0 && choices.length <= 10)
          && choices.every(choice => choice && typeof choice.value === 'string' && typeof choice.label === 'string');
      }
      function valid(value) {
        return value && typeof value.available === 'boolean' && typeof value.enabled === 'boolean'
          && typeof value.receiving === 'boolean'
          && Number.isInteger(value.intensity_min) && Number.isInteger(value.intensity_max)
          && value.intensity_max > value.intensity_min && Number.isInteger(value.intensity_step) && value.intensity_step > 0
          && (value.intensity === null || Number.isInteger(value.intensity)
            && value.intensity >= value.intensity_min && value.intensity <= value.intensity_max)
          && groups.every(group => (typeof value[group.field] === 'string' || value[group.field] === null)
            && validChoices(value[group.list], group.allowEmpty))
          && value.levels.every(level => Number.isInteger(level.intensity))
          && typeof value.areas_error === 'string' && typeof value.message === 'string' && typeof value.warning === 'string';
      }
      function renderGroup(group) {
        const choices = state[group.list];
        const existing = Array.from(group.element.children);
        const sameChoices = existing.length === choices.length
          && existing.every((button, index) => button.dataset.value === choices[index].value
            && button.querySelector('.label').textContent === choices[index].label);
        if (!sameChoices) {
          group.element.replaceChildren();
          choices.forEach(choice => {
            const button = document.createElement('button');
            button.type = 'button';
            button.className = 'level';
            button.dataset.value = choice.value;
            button.setAttribute('aria-pressed', 'false');
            const label = document.createElement('span');
            label.className = 'label';
            label.textContent = choice.label;
            const selected = document.createElement('span');
            selected.className = 'selected';
            selected.setAttribute('aria-hidden', 'true');
            button.append(label, selected);
            button.addEventListener('click', () => {
              if (!active && connected && state.available
                && state[group.field] !== choice.value)
                request({ field: group.field, value: choice.value, path: group.path, label: choice.label });
            });
            group.element.append(button);
          });
        }
      }
      function statusLabel() {
        if (!state || !state.available) return 'TV control unavailable';
        if (!state.enabled) return 'Sync is off';
        return state.receiving ? 'Sync enabled · picture detected' : 'Sync enabled · waiting for a picture';
      }
      function show(next) {
        state = next;
        connected = true;
        if (!state.available) { dragging = false; draftIntensity = queuedIntensity = null; }
        groups.forEach(renderGroup);
        areasMessage.textContent = state.areas_error
          ? state.areas_error + ' Open Overscan on the TV and refresh the Room list.'
          : state.areas.length === 0 ? 'Loading sync lights…' : '';
        areasMessage.hidden = areasMessage.textContent.length === 0;
        const response = state.response_modes.find(choice => choice.value === state.response_mode);
        responseSummary.textContent = 'Response' + (response ? ' · ' + response.label : '');
        connection.dataset.on = String(state.available && state.enabled && state.receiving);
        status.textContent = statusLabel();
        retry.hidden = state.available;
        if (!dragging && queuedIntensity === null)
          tell(state.warning || state.message || (state.enabled ? 'Changes apply while you watch.' : 'Your choice will be ready when sync starts.'), Boolean(state.warning));
        updateControls();
      }
      async function request(change) {
        if (!mounted || document.hidden || !auth.paired || active || !change && dragging) return;
        stopPoll();
        const sending = Boolean(change);
        if (sending) pairedHint.hidden = true;
        const operation = { controller: new AbortController(), timeout: null, sending, change,
          restoreIntensityFocus: sending && document.activeElement === intensity };
        let statusAccepted = false;
        active = operation;
        operation.timeout = setTimeout(() => operation.controller.abort(), 6000);
        updateControls();
        if (sending) tell(change.field === 'enabled' ? (change.value ? 'Starting sync…' : 'Stopping sync…')
          : change.field === 'area_id' ? 'Choosing your sync lights…' : 'Saving your setting…');
        try {
          const response = await auth.fetch(sending ? 'POST' : 'GET', sending ? change.path : '/status',
            sending && change.field !== 'enabled' ? { [change.field]: change.value } : undefined, operation.controller.signal);
          let next = await response.json();
          if (response.ok && sending && change.field === 'enabled') {
            const statusResponse = await auth.fetch('GET', '/status', undefined, operation.controller.signal);
            if (!statusResponse.ok) throw new Error('Status could not be confirmed');
            next = await statusResponse.json();
          }
          if (!mounted || document.hidden || active !== operation) return;
          if (!response.ok && !valid(next)) {
            const detail = next && typeof next.error === 'string' ? next.error
              : next && typeof next.message === 'string' ? next.message : 'The TV could not apply that change. Try again.';
            tell(detail, true);
            status.textContent = statusLabel();
            retry.hidden = false;
            return;
          }
          if (!valid(next)) throw new Error('unrecognized response');
          show(next);
          statusAccepted = response.ok && next.available;
          if (!response.ok) {
            tell(next.warning || next.message || 'The TV could not apply that change. Try again.', true);
            retry.hidden = false;
          } else if (sending && !next.warning && next.available) {
            if (next[change.field] === change.value) {
              if (change.field === 'enabled') tell(next.message || (next.enabled ? 'Sync enabled.' : 'Sync is off.'));
              else if (change.field === 'area_id') tell(change.label + ' selected.'
                + (next.enabled ? ' Sync reconnects to the selected lights.' : ' Ready for the next time you sync.'));
              else tell(change.label + ' saved.' + (next.enabled ? '' : ' Ready for the next time you sync.'));
            } else {
              tell('The TV did not confirm that setting. Try again.', true);
              retry.hidden = false;
            }
          }
        } catch (error) {
          if (!mounted || document.hidden || active !== operation) return;
          connected = false;
          dragging = false;
          draftIntensity = queuedIntensity = null;
          if (error instanceof OverscanAuth.PhoneAuthError) {
            if (error.kind === 'pairing') pairingView(error.message);
            else tell(error.message, true);
            retry.hidden = false;
            return;
          }
          connection.dataset.on = 'false';
          status.textContent = 'Can’t reach your TV';
          tell(sending ? 'The change could not be confirmed. Check that the TV is on and your phone is on home Wi-Fi, then try again.'
            : 'Turn on the TV, connect to your home Wi-Fi, then try again.', true);
          retry.hidden = false;
        } finally {
          clearTimeout(operation.timeout);
          if (active === operation) active = null;
          if (queuedIntensity !== null) {
            const value = queuedIntensity;
            queuedIntensity = null;
            if (statusAccepted && mounted && !document.hidden && connected && state.available) {
              request({ field: 'intensity', value, path: '/intensity', label: 'Intensity ' + value });
              return;
            }
            draftIntensity = null;
          }
          if (!dragging) draftIntensity = null;
          updateControls();
          if (operation.restoreIntensityFocus && mounted && !document.hidden && !intensity.disabled
            && (document.activeElement === document.body || document.activeElement === document.documentElement))
            intensity.focus({ preventScroll: true });
          if (refreshAfter && mounted && !document.hidden) {
            refreshAfter = false;
            request();
          } else schedule();
        }
      }
      function suspend() {
        stopPoll();
        connected = false;
        dragging = false;
        draftIntensity = queuedIntensity = null;
        if (active) active.controller.abort();
        updateControls();
      }
      function resume() {
        if (active) refreshAfter = true;
        else request();
      }
      function beginIntensity() {
        if (intensity.disabled) return;
        stopPoll();
        dragging = true;
        queuedIntensity = null;
        draftIntensity = Number(intensity.value);
        updateControls();
      }
      function saveIntensity() {
        if (!dragging) return;
        const value = Number(intensity.value);
        dragging = false;
        if (!mounted || document.hidden || !connected || !state || !state.available) {
          draftIntensity = queuedIntensity = null;
          updateControls();
          return;
        }
        draftIntensity = value;
        if (value === state.intensity) { draftIntensity = null; updateControls(); schedule(); return; }
        if (active) {
          queuedIntensity = value;
          tell('Waiting to save your intensity…');
          renderIntensity();
        } else request({ field: 'intensity', value, path: '/intensity', label: 'Intensity ' + value });
      }
      intensity.addEventListener('pointerdown', beginIntensity);
      intensity.addEventListener('input', () => {
        if (intensity.disabled) return;
        stopPoll(); dragging = true; queuedIntensity = null; draftIntensity = Number(intensity.value); updateControls();
      });
      intensity.addEventListener('change', saveIntensity);
      intensity.addEventListener('pointerup', saveIntensity);
      intensity.addEventListener('pointercancel', () => {
        dragging = false; draftIntensity = queuedIntensity = null; updateControls(); schedule();
      });
      retry.addEventListener('click', () => request());
      pairForm.addEventListener('submit', async event => {
        event.preventDefault();
        if (active || document.hidden || !pairForm.reportValidity()) return;
        const code = pairCode.value.trim().toUpperCase(), name = pairName.value.trim();
        stopPoll();
        const operation = { controller: new AbortController(), timeout: null, sending: true };
        active = operation;
        operation.timeout = setTimeout(() => operation.controller.abort(), 10000);
        updateControls();
        pairMessage.textContent = 'Pairing with your TV…';
        try {
          await auth.pair(code, name, operation.controller.signal);
          pairCode.value = '';
          pairingView('', true);
        } catch (error) {
          pairMessage.textContent = error instanceof OverscanAuth.PhoneAuthError ? error.message
            : 'Pairing could not be confirmed. Keep Phone control open on the TV and check your Wi-Fi. If the TV says this phone name is taken, choose a different name.';
        } finally {
          clearTimeout(operation.timeout);
          if (active === operation) active = null;
          updateControls();
          if (auth.paired && mounted && !document.hidden) request();
        }
      });
      document.addEventListener('focusin', event => {
        if (active && event.target !== intensity && event.target !== document.body && event.target !== document.documentElement)
          active.restoreIntensityFocus = false;
      });
      power.addEventListener('click', () => {
        if (!active && connected && state && state.available)
          request({ field: 'enabled', value: !state.enabled, path: state.enabled ? '/stop' : '/start' });
      });
      document.addEventListener('visibilitychange', () => document.hidden ? suspend() : resume());
      window.addEventListener('pagehide', () => { mounted = false; suspend(); });
      window.addEventListener('pageshow', event => { mounted = true; if (event.persisted) resume(); });
      pairingView(auth.storageMessage);
      try { pairName.value = auth.defaultName(); }
      catch (error) {
        pairSubmit.disabled = true;
        pairMessage.textContent = 'This browser cannot create a secure pairing. Open this page in an updated Safari or Chrome browser.';
        return;
      }
      request();
    })();
