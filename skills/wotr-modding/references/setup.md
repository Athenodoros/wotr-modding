# Setup

One-time setup for a machine and a project. Re-run `setup_data.py` after every game update: it rebuilds
whatever is older than the game's `blueprints.zip` (`--force` rebuilds everything).

## Contents
- What you need
- Create a project
- Local game data
- First deploy and test
- Paths per platform
- What's in a project

## What you need

- **Python 3.8+.** All tools use only the standard library; Pillow is needed only for portraits. On Windows,
  where there's usually no `python3` command, run the tools with `py -3` or `python`.
- **A current .NET SDK (8 or newer; 10 to run the bridge's unit tests)** to build the mod's DLL. It targets
  `net481` through the reference-assembly package, so Mono or Windows .NET Framework isn't needed at build
  time.
- **ilspycmd** (`dotnet tool install -g ilspycmd`) to decompile the game's code for reading.
- **The game**, installed on the same machine and started once, so its data folder exists. The **user**
  accepts the EULA on first launch; don't click through it for them.
- To test, you must be able to start the game and keep it in front with the display awake. It stalls on
  its splash screen otherwise.

If any of these is missing, tell the user what it costs (see the table in SKILL.md), and carry on with what
works.

## Create a project

```
python3 <skill dir>/scripts/new_mod.py path/to/MyMod --name MyMod --prefix mymod --display-name "My Mod"
cd path/to/MyMod && git init
```

- `--name` is the mod's UniqueName and C# namespace. Don't rename it after release.
- `--prefix` is a short id prefix for string keys, file names and console commands. Make it unlikely to clash
  with other mods.
- `mod.json` gets a random `guid_salt`. Never change it once anything is released: it seeds every GUID.

## Local game data

```
python3 tools/setup_data.py
```

This takes a minute or two. It makes, all gitignored and all **never to be committed or shipped**:

| Output | What it is |
|---|---|
| `data/blueprints.zip` | a link to the game's own blueprints.zip: Owlcat's source blueprints, readable JSON |
| `data/jbp-schema.json` | one real sample per serialised type, used by the compiler |
| `data/blueprints-index.tsv` | guid, type, name for all ~237,000 blueprints |
| `decompiled/` | `Assembly-CSharp`, `Owlcat.Runtime.Core` and `Core.Cheats`, decompiled as C# projects |
| `data/typeids.json` | type id → class, base class, namespace (from the decompiled source) |

Use `decompiled/` to answer "what does this component or action actually do?". Grep it, and read it; don't
copy from it.

## First deploy and test

```
python3 tools/deploy.py           # compile content, build the mod and the dev bridge, install, enable
python3 tools/launch.py --restart
python3 tools/bridge.py wait-for 's["mode"] == "main_menu"' 300
SAVE=<file>.zks python3 tests/e2e/run_all.py   # the example: spawn, recruit, build simulation, quest, camp scene
```

- `deploy.py` installs the dev bridge and turns on cheats in the game's `startup.json` (dev machines only).
  While it's installed, only `wotr_test_*` saves are written. Tell the user, and run
  `python3 tools/deploy.py --remove-dev` when testing is over.
- The tests need a save to load. Ask the user which, and pass `SAVE=<file>.zks`, or make a `wotr_test_*` save
  with `python3 tools/bridge.py save wotr_test_start`.
- If the game never reaches the main menu, see "Running the game" in engine-quirks.md.
- Then replace `content/example/` with the real content, keeping it as a reference until then.

## Paths per platform

`python3 tools/wotr_env.py` prints what it detected. Override with the environment variables `WRATH_INSTALL`,
`WRATH_DATA` and `WRATH_MANAGED`, or with `local.json` in the project (`{"install": ..., "data": ...,
"managed": ..., "process": ...}`).

| | macOS (tested) | Windows (verify) | Linux, Proton (verify) |
|---|---|---|---|
| Install | `~/Library/Application Support/Steam/steamapps/common/Pathfinder Second Adventure` | `C:\Program Files (x86)\Steam\steamapps\common\Pathfinder Second Adventure` | `~/.local/share/Steam/steamapps/common/Pathfinder Second Adventure` |
| Managed DLLs | `Wrath.app/Contents/Resources/Data/Managed` | `Wrath_Data\Managed` | `Wrath_Data/Managed` |
| `blueprints.zip`, `startup.json` | `Wrath.app/` | install root | install root |
| Game data (saves, `Modifications/`, `Portraits/`, `GameLog.txt`) | `~/Library/Application Support/Owlcat Games/Pathfinder Wrath Of The Righteous` | `%USERPROFILE%\AppData\LocalLow\Owlcat Games\Pathfinder Wrath Of The Righteous` | inside the Proton prefix: `steamapps/compatdata/1184370/pfx/drive_c/users/steamuser/AppData/LocalLow/...` |

There's no native Linux build: on Linux the game runs as the Windows build under Proton. The dev bridge then
writes its token inside the prefix, so set `WOTR_BRIDGE_DIR` to `.../pfx/drive_c/users/steamuser/.wotr-bridge`
for `bridge.py`. GOG installs are started directly rather than through Steam.

When you confirm or correct a Windows or Linux path, update `wotr_env.py` (and, if it's the skill's copy,
consider contributing it back).

## What's in a project

```
mod.json                 name, prefix, guid_salt, version
content/                 JSON content (content/test/ is dev-only)
src/<Name>/              runtime bootstrap (C#): logging, root etude, names, portraits, optional features, dev commands
src/WotrBridge*/         dev-only test bridge; tests/WotrBridge.Tests/ are its unit tests (dotnet test)
tests/e2e/               in-game tests (test_*.py, run_all.py)
tools/                   copies of the skill's scripts
art/                     portraits.json, raw/ source images
release/                 released-ids.json (commit it)
data/ decompiled/ build/ gitignored
```

The C# bootstrap's optional parts switch on from data: with no companions, interjections, hub fights or
loading screens in the content, they do nothing.
