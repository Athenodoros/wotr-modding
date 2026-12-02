# Agent instructions

This repository is an agent skill for modding Pathfinder: Wrath of the Righteous.

If you were asked to make, change, test or debug a WOTR mod, read
[skills/wotr-modding/SKILL.md](skills/wotr-modding/SKILL.md) first and follow it. It links to the reference
files you'll need. The tools are in `skills/wotr-modding/scripts/`; start a new mod project with
`python3 skills/wotr-modding/scripts/new_mod.py`.

If you're changing this repository itself:
- Keep `SKILL.md` under about 500 lines. Detail belongs in `references/`.
- Never add game code, game data or other mods' code here. Everything derived from the game is generated
  locally by `setup_data.py`.
- Findings go in the matching reference file, with their cause and how they were confirmed.
- Scripts use the Python standard library only (Pillow is optional, for portraits).
- `templates/project/` is copied by `new_mod.py`, which renames `ModTemplate` to the mod's name.
