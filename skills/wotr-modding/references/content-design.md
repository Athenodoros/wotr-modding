# Content design

Correctness keeps a mod from breaking. What players will love is whether the world feels more alive:
characters with history and opinions, who remember what you did; quests with real choices and visible
consequences; scenes that react to the story. Give this as much effort as the engineering, and more than
feels necessary. A thin, generic version of a feature usually isn't worth shipping.

## Contents
- Work like a DM
- Fitting the world
- Learning the player's game from their saves
- Characters
- Quests
- Dialog
- Branches and player assumptions
- Skill checks and DCs
- Checklists for new content
- Reviews

## Work like a DM

- Start from the player's campaign. Which act are they in? What mythic path, party, choices and unfinished
  threads do they have? New content should hook into what they're experiencing now and pay off later.
- Pitch before building: a short design doc with each character's want, fear, secret and arc; the quest beats
  for each act; and how the player's choices change outcomes. Show it to the user. A dedicated "DM"
  subagent that owns the campaign design works well; give it the constraints (base game or DLC, the acts
  covered, what other mods touch).
- Plan the whole arc, not just the opening. A companion who joins in Act 2 should have something to say and do
  in Acts 3–5, react to the main story's turning points, and have an ending.
- Scope honestly. A smaller cast with full arcs beats a large one with introductions only. If you must cut,
  cut breadth, not depth.

## Fitting the world

New content should feel as if Owlcat could have written it.

- **Ground it in the setting.** Golarion's places, faiths, factions, history and the Worldwound crusade. Use
  public setting references to get facts right:
  - lore wikis such as PathfinderWiki and Archives of Nethys
  - Paizo's published adventures, especially the *Wrath of the Righteous* Adventure Path
  - setting books
  General tabletop resources (GM advice, side-quest design, NPC design) help with structure. Golarion and
  the Adventure Paths are Paizo's IP: write your own content in their setting, under Paizo's Community Use
  Policy, rather than reproducing their text.
- **Don't take from fan works.** No fan fiction, fan-made characters, or other modders' quests and characters
  without their authors' permission. Invent your own, informed by the official setting.
- **Match the game's tone and mechanics.** Read how the base game writes companions of a similar archetype,
  and how its quests are structured in `blueprints.zip`. Check that every class, archetype, deity, item, area
  and creature you name exists in the base game (or in the DLC the user owns, if the mod targets it).
- **Check lore claims.** Names of revolutions, gods' domains, which nations border which. Players who know
  the setting notice mistakes.

## Learning the player's game from their saves

If you're building for a specific player (the user or someone they know) and their saves are on this
machine, ask before reading them. Then read them offline: they're zips of JSON, so use `inspect_save.py`, or
read `player.json` and `party.json` directly. They show:
- the current act and area, the party, mythic progress, and companions met and lost
- which quests are finished, active or failed, and which major choices were made
- older and abandoned saves: a playthrough the player might want to resume, or parts of the game they haven't
  reached

Use this to hook content into their real situation, and to avoid writing scenes for moments they've already
passed. Never modify their saves, and treat what you read as private.

## Characters

- **Give every character a want, a contradiction and a voice.** Each line should sound like them and nobody
  else.
- **Put them in the world.** A character who talks about something should be somewhere you can find them. If
  a quest mentions freed prisoners, the prisoners appear in camp. If someone is "waiting at the gate", spawn
  them at the gate. A dialog-only quest with nothing on the map feels hollow.
- **Relationships with the base cast.** Banter with existing companions, opinions on the main story's
  characters, reactions at the act transitions. Ground them in each base companion's actual personality and
  arc.
- **Memory.** Flags that record what the player did should change later lines. A callback to an early choice
  is worth more than a new scene.
- **Arcs end.** A personal quest should change the character, and the ending should show it (a camp scene, a
  letter, a changed line in their chat).

## Quests

- **Several ways through**: talk, fight, sneak, pay, or use a companion's skills, each with its own texture.
  Class-specific routes (a [Paladin] or [Angel] option) should be bonuses on top of general solutions, not
  the only interesting path.
- **Size and place.** A personal quest of about 15 minutes in three beats works well. It should reveal more
  of the world and the character, without upstaging the main plot.
- **Let the party talk.** Other companions weighing in during your quest's dialogs is cheap and safe, because
  you own those dialogs, and it makes the party feel present.
- **Leads, a complication, a twist, a choice, a visible payoff.** Players should see the result in the
  world: someone appears in camp, a reward the character uses, a later scene that references it.
- **Stakes the player cares about.** Tie them to the companion's arc and to the crusade.
- **Never strand a quest.** Every skill check has a non-random fallback (gold, a companion, another approach),
  and failed checks loop back to the choices. A run of bad rolls must still reach an ending.
- **Catch-up versions.** If a player installs mid-campaign, they may be past a beat. Give late starters an
  entry point, and don't depend on a scene they can no longer reach.
- **Cover every act it spans**: where the quest-giver stands in each hub, and what happens if the player
  leaves halfway.

## Dialog

- Write the way the game writes: short cues, concrete detail, quoted speech with narration around it, three to
  five answers, and a clear "leave" option.
- Make answers distinct choices (attitude, approach, information), not three ways of saying yes.
- Use narration (`speaker: "none"`) for what the player sees, and keep it brief.
- After drafting, have a reviewer with no background read all the prose for clarity. Unclear pronouns,
  references the player can't know yet, and jokes that need context come up constantly.

## Branches and player assumptions

The mod can't know who the player is. Check every line for assumptions about:
- **mythic path**: none chosen yet, or a different one. Paths are chosen at specific points, can change later,
  and have their own story beats. Never call the player by a path's name, and never assume one, without an
  in-game check.
- class, race, gender, alignment, faith, romance and party composition
- story choices they may not have made, or made differently

For each, either gate the line with an **in-game condition** that matches how the base game gates the same
thing, or write a neutral version. To find the right condition, read how the base game gates its own
path-specific answers and cues (an answer labelled with a mythic path, a romance line, a class line), and copy
that. A feature that appears at a path's first ascension is not the same as having chosen the path.

A worked example, the Aeon path:
- `AeonFirstAscension` is a feature from the Act 1 ascension. It doesn't mean the path has been chosen.
- The path itself is the `MythicAeon` etude, chosen later.
- The base game labels its [Aeon] answers through its own `AeonUnlocked` check.
- Gate "you are an Aeon" lines on the chosen path, and use the game's own labelling for answers.

Look up the equivalents for each path the same way. Each
branch needs its own test, or at least a check that its gating holds on saves that shouldn't see it.

## Skill checks and DCs

Difficulty rises steeply through the game. A DC that's hard in Act 1 is trivial in Act 4. Don't use a single
number: measure what the base game does around your content.

```
python3 tools/dc_survey.py                  # per chapter
python3 tools/dc_survey.py --match Drezen   # around a location
```

Sample output from the base game's dialog checks (BlueprintCheck DCs, DC 0 excluded):

| Folder | Where | p25 | median | p75 |
|---|---|---|---|---|
| c0 | prologue | 10 | 11 | 12 |
| c1 | Act 1 | 13 | 15 | 16 |
| c2_vs | Act 2 | 20 | 23.5 | 30 |
| c3 | Act 3 | 25 | 26 | 30 |
| c4 | Act 4 | 32 | 37 | 39 |
| c5 | Act 5 | 28 | 35 | 40 |
| Companions | companion quests (all acts) | 25 | 28 | 32 |

How to use it:
- Pick the DC from the chapter where the check is met, and from the local folder if it has enough samples.
- Use the median for an ordinary check, p25 for something most parties should pass, and p75 for an
  impressive feat. Spread a quest's checks across different skills, so different parties shine.
- A quest that spans acts should scale. Give later stages their own checks, or gate DC variants on the
  chapter.
- Re-run the survey yourself rather than trusting the table, because game updates change it.
- Skill checks roll the party's best character, so a dedicated specialist passes most checks at their median.
  That's fine, as long as the fallback route exists for parties without one.

## Checklists for new content

**Any new character in the world**
- [ ] A reason to be where they are, and they're actually placed there (spawn, home, retry on failure).
- [ ] Faction set (not hostile by accident), name, portrait and voice.
- [ ] Their dialog has intro, revisit and after-states. Nothing breaks if the player walks away mid-way.

**Companion** (also [companions.md](companions.md))
- [ ] A want, a secret, an arc across every act they can be present in, and an ending.
- [ ] Recruitment that makes sense from where the player is now. A chat with something to say in each act.
- [ ] A personal quest with several routes and a visible payoff.
- [ ] Banter with base companions, and reactions to the main story's big moments.
- [ ] A home in every hub. A build that passes the simulator. Looks verified in screenshots.

**Quest**
- [ ] Hook, leads, complication, choice, payoff the player can see.
- [ ] At least two non-class-specific routes, plus a non-random fallback.
- [ ] Journal entries that read well and objectives given before they're completed.
- [ ] NPCs and set pieces placed in the world, and in the right part of multi-part areas.
- [ ] Every branch tested, deterministic routes in e2e.

**Dialog, banter and interjections**
- [ ] Every line checked for player assumptions, with in-game gates or neutral versions.
- [ ] Speakers who aren't on the map use a portrait-only speaker.
- [ ] Interjections fire once, only with the companion in the active party, and never in a dialog other mods
      are known to patch heavily, without a deliberate decision.
- [ ] A clarity review by a reader with no background.

**Camp scene**
- [ ] Conditions that make sense (who's in the party, which flags are set), `Chance: 100`, and removes itself.
- [ ] Queued from an etude or dialog outcome behind a flag, so it's queued once.

## Reviews

Use subagents as fresh eyes once a draft exists:
- **DM review:** is it interesting? Where are the flat spots, the missing payoffs, the cardboard characters?
- **Lore review:** does everything exist in the setting and the base game, and are the facts right?
- **Assumption review:** which lines assume things about the player or their choices?
- **Clarity review:** can a reader with no background follow every line?
Fold their findings in, and settle anything they flag as ambiguous yourself.
