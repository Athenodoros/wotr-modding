#!/usr/bin/env python3
"""Offline check that a save will load with a build of this mod. Read-only: opens the .zks (a zip of JSON).

Every blueprint GUID the save references that is (or ever was) ours must exist in the build. A missing
one sends the load back to the main menu at ~60% ("Failed to load blueprint by guid" in GameLog.txt).
Run it on real players' saves before shipping an update.

  python3 tools/check_save.py <save.zks> [build ids.json]   (default: build/release/<Name>/ids.json)

Exit 0 when everything is present; 1 otherwise, listing what's missing.
"""
import json, os, re, sys, zipfile

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import wotr_env  # noqa: E402
import compile_content  # noqa: E402


def main(argv):
    if not argv:
        print(__doc__); return 2
    cfg = wotr_env.project()
    compile_content.configure(cfg)
    save = argv[0]
    ids_path = argv[1] if len(argv) > 1 else os.path.join(cfg["root"], "build", "release", cfg["name"], "ids.json")
    build = {k: v for k, v in json.load(open(ids_path, encoding="utf-8")).items() if not k.startswith("$")}
    have = {v["guid"] for v in build.values()}
    ours = {v["guid"]: k for k, v in build.items()}
    rel = os.path.join(cfg["root"], "release", "released-ids.json")
    if os.path.exists(rel):
        for i, v in json.load(open(rel, encoding="utf-8")).items():
            ours[(v.get("guid") if isinstance(v, dict) else None) or compile_content.guid_for(i)] = i
    else:
        print("warning: no release/released-ids.json, so ids from earlier releases that this build dropped can't be "
              "detected; run tools/record_release.py for every release", file=sys.stderr)
    seen = {}
    with zipfile.ZipFile(save) as z:
        for name in z.namelist():
            try:
                text = z.read(name).decode("utf-8", "ignore")
            except Exception:
                continue
            for g in set(re.findall(r"[0-9a-f]{32}", text)):
                if g in ours:
                    seen.setdefault(g, name)
    missing = sorted((ours[g], g, f) for g, f in seen.items() if g not in have)
    print(f"{save}: references {len(seen)} of our blueprints; build has {len(have)}")
    for i, g, f in missing:
        print(f"  MISSING {i} ({g}) referenced in {f}")
    print("OK: every blueprint of ours this save references is in the build" if not missing else
          f"{len(missing)} missing: this save will NOT load with that build")
    return 1 if missing else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
