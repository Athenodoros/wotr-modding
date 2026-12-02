# Saves, updates and compatibility

Players install mods mid-campaign, update them mid-campaign, and run them alongside dozens of others. A mod
that works on a fresh save in a clean install can still break a real player's game.

## Contents
- Ids are forever
- Checking a save against a build
- Updating content that players have already seen
- Repairing state on load
- Other mods
- DLC
- Logging for machines you can't see

## Ids are forever

A save stores, by GUID, everything the player touched:
- the cues and answers they've seen
- the answer lists
- quests and objectives, flags and etudes
- units, including your companions

If a GUID a save references no longer exists, **the load fails at about 60% and the game returns to the main
menu**. `GameLog.txt` says "Failed to load blueprint by guid". The cause is often subtle. In one real case, a
new dialog reused a cue id from an earlier conversation, which silently replaced that cue, and every save that
had seen the old conversation broke.

Rules:
- GUIDs come from `guid_salt` and the id. Never change `guid_salt`, and never rename, remove or reuse an id
  once a build has left your machine.
- Run `python3 tools/record_release.py` for **every** build you hand to anyone. It adds the build's ids to
  `release/released-ids.json` (commit that file). From then on, the compiler refuses a build that drops an
  id or changes its type.
- To retire content, keep the blueprint and disconnect it: an empty dialog, an etude that never starts again.
- If a past release wasn't recorded, rebuild each old version from version control and record its ids.

## Checking a save against a build

```
python3 tools/check_save.py <save.zks> [build/release/<Name>/ids.json]
```
It reads the save offline and lists every GUID of yours that the save references but the build lacks. Run it on
the user's real saves before every release. It's read-only.

## Updating content that players have already seen

- **The auto-level plan is saved with the unit.** Changing a companion's build blueprint doesn't change
  existing saves. Use `build_version` and the on-load repair ([companions.md](companions.md)).
- Players may be **past** where new content starts. Give new quest stages and scenes an entry that works
  from later points: start them on load if the earlier stage is done, and don't depend on scenes that have
  already played.
- A save mid-way through an old version of a quest should either continue on the old path or move cleanly to
  the new one. Decide which, and test both: an old save mid-quest, and a new start.
- `ShowOnce` cues and answers that were already seen stay hidden. A rewritten line with the same id won't
  be shown again to players who saw the old one.
- Check every message you give the player: what changes when they load, whether they need to do anything,
  and whether they should *not* do something (for example, respec a companion by hand while a repair is
  pending).

## Repairing state on load

When a released version left saves in a bad state, repair it in the mod rather than editing saves:
- **Version every repair.** Store a flag with the version applied, so each runs once per save.
- Run repairs only in a safe moment: exploration mode, not loading, not in dialog, combat or an open
  level-up, and with the affected unit's model loaded. Do one unit per tick.
- Use the game's own operations (respec commit, `AddClassLevels.LevelUp`, `SetDefault` on the doll) rather than
  poking fields directly.
- Log the before and after state. On failure, leave the unit untouched, log why, and carry on with the other
  repairs.
- Reproduce the player's state on your own save first. Prove the repair on it, including the failure path
  (`simulate-noacl`-style switches help).
- Editing a player's save file offline is possible (it's a zip of JSON), but you usually can't test the result
  in their setup. Prefer the in-mod repair.

## Other mods

- **Read, don't copy.** Many WOTR mods are open source. Read their code when you need to know how they
  interact with yours, but never include it in your mod.
- **Add, don't replace.** Prefer new blueprints of your own over patching base blueprints. When you must hook
  into base content, use additive `.patch` merges (`_#ArrayMergeSettings: Merge`), etudes of your own, or
  Harmony hooks that pass through untouched when your condition doesn't apply.
- **Know what popular mods touch** if you're building for a known mod list. List the blueprints the player's
  other Owlcat-loader mods patch or reference (their `.jbp`/`.patch` files are plain JSON). Avoid those, or
  decide deliberately.
- Known interactions:
  - **ToyBox** caches blueprint ids per mod version. Bump the manifest version on every build
    (`deploy.py` does), or its Etudes view crashes on stale data.
  - **Respec and levelling mods** patch level-up. A unit created fresh can come out with no class levels.
    Code that creates or rebuilds units must detect that and fall back (see companions.md).
  - **Dialog mods** patch base dialogs. Use the `PlayCue` interjection hook instead of editing those
    dialogs.
- Log `Harmony.GetPatchInfo` for the methods your risky code paths use, once per session. A player's log then
  names any mod that's interfering.

## DLC

- Players' DLC varies. Base-game content works for everyone. Content that uses DLC areas, units or items needs
  that DLC, and the game refuses saves that reference DLC the account doesn't own.
- Test with what this machine owns. If the target player owns DLC you can't test, stay in the base game, or
  say clearly what's untested.
- Never bypass the DLC ownership check.

## Logging for machines you can't see

The mod will run on machines where you can't attach a debugger:
- Log to a plain file in the mod's own folder (`<Name>.log`, with `.prev` kept), as well as the game's log.
- Write an environment line: game version, OS, locale, the other mods loaded, whether UMM is present.
- Add a self-test on first load (`SelfTest.cs`). If it fails, tell the player in game and point to the log.
- Log extra detail on risky paths: save load, unit creation and repair, recruitment, etude transitions,
  dialog actions.
- Wrap every hook in try/catch, skip the feature on failure, and never throw into the game.
