"""Helpers for in-game end-to-end tests, driving the game through the WotrBridge dev mod. Standard library only.

A test is a plain Python script under tests/e2e/ that imports this module, e.g.:

    import e2e
    t = e2e.Test("recruit_example")
    t.load_save(e2e.env("SAVE", "Manual_4_....zks"))
    t.console(f"{t.prefix}_spawn example.unit")
    t.talk_to("Example Name")
    t.answer_starting("Join")
    t.finish_dialog()
    t.check(t.roster_state("Example Name") == "InParty", "not recruited")
    t.passed()

Run every test with tests/e2e/run_all.py. Each test should start from the main menu or any loaded save,
and leave no dialog open. Prefer deterministic dev commands (play a camp scene, spawn a unit, set a flag)
over slow random game paths, and keep one test for the real path.
"""
import json
import os
import subprocess
import sys
import time

TOOLS = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, TOOLS)
import wotr_env  # noqa: E402

BRIDGE = [sys.executable, os.path.join(TOOLS, "bridge.py")]


def env(name, default=None):
    return os.environ.get(name, default)


class Fail(Exception):
    pass


class Test:
    def __init__(self, name):
        self.name = name
        cfg = wotr_env.project()
        self.prefix = cfg["prefix"]
        self.root = cfg["root"]
        self.started = time.time()

    # ---- raw bridge ----
    def bridge(self, *args, check=True, timeout=600):
        r = subprocess.run(BRIDGE + [str(a) for a in args], capture_output=True, text=True, timeout=timeout)
        if check and r.returncode != 0:
            raise Fail(f"bridge {' '.join(map(str, args))}: {r.stderr.strip() or r.stdout.strip()}")
        return r.stdout

    def json(self, *args, **kw):
        return json.loads(self.bridge(*args, **kw))

    def state(self):
        return self.json("state", "--log", "0")

    def mode(self):
        return self.state().get("mode")

    def console(self, command):
        return self.bridge("console", command)

    def wait_for(self, expr, timeout=120):
        r = subprocess.run(BRIDGE + ["wait-for", expr, str(timeout)], capture_output=True, text=True)
        return r.returncode == 0

    def events_since(self, since):
        return self.json("events", since)["events"]

    def event_cursor(self):
        return self.json("events", 999999999)["next"]

    # ---- flow ----
    def step(self, message):
        """Print a progress line, so whoever watches a long run can see where it is."""
        print(f"[{self.name} {time.time() - self.started:.0f}s] {message}", flush=True)

    def check(self, cond, message):
        if not cond:
            raise Fail(message)

    def fail(self, message):
        raise Fail(message)

    def passed(self, note=""):
        print(f"PASS {self.name} ({time.time() - self.started:.0f}s){' ' + note if note else ''}")

    def load_save(self, save, area_name=None):
        """Load a save from the main menu or in game, then wait until play is possible."""
        self.check(self.wait_for('s["mode"] == "main_menu" or (not s["loading"] and s["area"] is not None)', 240),
                   "game never reached the main menu (is it stuck on the splash screen? bring it to the front)")
        self.clear_dialogs()
        from_menu = self.mode() == "main_menu"
        self.bridge("load", save)
        if from_menu:
            self.check(self.wait_for('s["loading"] or s["mode"] != "main_menu"', 60), f"{save} never started loading")
        self.check(self.wait_for('not s["loading"] and s["mode"] != "loading"', 400), f"{save} never finished loading")
        # A failed load drops back to the main menu without a message.
        self.check(self.mode() != "main_menu",
                   f"{save} failed to load and the game went back to the main menu. GameLog.txt names the cause; "
                   "'Failed to load blueprint by guid' means the save has seen a blueprint that no enabled mod "
                   "provides (often: it was made with another mod enabled)")
        time.sleep(2)
        if area_name:
            st = self.state()
            self.check((st.get("area") or {}).get("name") == area_name, f"expected area {area_name}, got {st.get('area')}")

    def clear_dialogs(self):
        """Close any open dialog (loading a save over an open dialog hangs the game)."""
        if self.mode() == "dialog":
            self.console("bridge_end_dialog")
            self.wait_for('s["mode"] != "dialog"', 10)

    def dialog(self):
        return self.state().get("dialog") or {}

    def cue_text(self):
        return (self.dialog().get("cue") or {}).get("text", "")

    def answer(self, index):
        return self.json("answer", index)

    def answer_starting(self, prefix, skip=5):
        """Pick the answer whose text starts with prefix, clicking through up to `skip` narration cues first."""
        d = self.dialog()
        for _ in range(skip + 1):
            answers = d.get("answers", [])
            for i, a in enumerate(answers):
                if a["text"].lstrip('"[').startswith(prefix.lstrip('"[')):
                    return self.answer(i)
            r = self.answer(0)
            d = r.get("dialog") or r
        raise Fail(f"no answer starting {prefix!r} (cue: {self.cue_text()[:80]!r})")

    def finish_dialog(self, max_steps=40):
        """Click through until the dialog closes: answer 0, or the last answer if a cue repeats (a looping hub
        dialog's last answer is usually 'leave')."""
        last = None
        for _ in range(max_steps):
            if self.mode() != "dialog":
                return
            d = self.dialog()
            cur = (d.get("cue") or {}).get("text", "")
            n = len(d.get("answers", []))
            self.bridge("answer", (n - 1) if (cur == last and n > 1) else 0, check=False)
            last = cur
            time.sleep(1)
        raise Fail("dialog never closed")

    def units(self, all_units=True):
        return self.json("units", "--all", "--json") if all_units else self.json("units", "--json")

    def unit(self, name):
        return next((u for u in self.units() if u["name"] == name), None)

    def talk_to(self, name):
        """Start the first dialog attached to the unit with this name (it must be in the loaded area)."""
        u = self.unit(name)
        self.check(u is not None, f"no unit named {name!r} in the area")
        self.check(u["dialogs"], f"{name} has no dialog")
        return self.json("start-dialog", u["dialogs"][0]["id"], u["id"])

    def roster_state(self, name):
        """InParty / Remote / Detached / Ex / ... for a character the player has, or 'missing'. Check the roster,
        not the party: in some hubs companions are detached and Party lists only the main character."""
        return next((r["state"] for r in self.state().get("roster", []) if r["name"] == name), "missing")

    def flag(self, flag_id):
        """Value of one of our flags ('locked' if never unlocked), via the mod's <prefix>_state command."""
        for line in self.console(f"{self.prefix}_state").splitlines():
            p = line.split()
            if len(p) >= 4 and p[0] == "flag" and p[1] == flag_id:
                return p[3]
        return None

    def settle(self, timeout=400):
        """Back to free exploration: click through dialogs, wait out cutscenes and loading."""
        end = time.time() + timeout
        while time.time() < end:
            if self.mode() == "dialog":
                self.finish_dialog()
            elif self.wait_for('s["mode"] == "exploring" and not s["loading"]', 3):
                return
        raise Fail(f"game never became idle (mode {self.mode()})")

    def rest(self):
        """A real rest (camp, night watch, camp-scene roll). Returns 'dialog' if a camp scene opened, else 'idle'."""
        self.settle()
        self.check("started=True" in self.console("bridge_rest"), "rest did not start")
        time.sleep(5)
        self.check(self.wait_for('s["mode"] == "dialog" or (s["mode"] == "exploring" and not s["loading"])', 400), "rest never finished")
        for _ in range(6):   # a camp scene can open a few seconds after the game first looks idle
            if self.mode() == "dialog":
                return "dialog"
            time.sleep(2)
        return "idle"

    def screenshot(self, name, scale=0.5):
        out = os.path.join(self.root, "build", "e2e", f"{self.name}-{name}.png")
        os.makedirs(os.path.dirname(out), exist_ok=True)
        self.bridge("screenshot", out, "--scale", scale)
        return out


def main(test_fn, name):
    """Run test_fn(Test) and exit 0/1 with a PASS/FAIL line."""
    t = Test(name)
    try:
        test_fn(t)
    except Fail as e:
        print(f"FAIL {name}: {e}")
        try:
            t.screenshot("fail")
        except Exception:
            pass
        sys.exit(1)
