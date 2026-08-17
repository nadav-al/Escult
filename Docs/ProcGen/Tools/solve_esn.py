#!/usr/bin/env python3
"""
Reference solver for Escult Sketch Notation (ESN) levels — entry point.

The solver lives in the escult_solver/ package (region-abstraction exact
certifier; see the package docstrings). This wrapper keeps the historical
CLI contract so solve_esn.ps1 and the level-designer agent work unchanged:

  python solve_esn.py --esn-path <file> [--max-cost 30] [--max-states 300000]

The previous per-cell-move implementation is preserved verbatim as
solve_esn_legacy.py and serves as the differential-testing oracle
(fuzz_differential.py).
"""
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

from escult_solver.cli import main

if __name__ == '__main__':
    main()
