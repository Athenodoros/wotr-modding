"""E2E example: spawn the example companion, recruit him, check his build, run his quest and camp scene.

Needs the mod and WotrBridge deployed (python3 tools/deploy.py) and the game running (python3 tools/launch.py).
SAVE: the save file to load (any save with the party in a normal area). It defaults to the first save named
wotr_test_*. The test never picks one of the user's own saves by itself: ask them which one to use, or make a
wotr_test_ save (tools/bridge.py save wotr_test_start) from a point they agree on.
"""
import os
import sys

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "tools"))
import e2e  # noqa: E402

NAME = "Tobin Vael"


def test(t):
    save = e2e.env("SAVE")
    if not save:
        test_saves = [s["file"] for s in t.json("saves", "--json") if s["name"].startswith("wotr_test_")]
        t.check(test_saves, "no SAVE given and no wotr_test_* save exists: ask the user which save to use, then run "
                            "with SAVE=<file>.zks (it is only loaded, never written)")
        save = test_saves[0]
    t.step(f"loading {save}")
    t.load_save(save)
    t.step("spawning the companion")
    t.check(f"spawned example.unit" in t.console(f"{t.prefix}_spawn example.unit"), "spawn failed")

    t.step("recruiting")
    t.talk_to(NAME)
    t.answer_starting("\"Join us")
    t.finish_dialog()
    t.check(t.roster_state(NAME) == "InParty", f"{NAME} is {t.roster_state(NAME)}, expected InParty")
    t.check(t.flag("example.recruited") == "1", "recruited flag not set")

    t.step("simulating the build (levels 1-20, mythic 1-10)")
    sim = t.console(f"{t.prefix}_buildsim example")
    t.check("BUILD OK" in sim, "build simulation found problems:\n" + sim)

    t.step("quest, by its deterministic route (gold)")
    t.console(f"{t.prefix}_gold 100")
    t.talk_to(NAME)
    t.answer_starting("\"Something on your mind")
    t.answer_starting("\"Here, 50 gold")
    t.finish_dialog()
    t.check(t.flag("example.camp_queued") == "1", "quest outcome didn't run")
    t.step("camp scene")
    out = t.console(f"{t.prefix}_camp example.camp.letter_sent")
    t.check("played" in out, out)
    t.check(t.wait_for('s["mode"] == "dialog"', 20), "camp scene dialog didn't open")
    t.check("sealed reply" in t.cue_text(), "unexpected camp scene text: " + t.cue_text())
    t.finish_dialog()
    t.passed()


if __name__ == "__main__":
    e2e.main(test, "example")
