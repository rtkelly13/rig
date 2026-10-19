"""Module entrypoint for python -m shared_utilities.agent_launcher."""

from __future__ import annotations

import sys

from shared_utilities.agent_launcher.cli import main

if __name__ == "__main__":
    sys.exit(main())
