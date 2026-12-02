"""Create a new WOTR mod project from this skill's template.

  python3 <skill>/scripts/new_mod.py <target dir> --name MyMod --prefix mymod [--display-name "My Mod"]

  --name     the mod's UniqueName, C# project and namespace: letters and digits, starting with a letter
  --prefix   short lowercase id prefix for string keys, file names and console commands (e.g. "mymod");
             pick one unlikely to clash with other mods

The project gets: mod.json (with a random guid_salt: never change it once anything is released),
src/<Name>/ (the runtime bootstrap), src/WotrBridge*/ (dev-only test bridge), tools/ (copies of this
skill's scripts, so the project works on its own), content/example/ (a small working example),
tests/e2e/, and a .gitignore (in the template) that keeps game-derived data and saves out of version control.

Next: cd <target dir> && python3 tools/setup_data.py && python3 tools/deploy.py

Update an existing project's tools/ to this skill's current scripts (nothing else is touched):
  python3 <skill>/scripts/new_mod.py <project dir> --update-tools
"""
import argparse
import json
import os
import re
import shutil
import sys
import uuid

SKILL = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TEMPLATE = os.path.join(SKILL, "templates", "project")
SCRIPTS = os.path.join(SKILL, "scripts")
TEXT_EXT = {".cs", ".csproj", ".json", ".md", ".py", ".props", ".txt", ".gitignore"}



def copy_tools(tools):
    os.makedirs(tools, exist_ok=True)
    for f in os.listdir(SCRIPTS):
        if f.endswith(".py") and f != "new_mod.py":
            shutil.copyfile(os.path.join(SCRIPTS, f), os.path.join(tools, f))


def main(argv):
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("target")
    ap.add_argument("--name")
    ap.add_argument("--prefix")
    ap.add_argument("--update-tools", action="store_true")
    ap.add_argument("--display-name")
    ap.add_argument("--author", default="")
    a = ap.parse_args(argv)
    if a.update_tools:
        if not os.path.exists(os.path.join(a.target, "mod.json")):
            sys.exit(f"{a.target} has no mod.json")
        copy_tools(os.path.join(a.target, "tools"))
        print(f"updated {a.target}/tools from {SCRIPTS}")
        return
    if not a.name or not a.prefix:
        sys.exit("--name and --prefix are required")
    if not re.fullmatch(r"[A-Za-z][A-Za-z0-9]{1,40}", a.name) or a.name in ("WotrBridge", "ModTemplate"):
        sys.exit("--name: letters and digits, starting with a letter (and not WotrBridge)")
    if not re.fullmatch(r"[a-z][a-z0-9]{1,15}", a.prefix):
        sys.exit("--prefix: 2-16 lowercase letters/digits, starting with a letter")
    target = os.path.abspath(a.target)
    if os.path.exists(target) and os.listdir(target):
        sys.exit(f"{target} exists and isn't empty")

    shutil.copytree(TEMPLATE, target, ignore=shutil.ignore_patterns("bin", "obj", "__pycache__", "data", "decompiled", "build", "local.json", "local.props", "*.zks"), dirs_exist_ok=True)
    os.rename(os.path.join(target, "src", "ModTemplate"), os.path.join(target, "src", a.name))
    os.rename(os.path.join(target, "src", a.name, "ModTemplate.csproj"), os.path.join(target, "src", a.name, a.name + ".csproj"))
    display = a.display_name or a.name
    for dirpath, _, files in os.walk(target):
        for f in files:
            p = os.path.join(dirpath, f)
            if os.path.splitext(f)[1] not in TEXT_EXT and f != ".gitignore":
                continue
            with open(p, encoding="utf-8") as fh:
                s = fh.read()
            s2 = s.replace("ModTemplateDisplayName", display).replace("ModTemplateAuthor", a.author).replace("ModTemplate", a.name)
            if s2 != s:
                with open(p, "w", encoding="utf-8") as fh:
                    fh.write(s2)

    copy_tools(os.path.join(target, "tools"))
    with open(os.path.join(target, "mod.json"), "w", encoding="utf-8") as f:
        json.dump({"name": a.name, "prefix": a.prefix, "display_name": display, "version": "0.1.0",
                   "guid_salt": f"{a.name}-{uuid.uuid4().hex[:12]}"}, f, indent=2)
    print(f"created {target}")
    print("next: cd into it, then `python3 tools/setup_data.py` and `python3 tools/deploy.py`")


if __name__ == "__main__":
    main(sys.argv[1:])
