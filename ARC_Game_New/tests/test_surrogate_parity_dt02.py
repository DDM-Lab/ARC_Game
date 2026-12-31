"""The surrogate reproduces Unity games played at the 0.2 s gym timestep.

The fixtures in tests/fixtures/sim_parity are held at 0.3 s (conftest.py sets ARC_GYM_FIXED_DELTA
for the whole process, and oracle.sim.MapSpec caches the timestep per process), so the games here,
recorded at the current default of 0.2 s, are checked in a subprocess with ARC_GYM_FIXED_DELTA=0.2.

tests/fixtures/sim_parity_dt02 holds rules + 15% random-basket games (seeds 8101-8103, explore
seed 1) captured with oracle.sim.capture on the Linux headless build of Oct 16 (82b3ffef, gym
timestep 0.2 s by default; the Unity log shows "fixedDelta":0.2 at every stop), harness v7.1
(every call of a turn runs past a refusal, stop_on_refusal false), Auton job 174904. Each must
match Unity at every stop (check) and call by call (check_calls).
"""
import glob
import os
import subprocess
import sys

import pytest

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
FIXTURES = sorted(glob.glob(os.path.join(ROOT, "tests", "fixtures", "sim_parity_dt02", "*.json.gz")))

_CHECK = """
import gzip, json, sys
from oracle.sim.parity import check, check_calls
fixture = json.load(gzip.open(sys.argv[1], "rt"))
out = {"check": check(fixture)}
if "calls" in fixture:
    out["check_calls"] = check_calls(fixture)
print(json.dumps(out, default=str))
sys.exit(1 if any(out.values()) else 0)
"""


@pytest.mark.parametrize("path", FIXTURES, ids=[os.path.basename(p)[:-8] for p in FIXTURES])
def test_surrogate_reproduces_dt02(path):
    env = dict(os.environ, ARC_GYM_FIXED_DELTA="0.2", PYTHONDONTWRITEBYTECODE="1",
               CORA_SCORE_WASTE="0")   # headless Unity never applies the GUI's waste term
    r = subprocess.run([sys.executable, "-c", _CHECK, path], cwd=ROOT, env=env,
                       capture_output=True, text=True, timeout=600)
    assert r.returncode == 0, (r.stdout + r.stderr)[-2000:]
