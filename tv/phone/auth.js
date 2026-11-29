/* Same-origin client for Overscan's existing SHA-256 Digest pairing protocol. */
(() => {
  'use strict';
  const storageKey = 'overscan.phone.credentials.v1';
  class PhoneAuthError extends Error {
    constructor(message, kind) { super(message); this.name = 'PhoneAuthError'; this.kind = kind; }
  }
  function randomHex(length) {
    const bytes = new Uint8Array(length);
    crypto.getRandomValues(bytes);
    return Array.from(bytes, byte => byte.toString(16).padStart(2, '0')).join('');
  }
  function credentialsValid(value) {
    return value && typeof value.username === 'string' && /^[\x20-\x7e]{1,64}$/.test(value.username)
      && !/["\\:]/.test(value.username) && typeof value.api_key === 'string' && /^[a-z0-9_-]{43}$/i.test(value.api_key);
  }
  function challenge(header) {
    if (!header || !/^Digest\s/i.test(header) || header.length > 4096)
      throw new PhoneAuthError('The TV returned an unsupported sign-in challenge. Update Overscan and try again.', 'protocol');
    const text = header.replace(/^Digest\s+/i, '');
    const fields = Object.create(null);
    const field = /\s*([a-z][a-z0-9_-]*)\s*=\s*(?:"((?:[^"\\]|\\.)*)"|([^,\s]+))\s*(?:,|$)/igy;
    let position = 0;
    while (position < text.length) {
      field.lastIndex = position;
      const match = field.exec(text);
      if (!match || Object.prototype.hasOwnProperty.call(fields, match[1].toLowerCase()))
        throw new PhoneAuthError('The TV sign-in challenge could not be read. Try again.', 'protocol');
      fields[match[1].toLowerCase()] = (match[2] === undefined ? match[3] : match[2].replace(/\\(.)/g, '$1'));
      position = field.lastIndex;
    }
    if (fields.realm !== 'Overscan' || typeof fields.algorithm !== 'string' || fields.algorithm.toUpperCase() !== 'SHA-256'
      || fields.qop !== 'auth' || !/^[a-z0-9_-]{16,256}$/i.test(fields.nonce || ''))
      throw new PhoneAuthError('The TV uses an unsupported sign-in method. Update Overscan and try again.', 'protocol');
    return { nonce: fields.nonce, stale: fields.stale === 'true', count: 0 };
  }
  class Client {
    constructor() {
      this.credentials = null;
      this.digest = null;
      this.storageMessage = '';
      try {
        const raw = localStorage.getItem(storageKey);
        if (raw !== null) {
          const saved = JSON.parse(raw);
          if (!credentialsValid(saved)) throw new Error('Invalid saved credentials');
          this.credentials = saved;
        }
      } catch (error) {
        this.storageMessage = 'Your saved pairing could not be read. Allow this site to store data, then pair this phone again.';
      }
    }
    get paired() { return this.credentials !== null; }
    defaultName() { return 'Phone-' + randomHex(4); }
    clear() {
      this.credentials = null; this.digest = null;
      try { localStorage.removeItem(storageKey); }
      catch (error) { this.storageMessage = 'The browser could not clear its saved pairing. Allow site storage or clear this site’s data before pairing again.'; }
    }
    header(method, path) {
      const digest = this.digest;
      const nc = (++digest.count).toString(16).padStart(8, '0');
      const cnonce = randomHex(16);
      const ha1 = sha256(this.credentials.username + ':Overscan:' + this.credentials.api_key);
      const ha2 = sha256(method + ':' + path);
      const response = sha256(ha1 + ':' + digest.nonce + ':' + nc + ':' + cnonce + ':auth:' + ha2);
      return 'Digest username="' + this.credentials.username + '", realm="Overscan", nonce="' + digest.nonce
        + '", uri="' + path + '", algorithm=SHA-256, qop=auth, nc=' + nc + ', cnonce="' + cnonce + '", response="' + response + '"';
    }
    async fetch(method, path, body, signal) {
      if (!this.paired) throw new PhoneAuthError('Pair this phone using the code shown on your TV.', 'pairing');
      const send = () => {
        const headers = {};
        if (body !== undefined) headers['Content-Type'] = 'application/json';
        if (method !== 'GET' && this.digest) headers.Authorization = this.header(method, path);
        return fetch(path, { method, headers, body: body === undefined ? undefined : JSON.stringify(body),
          signal, credentials: 'omit', mode: 'same-origin', redirect: 'error', cache: 'no-store' });
      };
      let response = await send();
      if (response.status !== 401 || method === 'GET') return response;
      const next = challenge(response.headers.get('WWW-Authenticate'));
      if (this.digest && !next.stale) {
        this.clear();
        throw new PhoneAuthError(this.storageMessage || 'This phone is no longer authorized. Open Home automation on the TV and pair again.', 'pairing');
      }
      this.digest = next;
      response = await send();
      if (response.status === 401) {
        const rejected = challenge(response.headers.get('WWW-Authenticate'));
        this.digest = null;
        if (!rejected.stale) {
          this.clear();
          throw new PhoneAuthError(this.storageMessage || 'This phone is no longer authorized. Open Home automation on the TV and pair again.', 'pairing');
        }
        throw new PhoneAuthError('The TV sign-in challenge expired. Try that change again.', 'protocol');
      }
      return response;
    }
    async pair(code, name, signal) {
      try {
        localStorage.setItem(storageKey + '.check', '1');
        localStorage.removeItem(storageKey + '.check');
      } catch (error) {
        throw new PhoneAuthError('Allow this site to store data in your browser, then try pairing again.', 'storage');
      }
      const response = await fetch('/register', { method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ code, name }), signal, credentials: 'omit', mode: 'same-origin', redirect: 'error', cache: 'no-store' });
      const value = await response.json();
      if (!response.ok) throw new PhoneAuthError(typeof value.error === 'string' ? value.error
        : 'The TV could not pair this phone. Check the code and try again.', 'registration');
      if (!credentialsValid(value)) throw new PhoneAuthError('The TV returned an unreadable pairing. Choose another phone name and try again.', 'protocol');
      try { localStorage.setItem(storageKey, JSON.stringify({ username: value.username, api_key: value.api_key })); }
      catch (error) {
        throw new PhoneAuthError('The TV registered this name, but the browser could not save the pairing. Allow site storage, then pair using a different phone name.', 'storage');
      }
      this.credentials = value; this.digest = null; this.storageMessage = '';
    }
  }
  window.OverscanAuth = { Client, PhoneAuthError };
})();
