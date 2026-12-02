"""Shared paths and project settings for the wotr-modding tools. Standard library only.

Game locations differ per platform. Every path can be overridden with an environment variable, or in
the project's `local.json` (gitignored): {"install": "...", "data": "...", "managed": "..."}.

  WRATH_INSTALL  the Steam/GOG install folder ("Pathfinder Second Adventure")
  WRATH_DATA     the game's persistentDataPath (saves, Modifications/, GameLog.txt, Portraits/)
  WRATH_MANAGED  the folder holding Assembly-CSharp.dll

Tested on macOS (Steam). The Windows and Linux (Proton) defaults follow the usual Unity/Steam layouts and
are NOT yet tested: check them on first use and fix them here if they differ. Under Proton the dev bridge
writes its token inside the Wine prefix: set WOTR_BRIDGE_DIR for bridge.py.
"""
import json
import os
import platform
import sys

STEAM_APPID = 1184370
SYSTEM = platform.system()   # "Darwin", "Windows", "Linux"


def project_root(start=None):
    """The mod project root: the nearest folder (upwards) holding mod.json."""
    d = os.path.abspath(start or os.getcwd())
    while True:
        if os.path.exists(os.path.join(d, "mod.json")):
            return d
        parent = os.path.dirname(d)
        if parent == d:
            sys.exit("no mod.json found here or above (run new_mod.py first, or cd into the project)")
        d = parent


def project(root=None):
    """mod.json: {name, prefix, guid_salt, display_name, version}."""
    root = root or project_root()
    with open(os.path.join(root, "mod.json"), encoding="utf-8") as f:
        cfg = json.load(f)
    cfg["root"] = root
    return cfg


def _local(root):
    p = os.path.join(root, "local.json") if root else None
    if p and os.path.exists(p):
        with open(p, encoding="utf-8") as f:
            return json.load(f)
    return {}


def _first_existing(paths):
    for p in paths:
        if p and os.path.isdir(p):
            return p
    return paths[0] if paths else None


def game_paths(root=None):
    """{"install", "app", "managed", "data", "blueprints_zip", "startup_json", "process"} for this machine."""
    local = _local(root)
    home = os.path.expanduser("~")
    if SYSTEM == "Darwin":
        install = os.environ.get("WRATH_INSTALL") or local.get("install") or _first_existing([
            os.path.join(home, "Library/Application Support/Steam/steamapps/common/Pathfinder Second Adventure")])
        app = os.path.join(install, "Wrath.app")
        managed = os.path.join(app, "Contents/Resources/Data/Managed")
        data = os.path.join(home, "Library/Application Support/Owlcat Games/Pathfinder Wrath Of The Righteous")
        process = "Pathfinder Wrath Of The Righteous"
    elif SYSTEM == "Windows":   # untested defaults
        pf = os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)")
        install = os.environ.get("WRATH_INSTALL") or local.get("install") or _first_existing([
            os.path.join(pf, r"Steam\steamapps\common\Pathfinder Second Adventure"),
            r"C:\GOG Games\Pathfinder Wrath of the Righteous"])
        app = install
        managed = os.path.join(install, r"Wrath_Data\Managed")
        data = os.path.join(home, r"AppData\LocalLow\Owlcat Games\Pathfinder Wrath Of The Righteous")
        process = "Wrath.exe"
    else:                       # Linux: the Windows build under Steam Proton; untested defaults
        steam = _first_existing([os.path.join(home, ".local/share/Steam"), os.path.join(home, ".steam/steam")])
        install = os.environ.get("WRATH_INSTALL") or local.get("install") or os.path.join(
            steam, "steamapps/common/Pathfinder Second Adventure")
        app = install
        managed = os.path.join(install, "Wrath_Data/Managed")
        data = os.path.join(steam, f"steamapps/compatdata/{STEAM_APPID}/pfx/drive_c/users/steamuser/AppData/LocalLow/"
                                   "Owlcat Games/Pathfinder Wrath Of The Righteous")
        process = "Wrath.exe"
    managed = os.environ.get("WRATH_MANAGED") or local.get("managed") or managed
    data = os.environ.get("WRATH_DATA") or local.get("data") or data
    # blueprints.zip and startup.json sit together (inside Wrath.app on macOS; the install root elsewhere).
    bz = os.path.join(app, "blueprints.zip")
    return {
        "install": install, "app": app, "managed": managed, "data": data,
        "blueprints_zip": bz, "startup_json": os.path.join(os.path.dirname(bz), "startup.json"),
        "saves": os.path.join(data, "Saved Games"), "mods": os.path.join(data, "Modifications"),
        "process": local.get("process", process),
        "steam": "steamapps" in (install or ""),
    }


def check_game(paths):
    """Problems with the detected install, as a list of strings (empty = fine)."""
    problems = []
    if not os.path.isdir(paths["install"] or ""):
        problems.append(f"game install not found at {paths['install']} (set WRATH_INSTALL or local.json 'install')")
    if not os.path.exists(os.path.join(paths["managed"], "Assembly-CSharp.dll")):
        problems.append(f"Assembly-CSharp.dll not found in {paths['managed']} (set WRATH_MANAGED)")
    if not os.path.exists(paths["blueprints_zip"]):
        problems.append(f"blueprints.zip not found at {paths['blueprints_zip']}")
    if not os.path.isdir(paths["data"]):
        problems.append(f"game data folder not found at {paths['data']} (start the game once, or set WRATH_DATA)")
    return problems


if __name__ == "__main__":
    root = None
    try:
        root = project_root()
    except SystemExit:
        pass
    p = game_paths(root)
    print(json.dumps(p, indent=2))
    for problem in check_game(p):
        print("PROBLEM:", problem)
