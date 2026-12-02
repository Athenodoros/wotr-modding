"""Build and install the mod (and, for development, the WotrBridge test bridge) into the game.

  python3 tools/deploy.py                 compile content + build + install the mod and the dev bridge
  python3 tools/deploy.py --no-bridge     just the mod (what a player gets, but still with content/test)
  python3 tools/deploy.py --release       release layout: no content/test, no bridge, cheats left alone;
                                          also writes build/release-package/<Name>/ for packaging
  python3 tools/deploy.py --no-build      reinstall the last build
  python3 tools/deploy.py --remove-dev    uninstall the dev bridge and restore startup.json: do this before
                                          the user plays normally (the bridge blocks their saves)

Installs to <data>/Modifications/<Name>/ with the layout Owlcat's loader expects:
  OwlcatModificationManifest.json, OwlcatModificationSettings.json,
  Assemblies/<Name>.dll (only DLLs: every file here is loaded as an assembly, so never a .pdb),
  Blueprints/, Localization/, Bundles/ (must all exist, even empty), ids.json, Portraits/, Loading/
and enables it in <data>/OwlcatModificationManagerSettings.json (backed up first).

Dev only: installing the bridge also sets "EnableCheats": true in the game's startup.json so console
commands register (the original is backed up once, and --remove-dev restores it). A Steam "verify files"
undoes it too; re-run deploy. Content is compiled first: if it
fails, nothing installed is touched. Restart the game afterwards (blueprints load only at startup).
"""
import argparse
import datetime
import json
import os
import shutil
import subprocess
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import wotr_env  # noqa: E402

BRIDGE = "WotrBridge"


def run(cmd, **kw):
    print("+", " ".join(cmd))
    subprocess.run(cmd, check=True, **kw)


def version_stamp(cfg):
    """<major>.<minor>.<build>: a new manifest version on every build (build = minutes since 2020, always
    increasing). Tools that cache per mod version (ToyBox's blueprint cache, for one) otherwise keep a stale
    view of your blueprints after an update."""
    parts = cfg.get("version", "0.1.0").split(".")
    minutes = int((datetime.datetime.utcnow() - datetime.datetime(2020, 1, 1)).total_seconds() // 60)
    return ".".join(parts[:2] + [str(minutes)])


def build_dll(cfg, project, managed):
    proj = os.path.join(cfg["root"], "src", project, project + ".csproj")
    if not os.path.exists(proj):
        sys.exit(f"deploy: no project {proj}")
    dotnet = shutil.which("dotnet") or os.path.expanduser("~/.dotnet/dotnet")
    env = dict(os.environ, DOTNET_CLI_TELEMETRY_OPTOUT="1")
    run([dotnet, "build", proj, "-c", "Release", "-nologo", "-v", "q", f"-p:WrathManaged={managed}"], env=env)
    return os.path.join(cfg["root"], "src", project, "bin", "Release", "net481")


def assemble(cfg, name, dll_dir, content_dir, dest, version):
    """Write the mod folder at dest (replacing what was there)."""
    for sub in ("Assemblies", "Blueprints", "Localization", "Portraits", "Loading", "Bundles"):
        shutil.rmtree(os.path.join(dest, sub), ignore_errors=True)
    for f in ("ids.json",):
        if os.path.exists(os.path.join(dest, f)):
            os.remove(os.path.join(dest, f))
    for sub in ("Assemblies", "Blueprints", "Localization", "Bundles"):
        os.makedirs(os.path.join(dest, sub), exist_ok=True)
    with open(os.path.join(dll_dir, "OwlcatModificationManifest.json"), encoding="utf-8") as f:
        manifest = json.load(f)
    manifest["Version"] = version
    with open(os.path.join(dest, "OwlcatModificationManifest.json"), "w", encoding="utf-8") as f:
        json.dump(manifest, f, indent=2)
    shutil.copyfile(os.path.join(dll_dir, "OwlcatModificationSettings.json"), os.path.join(dest, "OwlcatModificationSettings.json"))
    shutil.copyfile(os.path.join(dll_dir, name + ".dll"), os.path.join(dest, "Assemblies", name + ".dll"))
    if content_dir:
        for sub in ("Blueprints", "Localization", "Portraits", "Loading"):
            src = os.path.join(content_dir, sub)
            if os.path.isdir(src):
                shutil.copytree(src, os.path.join(dest, sub), dirs_exist_ok=True)
        shutil.copyfile(os.path.join(content_dir, "ids.json"), os.path.join(dest, "ids.json"))


def enable(paths, mods):
    settings = os.path.join(paths["data"], "OwlcatModificationManagerSettings.json")
    s = {}
    if os.path.exists(settings):
        with open(settings, encoding="utf-8") as f:
            s = json.load(f)
        if not os.path.exists(settings + ".before-wotr-modding"):   # the user's original, kept once
            shutil.copyfile(settings, settings + ".before-wotr-modding")
    s.setdefault("SourceDirectories", [])
    enabled = s.setdefault("EnabledModifications", [])
    for m in mods:
        if m not in enabled:
            enabled.append(m)
    with open(settings, "w", encoding="utf-8") as f:
        json.dump(s, f, indent=2)
    print("enabled:", enabled)


def enable_cheats(paths):
    p = paths["startup_json"]
    st = {}
    if os.path.exists(p):
        with open(p, encoding="utf-8") as f:
            st = json.load(f)
    if not st.get("EnableCheats"):
        if os.path.exists(p) and not os.path.exists(p + ".before-wotr-modding"):
            shutil.copyfile(p, p + ".before-wotr-modding")
        elif not os.path.exists(p):
            open(p + ".created-by-wotr-modding", "w").close()
        st["EnableCheats"] = True
        with open(p, "w", encoding="utf-8") as f:
            json.dump(st, f)
        print(f"set EnableCheats in {p} (dev machine only)")


def remove_dev(paths):
    """Uninstall the dev bridge and put startup.json back as it was."""
    shutil.rmtree(os.path.join(paths["mods"], BRIDGE), ignore_errors=True)
    settings = os.path.join(paths["data"], "OwlcatModificationManagerSettings.json")
    if os.path.exists(settings):
        with open(settings, encoding="utf-8") as f:
            s = json.load(f)
        s["EnabledModifications"] = [m for m in s.get("EnabledModifications", []) if m != BRIDGE]
        with open(settings, "w", encoding="utf-8") as f:
            json.dump(s, f, indent=2)
    p = paths["startup_json"]
    if os.path.exists(p + ".before-wotr-modding"):
        shutil.move(p + ".before-wotr-modding", p)
        print(f"restored {p}")
    elif os.path.exists(p + ".created-by-wotr-modding"):
        os.remove(p)
        os.remove(p + ".created-by-wotr-modding")
        print(f"removed {p} (it didn't exist before)")
    elif os.path.exists(p):
        with open(p, encoding="utf-8") as f:
            st = json.load(f)
        st.pop("EnableCheats", None)
        with open(p, "w", encoding="utf-8") as f:
            json.dump(st, f)
        print(f"turned cheats off in {p}")
    print("WotrBridge removed; the game saves normally again (restart it if it's running)")


def main(argv):
    ap = argparse.ArgumentParser(description="Build and install the mod for Owlcat's mod loader.")
    ap.add_argument("--no-build", action="store_true")
    ap.add_argument("--no-bridge", action="store_true")
    ap.add_argument("--release", action="store_true")
    ap.add_argument("--remove-dev", action="store_true")
    a = ap.parse_args(argv)
    cfg = wotr_env.project()
    name = cfg["name"]
    paths = wotr_env.game_paths(cfg["root"])
    if a.remove_dev:
        remove_dev(paths)
        return
    problems = wotr_env.check_game(paths)
    if problems:
        sys.exit("deploy: " + "\n".join(problems))
    tools = os.path.dirname(os.path.abspath(__file__))
    out = os.path.join(cfg["root"], "build", "release" if a.release else "dev", name)

    # 1. content (fails before anything is installed)
    cmd = [sys.executable, os.path.join(tools, "compile_content.py"), "--out", out]
    if a.release:
        cmd += ["--exclude", "test"]
    if subprocess.run(cmd).returncode != 0:
        sys.exit("deploy: content compile failed; nothing installed")
    crop = os.path.join(tools, "portrait_crop.py")
    if subprocess.run([sys.executable, crop, "--out", os.path.join(out, "Portraits")]).returncode != 0:
        sys.exit("deploy: portraits failed; nothing installed")

    # 2. DLLs
    mods = [name] + ([] if (a.no_bridge or a.release) else [BRIDGE])
    built = {}
    for m in mods:
        built[m] = os.path.join(cfg["root"], "src", m, "bin", "Release", "net481") if a.no_build else build_dll(cfg, m, paths["managed"])

    # 3. install
    version = version_stamp(cfg)
    for m in mods:
        dest = os.path.join(paths["mods"], m)
        os.makedirs(dest, exist_ok=True)
        assemble(cfg, m, built[m], out if m == name else None, dest, version)
        print(f"installed {m} {version} -> {dest}")
    if a.release:
        rel = os.path.join(cfg["root"], "build", "release-package", name)
        shutil.rmtree(rel, ignore_errors=True)
        os.makedirs(rel)
        assemble(cfg, name, built[name], out, rel, version)
        for f in os.listdir(os.path.join(rel, "Assemblies")):
            if f.startswith(BRIDGE):
                sys.exit("deploy: the bridge must never ship")
        print(f"release folder: {rel}")
        print("before handing it to anyone: run tools/check_save.py on real saves, then tools/record_release.py")
    enable(paths, mods)
    if BRIDGE in mods:
        enable_cheats(paths)
    print("restart the game to load the changes (tools/launch.py --restart)")


if __name__ == "__main__":
    main(sys.argv[1:])
