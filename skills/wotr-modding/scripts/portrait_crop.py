"""Turn chosen portrait images into the three sizes the game's custom-portrait folders use.

  art/portraits.json: {"selected": {"<portrait id>": "<file in art/raw/>", ...}}
  output: <out>/<prefix>_<id>/{Small.png 185x242, Medium.png 330x432, Fulllength.png 692x1024}

A unit's "Portrait": "<id>" in content refers to that folder; the mod's bootstrap copies the folders into
<data>/Portraits/ and binds them after blueprints load. Source images work best at 3:4 (e.g. 768x1024),
with the face in the upper-middle. Needs Pillow only when there are portraits to crop.

Usage: python3 tools/portrait_crop.py --out build/dev/<Name>/Portraits
"""
import argparse
import json
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import wotr_env  # noqa: E402


def main(argv):
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", required=True)
    a = ap.parse_args(argv)
    cfg = wotr_env.project()
    conf = os.path.join(cfg["root"], "art", "portraits.json")
    selected = {}
    if os.path.exists(conf):
        with open(conf, encoding="utf-8") as f:
            selected = json.load(f).get("selected", {})
    if not selected:
        return 0
    try:
        from PIL import Image
    except ImportError:
        print("portrait_crop: Pillow is needed (pip install pillow)", file=sys.stderr)
        return 1
    os.makedirs(a.out, exist_ok=True)
    for pid, fname in selected.items():
        src = os.path.join(cfg["root"], "art", "raw", fname)
        if not os.path.exists(src):
            print(f"portrait_crop: missing {src}", file=sys.stderr)
            return 1
        im = Image.open(src).convert("RGB")
        W, H = im.size
        out = os.path.join(a.out, f"{cfg['prefix']}_{pid}")
        os.makedirs(out, exist_ok=True)
        fw = min(W, int(H * 692 / 1024))
        im.crop(((W - fw) // 2, 0, (W - fw) // 2 + fw, H)).resize((692, 1024), Image.LANCZOS).save(os.path.join(out, "Fulllength.png"))
        ch = min(int(H * 0.96), int(W * 0.72 * 432 / 330))   # head and shoulders, keeping 330:432
        cw = int(ch * 330 / 432)
        top = int(H * 0.04)
        box = ((W - cw) // 2, top, (W - cw) // 2 + cw, top + ch)
        im.crop(box).resize((330, 432), Image.LANCZOS).save(os.path.join(out, "Medium.png"))
        im.crop(box).resize((185, 242), Image.LANCZOS).save(os.path.join(out, "Small.png"))
        print(f"portrait {pid} <- {fname}")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
