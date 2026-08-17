#!/usr/bin/env python3
"""
Benchmark harness for the Escult ESN solver.

Runs a solver CLI (any script speaking the solve_esn.py contract: --esn-path,
--max-cost, --max-states, JSON on stdout) over every level under a root
directory, in parallel, and reports verdict / minCost / statesVisited / wall
time per level. Used to capture baselines and acceptance numbers for the
solver rewrite (see plan: replay gate -> exact certification).

Usage:
  python bench_solver.py [--solver solve_esn.py] [--levels-root ../../../Assets/ProcGen/Levels]
                         [--jobs 8] [--timeout 120] [--max-cost 30] [--max-states 300000]
                         [--label legacy] [--out bench_results/<label>.json]
"""
import argparse
import json
import os
import subprocess
import sys
import time
from concurrent.futures import ThreadPoolExecutor  # workers are subprocesses; threads are enough

HERE = os.path.dirname(os.path.abspath(__file__))


def find_levels(root):
    out = []
    for dirpath, _dirs, files in os.walk(root):
        for f in files:
            if f.endswith('.esn.txt'):
                out.append(os.path.join(dirpath, f))
    return sorted(out)


def run_one(python, solver, esn, max_cost, max_states, timeout, extra_args):
    cmd = [python, solver, '--esn-path', esn,
           '--max-cost', str(max_cost), '--max-states', str(max_states)] + extra_args
    t0 = time.perf_counter()
    row = {'level': os.path.basename(esn)[:-len('.esn.txt')], 'file': esn}
    try:
        p = subprocess.run(cmd, capture_output=True, text=True, timeout=timeout)
        row['seconds'] = round(time.perf_counter() - t0, 3)
        try:
            d = json.loads(p.stdout)
        except ValueError:
            row['verdict'] = 'CRASH'
            row['error'] = (p.stderr or p.stdout or '')[-400:]
            return row
        if not d.get('ok', False):
            row['verdict'] = 'PARSE-FAIL'
            row['error'] = d.get('error', '')
            return row
        if d.get('solvable'):
            row['verdict'] = 'SOLVABLE'
            row['minCost'] = d.get('minCost')
        else:
            err = d.get('error', '')
            # the contract distinguishes proven-unsolvable from gave-up
            row['verdict'] = 'INCONCLUSIVE' if 'state space exceeded' in err else 'UNSOLVABLE'
            if err:
                row['error'] = err
        row['statesVisited'] = d.get('statesVisited')
        return row
    except subprocess.TimeoutExpired:
        row['seconds'] = round(time.perf_counter() - t0, 3)
        row['verdict'] = 'TIMEOUT'
        return row


def main():
    ap = argparse.ArgumentParser(description='Escult solver benchmark harness')
    ap.add_argument('--solver', default=os.path.join(HERE, 'solve_esn.py'))
    ap.add_argument('--levels-root',
                    default=os.path.normpath(os.path.join(HERE, '..', '..', '..',
                                                          'Assets', 'ProcGen', 'Levels')))
    ap.add_argument('--jobs', type=int, default=min(8, os.cpu_count() or 1))
    ap.add_argument('--timeout', type=float, default=120.0)
    ap.add_argument('--max-cost', type=int, default=30)
    ap.add_argument('--max-states', type=int, default=300000)
    ap.add_argument('--label', default=None, help='name for this run (defaults to solver filename)')
    ap.add_argument('--out', default=None, help='write results JSON here '
                    '(default bench_results/<label>.json next to this script)')
    ap.add_argument('--extra-args', default='', help='extra args passed through to the solver')
    args = ap.parse_args()

    levels = find_levels(args.levels_root)
    if not levels:
        print(f'no .esn.txt levels under {args.levels_root}', file=sys.stderr)
        sys.exit(1)

    label = args.label or os.path.splitext(os.path.basename(args.solver))[0]
    extra = args.extra_args.split() if args.extra_args else []
    with ThreadPoolExecutor(max_workers=args.jobs) as pool:
        rows = list(pool.map(lambda e: run_one(sys.executable, args.solver, e,
                                               args.max_cost, args.max_states,
                                               args.timeout, extra), levels))

    widths = {'level': max(5, max(len(r['level']) for r in rows))}
    print(f"\n== bench: {label} · {len(rows)} levels · solver {os.path.basename(args.solver)} ==")
    print(f"{'level':<{widths['level']}}  {'verdict':<13} {'minCost':>7} {'states':>9} {'seconds':>8}")
    for r in rows:
        print(f"{r['level']:<{widths['level']}}  {r['verdict']:<13} "
              f"{str(r.get('minCost', '')):>7} {str(r.get('statesVisited', '')):>9} "
              f"{r.get('seconds', ''):>8}")
    bad = [r for r in rows if r['verdict'] in ('CRASH', 'PARSE-FAIL', 'TIMEOUT', 'INCONCLUSIVE')]
    print(f"\n{len(rows) - len(bad)}/{len(rows)} conclusive verdicts")
    for r in bad:
        print(f"  !! {r['level']}: {r['verdict']} {r.get('error', '')[:160]}")

    out = args.out or os.path.join(HERE, 'bench_results', f'{label}.json')
    os.makedirs(os.path.dirname(out), exist_ok=True)
    with open(out, 'w', encoding='utf-8') as f:
        json.dump({'label': label, 'solver': args.solver, 'maxCost': args.max_cost,
                   'maxStates': args.max_states, 'rows': rows}, f, indent=2)
    print(f'results written to {out}')


if __name__ == '__main__':
    main()
