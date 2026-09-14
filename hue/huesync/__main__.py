"""Command line entry point.

    huesync pair            find the bridge, press the link button once, store keys
    huesync areas           list entertainment areas and how zones would map onto them
    huesync select <id>     choose the area to drive
    huesync run             the service: receive on 9001, stream at 25 Hz
    huesync status          what is configured and whether it is reachable

`run` is the only command a service manager needs, and it is non-interactive by
construction: everything it depends on was decided by `pair` and `select`.
"""

from __future__ import annotations

import argparse
import logging
import signal
import sys
import time
from typing import List, Optional

from . import bridge as bridge_mod
from . import mapping
from .config import Config, ConfigError, DEFAULT_PATH
from .service import SyncService, parse_channels

log = logging.getLogger("huesync")

PAIR_POLL_SECONDS = 1.0
PAIR_TIMEOUT_SECONDS = 60.0


def _setup_logging(verbose: bool) -> None:
    logging.basicConfig(
        level=logging.DEBUG if verbose else logging.INFO,
        format="%(asctime)s %(levelname)-7s %(name)s: %(message)s",
        datefmt="%H:%M:%S")


# ---------------------------------------------------------------------------
# Commands
# ---------------------------------------------------------------------------


def cmd_pair(args, cfg: Config) -> int:
    ip = args.ip
    bridge_id = None
    if ip:
        info = bridge_mod.unauthenticated_config(ip)
        bridge_id = str(info.get("bridgeid", "")).lower()
    else:
        print("Looking for a Hue bridge...")
        found = bridge_mod.discover()
        if not found:
            print("No bridge found. Pass --ip if it is on another subnet.",
                  file=sys.stderr)
            return 1
        if len(found) > 1:
            print("Several bridges found; pass --ip to choose:")
            for candidate_ip, candidate_id in found:
                print("  %-15s  %s" % (candidate_ip, candidate_id))
            return 1
        ip, bridge_id = found[0]
    print("Bridge %s at %s" % (bridge_id, ip))

    client = bridge_mod.Bridge(ip, bridge_id=bridge_id)
    fingerprint = client.verify_identity()

    print("\nPress the link button on the bridge now.")
    deadline = time.monotonic() + PAIR_TIMEOUT_SECONDS
    username = clientkey = None
    while time.monotonic() < deadline:
        try:
            username, clientkey = client.pair()
            break
        except bridge_mod.LinkButtonNotPressed:
            remaining = int(deadline - time.monotonic())
            print("  waiting... %ds left  " % remaining, end="\r", flush=True)
            time.sleep(PAIR_POLL_SECONDS)
    print()
    if not username:
        print("Timed out waiting for the link button.", file=sys.stderr)
        return 1

    cfg.bridge.update({"ip": ip, "id": bridge_id, "cert_sha256": fingerprint,
                       "username": username, "clientkey": clientkey})
    cfg.save()
    print("Paired. Credentials written to %s" % cfg.path)

    # Selecting the area here too means a first-time user reaches a runnable
    # state in one command whenever the choice is unambiguous.
    client.application_key = username
    areas = client.entertainment_configurations()
    if len(areas) == 1:
        cfg.area["id"] = areas[0]["id"]
        cfg.area["name"] = (areas[0].get("metadata") or {}).get("name")
        cfg.save()
        print("Selected the only entertainment area: %r" % cfg.area["name"])
        print("\nReady. Start the service with:  huesync run")
    elif areas:
        print("\n%d entertainment areas found. Choose one:" % len(areas))
        for area in areas:
            print("  %s  %s" % (area["id"],
                                (area.get("metadata") or {}).get("name", "")))
        print("\n  huesync select <id>")
    else:
        print("\nNo entertainment areas exist yet. Create one in the Hue app "
              "(Settings -> Entertainment areas), then run `huesync areas`.")
    return 0


def cmd_areas(args, cfg: Config) -> int:
    cfg.require_paired()
    client = _client(cfg)
    areas = client.entertainment_configurations()
    if not areas:
        print("No entertainment areas. Create one in the Hue app.")
        return 1
    selected = cfg.area.get("id")
    for area in areas:
        area_id = area["id"]
        name = (area.get("metadata") or {}).get("name", "")
        marker = "*" if area_id == selected else " "
        status = area.get("status", "?")
        print("%s %s  %-28s  status=%s" % (marker, area_id, name, status))
        if args.detail:
            try:
                channels = parse_channels(area)
            except bridge_mod.BridgeError as exc:
                print("    %s" % exc)
                continue
            fits = ([args.fit] if args.fit
                    else [str(cfg.output.get("fit", mapping.FIT_ABSOLUTE))])
            if args.compare_fit:
                fits = [mapping.FIT_ABSOLUTE, mapping.FIT_STRETCH]
            for fit in fits:
                zone_map = mapping.ZoneMap(
                    channels, args.h_zones, args.v_zones,
                    sigma=float(cfg.output["sigma"]),
                    blend_in_linear=bool(cfg.output["blend_in_linear"]),
                    fit=fit)
                for line in zone_map.describe().splitlines():
                    print("    " + line)
    return 0


def cmd_select(args, cfg: Config) -> int:
    cfg.require_paired()
    client = _client(cfg)
    areas = {a["id"]: a for a in client.entertainment_configurations()}
    if args.area_id not in areas:
        print("No entertainment area with id %s. Known ids:" % args.area_id,
              file=sys.stderr)
        for area_id, area in areas.items():
            print("  %s  %s" % (area_id,
                                (area.get("metadata") or {}).get("name", "")),
                  file=sys.stderr)
        return 1
    cfg.area["id"] = args.area_id
    cfg.area["name"] = (areas[args.area_id].get("metadata") or {}).get("name")
    cfg.save()
    print("Selected %r (%s)" % (cfg.area["name"], args.area_id))
    return 0


def cmd_status(args, cfg: Config) -> int:
    print("config          %s" % cfg.path)
    print("bridge          %s  id=%s" % (cfg.bridge.get("ip") or "-",
                                         cfg.bridge.get("id") or "-"))
    print("paired          %s" % ("yes" if cfg.is_paired else "no"))
    print("area            %s  %s" % (cfg.area.get("id") or "-",
                                      cfg.area.get("name") or ""))
    print("listening on    udp/%s:%s" % (cfg.input["bind"], cfg.input["port"]))
    print("send rate       %.0f Hz" % float(cfg.output["rate_hz"]))
    if not cfg.bridge.get("ip"):
        return 0
    try:
        info = bridge_mod.unauthenticated_config(
            cfg.bridge["ip"],
            port=int(cfg.bridge.get("https_port", bridge_mod.HTTPS_PORT)))
        print("reachable       yes (swversion %s, apiversion %s)"
              % (info.get("swversion"), info.get("apiversion")))
    except bridge_mod.BridgeError as exc:
        print("reachable       no (%s)" % exc)
        return 1
    return 0


def cmd_run(args, cfg: Config) -> int:
    cfg.require_paired()
    cfg.require_area()
    if args.rate:
        cfg.output["rate_hz"] = args.rate
    if args.brightness is not None:
        cfg.output["brightness"] = args.brightness

    on_frame = _console_preview if args.preview else None
    service = SyncService(cfg, dry_run=args.dry_run, on_frame=on_frame)

    def handle(signum, _frame):
        log.info("signal %d received; shutting down", signum)
        service.stop()

    signal.signal(signal.SIGINT, handle)
    signal.signal(signal.SIGTERM, handle)
    return service.run()


def _console_preview(colors) -> None:
    """A one-line colour bar, for checking the mapping without looking at a wall."""
    cells = []
    for r, g, b in colors:
        cells.append("\x1b[48;2;%d;%d;%dm  \x1b[0m"
                     % (int(r * 255), int(g * 255), int(b * 255)))
    sys.stdout.write("\r" + "".join(cells))
    sys.stdout.flush()


def _client(cfg: Config) -> bridge_mod.Bridge:
    ip = cfg.bridge.get("ip")
    if not ip:
        raise ConfigError("no bridge address in %s; run `huesync pair`" % cfg.path)
    client = bridge_mod.Bridge(ip,
                               application_key=cfg.bridge.get("username"),
                               bridge_id=cfg.bridge.get("id"),
                               cert_fingerprint=cfg.bridge.get("cert_sha256"),
                               port=int(cfg.bridge.get("https_port",
                                                       bridge_mod.HTTPS_PORT)))
    client.verify_identity()
    return client


# ---------------------------------------------------------------------------


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        prog="huesync",
        description="Drive a Hue entertainment area from the TV's edge frames.")
    parser.add_argument("--config", default=DEFAULT_PATH,
                        help="configuration file (default: %(default)s)")
    parser.add_argument("-v", "--verbose", action="store_true")
    sub = parser.add_subparsers(dest="command", required=True)

    p = sub.add_parser("pair", help="pair with the bridge (press the link button)")
    p.add_argument("--ip", help="bridge address, if discovery cannot find it")
    p.set_defaults(func=cmd_pair)

    p = sub.add_parser("areas", help="list entertainment areas")
    p.add_argument("--detail", action="store_true",
                   help="show which screen zones each light would follow")
    p.add_argument("--h-zones", type=int, default=16)
    p.add_argument("--v-zones", type=int, default=9)
    p.add_argument("--fit", choices=[mapping.FIT_ABSOLUTE, mapping.FIT_STRETCH],
                   help="override the configured mapping fit for this listing")
    p.add_argument("--compare-fit", action="store_true",
                   help="show the map under both fits, to choose between them")
    p.set_defaults(func=cmd_areas)

    p = sub.add_parser("select", help="choose the entertainment area to drive")
    p.add_argument("area_id")
    p.set_defaults(func=cmd_select)

    p = sub.add_parser("run", help="run the service")
    p.add_argument("--rate", type=float,
                   help="send rate in Hz (default 25; the bridge discards faster)")
    p.add_argument("--brightness", type=float, help="master brightness, 0..1")
    p.add_argument("--dry-run", action="store_true",
                   help="do everything except start the stream and send")
    p.add_argument("--preview", action="store_true",
                   help="print a live colour bar of what each channel receives")
    p.set_defaults(func=cmd_run)

    p = sub.add_parser("status", help="show configuration and reachability")
    p.set_defaults(func=cmd_status)
    return parser


def main(argv: Optional[List[str]] = None) -> int:
    args = build_parser().parse_args(argv)
    _setup_logging(args.verbose)
    try:
        cfg = Config.load(args.config)
        return args.func(args, cfg)
    except (ConfigError, bridge_mod.BridgeError) as exc:
        print("error: %s" % exc, file=sys.stderr)
        return 1
    except KeyboardInterrupt:
        return 130


if __name__ == "__main__":
    sys.exit(main())
