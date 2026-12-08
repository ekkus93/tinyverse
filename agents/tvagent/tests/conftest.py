import sys
from pathlib import Path

# Make `import tvagent` (agents/) and the helpers next to this file
# (`import fake_peer`) work when pytest runs from any directory.
HERE = Path(__file__).resolve()
for path in (HERE.parent, HERE.parents[2]):
    sys.path.insert(0, str(path))
