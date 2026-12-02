#!/usr/bin/env python3
"""Client for the WotrBridge dev mod (localhost-only, token-protected test bridge). Standard library only.

The bridge writes its token and config to ~/.wotr-bridge/ the first time the game runs with it.
API contract: references/testing.md.

  bridge health
  bridge state [--log N]
  bridge console "<command>"
  bridge commands                      (list registered console commands)
  bridge saves [--json] | load <file.zks|name> | save wotr_test_<name>
  bridge bp-index [--rebuild|--status]  (build the blueprint name index, ~minutes)
  bridge bp <name terms> [--type BlueprintUnit] [--limit N]
  bridge units [--all] [--json]                 (units in area; default only those with dialogs)
  bridge answer <index> | --id <guid>
  bridge start-dialog <dialog-guid> [unit-uid]
  bridge events [since]
  bridge screenshot <out.png> [--scale 0.5]
  bridge camera [--unit <name or uid>] [--zoom 0..1] [--rot degrees]
  bridge wait-for '<python expr over s>' [timeout-sec]
      e.g. bridge wait-for 's["mode"] == "main_menu"' 180
           bridge wait-for 'not s["loading"] and s["mode"] != "main_menu"'

Exit codes: 0 ok, 1 HTTP/bridge error, 2 usage, 3 bridge unreachable, 4 wait-for timed out.
"""
import json
import os
import sys
import time
import urllib.error
import urllib.request

def _bridge_dir():
    """Where the bridge keeps its token: WOTR_BRIDGE_DIR, else ~/.wotr-bridge (also tried: ~/Documents/.wotr-bridge,
    where older builds wrote it on Windows). Under Proton/Wine it's inside the prefix: set WOTR_BRIDGE_DIR."""
    env = os.environ.get("WOTR_BRIDGE_DIR")
    cands = [env] if env else [os.path.expanduser("~/.wotr-bridge"), os.path.expanduser("~/Documents/.wotr-bridge")]
    for c in cands:
        if os.path.exists(os.path.join(c, "token")):
            return c
    return cands[0]


DIR = _bridge_dir()


def config():
    port = 27183
    try:
        with open(os.path.join(DIR, "config.json"), encoding="utf-8") as f:
            cfg = {k.lower(): v for k, v in json.load(f).items()}  # the C# side is case-insensitive
            port = int(cfg.get("port", port))
    except (OSError, ValueError, AttributeError):
        pass
    try:
        with open(os.path.join(DIR, "token"), encoding="utf-8") as f:
            token = f.read().strip()
    except OSError:
        sys.exit(f"no bridge token in {DIR} (has the game run once with WotrBridge installed? set WOTR_BRIDGE_DIR if it's elsewhere)")
    return port, token


def call(method, path, body=None, raw=False, timeout=30, allow_409=False):
    port, token = config()
    data = json.dumps(body).encode() if body is not None else None
    req = urllib.request.Request(f"http://127.0.0.1:{port}{path}", data=data, method=method)
    req.add_header("Authorization", "Bearer " + token)
    if data is not None:
        req.add_header("Content-Type", "application/json")
    try:
        with urllib.request.urlopen(req, timeout=timeout) as r:
            payload = r.read()
            return payload if raw else json.loads(payload)
    except urllib.error.HTTPError as e:
        if allow_409 and e.code == 409:
            return None
        try:
            msg = json.loads(e.read()).get("error")
        except ValueError:
            msg = e.reason
        print(f"bridge: HTTP {e.code}: {msg}", file=sys.stderr)
        sys.exit(1)
    except (urllib.error.URLError, ConnectionError, TimeoutError) as e:
        print(f"bridge: unreachable on 127.0.0.1:{port} ({e})", file=sys.stderr)
        sys.exit(3)


def show(obj):
    print(json.dumps(obj, indent=2, ensure_ascii=False))


def wait_for(expr, timeout):
    deadline = time.time() + timeout
    last_err = None
    while time.time() < deadline:
        try:
            port, token = config()
            req = urllib.request.Request(f"http://127.0.0.1:{port}/state?log=0")
            req.add_header("Authorization", "Bearer " + token)
            with urllib.request.urlopen(req, timeout=10) as r:
                s = json.loads(r.read())
            if eval(expr, {}, {"s": s}):  # expr comes from our own test scripts
                show({"mode": s.get("mode"), "loading": s.get("loading"), "area": s.get("area")})
                return
            last_err = f"mode={s.get('mode')} loading={s.get('loading')}"
        except (urllib.error.URLError, ConnectionError, TimeoutError, ValueError) as e:
            last_err = str(e)  # game still starting / loading
        time.sleep(1)
    print(f"bridge: wait-for timed out after {timeout}s ({last_err})", file=sys.stderr)
    sys.exit(4)


def main(argv):
    if not argv:
        print(__doc__)
        sys.exit(2)
    cmd, args = argv[0], argv[1:]

    def opt(name, default=None):
        if name in args:
            i = args.index(name)
            v = args[i + 1]
            del args[i:i + 2]
            return v
        return default

    if cmd == "health":
        show(call("GET", "/health", timeout=5))
    elif cmd == "state":
        show(call("GET", f"/state?log={opt('--log', '20')}"))
    elif cmd == "bp-index":
        show(call("POST", "/blueprints/index" + ("?rebuild=1" if "--rebuild" in args else "")) if "--status" not in args else call("GET", "/blueprints/index"))
    elif cmd == "bp":
        t = opt("--type"); lim = opt("--limit", "50")
        from urllib.parse import quote
        r = call("GET", f"/blueprints?q={quote(' '.join(args))}&limit={lim}" + (f"&type={quote(t)}" if t else ""))
        for b in r["results"]:
            print(f'{b["guid"]}  {b["type"][:28]:28} {b["name"]}')
    elif cmd == "camera":
        body = {}
        u, z, r = opt("--unit"), opt("--zoom"), opt("--rot")
        if u is not None: body["unit"] = u
        if z is not None: body["zoom"] = float(z)
        if r is not None: body["rotation"] = float(r)
        show(call("POST", "/camera", body))
    elif cmd == "units":
        units = call("GET", "/units" + ("?all=1" if "--all" in args else ""))["units"]
        if "--json" in args:
            show(units); return
        for u in units:
            ds = ", ".join(f'{d["name"]} {d["id"]}' for d in u["dialogs"]) or "-"
            print(f'{u["name"][:24]:24} {u["id"][:36]:36} {u["blueprintName"][:30]:30} {ds}')
    elif cmd == "saves":
        saves = call("GET", "/saves")["saves"]
        if "--json" in args:
            show(saves); return
        for sv in saves:
            print(f'{sv["file"]:70} {sv["type"]:9} {sv["area"]}')
    elif cmd == "load" and args:
        body = {"file": args[0]} if args[0].endswith(".zks") else {"name": " ".join(args)}
        deadline = time.time() + 180
        while True:   # 409 = the main menu is still booting; retry rather than start a broken load
            r = call("POST", "/load", body, allow_409=time.time() < deadline)
            if r is not None:
                show(r); break
            time.sleep(2)
    elif cmd == "save" and args:
        show(call("POST", "/save", {"name": args[0]}))
    elif cmd == "commands":
        print("\n".join(call("GET", "/console/commands")["commands"]))
    elif cmd == "console" and args:
        r = call("POST", "/console", {"command": " ".join(args)})
        print("\n".join(r.get("output") or []) or "(no output)")
    elif cmd == "answer":
        gid = opt("--id")
        show(call("POST", "/dialog/answer", {"id": gid} if gid else {"index": int(args[0])}))
    elif cmd == "start-dialog" and args:
        body = {"dialog": args[0]}
        if len(args) > 1:
            body["unit"] = args[1]
        show(call("POST", "/dialog/start", body))
    elif cmd == "events":
        show(call("GET", f"/events?since={args[0] if args else 0}"))
    elif cmd == "screenshot" and args:
        scale = opt("--scale", "1")
        png = call("GET", f"/screenshot?scale={scale}", raw=True)
        with open(args[0], "wb") as f:
            f.write(png)
        print(args[0])
    elif cmd == "wait-for" and args:
        wait_for(args[0], float(args[1]) if len(args) > 1 else 120)
    else:
        print(__doc__)
        sys.exit(2)


if __name__ == "__main__":
    main(sys.argv[1:])
