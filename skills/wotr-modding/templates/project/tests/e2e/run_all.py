"""Run every tests/e2e/test_*.py in turn, closing any open dialog between tests. Exit 1 if any failed.

Long suites: watch the output as it runs, and look at the game (a screenshot) whenever a test seems slow;
a stuck test is as often a bug in the test or a base-game pop-up as a bug in the mod.
"""
import glob
import os
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
TOOLS = os.path.join(HERE, "..", "..", "tools")


def main(argv):
    only = set(argv)
    failed = []
    for path in sorted(glob.glob(os.path.join(HERE, "test_*.py"))):
        name = os.path.basename(path)[5:-3]
        if only and name not in only:
            continue
        subprocess.run([sys.executable, os.path.join(TOOLS, "bridge.py"), "console", "bridge_end_dialog"], capture_output=True)
        r = subprocess.run([sys.executable, path])
        if r.returncode != 0:
            failed.append(name)
        sys.stdout.flush()
    print("ALL PASS" if not failed else f"FAILED: {', '.join(failed)}")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
