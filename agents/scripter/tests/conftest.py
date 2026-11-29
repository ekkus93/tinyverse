import sys
from pathlib import Path

# Make `import scripter` and `import tvagent` (the shared code in agents/)
# work when pytest runs from any directory.
HERE = Path(__file__).resolve()
for path in (HERE.parents[1], HERE.parents[2]):
    sys.path.insert(0, str(path))
