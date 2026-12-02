# Companions

A companion is the most demanding thing to add. It needs:
- a unit
- a build that auto-levels cleanly from 1 to 20 and through mythic rank 10
- a model that shows gear
- a portrait and a voice
- a place to stand in every hub
- recruitment, chats, a personal quest and reactions

Much of this can be wrong while everything still "works" in a quick test. Players find the rest hours later.

## Contents
- How Owlcat builds story companions
- The auto-level plan
- Getting a good build
- Stats, deity, background
- Looks: model, doll, outfit, portrait, voice
- Homes in every hub
- Changing a released companion
- Verification checklist

## How Owlcat builds story companions

Read one before writing yours. `<Name>_Companion` is the unit and `<Name>_FeatureList` holds its build.
Look at both in `data/blueprints.zip`, and diff yours against several. The compiler's companion sugar mirrors
them:
- `ClassLevelLimit` (starting level), `MythicLevelLimit`, `UnitIsStoryCompanion` and `AllowDyingCondition`
  components
- `m_AddFacts` pointing at a feature that carries one `AddClassLevels` per class, plus the mythic one
- level 1 selections for **deity** (`DeitySelection`) and **background** (`BackgroundsBaseSelection` →
  category → background). Most base companions have both.
- `RaceStat`, set per companion
- the companion variant of mythic-path buffs, where the base companions use one (they differ from the
  player's)

The game's own prebuilt characters (`Prebuild<Class>FeatureList`) are also good references. They list
heritage selections for every race, so one build works for any race, and they include full spell picks
(`spells_from`).

## The auto-level plan

This is where the worst bugs hide. Verified in the game code (`AddClassLevels`, `LevelUpController`,
`UnitProgressionData`):

- **The plan for levels 2–20 is computed once, when the unit is created, and saved** (`m_LevelPlans`). Editing
  the blueprint later doesn't change an existing save's plan. Mythic plans are computed live.
- **One manual pick drops the whole remaining plan** (`LevelUpController.Commit` → `DropLevelPlans`). The
  restore copy isn't saved. So any slot the plan can't fill makes the player pick by hand, and that companion
  is off auto-level for good.
- In each selection, the game takes **the first entry in your list that is selectable now**. Order lists by
  the level each pick becomes legal, and in the order you want them.
- **Basic feats have no fallback.** An exhausted `BasicFeatSelection` list leaves an empty slot. Count the
  slots: a single-class character gets 10 by level 20, a human 11.
- **Every other selection falls back to its first legal option** (`selection.Items.FirstOrDefault(CanSelect)`)
  when your list has nothing selectable. That's how a rogue with 5 Strength ends up with a Strength-based talent:
  an advanced talent listed too early, and the selection's first entry taken instead.
- Mythic lists need 5 abilities and 5 feats for ranks 1–10.
- Level 1 is applied with prerequisites ignored, so an invalid level-1 pick goes in silently.
- On load, the game re-checks a saved plan and **silently drops picks that look unavailable**. A plan can lose
  entries in a save without any error.
- A plan only exists for player-faction units created with the plan holder (`LevelUpPlanUnitHolder`, added and
  removed around unit setup).
- Parametrized feats (Weapon Focus and the like) need the feat in the parent selection **and** a param entry.
  Each param entry is used once.
- Check weapon and shield feats against the equipped kit. For example, a tower shield has no bash weapon, so
  shield-bash feats are useless with one.

**Simulate every build** with `<prefix>_buildsim [id]` (the template's `CompanionBuilds.cs`). It creates the
companion fresh, levels it to 20 and mythic rank 10 along the plan, and fails on:
- an empty slot, an unfilled spell slot, or unspent skill or attribute points
- picks that aren't in your plan (game fallbacks)
- level-1 picks whose prerequisites fail
- a missing deity or background

It prints the picks per level, to compare with the intended build. It doesn't judge fit, so also check by
hand:
- each feat's key stat is at least 13
- weapon and shield feats suit the equipped kit
- the build makes sense for the character
The compiler rejects base stats above 18, and warns when the point-buy total is outside 20–32. Run it after every build change; the
example e2e test does. Other dev commands: `<prefix>_build [name]` shows the current picks, plan and doll;
`<prefix>_levelup <name> [n] [mythic]` levels along the plan; and `<prefix>_dropplan` simulates a manual pick.

## Getting a good build

Agents are bad at inventing WOTR builds from scratch. The rules interactions are deep, and community
knowledge is much better than reasoning from feat text. So:

- **Base each build on a well-received published build** (well-rated wiki and guide-site builds, popular
  Steam guides, long-running forum consensus) for the same class and archetype, adapted to the character.
  Cite the sources in the content's `_comment` and in your report.
- If no well-received level-by-level build exists for an archetype, say so to the user. Offer the closest
  documented option, or a stronger, better-documented archetype that fits the character. Don't ship a weak
  archetype on flavour alone without telling them. Community consensus also tells you which options are
  rated weak.
- Prefer single-class or simple multiclass plans. Auto-level handles them better, and players can read them.
- Builds must not depend on DLC the player may not own.
- Then verify in the game with the simulator. A published build can still fail the game's plan logic (list
  order, level gates).

## Stats, deity, background

- Base stats go **before** racial bonuses. Owlcat's companions use 20–32 points of point-buy, and never more
  than 18 in a base stat. Entering a final stat (say 19 or 20) double-counts the racial bonus and produces
  overpowered companions that players notice.
- Set `race_stat` for humans and half-elves, or their +2 goes to Constitution.
- Always give a deity (the game has an atheism option too) and a background. Players notice "None", and
  they lose its bonuses.

## Looks: model, doll, outfit, portrait, voice

- **A borrowed NPC prefab is static.** Its outfit is baked in, it doesn't show gear, and the inventory model
  doesn't animate. `UnitEntityData.CreateView` builds a dressable avatar only when the unit has
  `UnitPartDollData` with a `RacePreset`, as the player character and mercenaries do. The template's
  `CompanionCare.cs` gives each companion a doll (race and gender from the unit; head, hair, beard and colours
  from `doll`).
- Store head, hair and beard as **asset ids**, not indices: the index lists change with owned DLC. Use
  `<prefix>_doll <name> list` and `<prefix>_doll <name> head N hair N ...` to tune them in the game. It prints
  the ids to copy into content.
- Story companions don't wear their class outfit under armour unless `ForceUseClassEquipment` is set (saved
  with the unit). Without it, a doll shows bare legs. Some class outfits include hoods, as the base companions'
  do.
- Faces come from the race's base heads, so they won't match a painted portrait closely. Match hair, colouring
  and gear, and say so.
- Portraits: see [art.md](art.md). `voice` is a `PC_<Gender>_<Personality>_Barks` set.
- Screenshot the companion in the world, in the inventory with armour and helmet on and off, and on the
  character sheet (deity, background, class).

## Homes in every hub

- Once recruited, a companion who isn't in the active party should stand somewhere in the current hub.
  Otherwise their chats and quest hooks are unreachable.
- `homes: [{area, loc, offset}]` copies Owlcat's pattern: unhide, then translocate to a hub locator plus an
  offset, on each area load.
- **The crusade's hub moves between acts.** Give a home in each hub your companion can be in, and test each
  one. `<prefix>_where` reports each companion's distance from their home in the current area. A home in a
  part of a multi-part area that isn't loaded puts them in empty space, so check with a screenshot.

## Changing a released companion

Players' saves keep the old plan, picks, stats and looks. The template repairs them on load:
- `build_version`: bump it when the build changes. On load, in exploration only, `CompanionCare.cs` respecs any
  saved companion whose `<id>.build` flag is older, through the game's own respec commit
  (`UnitHelper.RespecOnCommit`), at the same XP and mythic XP. They come back on the new build, with a new
  plan, deity and background.
  - If the fresh unit comes out with **no class levels** (another mod interfering), it applies
    `AddClassLevels.LevelUp` itself, with the plan holder added around it, and resets a stale level cache.
  - It logs, once per session, every Harmony patch on the levelling path, so a player's log names the mod
    involved.
  - A failed rebuild leaves the companion as it was and doesn't block the doll.
- Test the repair on a save that reproduces the player's state:
  1. Make it with the old build.
  2. Level the companions to the player's level, with some picks taken by hand.
  3. Load it with the new build.
  `<prefix>_rebuild <name> simulate-noacl` reproduces the "no class levels" case.
- `inspect_save.py` reads a companion's picks, plan and deity from a player's save offline, so you know which
  repair applies before you write it.
- For picks the player wants to redo, the game has a `RespecCompanion` action (`ForFree`,
  `MatchPlayerXpExactly`). It can go in a companion's chat as a one-time "retrain" option.
- Tell players not to respec by hand (with other mods) while a repair is pending. A manual respec puts them on
  whatever they pick, and manual level-ups drop the plan again.

## Verification checklist (every companion change)

1. `<prefix>_buildsim`: BUILD OK for every companion.
2. A parity diff against several base-game companions. Every component, selection and field they have and
   yours lacks is either added or written down as a deliberate choice.
3. A text scan for player assumptions:
   - mythic path, class, race, gender, faith, alignment
   - story choices the player may not have made
   Every such line needs an in-game condition and a neutral alternative (see content-design.md).
4. Screenshots: world model, inventory with gear, character sheet.
5. Homes: in each act's hub.
6. Recruitment and chats in the e2e suite.
7. An update to a released companion: repair tested on an old-build save.
