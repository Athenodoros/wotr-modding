# Content format

Content is JSON in `content/**/*.json`. `tools/compile_content.py` (run by `deploy.py`) compiles it into the
game's own formats:
- `Blueprints/*.jbp`: the format of the game's `blueprints.zip`, read by the mod loader
- `Localization/<locale>.json`: every locale
- `ids.json`: our id → GUID and type, plus extra fields for the C# bootstrap and `$meta`

`content/test/` is for dev-only content. `deploy.py --release` excludes it. Copy from `content/example/`.

## Contents
- Basics
- Top-level keys
- Dialogs
- Quests
- Camp scenes
- Companions
- Loading screens
- Patterns
- Finding things in the game's data

## Basics

| Thing | How to write it |
|---|---|
| Element (condition, action, evaluator, component) | `{"$": "ClassName", "Field": value, ...}`. If a short name is ambiguous, the compiler picks by context (condition list or action list). `"$typeId"` forces a type. |
| Reference to our blueprint | `"@our.id"` |
| Reference to a game blueprint | `"bp:GameName"`, or `"bp:GameName#BlueprintType"` when the name is ambiguous, or a raw 32-hex GUID. Names come from `data/blueprints-index.tsv`. |
| Localized text | A plain string in any field the game types as a LocalizedString. The key is `<prefix>.<id>.<field>`. |
| ConditionsChecker | A list (AND), `{"any": [...]}` (OR) or `{"all": [...]}`. Nested inside a condition list, `{"any"/"all"}` becomes an `OrAndLogic` condition. |
| ActionList | A list of actions. |
| Vector (e.g. `Offset`) | `[x, y, z]` in **metres** (stored as integer centimetres). |
| Scene object (locator, spawner) | `"loc:<name>"`, defined under a top-level `"locators"` key in any file. |

Every object is filled from a real sample of its type, taken from the game's own blueprints
(`data/jbp-schema.json`). An unknown field is a compile error that lists the valid ones, so let the
compiler correct your field names. References to `bp:` names that don't resolve, and to `@ids` that don't
exist, are errors too.

**Ids are forever.** An id's GUID is `md5(guid_salt/id)`. Renaming an id, or reusing one for something else,
breaks every save that saw the old one. Pick descriptive, namespaced ids (`<character>.<thing>`) from the
start. Once a build is released, `release/released-ids.json` makes removing one a compile error.

## Top-level keys

- `blueprints`: raw blueprints, `{"$": "BlueprintX", "id": "...", "template": "bp:..."?, fields...}`.
  - `template` copies a game blueprint, then overrides it. Remember that it keeps the template's components.
  - On a unit, `Name` sets its name, and `Portrait: "<id>"` uses `Portraits/<prefix>_<id>`.
  - `"hub_fight": true` on a unit lifts a hub's peaceful zone while that unit is alive.
  - On an etude, `"autostart": true` makes it a child of `<prefix>.root`, which the bootstrap starts in every
    save.
- `flags`: a list of ids, each a `BlueprintUnlockableFlag`. Use them with `UnlockFlag`, `FlagUnlocked`,
  `IncrementFlagValue` and `FlagInRange`.
- `locators`: `{name: {name, entity, scene}}`.
- `dialogs`, `quests`, `camp_scenes`, `companions` and `loading_screens`: described below.
- `_comment` and any other unknown top-level key are ignored. Use `_comment` for notes. Unknown keys
  *inside* blueprints are errors.

## Dialogs

```json
{"id": "x.talk", "speaker": "@x.unit", "start": ["chat", "again", "intro"],
 "cues":    {"intro": {"text": "...", "speaker": "none", "on_show": [...], "continue": "greet"},
             "greet": {"text": "...", "answers": ["ask", "join", "bye"]},
             "chat":  {"if": [...], "text": "..."}},
 "answers": {"ask": {"text": "...", "next": "ask_r", "once": true, "if": [...], "do": [...]}},
 "if": [...], "on_start": [...], "on_finish": [...]}
```

- Cue keys:
  - `text`, `speaker` (`"@unit"`, `"bp:GameUnit"` or `"none"` for narration)
  - `as: "@unit"`: shows that unit's name and portrait without the unit on the map
  - `answers`, `continue`
  - `if`: the cue is optional
  - `on_show`, `on_stop`
  - `once`: shown once per playthrough
  - `before: "<game cue GUID>"`: an interjection, see below
- Answer keys:
  - `text`, `next`
  - `if`: shown only if it holds
  - `select_if`: shown but greyed out unless it holds
  - `do`: actions on select
  - `once`
  - `check`: a skill check, see below
- **One dialog per character with a conditional `start` list** works well: recruited → chat, met → again, else
  intro. Ordering matters: the first cue whose conditions pass plays.
- A conditional cue that's last in a list falls through to its own `continue`. A list whose last option is
  conditional and has nothing to fall through to is a compile error. In the game it would silently abort the
  dialog.
- **Skill checks:** an answer with `"check": {"skill": "CheckDiplomacy", "dc": 24, "success": "cue",
  "fail": "cue"}` becomes the game's own `BlueprintCheck`. It rolls the party's best, and the answer shows
  "[Persuasion 24]".
  - `skill` is a StatType name:
    - talking: `CheckDiplomacy` (Persuasion), `CheckIntimidate`, `CheckBluff`
    - knowledge and lore: `SkillKnowledgeWorld`, `SkillKnowledgeArcana`, `SkillLoreReligion`, `SkillLoreNature`
    - other skills: `SkillPerception`, `SkillThievery` (Trickery), `SkillAthletics`, `SkillMobility`,
      `SkillStealth`, `SkillUseMagicDevice`
  - Give a failable check `"once": true` and a route back to the other choices. Pick DCs with `dc_survey.py`
    (see content-design.md).
- More dialog options:
  - `check` can also take `"hidden": true` (no label) and `"if": [...]`.
  - `"show_check": {"skill", "dc"}` on an answer sets the game's hidden roll gate. You rarely want it; see
    engine-quirks.md.
  - A dialog's `"type"` is `Common` by default; copy the base game's value for books and other special
    dialogs.
- **Interjections:** a cue with `"before": "<game cue GUID>"` plays just before that base-game cue, then
  continues into it. Give it an `if`, usually that your companion is in the active party. It plays once, and
  no base dialog is edited. Find target cues by searching the cue text in `blueprints.zip`. The compiler checks
  that the target is a `BlueprintCue`.

## Quests

```json
{"id": "x.quest", "Title": "...", "Description": "...", "CompletionText": "...",
 "objectives": {"find": {"Title": "...", "Description": "...", "next": ["return"]},
                "return": {"Title": "...", "finish_parent": true, "hidden": false}}}
```

- Objective ids are `<quest id>.obj.<key>`. `group` defaults to `CompanionQuests`, `type` to `Normal`, and
  `last_chapter` (after which the quest can't continue) to 5.
- Start with `{"$": "GiveObjective", "m_Objective": "@x.quest.obj.find"}`, and finish with `SetObjectiveStatus`
  (`Status: "Complete"` or `"Fail"`). Give an objective before you complete it.
- Test progress with `{"$": "ObjectiveStatus", "m_QuestObjective": "@...", "State": "None|Started|Completed|Failed"}`.

## Camp scenes

`{"id", "dialog": "@dialog", "owner": {"$": "PlayerCharacter"}, "if": [...], "do": [...], "chance": 100,
"not_on_global_map": false}` (the default is `true`: no scene during world-map rests) compiles to a `BlueprintCampingEncounter` that plays after a successful rest and
then removes itself. Queue it with `{"$": "AddCampingEncounter", "m_Encounter": "@id"}`, from an etude behind a
flag or from a dialog outcome. Pair conditions: `{"$": "CompanionInParty", "m_companion": "@x.unit",
"MatchWhenActive": true}`. In tests, `<prefix>_camp` lists the queued scenes and whether their conditions
pass, and `<prefix>_camp <id>` plays one directly.

## Companions

The companion sugar builds a unit the way Owlcat builds story companions. Read
[companions.md](companions.md) before writing one, and copy `content/example/companion.json`.

| Key | Meaning |
|---|---|
| `id`, `Name`, `Portrait` | Ids `<id>.unit`, `<id>.levels`, `<id>.build` (and `<id>.unit.portrait`) are generated |
| `body` | a game unit whose 3D prefab is borrowed (only the model) |
| `Gender`, `race` (`bp:HumanRace`...), `Alignment`, `voice` (`bp:PC_*_Barks`) | |
| `stats` | Base scores **before** racial bonuses, at most 18 each, 20–32 point-buy (as Owlcat's companions) |
| `race_stat` | Where a human or half-elf puts the racial +2 (default Constitution) |
| `start_level` | Level on creation (recruiting raises XP to the party's) |
| `levels` | An `AddClassLevels` spec, or a list of them for multiclass (`Levels` summing to 20). **This is the auto-level plan.** |
| `mythic` | The mythic `AddClassLevels` (10 ranks) |
| `deity`, `background` | Level-1 picks: `"bp:IomedaeFeature"`; `["bp:Backgrounds<Category>Selection", "bp:Background<Name>"]` |
| `equipment` | Slots `m_PrimaryHand`, `m_SecondaryHand`, `m_Armor`, ... and `quick: [...]` |
| `inventory` | Starting items |
| `dialog` | `"@dialog"`, opened on click |
| `homes` | `[{area: "bp:<Area>#BlueprintArea", loc: "loc:<name>", offset}]`: where the companion stands in a hub once the flag `<id>.recruited` is set. Unlock that flag in the recruit answer. The compiler creates the flag if your content doesn't. |
| `hub_fight` | `true` for a companion who fights inside a hub (rare) |
| `doll` | Dressable model: `{head, hair, beard, hair_color, skin, eyes, preset, equip, equip2}`; `{}` = race defaults |
| `build_version` | Bump when the build changes: saved companions are respecced to it on load |

In `levels.Selections`:
- `{"m_Selection": "bp:FighterFeatSelection", "m_Features": [...]}` lists, in the order the game should take
  them.
- `{"param": "bp:WeaponFocus", "weapon": "Greatsword"}` or `"school": "Evocation"` is a parametrized pick. List
  the feat itself in its parent selection too. Each param entry is used once.
- `"spells_from": "bp:Prebuild<Class>FeatureList"` copies a game prebuild's spell picks.

## Loading screens

`{"loading_screens": {"settings": {"hint_chance": 0.3, "picture_chance": 0.15}, "hints": [{"text", "flag"?,
"not_flag"?, "min_chapter"?}], "pictures": [{"image": "art/...png", "caption"?, gates...}]}}`.
- The runtime (`LoadingScreens.cs`) sometimes replaces the game's tip and picture. Pictures are shown only on
  local areas.
- Gates are checked against the state at the last area load, because the save being loaded can't be read
  yet. The first load after starting the game therefore always shows the game's own screen.
- Dev commands: `<prefix>_loading` lists the entries, and `<prefix>_loading tip|picture <n>` forces one.

## Patterns

- **Gold:** condition `{"$": "ItemsEnough", "Money": true, "Quantity": N, "m_ItemToCheck": null}`, action
  `{"$": "RemoveItemFromPlayer", "Money": true, "Quantity": N, "m_ItemToRemove": null}`.
- **Recruit:** an answer action `{"$": "Recruit", "AddToParty": true, "Recruited": [{"m_CompanionBlueprint":
  "@x.unit", "NPCUnit": {"$": "DialogFirstSpeaker"}}]}`.
- **Spawn once, retrying:** a `Conditional` on a "spawned" flag around a `Summon` whose `OnSummmon` sets the
  flag. Run it from an area-linked autostart etude, so a failed placement retries on the next load.
- **React now, not on the next area load:** act in the dialog itself, or `StartEtude` an etude (with
  `m_AllowActionStart: true`) whose trigger does the work.
- **A fight in a hub:** stand-ins until the fight starts, then summon the hostiles (`"hub_fight": true`) into a
  summon pool and `StartCombat` them. A `SummonPoolTrigger` on the pool reaching 0 marks the win.
- **Generated content:** for long, repetitive content (many banter pairs, many reactions), write a small
  script that emits the JSON and commit both the script and its output.

## Finding things in the game's data

- `data/blueprints-index.tsv` is guid, type, name. Grep it. With the game running, `bridge.py bp <terms>` searches
  an index the bridge builds in game (`bridge.py bp-index` once).
- `data/blueprints.zip` holds Owlcat's source. Read the nearest base-game equivalent of whatever you're making
  (a companion's unit and `*_FeatureList`, a camp encounter, a quest and its etudes, a hub's
  `*DefaultPosition` etudes) before writing yours.
- `decompiled/` holds the game's code, for what a component, condition or action actually does.
- Base-game items mostly follow a `*Standard` naming pattern (`BandedStandard`); masterwork weapons are
  `Masterwork<Weapon>`.
