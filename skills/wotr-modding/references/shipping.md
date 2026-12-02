# Shipping

How players get, update, debug and remove the mod deserves as much thought as the content. What fits
depends on who the players are: Nexus users with a mod manager, or a few players who have never installed a mod.
Ask the user, then design for that audience.

## Build

- `python3 tools/deploy.py --release` compiles without `content/test/`, builds the mod alone (never the bridge),
  stamps a new manifest version, installs it locally, and writes the release folder to
  `build/release-package/<Name>/`. Zip that folder for players.
- Install that exact release locally, load a save, check the self-test passes and run your key e2e tests.
  The bridge can be installed alongside for the test; its folder is separate.
- `python3 tools/check_save.py` on any real saves you have, then `python3 tools/record_release.py`.
- Tag the commit, and keep release notes: what changed, and what the player must or mustn't do.

## Think through, with the user

- **Install:** the destination is `<game data>/Modifications/<Name>/`, plus an entry in
  `OwlcatModificationManagerSettings.json` → `EnabledModifications`. The game's own mod menu can also enable it.
  For players who don't use mod managers, a small install script, with a plain-language preflight (game found?
  game closed?) that changes nothing if anything's off, saves a lot of back-and-forth. Back up the settings
  file first.
- **Save first:** ask players to make a normal save before installing, so a bad result costs nothing.
- **Update:** replace the folder in place. Old saves must keep loading (see saves-and-compat.md). Say what the
  first load after updating will do.
- **Debug:** decide in advance how a player sends you what you need: your mod's log (and `.prev`),
  `GameLog.txt`, the mod lists and optionally the save. Owlcat-loader mods are listed in
  `OwlcatModificationManagerSettings.json`. Unity Mod Manager mods live in `<install>/Mods/*/` (`Info.json`
  plus their settings files). A "collect logs" script that zips them saves a round
  trip, and the in-game self-test message can point to it.
- **Uninstall:** remove the folder, the settings entry, and the mod's portrait folders
  (`<game data>/Portraits/<prefix>_*`, copied there by the bootstrap). Be honest that saves made with the mod may need
  it, and that the pre-install save is the clean fallback.
- **Platforms:** Windows, macOS (Intel and Apple Silicon) and Linux players use different paths and tools.
  Scripts must not need anything the player may not have; don't assume Python is installed on a player's
  machine.

## Never ship

- Whole copies of game blueprints you don't need. A blueprint compiled with `"template"` starts as a copy of
  that game blueprint, mostly references to other game assets plus numbers. Companions use one as their
  structural base. This is normal practice for WOTR content mods, but keep templates to what you need,
  override everything that's yours, and prefer referencing game blueprints by GUID over copying them.
- `WotrBridge`, or anything that enables cheats or blocks saves.
- `content/test/` or dev-only units, flags and dialogs.
- Decompiled game code, harvested game data (`data/`), or other mods' code.
- Private or personal content the user hasn't decided to publish.
