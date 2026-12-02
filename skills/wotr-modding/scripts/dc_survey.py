"""Survey the base game's own dialog skill checks (BlueprintCheck DCs), by chapter and by location, so new
checks can match the difficulty of the content around them. Reads data/blueprints.zip (setup_data.py).

  python3 tools/dc_survey.py                 per-chapter summary (c0 prologue ... c5 Act 5; DLC folders separate)
  python3 tools/dc_survey.py --by-folder     per dialog folder (location / quest line), largest first
  python3 tools/dc_survey.py --match Drezen  only folders whose path contains a word

Dialogs live under World/Dialogs/<chapter or DLC>/<location>/ in blueprints.zip. A DC of 0 usually means the
check is skipped or scaled at runtime; those are left out. Skip DLC rows unless your mod targets that DLC.
"""
import argparse
import collections
import json
import os
import statistics
import sys
import zipfile

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import wotr_env  # noqa: E402


def collect(zip_path):
    rows = []
    with zipfile.ZipFile(zip_path) as z:
        for name in z.namelist():
            if not name.endswith(".jbp") or not name.startswith("World/Dialogs/"):
                continue
            raw = z.read(name)
            if b"BlueprintCheck" not in raw[:400]:
                continue
            d = json.loads(raw.decode("utf-8-sig")).get("Data", {})
            if not d.get("$type", "").endswith(", BlueprintCheck") or not d.get("DC"):
                continue
            parts = name.split("/")
            rows.append((parts[2], "/".join(parts[2:4]), d.get("Type", "?"), int(d["DC"])))
    return rows


def summary(label, dcs):
    s = sorted(dcs)
    q = lambda f: s[min(len(s) - 1, int(len(s) * f))]
    return f"{label:44} n={len(s):4}  p25={q(0.25):3}  median={statistics.median(s):5}  p75={q(0.75):3}  max={s[-1]:3}"


def main(argv):
    ap = argparse.ArgumentParser()
    ap.add_argument("--by-folder", action="store_true")
    ap.add_argument("--match")
    a = ap.parse_args(argv)
    root = wotr_env.project_root()
    rows = collect(os.path.join(root, "data", "blueprints.zip"))
    if a.match:
        rows = [r for r in rows if a.match.lower() in r[1].lower()]
    groups = collections.defaultdict(list)
    for chapter, folder, _, dc in rows:
        groups[folder if (a.by_folder or a.match) else chapter].append(dc)
    order = sorted(groups.items(), key=lambda kv: (-len(kv[1]), kv[0])) if (a.by_folder or a.match) else sorted(groups.items())
    for k, v in order:
        print(summary(k, v))


if __name__ == "__main__":
    main(sys.argv[1:])
