"""One-time (and after every game update) local data setup for a mod project. Standard library only.

Everything this writes is derived from the user's own game install and stays on their machine:
data/ and decompiled/ are gitignored, and must never be committed, shipped or published (they are
Owlcat's property).

Steps:
  1. data/blueprints.zip    link (or copy) to the game's own blueprints.zip: Owlcat's source blueprints
  2. data/jbp-schema.json   one real sample per $type, harvested from those blueprints (harvest_schema.py)
  3. data/blueprints-index.tsv   guid / type / name of every game blueprint, for "bp:Name" lookups
  4. decompiled/            Assembly-CSharp decompiled with ilspycmd, if available (read it, never copy it)
  5. data/typeids.json      TypeId -> class name, base class, namespace, from the decompiled source

Re-running is cheap: each step is skipped while its output is newer than the game's blueprints.zip (so after
a game update everything is rebuilt). --force redoes everything.

Usage: python3 tools/setup_data.py [--skip-decompile] [--force]
"""
import argparse
import glob
import json
import os
import re
import shutil
import subprocess
import sys
import zipfile

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import wotr_env  # noqa: E402
import harvest_schema  # noqa: E402


def link_or_copy(src, dst):
    if os.path.lexists(dst):
        os.remove(dst)
    try:
        os.symlink(src, dst)
        print(f"linked {dst} -> {src}")
    except (OSError, NotImplementedError):
        shutil.copyfile(src, dst)
        print(f"copied {src} -> {dst}")


def build_index(zip_path, out_path):
    """guid, type, name for every blueprint. The name is the .jbp file name (the blueprint's unique name)."""
    rows = []
    with zipfile.ZipFile(zip_path) as z:
        for n in z.namelist():
            if not n.endswith(".jbp"):
                continue
            try:
                d = json.loads(z.read(n).decode("utf-8-sig"))
            except ValueError:
                continue
            t = (d.get("Data") or {}).get("$type", "")
            rows.append((d.get("AssetId", ""), t.split(", ", 1)[1] if ", " in t else t, os.path.basename(n)[:-4]))
    with open(out_path, "w", encoding="utf-8") as f:
        f.write("guid\ttype\tname\n")
        for r in sorted(rows, key=lambda r: (r[2], r[0])):
            f.write("\t".join(r) + "\n")
    print(f"indexed {len(rows)} blueprints -> {out_path}")


def decompile(managed, out_dir):
    tool = shutil.which("ilspycmd") or (os.path.expanduser("~/.dotnet/tools/ilspycmd") if os.path.exists(os.path.expanduser("~/.dotnet/tools/ilspycmd")) else None)
    if not tool:
        print("ilspycmd not found: install the .NET SDK, then `dotnet tool install -g ilspycmd`, and re-run. "
              "Skipping decompile (the compiler then can't tell conditions from actions with the same name).")
        return False
    for asm in ("Assembly-CSharp", "Owlcat.Runtime.Core", "Core.Cheats"):
        dll = os.path.join(managed, asm + ".dll")
        target = os.path.join(out_dir, asm)
        if not os.path.exists(dll):
            continue
        if os.path.isdir(target) and os.listdir(target):
            print(f"{target} exists; skipping (use --force to redo)")
            continue
        os.makedirs(target, exist_ok=True)
        print(f"decompiling {asm} (a few minutes)...")
        env = dict(os.environ)
        user_dotnet = os.path.expanduser("~/.dotnet")
        if "DOTNET_ROOT" not in env and os.path.isdir(user_dotnet):
            env["DOTNET_ROOT"] = user_dotnet   # a per-user .NET install: global tools can't find the runtime otherwise
        env.setdefault("DOTNET_ROLL_FORWARD", "Major")   # ilspycmd targets an older runtime than the newest SDK
        r = subprocess.run([tool, "-p", "-o", target, dll], stdout=subprocess.DEVNULL, stderr=subprocess.PIPE, text=True, env=env)
        if r.returncode != 0:
            print(f"ilspycmd failed on {asm} (exit {r.returncode}): {r.stderr.strip()[:500]}")
            shutil.rmtree(target, ignore_errors=True)
            return False
    return True


def build_typeids(decompiled, out_path):
    """[TypeId("...")] attributes mark every serialisable game type; map each to its class, base and namespace."""
    out = {}
    pat = re.compile(r'\[TypeId\("([0-9a-f]{32})"\)\][\s\S]{0,400}?\bclass (\w+)(?:<[^>]*>)?\s*(?::\s*([\w.<>]+))?')
    for f in glob.glob(os.path.join(decompiled, "**", "*.cs"), recursive=True):
        with open(f, encoding="utf-8", errors="ignore") as fh:
            s = fh.read()
        if "TypeId(" not in s:
            continue
        ns = re.search(r"^namespace ([\w.]+)", s, re.M)
        for m in pat.finditer(s):
            out[m.group(1)] = {"name": m.group(2), "base": (m.group(3) or "").split("<")[0], "ns": ns.group(1) if ns else ""}
    with open(out_path, "w", encoding="utf-8") as f:
        json.dump(out, f)
    print(f"{len(out)} type ids -> {out_path}")


def main(argv):
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--skip-decompile", action="store_true")
    ap.add_argument("--force", action="store_true", help="redo every step")
    a = ap.parse_args(argv)
    root = wotr_env.project_root()
    paths = wotr_env.game_paths(root)
    problems = [p for p in wotr_env.check_game(paths) if "data folder" not in p]
    if problems:
        sys.exit("\n".join(problems))
    data = os.path.join(root, "data")
    os.makedirs(data, exist_ok=True)
    bz = os.path.join(data, "blueprints.zip")
    link_or_copy(paths["blueprints_zip"], bz)
    game_time = os.path.getmtime(paths["blueprints_zip"])

    def stale(path):
        return a.force or not os.path.exists(path) or os.path.getmtime(path) < game_time
    schema = os.path.join(data, "jbp-schema.json")
    if stale(schema):
        harvest_schema.main(bz, schema)
    index = os.path.join(data, "blueprints-index.tsv")
    if stale(index):
        build_index(bz, index)
    dec = os.path.join(root, "decompiled")
    if not a.skip_decompile:
        if os.path.isdir(dec) and (a.force or os.path.getmtime(dec) < game_time):
            shutil.rmtree(dec)
        decompile(paths["managed"], dec)
    typeids = os.path.join(data, "typeids.json")
    empty = os.path.exists(typeids) and os.path.getsize(typeids) < 10
    if os.path.isdir(dec) and os.listdir(dec) and (stale(typeids) or empty):
        build_typeids(dec, typeids)
    elif not os.path.exists(typeids):
        with open(typeids, "w", encoding="utf-8") as f:
            json.dump({}, f)
        print("wrote an empty typeids.json (no decompiled source). The compiler can't then tell conditions from "
              "actions with the same name: those need \"$typeId\". Install ilspycmd and re-run.")
    print("data ready")


if __name__ == "__main__":
    main(sys.argv[1:])
