# Engine quirks

Behaviour of WOTR (verified on game version 2.7.0y: Unity 2020.3, Mono, Owlcat's built-in mod loader) that
cost real debugging time. Each
entry gives the cause where it's known. Check here first when something misbehaves. The class and member
names come from the decompiled `Assembly-CSharp`. Confirm them against your own decompile, because a game
update can change them.

## Contents
- Mod loader
- Console and cheats
- Loading saves
- Blueprints in general
- Units
- Dialogs
- Quests
- Etudes and triggers
- Areas, locators and hubs
- Combat
- Camp scenes and resting
- Companions, levelling and looks
- Saves
- Other mods
- Running the game

## Mod loader (Owlcat's built-in loader, not Unity Mod Manager)

- A mod lives in `<persistentDataPath>/Modifications/<UniqueName>/` and loads only if it's listed in
  `OwlcatModificationManagerSettings.json` → `EnabledModifications`.
- It needs `OwlcatModificationManifest.json` **and** `OwlcatModificationSettings.json` (`{"BlueprintPatches": []}`
  is enough).
- `Assemblies/`, `Blueprints/`, `Bundles/` and `Localization/` must all exist, even when empty. A missing one
  throws during loading.
- **Every file in `Assemblies/` is loaded as an assembly.** A `.pdb` (or anything else) there breaks the load.
  Ship only DLLs.
- The entry point is the one `[OwlcatModificationEnterPoint] static void Load(OwlcatModification)` per assembly.
  It runs early, **before blueprints are loaded**: `ResourcesLibrary.TryGetBlueprint` returns null then. Do
  blueprint work in a postfix on `BlueprintsCache.Init`, which is what the template does.
- Blueprints in `Blueprints/*.jbp` use the same JSON format as the game's own `blueprints.zip`. Strings go in
  `Localization/<locale>.json`, and **only the current game language's file is read**. Write every locale, or
  other languages show blank lines. The compiler does this.
- Blueprint patches (`.patch` files with `_#ArrayMergeSettings: Merge`) can extend base blueprints additively.
  Avoid replacing base blueprints: other mods patch them too.
- Unity Mod Manager mods are a separate system that many players also run. Both kinds load together, and both
  use the game's Harmony.

## Console and cheats

- The developer console only runs commands in a development build. `SmartConsole.ExecuteLine` returns early
  otherwise, and so do `SmartConsole.RegisterCommand` and `SmartConsole.Print`.
- Most cheat commands register only when `startup.json` has `"EnableCheats": true`. It sits next to
  `blueprints.zip`, inside `Wrath.app` on macOS. A Steam "verify files" resets it.
- The game registers its cheat commands before mods load, so they're dropped. The bridge patches
  `RegisterCommand` and then re-runs `CheatsCommon/CheatsRelease/CheatsSilly.RegisterCheats` with a throwaway
  `KeyboardAccess`. That gives about 1,850 working commands (`etude_start`, `tp2loc`, `gain_xp`, ...).
- The output of `list_saves`-style commands goes through `SmartConsole.Print`/`WriteLine`, which are no-ops in
  release builds. Capture it with Harmony postfixes on both.
- **With cheats on, `CheatsCommon.RandomEncounters` reads `false`**, because `SmartConsole.Variable` stores its
  initial value only in dev builds. `RestController` then skips every camping encounter, your camp scenes
  included. The bridge sets it back to `true`. Players without cheats aren't affected.
- `kill_all` only hits enemies already in combat.

## Loading saves

- From the main menu, load through `MainMenu.LoadGame(save)`, which runs `LoadGameFromMainMenu` and loads the
  obligatory `BaseMechanics` scene first. Calling `Game.LoadGame` there fails with "Destination scene is not
  valid" and loops back to the main menu. In game, `Game.LoadGame` is right.
- Loading a save while a dialog is open hangs the game. Close the dialog first.
- A save that needs DLC the account doesn't own is **silently skipped**: no error, nothing happens. Never
  bypass that check. Test on your own saves instead.

## Blueprints in general

- **Vectors are integer centimetres** in `.jbp`: `"x|y|z"` (`Vector3Converter` does `int.Parse / 100`). A
  hand-written `"1.5|0|2"` throws, and **the whole blueprint silently fails to load**. Everything that
  depends on it disappears with it. The compiler takes metres as `[x, y, z]`.
- A blueprint that fails to load is easy to miss. Check that every one of yours loaded (the template's
  bootstrap logs "content check: N/N blueprints loaded", and the self-test fails otherwise).
- Two enums look alike: `SetObjectiveStatus.Status` takes `Complete`/`Fail`, but the `ObjectiveStatus`
  condition's `State` takes `None`/`Started`/`Completed`/`Failed`.
- Blueprint names aren't unique. The same name can be a unit and a feature, or two units. Resolve by type or
  GUID.
- Unknown keys in `.jbp` are ignored. Typos fail silently in the game, which is why the compiler validates
  every field against real samples.
- Base-game units referenced as dialog speakers use the game blueprint (`bp:Regill_Companion`), not one of
  yours.

## Units

- **A unit made from a template keeps the template's components**: class levels, brain, faction, starting
  inventory. Spawning a copy of a story NPC can hand its starting items to the party. Build companions from a
  clean story-companion structure and borrow only the model.
- A unit's display name is a Unity asset (`LocalizedName`), not blueprint text. The template patches
  `BlueprintUnit.CharacterName` to read `<prefix>.<id>.name` from your strings.
- **Custom portraits can't be set from blueprint data.** `PortraitData.m_CustomPortraitId` is private (the
  serializer ignores it), and the `PortraitData(customId)` constructor needs `CustomPortraitsManager`, which
  isn't ready while mods load. The template sets `Data = new PortraitData(id)` after blueprints load.
  Without that, the portrait blueprint copied from a sample can point at a DLC portrait the player doesn't
  own.
- Check the template's faction. Some generic units belong to the Player faction, and some are hostile. Set
  `m_Faction` (for example `bp:Neutrals`).
- `DumbMonsterBrain` never starts a fight. Give units meant to fight a real combat brain (reference the brain a
  comparable game unit uses).
- Fog of war hides units from screenshots. Move the camera or the main character to them first.

## Dialogs

- **`BlueprintAnswer.ShowCheck` is a hidden party-roll gate, not a label.** If set, the game rolls once,
  caches the result, and *hides the answer* on a fail. An answer that leads to a real `BlueprintCheck` gets
  its "[Persuasion 24]" label from that check, so leave `ShowCheck` empty (`Type: Unknown`, `DC: 0`). An
  uninitialised (null) `ShowCheck` throws when answers are built.
- The game picks the **first** cue whose conditions pass in a `start`/`continue`/`next` list. If none pass, a
  dialog start aborts the whole dialog (a camp scene is lost), and a continue silently ends it. End every list
  with an unconditional option. The compiler enforces this.
- A cue whose speaker unit isn't on the map is **skipped**. For speakers who aren't present (letters, camp
  memories), use `Speaker.m_SpeakerPortrait` with `NoSpeaker`: that shows the name and portrait without the
  unit.
- `ShowOnce` cues and answers are recorded in the save (`Player.Dialog.ShownCues`/`SelectedAnswers`). That is
  one reason ids must never change.
- **Interjections without patching base dialogs:** a Harmony prefix on `DialogController.PlayCue(BlueprintCueBase)`
  can swap in your cue just before a given base cue, and your cue continues into the original. Skip it while
  a book page is playing (`m_PlayingBookPageCount > 0`), and play each interjection once. See
  `Interjections.cs`.
- `DialogController.StartDialogWithUnit(dialog, unit, initiator)` starts a dialog from code. Selections apply
  over the next few frames.

## Quests

- **Completing an objective that was never given does nothing**, so the quest never finishes. Always
  `GiveObjective` before `SetObjectiveStatus`, even in the same action list.
- Companion quests use group `CompanionQuests` and type `Normal`, like the base game's.
- Give every quest step a non-random route forward (gold, a companion, a second approach). A bad roll must
  never strand a quest.

## Etudes and triggers

Etudes are the game's story-state machine: started, playing (when their linked area is loaded and their
conditions hold), completed.

- An `EtudePlayTrigger` runs **once when its etude starts playing, and once per area load**. Nothing reacts
  "live" in between. To make something happen mid-visit, either act directly in the dialog that causes it (a
  `Conditional` in the answer's actions), or `StartEtude` a non-autostart etude whose trigger does it.
- **An etude started by a `StartEtude` action needs `m_AllowActionStart: true`.** Without it the game refuses
  ("Etude disallows start action" in GameLog) and nothing happens.
- **Multi-part areas** (Drezen and other capitals, for example): an etude linked to the area plays only in its
  main part unless it has `m_IncludeAreaParts: true`. A quest started indoors then never spawns its NPCs
  outdoors.
- The mod's content needs an entry point in every save. The template starts one root etude (`<prefix>.root`)
  on each area load if it isn't started yet. Every `"autostart": true` etude is its child.
- Summons can fail (for example when the spot is blocked). For a one-time spawn, set the "spawned" flag in the
  `Summon`'s own `OnSummmon` action list, with that spelling, and summon on `IsActivateOnLoadArea`/each load
  until the flag is set. A failed summon then retries.

## Areas, locators and hubs

- Place things with `LocatorTransform`/`LocatorPosition` on scene objects found in base blueprints
  (`EntityNameInEditor`, `_entity_id`, `SceneAssetGuid`), plus an `Offset`.
- **Use only locators in scenes that are always loaded.** Per-companion scenes load with that companion's
  etudes. A locator in an unloaded scene fails to evaluate, and the action does nothing. The hub's main scene
  is safe. Find it by counting `SceneAssetGuid`s across the hub's blueprints.
- Owlcat places companions in hubs with `*DefaultPosition`-style etudes: `HideUnit` with `Unhide: true`, then
  `TranslocateUnit` to a locator plus an offset, once the companion is recruited. Copy that pattern for homes.
- Hubs move between acts (the crusade's base changes). Give companions a home in every hub, or their chats and
  quests become unreachable.
- Hubs are **peaceful zones** (`RuntimeAreaSettings.Peaceful`). `UnitMemoryController` skips noticing enemies
  there, so hostiles stand still and `StartCombat` has no effect. To stage a fight in a hub, summon the
  hostiles only when it starts, and release the peaceful counter while they live (`HubFight.cs`, driven by
  `"hub_fight": true` on the unit). The flag isn't saved, so a mid-fight save can't break the hub.

## Camp scenes and resting

- A camp scene is a `BlueprintCampingEncounter` queued with `AddCampingEncounter`. It's rolled after a
  successful rest, and it should remove itself (`RemoveCampingEncounter`) when it plays.
- **One scene plays per rest, and the first one whose conditions pass wins.** Base-game scenes share the queue.
  Base-game camp scenes use `Chance: 100`. A lower chance mostly means yours rarely play.
- Rests in hubs work differently (`OverrideCampingAction`). Camp encounters are rolled on a rest **with a night
  watch**: out in the field or from the world map, not in a hub. Pair banter also needs both characters in
  the active party, so it can take several rests to see. Test the content with `<prefix>_camp <id>`, and the
  real path once.
- A finished rest **autosaves into a rotating slot**, which can overwrite a player's own autosave during
  tests. The bridge's save guard blocks every save not named `wotr_test_*`.
- Driving a rest from code: `RestController.Start(null)`, then `StartCamp()` once Rest mode is active (game
  modes switch on the next frame), then `FinishRest()` when the results screen shows.

## Companions, levelling and looks

These are covered in [companions.md](companions.md). The short version:
- The auto-level plan is computed once, at unit creation, and saved.
- One manual pick drops the rest of it.
- Basic feats have no fallback. Every other selection falls back to its first legal option.
- `RaceStat` defaults to Constitution.
- Deity and background are build picks.
- Without `UnitPartDollData` a unit can't show gear.
- Story companions don't wear their class outfit unless `ForceUseClassEquipment` is set.

## Saves

- A save (`.zks`) is a zip of JSON files (`player.json`, `party.json`, area states, ...). It also has a
  `checksums` file, which only feeds the game's bug reporter. Read saves offline with `inspect_save.py` and
  `check_save.py`.
- A save that references a blueprint GUID that no longer exists **fails to load at about 60% and returns to the
  main menu** ("Failed to load blueprint by guid" in `GameLog.txt`). Mods' blueprints count. This is why
  released ids must never disappear.
- Etudes, flags, quests, shown cues and selected answers are all stored by GUID.

## Other mods

- **ToyBox caches blueprint ids per mod version.** If your manifest version never changes, ToyBox keeps a stale
  list after an update and its Etudes view can crash and then stay blank. Stamp a new version on every build
  (`deploy.py` does).
- Levelling mods (respec mods, ToyBox's level-up options) patch the level-up code, and can leave a freshly
  created unit with **no class levels at all** (`AddClassLevels` never ran). A rebuild must
  check for that, and fall back to applying `AddClassLevels.LevelUp` itself. See
  [companions.md](companions.md).
- To find which mod patches a method, `Harmony.GetPatchInfo(method)` lists owners and patch methods. Log it
  once per session on risky paths, so a player's log names the culprit.
- Dialog mods often patch base dialogs. Add your own content instead of editing theirs or the base game's, and
  use the `PlayCue` hook for interjections.

## Running the game

- The game can **hang on its splash video, or exit with "Display is invalid"**, when its window isn't in front,
  the screen is locked or asleep, or the display set-up changed since it last ran. The game log stops a few
  seconds into startup. Bring it to the front, or restart it with the display awake. On macOS it runs as an
  x86_64 build under Rosetta on Apple Silicon.
- Blueprints load only at startup. Every content change needs a game restart.
- The first launch shows the EULA, an analytics prompt and a brightness screen. The **user** accepts the EULA
  themselves; don't click through legal agreements for them.
