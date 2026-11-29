"""An example Tinyverse agent that writes Lua object scripts on request in chat."""

import sys as _sys
from pathlib import Path as _Path

# The code shared by the example agents lives in agents/tvagent/, next to
# this package's folder; make it importable however the scripter is started.
_AGENTS = str(_Path(__file__).resolve().parents[2])
if _AGENTS not in _sys.path:
    _sys.path.insert(0, _AGENTS)
