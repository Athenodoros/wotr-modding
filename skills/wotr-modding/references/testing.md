# Testing in the game

Tests that the content compiles and the blueprints load are necessary, and nowhere near enough. Most real bugs
only show in play: a wrong build pick, a model that doesn't show armour, a camp scene that never fires, a line
that assumes the wrong mythic path. The tools here let an agent drive the real game.

## Contents
- Levels of verification
- The bridge
- Bridge API
- Writing e2e tests
- Running and watching suites
- Test saves and save safety
- Debugging a failure

## Levels of verification

Report which level each change reached:
1. **Compiles.** `compile_content.py` validates fields, references and dialog structure.
2. **Loads.** The mod log says "content check: N/N blueprints loaded", and the self-test passes.
3. **Works by script.** An e2e test drives it through the bridge.
4. **Looks right.** Screenshots of characters, placement, UI and loading screens, looked at by you.
5. **Plays right.** Every branch and act it spans, and the real (slow, random) path at least once.

If the game can't run on this machine, stop at level 1–2. Tell the user, and give them a short list of what to
check by hand.

## The bridge

`WotrBridge` is a dev-only mod that runs a small HTTP server inside the game:
- It listens on `127.0.0.1` only (port 27183, or `~/.wotr-bridge/config.json` `{"port": N}`).
- Every request needs the token from `~/.wotr-bridge/token`, which is created on first run.
- It has no arbitrary-code endpoint. The most powerful thing it offers is the game's own developer console.
- Game calls run on Unity's main thread, from a queue drained each frame within a time budget.

While installed, it:
- enables cheats (via `startup.json`) and registers the console commands that release builds drop
- resets `random_enc` so camp scenes can fire with cheats on
- **blocks every save not named `wotr_test_*`**: autosaves, quicksaves, everything

`deploy.py` installs it; `deploy.py --release` never does. **Remove it before the user plays normally:**
`python3 tools/deploy.py --remove-dev` deletes it, disables it and restores `startup.json`. While it's
installed, every blocked save shows an on-screen warning, but the progress is still not saved.

Your mod reports events to it through reflection (`DevEvents.Record`), so the mod has no dependency on the
bridge.

## Bridge API

`tools/bridge.py` wraps it. Run `python3 tools/bridge.py` for usage. Every call returns JSON.

| Endpoint | Client | Notes |
|---|---|---|
| `GET /health` | `health` | Works during loading. `frame` stops increasing if the game hangs. |
| `GET /state?log=N` | `state` | `mode` (`main_menu`, `loading`, `exploring`, `combat`, `dialog`, `cutscene`, `globalmap`, `kingdom`, `crusade`, `other`), `loading`, `area` {id, name, part}, `party`, `roster` (every character with companion state: `InParty`, `Remote`, `Detached`, `Ex`...), `dialog` {cue, answers}, `log` lines |
| `POST /console` | `console "<cmd>"` | Runs a console line and returns what it printed. Loads return straight away; wait for state. |
| `GET /console/commands` | `commands` | Every registered command. |
| `POST /dialog/start` | `start-dialog <dialog guid> [unit uid]` | Skips the walk and click. |
| `POST /dialog/answer` | `answer <i>` / `answer --id <guid>` | `409` if no dialog, `422` if unavailable. Waits for the next cue. |
| `GET /units[?all=1]` | `units [--all] [--json]` | Non-party units in the area, with their dialogs. |
| `GET /saves`, `POST /load`, `POST /save` | `saves`, `load <file>`, `save wotr_test_<name>` | Loads go through the main menu's path when there. Saves must be named `wotr_test_*`. |
| `GET /events?since=N` | `events [since]` | Ring buffer: `area_loaded`, `dialog_opened`/`closed`/`cue`, `save_blocked`, plus your mod's events. |
| `GET /screenshot?scale=` | `screenshot <out.png> [--scale 0.5]` | The next rendered frame. Works even when the window can't be clicked. |
| `POST /camera` | `camera --unit <name> --zoom 0..1 --rot deg` | Point the camera before a screenshot. |
| | `wait-for '<python expr over s>' [sec]` | Poll state until true. Exit 4 means a timeout. |

Bridge console commands:
- `bridge_rest`: a real rest, start to finish, without clicks
- `bridge_tp <unit name>`: move the main character next to a unit, for fog of war and screenshots
- `bridge_end_dialog`
- `bridge_combat`: who's in combat, and who's hostile
- `bridge_kill <name>`

Template mod commands (`<prefix>_...`):
- `list`, `state` (our flags, etudes and the camp queue), `flag <id> <n>`, `spawn <unit id>`, `gold <n>`
- `camp [id]`: list queued camp scenes, or play one
- `unit <name>`: faction, combat state and brain
- `portrait <name>`
- `loading`
- the companion tools: `build`, `buildsim`, `levelup`, `mythicxp`, `dropplan`, `rebuild`, `doll`, `where`

The bridge can also build a blueprint name index in game (`bp-index`), cached in `~/.wotr-bridge/`. Like
`data/`, it's derived from the game: keep it local. `data/blueprints-index.tsv` from `setup_data.py` is the
usual way.

Plus about 1,850 game cheats: `tp2loc_*`, `etude_start`, `gain_xp` and more. `commands` lists them.

## Writing e2e tests

Tests are Python scripts in `tests/e2e/test_*.py` using `tools/e2e.py` (see `test_example.py`):

```python
import e2e
def test(t):
    t.step("loading"); t.load_save(e2e.env("SAVE", "Manual_..."))
    t.console(f"{t.prefix}_spawn example.unit")
    t.talk_to("Tobin Vael"); t.answer_starting("\"Join us"); t.finish_dialog()
    t.check(t.roster_state("Tobin Vael") == "InParty", "not recruited")
    t.passed()
if __name__ == "__main__": e2e.main(test, "example")
```

- **Prefer deterministic shortcuts**, then keep one test of the real path:
  - Spawn with `<prefix>_spawn` rather than travelling.
  - Play camp scenes with `<prefix>_camp <id>` rather than resting at random. Real rests also compete with
    base-game scenes, and only one plays per rest.
  - Set flags with `<prefix>_flag`, and move with `tp2loc_*` cheats.
  - Take routes without dice (gold, companion options), because checks roll.
- Assert on state: flags, roster state, quest objectives, events. Don't assert on positions on screen.
- Check the **roster**, not the party. In some hubs companions are "detached", and the party list shows
  only the main character.
- Capture screenshots of placement and new characters, and *look at them*. A test can pass with a character
  standing inside a wall, or in an unloaded part of an area.
- Leave no dialog open. Loading over an open dialog hangs the game.
- Keep each test independent: load its own save, and expect any starting mode.
- Text checks: match a distinctive phrase rather than the whole line.
- Call `t.step("...")` before each stage. It prints a progress line, so a long run can be watched, and
  a stall shows where it is.

## Running and watching suites

- `python3 tests/e2e/run_all.py [names...]` runs every test and closes stray dialogs between them.
- A full suite with save loads takes many minutes. Run it in the background and **watch it**:
  - check progress every minute or two
  - report each result as it lands
  - treat a game state that stops changing as a stall to look at
  Don't wait for one result at the end.
- When a test is slow or stuck, take a screenshot. Common causes, in order:
  - a base-game pop-up or cutscene over the screen
  - a looping base-game hub dialog
  - the game hung at the splash screen (see engine-quirks.md)
  - a bug in the test itself (waiting for the wrong mode, a typo in a command)
  - only then, the mod
- The suite runs test scripts from the working tree against whatever build is *deployed*. After editing
  content, redeploy and restart before trusting the results.
- Keep the suite fast: a slow suite gets skipped. Replace random and slow paths with dev commands wherever
  the real path is covered elsewhere.

## Screen, focus and a locked machine

- Starting the game needs the display awake and the game's window in front (see engine-quirks.md).
- Once the game is running and loaded, the bridge keeps working behind a locked or hidden screen, including
  `/screenshot`. Only OS-level clicks and keys stop working. So a suite can finish while the user is away, but
  a game restart can't.

## Testing on a player's machine

When the mod must work on a machine you can't drive (a player with other mods, different DLC, another OS),
give the user a small test kit to run there:
- It installs the bridge only for the run, and removes it afterwards.
- It works on a *copy* of the player's save: it only loads and never saves.
- It needs nothing the player may not have (don't assume Python).
- It collects your mod's log and `GameLog.txt` at the end.

## Test saves and save safety

- Use the user's own saves only with their permission, and only by loading them. Make new saves only as
  `wotr_test_*` (the bridge enforces this). Steam Cloud syncs saves, so a test save is visible on the user's
  other machines; delete test saves when you're done.
- Keep a set of saves at useful points: the start of each act, each hub, before key story moments. Note them in
  the project's docs. Without a save at a late point (high mythic rank, the last act), say that those branches
  are only gating-checked.
- To reproduce a player's problem, build their state on your own save: same act, same companion levels, picks
  taken by hand, the old build of your mod. Their save may need DLC this account lacks.
- A save made with another mod enabled won't load without that mod: the game drops back to the main menu
  without a message. `load_save` reports this; enable the mod, or use a save that never had it.

## Debugging a failure

1. **Your mod's log** (`Modifications/<Name>/<Name>.log`, plus `.prev` for the last session): load steps,
   self-test, guarded errors.
2. **`GameLog.txt` / `GameLogFull.txt`** in the game's data folder: blueprint load failures ("Failed to load
   blueprint"), etude refusals ("disallows start action"), exceptions. Search for the first error, not the last.
3. **State:** `<prefix>_state` for flags, etudes and the camp queue; `bridge.py state` for the game;
   `<prefix>_unit` for a unit's faction and combat state.
4. **The game's code:** find what the failing component actually does in `decompiled/`, rather than guessing.
5. Add a dev command or log line that prints the inputs to the failing decision, rerun, read. That beats
   repeated guessing.
