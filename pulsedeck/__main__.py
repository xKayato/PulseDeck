"""`python -m pulsedeck [--debug]` : lancement avec console (développement)."""

import sys

from .app import main

sys.exit(main())
