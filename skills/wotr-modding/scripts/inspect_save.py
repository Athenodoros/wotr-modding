#!/usr/bin/env python3
"""Offline report on this mod's companions inside a .zks save (read-only): level, picks per level,
deity/background, auto-level plan state. Use it on a player's save to see what state a companion is in
before writing a repair. Usage: python3 tools/inspect_save.py <save.zks> [ids.json]"""
import json, os, sys, zipfile
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import wotr_env  # noqa: E402
CFG = ROOT = ids = names = ours = units = None


def _load(ids_path):
    global CFG, ROOT, ids, names, ours, units
    CFG = wotr_env.project()
    ROOT = CFG["root"]
    ids_path = ids_path or os.path.join(ROOT, "build", "dev", CFG["name"], "ids.json")
    ids = {k: v for k, v in json.load(open(ids_path, encoding="utf-8")).items() if not k.startswith("$")}
    names = {}
    for line in open(os.path.join(ROOT, "data/blueprints-index.tsv"), encoding="utf-8"):
        p = line.rstrip("\n").split("\t")
        if len(p) >= 3: names[p[0]] = p[2]
    ours = {v["guid"]: k for k, v in ids.items()}
    for k, v in ids.items(): names.setdefault(v["guid"], CFG["prefix"] + ":" + k)
    units = {v["guid"]: k.split(".")[0] for k, v in ids.items() if k.endswith(".unit")}


def n(g):
    return names.get(g, g) if isinstance(g, str) else g


def find_descriptors(o, out):
    if isinstance(o, dict):
        if o.get("OriginalBlueprint") in units and "Progression" in o: out.append(o)
        for v in o.values(): find_descriptors(v, out)
    elif isinstance(o, list):
        for v in o: find_descriptors(v, out)

def main():
    if len(sys.argv) < 2:
        print(__doc__); sys.exit(2)
    path = sys.argv[1]
    _load(sys.argv[2] if len(sys.argv) > 2 else None)
    z = zipfile.ZipFile(path)
    found = []
    for f in z.namelist():
        if f in ("party.json", "player.json"):
            try: find_descriptors(json.loads(z.read(f).decode("utf-8-sig")), found)
            except ValueError: print("skip unreadable", f, file=sys.stderr)
    seen = set()
    for d in found:
        cid = units[d["OriginalBlueprint"]]
        if cid in seen: continue
        seen.add(cid)
        pr = d["Progression"]
        print(f"== {cid}  xp={pr.get('Experience')} mythicXp={pr.get('MythicExperience')}")
        print("   classes:", [(n(c.get("CharacterClass")), c.get("Level"), [n(a) for a in c.get("Archetypes", [])]) for c in pr.get("Classes", [])])
        sels = pr.get("m_Selections", {})
        items = sels.items() if isinstance(sels, dict) else [(s.get("Key"), s.get("Value")) for s in sels]
        deity = background = False
        for key, val in items:
            if not isinstance(val, dict): continue
            by = val.get("m_SelectionsByLevel", {})
            picks = by.items() if isinstance(by, dict) else []
            line = ", ".join(f"L{lvl}:{'+'.join(n(x) for x in v)}" for lvl, v in picks)
            kn = n(key)
            if "Deity" in kn: deity = True
            if "Background" in kn: background = True
            print(f"   {kn:34} {line}")
        plans = [lp.get("Level") for lp in pr.get("m_LevelPlans", [])]
        print(f"   deity={'yes' if deity else 'NO'} background={'yes' if background else 'NO'}"
              f"  plan levels={plans[:1]}..{plans[-1:]} ({len(plans)})  mythicPlanDisabled={pr.get('m_MythicLevelPlanDisabled', False)}")
    if not seen: print("none of our companions in this save")

if __name__ == "__main__":
    main()
