# wotr-modding

An agent skill for making content mods for **Pathfinder: Wrath of the Righteous**: new companions, dialogs,
quests, camp scenes, interjections and loading screens, built with Owlcat's built-in mod loader and tested in
the real game by the agent itself.

It gives a coding agent (Claude Code, or any agent that reads Agent Skills or `AGENTS.md`):
- **What we learned the hard way:** engine quirks, save-breaking traps, how auto-level really works, and
  compatibility with popular mods.
- **Design guidance** for content that makes the world feel alive, not just technically correct.
- **Tools:**
  - a JSON → native blueprint compiler that validates against the game's own data
  - a dev-only test bridge that lets the agent drive the running game (load saves, talk, rest, take
    screenshots)
  - in-game end-to-end tests
  - a companion build simulator
  - offline save checkers
  - a project template with a small working example

You don't need to code to use it. You describe what you want, and the agent builds and tests it.

## Install

### Claude Code

In Claude Code, type:

```
/plugin marketplace add Athenodoros/wotr-modding
/plugin install wotr-modding@wotr-modding
```

Or from a terminal:

```bash
claude plugin marketplace add Athenodoros/wotr-modding
```

```bash
claude plugin install wotr-modding@wotr-modding
```

You can also paste this repository's link into Claude Code and ask it to install the skill. Then ask for
what you want, for example: *"Make me a new companion for Wrath of the Righteous: a dwarven priest who
joins in Act 2."*

To update: `/plugin marketplace update wotr-modding`.

### Other coding agents

The skill follows the open [Agent Skills](https://agentskills.io) format: `skills/wotr-modding/SKILL.md`
plus `references/`, `scripts/` and `templates/`. Point your agent at that folder, or copy it to wherever
your agent loads skills from. Agents that only read `AGENTS.md` can be pointed at this repository's
[AGENTS.md](AGENTS.md).

## What you need

- Pathfinder: Wrath of the Righteous, installed on the same computer as the agent
- Python 3
- The .NET SDK, to build the mod's code. The agent can walk you through installing it.
- For in-game testing: the agent must be able to start the game. The screen must be awake and unlocked when
  the game starts. Once it's running, tests carry on behind a locked screen.

It's tested on macOS with Steam. The Windows and Linux paths are written in but not yet tested. Reports and
fixes are welcome.

## What it will and won't do

- It reads the game's code and data **locally** to learn how things work. It never commits, publishes or ships
  them: they belong to Owlcat Games.
- It reads other mods' source to sort out compatibility, but never copies it.
- It never overwrites your saves. While testing, the game can only make saves named `wotr_test_*`.
- During development it turns on the game's cheat console and installs a test bridge. Both are dev-only. A
  release build includes neither.
  - **While the bridge is installed, the game only writes saves named `wotr_test_*`**, so don't play
    normally until it's gone.
  - The agent removes it with `python3 tools/deploy.py --remove-dev`; ask it to if you're unsure.

## Repository layout

```
.claude-plugin/          Claude Code plugin + marketplace manifests
skills/wotr-modding/
  SKILL.md               entry point for the agent
  references/            setup, engine quirks, content format, design, companions, testing, saves, shipping, art
  scripts/               the tools (Python, standard library only)
  templates/project/     what new_mod.py copies: C# bootstrap, dev bridge, example content, e2e tests
AGENTS.md                entry point for agents that don't load skills
```

## Contributing

Findings are the most valuable contribution: a quirk, a fix for a platform path, a better pattern. Add them
to the matching reference file with the cause, and how you confirmed it.

## Legal

This is an unofficial fan project, not affiliated with or endorsed by Owlcat Games or Paizo. *Pathfinder* is a
trademark of Paizo Inc. *Pathfinder: Wrath of the Righteous* is developed by Owlcat Games. The repository
contains no game code or game data. Code here is MIT-licensed (see [LICENSE](LICENSE)).
