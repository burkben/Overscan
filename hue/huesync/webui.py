"""A small control surface: HTTP API plus one page.

There was no way to turn this off without an SSH session, which is a poor answer
when the actual situation is someone wanting to watch television without the
room reacting to it.  This serves a page you can open from a phone, and an API
underneath it.

The API is the substrate, not an afterthought behind the page.  Two reasons that
ordering matters: a control plane shaped like a web page cannot be driven by
anything else, and the long-term intent is for this service to move onto the TV,
where an HTTP endpoint travels with the code and a browser UI does not.

Home Assistant is deliberately not integrated here.  `POST /api/power` is a
fifteen-line `rest_command` away if that is ever wanted, and skipping it keeps
the off switch working while Home Assistant is restarting -- which is precisely
when someone is most likely to be fiddling with the house.

Deliberately unauthenticated, and bound where you put it.  It controls the
lights in one room on a home LAN.  It never returns the bridge username or
clientkey: those are the PSK, and anyone holding them can drive the lights
directly.
"""

from __future__ import annotations

import json
import logging
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from typing import Any, Callable, Dict, Optional

log = logging.getLogger(__name__)

DEFAULT_PORT = 9080


class ControlServer:
    """Serves the control page and API for one running SyncService."""

    def __init__(self, service, port: int = DEFAULT_PORT, bind: str = "0.0.0.0"):
        self.service = service
        self.port = port
        self.bind = bind
        self._httpd: Optional[ThreadingHTTPServer] = None
        self._thread: Optional[threading.Thread] = None

    # -- lifecycle -----------------------------------------------------------

    def start(self) -> bool:
        try:
            httpd = ThreadingHTTPServer((self.bind, self.port),
                                        _make_handler(self.service))
        except OSError as exc:
            # A busy port must not take the light service down with it.
            log.warning("control page not available: %s:%d is in use (%s)",
                        self.bind, self.port, exc)
            return False
        httpd.daemon_threads = True
        self._httpd = httpd
        self._thread = threading.Thread(target=httpd.serve_forever,
                                        kwargs={"poll_interval": 0.2},
                                        name="control-server", daemon=True)
        self._thread.start()
        log.info("control page on http://%s:%d/",
                 "<host>" if self.bind == "0.0.0.0" else self.bind, self.port)
        return True

    def stop(self) -> None:
        if self._httpd is not None:
            self._httpd.shutdown()
            self._httpd.server_close()
            self._httpd = None
        if self._thread is not None:
            self._thread.join(timeout=2.0)
            self._thread = None


# ---------------------------------------------------------------------------
# State reporting
# ---------------------------------------------------------------------------


def snapshot(service) -> Dict[str, Any]:
    """Everything the page needs, and nothing that would let a reader drive the
    bridge themselves."""
    cfg = service.config
    stats = service.stats
    receiver = service.receiver
    frame = receiver.slot.get()

    elapsed = None
    if stats.ended is not None:
        elapsed = stats.ended - stats.started
    else:
        import time as _t
        elapsed = max(1e-6, _t.monotonic() - stats.started)

    carried = stats.fresh + stats.repeats
    return {
        "enabled": service.enabled,
        "holding": service.holding,
        "paused_reason": service.paused_reason,
        "streaming": bool(carried) and service.enabled,
        "tv": {
            "sending": frame is not None and frame.age() < 3.0,
            "source": frame.source if frame is not None else None,
            "last_frame_age_s": round(frame.age(), 2) if frame is not None else None,
            "frames_received": receiver.frames_received,
            "frames_rejected": receiver.frames_rejected,
            "zones_repaired": receiver.zones_repaired,
            "geometry": ("%dx%d" % (frame.h_count, frame.v_count)
                         if frame is not None else None),
        },
        "output": {
            "send_hz": round(stats.ticks / elapsed, 1) if elapsed else 0.0,
            "receive_fps": round(receiver.frames_received / elapsed, 1) if elapsed else 0.0,
            "fresh": stats.fresh,
            "repeated": stats.repeats,
            "late": stats.late_ticks,
            "age_mean_ms": round(stats.age_total / carried * 1000, 1) if carried else 0.0,
            "age_max_ms": round(stats.age_max * 1000, 1),
        },
        "settings": {
            "brightness": float(cfg.output["brightness"]),
            "fit": str(cfg.output.get("fit", "absolute")),
            "rate_hz": float(cfg.output["rate_hz"]),
        },
        "area": {"id": cfg.area.get("id"), "name": cfg.area.get("name")},
        # Address only. The username and clientkey are the pre-shared key and
        # are never served.
        "bridge": {"ip": cfg.bridge.get("ip"), "id": cfg.bridge.get("id")},
    }


def mapping_report(service) -> str:
    zone_map = getattr(service, "_zone_map", None)
    if zone_map is None:
        return ("No mapping yet -- it is built from the first frame the TV "
                "sends, because the zone counts come from the frame itself.")
    return zone_map.describe()


# ---------------------------------------------------------------------------
# Handler
# ---------------------------------------------------------------------------


def _make_handler(service):
    class Handler(BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"
        server_version = "huesync"

        def log_message(self, fmt, *args):
            log.debug("control %s - %s", self.address_string(), fmt % args)

        # -- helpers ---------------------------------------------------------

        def _send(self, code: int, body: bytes, ctype: str) -> None:
            self.send_response(code)
            self.send_header("Content-Type", ctype)
            self.send_header("Content-Length", str(len(body)))
            self.send_header("Cache-Control", "no-store")
            self.end_headers()
            self.wfile.write(body)

        def _json(self, payload: Any, code: int = 200) -> None:
            self._send(code, json.dumps(payload, indent=2).encode("utf-8"),
                       "application/json; charset=utf-8")

        def _body(self) -> Dict[str, Any]:
            length = int(self.headers.get("Content-Length") or 0)
            if not length:
                return {}
            try:
                return json.loads(self.rfile.read(length).decode("utf-8"))
            except ValueError:
                return {}

        # -- routes ----------------------------------------------------------

        def do_GET(self):
            path = self.path.split("?", 1)[0].rstrip("/") or "/"
            if path == "/":
                return self._send(200, PAGE.encode("utf-8"),
                                  "text/html; charset=utf-8")
            if path == "/api/status":
                return self._json(snapshot(service))
            if path == "/api/mapping":
                return self._json({"report": mapping_report(service)})
            if path == "/healthz":
                return self._send(200, b"ok", "text/plain")
            return self._json({"error": "not found"}, 404)

        def do_POST(self):
            path = self.path.split("?", 1)[0].rstrip("/") or "/"
            body = self._body()

            if path == "/api/power":
                want = body.get("enabled")
                if not isinstance(want, bool):
                    return self._json(
                        {"error": "expected {\"enabled\": true|false}"}, 400)
                if want:
                    service.resume()
                else:
                    service.pause("turned off from the control page")
                log.info("control page turned the lights %s",
                         "on" if want else "off")
                return self._json(snapshot(service))

            if path == "/api/hold":
                # Used by the television's own control screen while it is in
                # front of the picture. `seconds` is a lease rather than a
                # switch: the caller renews it while its screen is open, so a
                # television that is switched off mid-hold thaws by itself.
                seconds = body.get("seconds", 60.0)
                try:
                    seconds = float(seconds)
                except (TypeError, ValueError):
                    return self._json({"error": "seconds must be a number"}, 400)
                if seconds > 0:
                    service.hold(min(seconds, 600.0))
                else:
                    service.release_hold()
                return self._json(snapshot(service))

            if path == "/api/settings":
                return self._json(self._apply_settings(body))

            return self._json({"error": "not found"}, 404)

        def _apply_settings(self, body: Dict[str, Any]) -> Dict[str, Any]:
            out = service.config.output
            changed = []
            if "brightness" in body:
                try:
                    v = max(0.0, min(1.0, float(body["brightness"])))
                except (TypeError, ValueError):
                    return {"error": "brightness must be a number 0..1"}
                out["brightness"] = v
                changed.append("brightness")
            if "fit" in body:
                if body["fit"] not in ("absolute", "stretch"):
                    return {"error": "fit must be 'absolute' or 'stretch'"}
                out["fit"] = body["fit"]
                # The weight matrix is precomputed, so it has to be rebuilt --
                # dropping it makes the next frame do that.
                service._zone_map = None
                changed.append("fit")
            if changed:
                try:
                    service.config.save()
                except OSError as exc:
                    log.warning("settings applied but not persisted: %s", exc)
            return {"changed": changed, **snapshot(service)}

    return Handler


# ---------------------------------------------------------------------------
# The page. One file, no build step, no CDN -- it has to work on a phone on a
# LAN with no internet, which rules out anything fetched at load time.
# ---------------------------------------------------------------------------

PAGE = """<!doctype html>
<html lang="en"><head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>TizenHueSync</title>
<style>
:root{color-scheme:dark;--bg:#12131a;--card:#1c1e29;--line:#2c2f3d;--fg:#e8e9f0;
--dim:#9aa0b5;--on:#3ddc84;--off:#5a5f75;--warn:#ffb454}
*{box-sizing:border-box}
body{margin:0;background:var(--bg);color:var(--fg);
font:15px/1.5 -apple-system,BlinkMacSystemFont,"Segoe UI",Roboto,sans-serif}
.wrap{max-width:560px;margin:0 auto;padding:20px 16px 48px}
h1{font-size:19px;margin:0 0 2px}
.sub{color:var(--dim);font-size:13px;margin-bottom:20px}
.card{background:var(--card);border:1px solid var(--line);border-radius:12px;
padding:16px;margin-bottom:14px}
.power{display:flex;align-items:center;justify-content:space-between;gap:16px}
button.toggle{border:0;border-radius:999px;width:92px;height:50px;cursor:pointer;
background:var(--off);position:relative;transition:background .18s;flex:none}
button.toggle[aria-pressed="true"]{background:var(--on)}
button.toggle::after{content:"";position:absolute;top:5px;left:5px;width:40px;
height:40px;border-radius:50%;background:#fff;transition:transform .18s}
button.toggle[aria-pressed="true"]::after{transform:translateX(42px)}
.state{font-size:17px;font-weight:600}
.reason{color:var(--dim);font-size:13px}
.grid{display:grid;grid-template-columns:1fr 1fr;gap:10px 16px}
.k{color:var(--dim);font-size:12px;text-transform:uppercase;letter-spacing:.4px}
.v{font-variant-numeric:tabular-nums;font-size:15px}
.dot{display:inline-block;width:8px;height:8px;border-radius:50%;
background:var(--off);margin-right:7px;vertical-align:1px}
.dot.live{background:var(--on)}
.dot.warn{background:var(--warn)}
label.row{display:flex;align-items:center;justify-content:space-between;gap:14px;
margin-bottom:12px}
input[type=range]{flex:1;accent-color:var(--on)}
select{background:var(--bg);color:var(--fg);border:1px solid var(--line);
border-radius:8px;padding:7px 10px;font-size:14px}
pre{white-space:pre-wrap;word-break:break-word;font-size:12px;color:var(--dim);
margin:0;font-family:ui-monospace,SFMono-Regular,Menlo,monospace}
.muted{color:var(--dim);font-size:12px;margin-top:10px}
.err{color:var(--warn);font-size:13px;min-height:18px}
</style></head><body><div class="wrap">

<h1>TizenHueSync</h1>
<div class="sub" id="area">&nbsp;</div>

<div class="card power">
  <div>
    <div class="state" id="stateText">...</div>
    <div class="reason" id="reason">&nbsp;</div>
  </div>
  <button class="toggle" id="toggle" aria-pressed="false" aria-label="Lights"></button>
</div>

<div class="card">
  <div class="grid">
    <div><div class="k">TV</div><div class="v" id="tv">&mdash;</div></div>
    <div><div class="k">Sending</div><div class="v" id="sendHz">&mdash;</div></div>
    <div><div class="k">Frame age</div><div class="v" id="age">&mdash;</div></div>
    <div><div class="k">Repaired zones</div><div class="v" id="repaired">&mdash;</div></div>
  </div>
  <div class="muted" id="bridge">&nbsp;</div>
</div>

<div class="card">
  <label class="row"><span>Brightness</span>
    <input type="range" id="bright" min="0" max="100" step="1">
    <span class="v" id="brightVal" style="width:3.5em;text-align:right">&mdash;</span>
  </label>
  <label class="row"><span>Light layout fit</span>
    <select id="fit">
      <option value="absolute">absolute &mdash; trust the Hue app positions</option>
      <option value="stretch">stretch &mdash; spread lights across the screen</option>
    </select>
  </label>
  <div class="err" id="err"></div>
</div>

<div class="card">
  <div class="k" style="margin-bottom:8px">Zone mapping</div>
  <pre id="mapping">loading...</pre>
</div>

</div><script>
const $ = id => document.getElementById(id);
let busy = false;

function fmt(n, unit){ return (n===null||n===undefined) ? "\\u2014" : n+unit; }

function render(s){
  $("toggle").setAttribute("aria-pressed", s.enabled ? "true" : "false");
  $("stateText").textContent = s.enabled
    ? (s.holding ? "Held" : (s.tv.sending ? "Tracking the TV" : "On, waiting for the TV"))
    : "Off";
  // A hold looks exactly like a fault from here -- the lights stop moving while
  // the page still says they are tracking -- so it has to be named.
  $("reason").textContent = s.enabled
    ? (s.holding ? "frozen while the TV's on-screen control is open"
                 : (s.tv.sending ? "" : "the TV is not sending edge frames"))
    : (s.paused_reason || "lights released");
  $("area").textContent = s.area.name
    ? s.area.name + " \\u00b7 " + (s.bridge.ip || "")
    : "no entertainment area selected";
  const live = s.tv.sending;
  $("tv").innerHTML = '<span class="dot ' + (live?"live":"warn") + '"></span>'
    + (live ? (s.output.receive_fps + " fps") : "silent");
  $("sendHz").textContent = s.enabled ? fmt(s.output.send_hz, " Hz") : "\\u2014";
  $("age").textContent = fmt(s.output.age_mean_ms, " ms");
  $("repaired").textContent = s.tv.zones_repaired;
  $("bridge").textContent = s.tv.geometry
    ? ("zones " + s.tv.geometry + " \\u00b7 " + s.output.fresh + " frames sent")
    : "";
  if (!busy){
    $("bright").value = Math.round(s.settings.brightness*100);
    $("brightVal").textContent = Math.round(s.settings.brightness*100) + "%";
    $("fit").value = s.settings.fit;
  }
}

async function poll(){
  try{
    const s = await (await fetch("/api/status")).json();
    render(s); $("err").textContent = "";
  }catch(e){ $("err").textContent = "lost contact with the service"; }
}

async function post(path, body){
  busy = true;
  try{
    const r = await fetch(path, {method:"POST",
      headers:{"Content-Type":"application/json"}, body:JSON.stringify(body)});
    const s = await r.json();
    if (s.error){ $("err").textContent = s.error; } else { $("err").textContent=""; render(s); }
  }catch(e){ $("err").textContent = "request failed"; }
  finally{ busy = false; }
}

$("toggle").onclick = () => {
  const now = $("toggle").getAttribute("aria-pressed") === "true";
  post("/api/power", {enabled: !now});
};
$("bright").oninput = e => { busy = true;
  $("brightVal").textContent = e.target.value + "%"; };
$("bright").onchange = e => post("/api/settings", {brightness: e.target.value/100});
$("fit").onchange = e => { post("/api/settings", {fit: e.target.value})
  .then(loadMapping); };

async function loadMapping(){
  try{
    const m = await (await fetch("/api/mapping")).json();
    $("mapping").textContent = m.report;
  }catch(e){}
}

poll(); loadMapping();
setInterval(poll, 1000);
setInterval(loadMapping, 15000);
</script></body></html>
"""
