# ModTemplate

A Pathfinder: Wrath of the Righteous mod for Owlcat's built-in mod loader, made from the wotr-modding
skill's template. Agents: load the **wotr-modding** skill (or read its `SKILL.md`) before working here.

## Layout
- `mod.json`: name, id prefix, guid_salt (never change it after a release), version
- `content/`: content as JSON, compiled by `tools/compile_content.py`. `content/test/` is dev-only.
- `src/ModTemplate/`: the runtime bootstrap (C#). `src/WotrBridge*/`: the dev-only test bridge, never shipped.
- `tests/e2e/`: in-game tests (`python3 tests/e2e/run_all.py`)
- `tools/`: deploy, launch, bridge client, save checkers (copies of the skill's scripts)
- `release/released-ids.json`: every id ever shipped. Commit it; never remove an id.
- `data/`, `decompiled/`: local game data from `tools/setup_data.py`. Owlcat's property: never commit or ship.

## Loop
`python3 tools/deploy.py` → `python3 tools/launch.py --restart` → `SAVE=<file>.zks python3 tests/e2e/run_all.py`

While the dev bridge is installed the game only writes `wotr_test_*` saves. `python3 tools/deploy.py --remove-dev`
removes it before normal play. Update `tools/` from a newer skill with
`python3 <skill>/scripts/new_mod.py . --update-tools`.

## Project notes
Record decisions, test saves, the target player's setup and anything learned about this mod here.
