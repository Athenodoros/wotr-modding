"""Harvest a per-type schema from the game's own blueprints.zip.

For every "$type" seen (blueprints and nested elements/components), keep the richest real
sample object. The compiler uses these samples to fill every field the game's deserializer
expects, so our generated .jbp files look exactly like Owlcat's.

Usage: python3 tools/harvest_schema.py data/blueprints.zip data/jbp-schema.json  (setup_data.py runs it)
"""
import json, sys, zipfile

def walk(o, out):
    if isinstance(o, dict):
        t = o.get("$type")
        if isinstance(t, str) and ", " in t:
            tid, name = t.split(", ", 1)
            cur = out.get(tid)
            if cur is None or len(o) > len(cur["sample"]):
                out[tid] = {"name": name, "sample": o}
        for v in o.values():
            walk(v, out)
    elif isinstance(o, list):
        for v in o:
            walk(v, out)

def main(zip_path, out_path):
    out = {}
    with zipfile.ZipFile(zip_path) as z:
        names = [n for n in z.namelist() if n.endswith(".jbp")]
        for i, n in enumerate(names):
            try:
                walk(json.loads(z.read(n).decode("utf-8-sig")).get("Data"), out)
            except Exception as e:
                print("skip", n, e, file=sys.stderr)
            if i % 25000 == 0:
                print(f"{i}/{len(names)} types={len(out)}", file=sys.stderr)
    with open(out_path, "w", encoding="utf-8") as f:
        json.dump(out, f)
    print(f"{len(out)} types -> {out_path}")

if __name__ == "__main__":
    main(*sys.argv[1:3])
