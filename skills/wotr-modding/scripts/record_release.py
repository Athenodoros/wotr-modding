"""Record every id a release ships into release/released-ids.json (commit that file).

From then on the compiler refuses any build that drops, renames or retypes one of them: saves that have
seen a blueprint (a cue, an answer, a quest, a flag, an etude...) fail to load without it.

Run it every time you hand a build to anyone: python3 tools/record_release.py [build ids.json]
"""
import json
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import wotr_env  # noqa: E402


def main(argv):
    cfg = wotr_env.project()
    ids_path = argv[0] if argv else os.path.join(cfg["root"], "build", "release", cfg["name"], "ids.json")
    with open(ids_path, encoding="utf-8") as f:
        ids = {k: {"type": v["type"], "guid": v["guid"]} for k, v in json.load(f).items() if not k.startswith("$")}
    out = os.path.join(cfg["root"], "release", "released-ids.json")
    os.makedirs(os.path.dirname(out), exist_ok=True)
    released = {}
    if os.path.exists(out):
        with open(out, encoding="utf-8") as f:
            released = {k: (v if isinstance(v, dict) else {"type": v}) for k, v in json.load(f).items()}
    added = {k: t for k, t in ids.items() if k not in released}
    released.update(added)
    with open(out, "w", encoding="utf-8") as f:
        json.dump(dict(sorted(released.items())), f, indent=1)
    print(f"{len(added)} new ids recorded; {len(released)} released in total -> {out}")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
