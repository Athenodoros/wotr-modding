"""Start, restart or quit the game (through Steam when it's a Steam install). Blueprints load only at startup, so content changes need a restart.

  python3 tools/launch.py              start (no-op if running)
  python3 tools/launch.py --restart    quit first, then start
  python3 tools/launch.py --quit

Known startup stalls (seen on macOS; check for them before debugging your mod): the game can hang on its
splash video, or exit with "Display is invalid", when its window isn't in front, the screen is locked or
asleep, or the display configuration changed since the last run. Bring it to the front or restart it.
"""
import os
import subprocess
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import wotr_env  # noqa: E402


def running(proc):
    if wotr_env.SYSTEM == "Windows":
        out = subprocess.run(["tasklist", "/FI", f"IMAGENAME eq {proc}"], capture_output=True, text=True).stdout
        return proc.lower() in out.lower()
    return subprocess.run(["pgrep", "-x", proc], capture_output=True).returncode == 0


def quit_game(proc):
    if not running(proc):
        return
    if wotr_env.SYSTEM == "Darwin":
        subprocess.run(["osascript", "-e", f'tell application "{proc}" to quit'], capture_output=True)
    elif wotr_env.SYSTEM == "Windows":
        subprocess.run(["taskkill", "/IM", proc], capture_output=True)
    else:
        subprocess.run(["pkill", "-TERM", "-x", proc], capture_output=True)
    for _ in range(30):
        if not running(proc):
            return
        time.sleep(1)
    print("launch: game didn't quit in 30s; killing it", file=sys.stderr)
    if wotr_env.SYSTEM == "Windows":
        subprocess.run(["taskkill", "/F", "/IM", proc], capture_output=True)
    else:
        subprocess.run(["pkill", "-KILL", "-x", proc], capture_output=True)
    time.sleep(2)


def start(paths):
    if not paths["steam"]:   # GOG or another store: start the game itself
        if wotr_env.SYSTEM == "Darwin":
            subprocess.run(["open", paths["app"]], check=True)
        else:
            exe = os.path.join(paths["install"], "Wrath.exe" if wotr_env.SYSTEM == "Windows" else "Wrath")
            subprocess.Popen([exe], cwd=paths["install"])
        return
    url = f"steam://run/{wotr_env.STEAM_APPID}"
    if wotr_env.SYSTEM == "Darwin":
        subprocess.run(["open", url], check=True)
    elif wotr_env.SYSTEM == "Windows":
        os.startfile(url)  # noqa: (Windows only)
    else:
        subprocess.run(["xdg-open", url], check=True)


def main(argv):
    try:
        root = wotr_env.project_root()
    except SystemExit:
        root = None
    paths = wotr_env.game_paths(root)
    proc = paths["process"]
    if "--quit" in argv:
        quit_game(proc)
        return 0
    if "--restart" in argv:
        quit_game(proc)
    if running(proc):
        print("already running")
        return 0
    start(paths)
    for _ in range(90):
        if running(proc):
            print(f"started ({proc})")
            return 0
        time.sleep(1)
    print(f"launch: {proc} didn't appear within 90s (check Steam, or set \"process\" in local.json)", file=sys.stderr)
    return 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
