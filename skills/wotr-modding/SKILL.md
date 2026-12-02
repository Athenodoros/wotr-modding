---
name: wotr-modding
description: Make content mods for Pathfinder - Wrath of the Righteous (WOTR) with Owlcat's built-in mod loader - new companions, dialogs, quests, camp scenes, interjections, loading screens - and test them in the real game. Use when creating, changing, debugging or verifying a WOTR mod, writing WOTR blueprints (.jbp), or investigating how the game's engine, saves, levelling or other mods behave.
license: MIT
compatibility: Needs Python 3. Building the mod's DLL needs a current .NET SDK (8+; 10 for the bridge's unit tests). Testing in game needs the game installed on the same machine; screenshots/computer use help but are optional. Tested on macOS (Steam, game 2.7.0y); Windows/Linux paths are defaults to verify.
---

# WOTR modding

This skill holds what was learned building a large content mod for Pathfinder: Wrath of the Righteous (new
companions with full builds, quests, camp scenes, interjections into the game's own dialogs, loading screens),
and the tools that made it reliable: a content compiler, a test bridge that drives the running game, save
checkers, and a project template.

The bar is high on two fronts, and both matter:
- **Correct:** the mod must never break a player's save or game, and must keep working through updates.
- **Alive:** what players remember is characters who feel like they belong in Golarion, stories that react
  to their choices, and scenes that make the world feel lived-in. Spend real effort here. A companion with a
  perfect build and three lines of dialog is a failure; see [references/content-design.md](references/content-design.md).

## First use: check what's available, then set up

Work out what this machine can do before planning, and tell the user plainly:

| Capability | Check | Without it |
|---|---|---|
| Python 3 | `python3 --version` (on Windows, `py -3` or `python`) | Required for every tool. |
| .NET SDK (8+; builds `net481`) | `dotnet --version` | You can write content, but not build the mod's DLL. |
| WOTR installed here | `python3 <this skill>/scripts/wotr_env.py` | No game data: you can't compile content (it needs the game's own blueprints), test, or decompile. Ask the user for the install path first. |
| Game runnable by you | Can you launch it and see it? | Content compiles, but nothing is verified in game. Say so in every report, and give the user a short manual test list instead. |
| Screenshots / computer use | Your harness's tools | The bridge's `/screenshot` covers most needs once the game runs. Computer use helps with first-launch prompts and anything stuck before the mod loads. |
| ilspycmd (`dotnet tool install -g ilspycmd`) | `ilspycmd --version` | You can't read the game's code, so engine questions become guesswork, and the compiler can't tell apart conditions and actions that share a name. Strongly recommended. |

If something useful is missing, suggest it once, with the reason, the first time it matters. Then work with
what there is.

Then follow [references/setup.md](references/setup.md). In short:
1. `python3 <this skill>/scripts/new_mod.py <dir> --name MyMod --prefix mymod` scaffolds a project.
2. In the project, `python3 tools/setup_data.py` links the game's blueprints, harvests a schema, builds a name
   index and decompiles the game's code. Everything it makes stays local.
3. The user starts the game once themselves and accepts the EULA.
4. `python3 tools/deploy.py`, then `python3 tools/launch.py` and
   `python3 tools/bridge.py wait-for 's["mode"] == "main_menu"' 300`.
5. Ask the user which save the tests may load, or make a `wotr_test_*` save. Then
   `SAVE=<file>.zks python3 tests/e2e/run_all.py` runs the example companion end to end in the game.

On an existing project (one with a `mod.json`), read its own notes (`AGENTS.md`) first. If the skill has been
updated since, refresh the project's tools with `new_mod.py <project> --update-tools`.

**Before designing anything, ask the user:**
- who it's for
- where they are in the game: act, mythic path, party, and which save to look at
- which DLC they own
- which other mods they run
- what they'd love to see

These shape everything else.

## Hard rules

- **Owlcat's code and data are theirs.** Read the decompiled source and `blueprints.zip` locally as much as you
  like, but never commit, publish or ship them, or anything copied from them: no decompiled code in the
  mod, and no harvested `data/`. The template's `.gitignore` keeps `data/` and `decompiled/` out of version
  control. Game blueprint *names and GUIDs* in your content are fine; that's how mods reference the game.
- **Other mods' code is their authors'.** Read it (it's often on GitHub) to understand compatibility or a
  crash, but never copy it into your mod or bundle it.
- **Never risk a player's saves.**
  - Never overwrite or delete a save you didn't make.
  - Name test saves `wotr_test_*`; the dev bridge blocks every other save while it's installed.
  - Never bypass the game's DLC ownership check to load a save.
- **Never remove, rename or reuse a blueprint id once a build has left your machine.** Saves that saw it fail
  to load. Run `tools/record_release.py` for every build you hand out; the compiler then enforces it. See
  [references/saves-and-compat.md](references/saves-and-compat.md).
- **The WotrBridge test mod is dev-only.** It enables cheats and **blocks every save not named
  `wotr_test_*`**, the player's own included. It never goes in a release; `deploy.py --release` refuses.
  Before you end a session, run `python3 tools/deploy.py --remove-dev`, or tell the user plainly that it's
  still installed and how to remove it.
- **Every runtime hook degrades safely.** Wrap each step in try/catch, log to the mod's own log file, and on
  failure skip the feature. Never throw into the game.
- **Verified means seen working in the game.** "It compiles" and "the blueprints load" are steps on the way.
  Report exactly what was and wasn't verified.

## How work goes

1. **Research before writing.** Find how Owlcat built the nearest equivalent in `data/blueprints.zip` (say,
   an existing companion, camp scene, quest or etude), and read the relevant game code in `decompiled/`. Follow
   Owlcat's structure; don't invent one. `tools/compile_content.py` fills every field from real game samples.
2. **Design like a DM** for anything players will experience ([references/content-design.md](references/content-design.md)).
   Write a short pitch and show it to the user before building. The minimum bar for a companion:
   - an arc across every act they can be present in, with an ending
   - a personal quest with two or more routes that don't depend on class, and a payoff the player can see
   - banter with the base cast, and reactions to the main story's turning points
   - in-game gates on any line that assumes things about the player
   - a home in every hub
3. **Write content as JSON** in `content/`, compiled to native blueprints ([references/content-format.md](references/content-format.md)).
   C# is only for what blueprints can't do.
4. **Deploy, restart, test in game** through the bridge ([references/testing.md](references/testing.md)).
   Prefer deterministic dev commands (spawn a unit, play a camp scene, set a flag) over slow random paths, and
   keep one test for the real path.
5. **Verify like a player.**
   - Screenshot new characters in the world and in the inventory.
   - Play each branch.
   - Check every act the content touches, not just the one you tested in.
   - For companions, run the build simulator ([references/companions.md](references/companions.md)).
6. **Before handing a build out:**
   - build with `deploy.py --release`
   - run `check_save.py` on the user's real saves
   - run `record_release.py`
   - give the user install, update and uninstall notes ([references/shipping.md](references/shipping.md))

When something misbehaves, check [references/engine-quirks.md](references/engine-quirks.md) first. Most
surprises are listed there with their cause.

## References

| File | Read when |
|---|---|
| [setup.md](references/setup.md) | First time on a machine or project; paths per OS; what `setup_data.py` makes |
| [engine-quirks.md](references/engine-quirks.md) | Anything behaves unexpectedly; before writing etudes, dialogs, quests, fights, units |
| [content-format.md](references/content-format.md) | Writing or changing content JSON |
| [content-design.md](references/content-design.md) | Designing characters, quests, dialog, scenes; DCs; checklists for new content |
| [companions.md](references/companions.md) | Adding or changing a companion: builds, auto-level, looks, homes, verification |
| [testing.md](references/testing.md) | Running or writing in-game tests; the bridge API; watching long runs |
| [saves-and-compat.md](references/saves-and-compat.md) | Updates to released mods; save safety; other mods (ToyBox, levelling mods, dialog mods); DLC |
| [shipping.md](references/shipping.md) | Packaging, versioning, install, debug and uninstall for players |
| [art.md](references/art.md) | Portraits and loading-screen pictures |

## Tools (copied into each project's `tools/`)

| Tool | Does |
|---|---|
| `new_mod.py` | Scaffold a project (skill folder only) |
| `setup_data.py` | Local game data: blueprints link, schema, name index, decompile, type ids |
| `compile_content.py` | `content/**/*.json` to `.jbp` + localization + `ids.json` |
| `deploy.py` | Compile, build, install (`--release` for the player layout) |
| `launch.py` | Start, restart or quit the game through Steam |
| `bridge.py` | Drive the running game: state, console, dialogs, saves, units, screenshots, events |
| `e2e.py` | Helpers for in-game tests (`tests/e2e/test_*.py`, `run_all.py`) |
| `dc_survey.py` | Skill-check DCs the base game uses, by chapter and location |
| `check_save.py` | Will this save load with this build? (offline, read-only) |
| `inspect_save.py` | Companion state inside a save (offline, read-only) |
| `record_release.py` | Add a release's ids to the ledger the compiler enforces |
| `portrait_crop.py` | Chosen art to the game's three portrait sizes |
| `wotr_env.py` | Game paths per OS (run it to see what was detected) |
