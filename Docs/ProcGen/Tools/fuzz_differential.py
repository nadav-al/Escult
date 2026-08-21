#!/usr/bin/env python3
"""
Differential fuzzer: new region-abstraction solver vs the legacy per-cell
oracle (solve_esn_legacy.py).

Generates small random ESN levels (small enough that the legacy solver
terminates), runs both solvers in-process, and compares the certification
contract: `solvable` and `minCost`. Any mismatch dumps the level to
fuzz_failures/ for reproduction.

Known deliberate divergence (excluded from generation): gate initial=OPEN —
the legacy solver parses it but always starts every gate CLOSED; the new
solver honors it (ruleset section 5.1, matches C#). The fuzzer only emits
CLOSED gates.

FoldingFloor cells (lowercase glyphs) are generated occasionally too (plan
section 8.2.1), with wiring that mixes gate and floor targets on the same
altar. The legacy oracle (solve_esn_legacy.py) has no concept of FoldingFloor
and never will, so floor-bearing cases SKIP the legacy-oracle leg of
check_case and are validated only by the self-check: the new solver's
A*+segments mode vs its blind-exact mode (both FoldingFloor-aware) must
still agree — this is the automated regression check actually achievable
today for this mechanic (plan section 8.2 item 1).

Usage:
  python fuzz_differential.py [--cases 2000] [--seed 1] [--jobs 8]
"""
import argparse
import json
import os
import random
import sys
from concurrent.futures import ProcessPoolExecutor

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)

GATE_LETTERS = 'AB'
FLOOR_LETTERS = 'ab'


def gen_level(rng):
    w = rng.randint(7, 11)
    h = rng.randint(6, 9)
    grid = [['#'] * w for _ in range(h)]
    interior = [(x, y) for y in range(1, h - 1) for x in range(1, w - 1)]
    for x, y in interior:
        r = rng.random()
        grid[y][x] = '.' if r < 0.62 else ('~' if r < 0.85 else '#')

    def free_cells():
        return [(x, y) for x, y in interior if grid[y][x] == '.']

    def pit_cells():
        return [(x, y) for x, y in interior if grid[y][x] == '~']

    cells = free_cells()
    if len(cells) < 5:
        return None, False
    rng.shuffle(cells)
    gx, gy = cells.pop()
    grid[gy][gx] = '@'
    has_cat = rng.random() < 0.85
    if has_cat:
        cx, cy = cells.pop()
        grid[cy][cx] = 'C'
    dx, dy = cells.pop()
    grid[dy][dx] = 'O'

    legend = [f'souls: {rng.randint(1, 4)}']
    n_gates = rng.choice([0, 0, 1, 1, 2])
    gate_ids = []
    for gi in range(n_gates):
        gid = GATE_LETTERS[gi]
        # straight run of 1-3 cells on free ground
        if not cells:
            break
        x0, y0 = cells.pop()
        run = [(x0, y0)]
        horiz = rng.random() < 0.5
        for k in range(1, rng.randint(1, 3)):
            nx, ny = (x0 + k, y0) if horiz else (x0, y0 + k)
            if (nx, ny) in cells:
                cells.remove((nx, ny))
                run.append((nx, ny))
            else:
                break
        for x, y in run:
            grid[y][x] = gid
        gate_ids.append(gid)
        cfg = []
        if rng.random() < 0.5:
            cfg.append('initial=CLOSED')      # OPEN excluded: legacy ignores it
        if rng.random() < 0.35:
            cfg.append('over=PIT')
        if cfg:
            legend.append(f'{gid}: ' + ' '.join(cfg))

    # FoldingFloor cells (plan section 8.2.1): straight run of 1-3 cells on
    # existing pit terrain ('~'), mirroring the gate-generation pattern above
    # but consuming pit cells (FoldingFloor is always over Pit, no over=
    # attribute) instead of free ground.
    has_floor = False
    n_floors = rng.choice([0, 0, 0, 1, 1]) if rng.random() < 0.4 else 0
    floor_ids = []
    pits = pit_cells()
    for fi in range(n_floors):
        fid = FLOOR_LETTERS[fi]
        if not pits:
            break
        x0, y0 = pits.pop()
        run = [(x0, y0)]
        horiz = rng.random() < 0.5
        for k in range(1, rng.randint(1, 3)):
            nx, ny = (x0 + k, y0) if horiz else (x0, y0 + k)
            if (nx, ny) in pits:
                pits.remove((nx, ny))
                run.append((nx, ny))
            else:
                break
        for x, y in run:
            grid[y][x] = fid
        floor_ids.append(fid)
        has_floor = True
        if rng.random() < 0.5:
            legend.append(f'{fid}: initial=' + ('PIT' if rng.random() < 0.5 else 'FLOOR'))

    n_altars = rng.choice([0, 1, 1, 2]) if gate_ids or floor_ids or rng.random() < 0.3 else 0
    for ai in range(n_altars):
        if not cells:
            break
        aid = str(ai + 1)
        x, y = cells.pop()
        grid[y][x] = aid
        # mixed gate/floor wiring on the same altar (plan section 8.2.1)
        pool = list(gate_ids) + list(floor_ids)
        if pool and rng.random() < 0.85:
            k = rng.randint(1, len(pool))
            targets = rng.sample(pool, k)
            legend.append(f'{aid} -> ' + ', '.join(targets))

    canvas = [''.join(row) for row in grid]
    esn = '\n'.join(canvas) + '\n\n' + '\n'.join(legend) + '\n'
    return esn, has_floor


def run_new(esn_text, max_states, use_heuristic, segments):
    from escult_solver.model import parse_esn, ParseError
    from escult_solver.search import solve
    try:
        lv = parse_esn(esn_text.splitlines())
    except ParseError as e:
        return {'parse_fail': str(e)}
    r = solve(lv, max_cost=30, max_states=max_states,
              use_heuristic=use_heuristic, segments=segments)
    return {'solvable': r.solvable, 'minCost': r.min_cost if r.solvable else None,
            'error': r.error, 'states': r.states_visited}


def run_legacy(esn_text, max_states, tmpdir, tag):
    """Legacy solver is a script with a main(); run it via subprocess."""
    import subprocess
    p = os.path.join(tmpdir, f'fuzz_{tag}.esn.txt')
    with open(p, 'w', encoding='utf-8') as f:
        f.write(esn_text)
    try:
        out = subprocess.run(
            [sys.executable, os.path.join(HERE, 'solve_esn_legacy.py'),
             '--esn-path', p, '--max-cost', '30', '--max-states', str(max_states)],
            capture_output=True, text=True, timeout=120)
        d = json.loads(out.stdout)
    except Exception as e:                     # noqa: BLE001 - report any breakage as a case failure
        return {'parse_fail': f'legacy crash: {e}'}
    finally:
        try:
            os.remove(p)
        except OSError:
            pass
    if not d.get('ok', False):
        return {'parse_fail': d.get('error', '?')}
    err = d.get('error', '')
    return {'solvable': d.get('solvable', False),
            'minCost': d.get('minCost') if d.get('solvable') else None,
            'error': err, 'states': d.get('statesVisited')}


def check_case(seed_and_opts):
    seed, max_states, tmpdir = seed_and_opts
    rng = random.Random(seed)
    esn, has_floor = gen_level(rng)
    if esn is None:
        return ('skip', seed, None)
    # production config (A* + segment macro) vs pure-exact M1 baseline
    new = run_new(esn, max_states, use_heuristic=True, segments=True)
    blind = run_new(esn, max_states, use_heuristic=False, segments=False)
    if ('parse_fail' in new) != ('parse_fail' in blind) or \
            ('parse_fail' not in new and
             (new['solvable'], new['minCost']) != (blind['solvable'], blind['minCost'])):
        return ('mismatch', seed, {'esn': esn, 'new': new, 'old': blind,
                                   'reason': 'astar+segments vs exact-baseline self-mismatch'})
    if has_floor:
        # The legacy oracle has no concept of FoldingFloor and never will
        # (plan section 8.2 item 1) — the self-check above (both NEW-solver
        # modes, both FoldingFloor-aware) is the whole check for these cases.
        return ('ok', seed, None)
    old = run_legacy(esn, max_states, tmpdir, seed)
    npf, opf = 'parse_fail' in new, 'parse_fail' in old
    if npf or opf:
        if npf and opf:
            return ('skip', seed, None)        # both refuse: fine
        return ('mismatch', seed, {'esn': esn, 'new': new, 'old': old,
                                   'reason': 'one solver failed to parse'})
    o_gaveup = old.get('error') and 'state space exceeded' in old['error']
    n_gaveup = new.get('error') and 'state space exceeded' in new['error']
    if o_gaveup or n_gaveup:
        return ('inconclusive', seed, {'new_gaveup': bool(n_gaveup), 'old_gaveup': bool(o_gaveup)})
    if new['solvable'] != old['solvable'] or new['minCost'] != old['minCost']:
        return ('mismatch', seed, {'esn': esn, 'new': new, 'old': old,
                                   'reason': 'verdict/minCost differ'})
    return ('ok', seed, None)


def main():
    ap = argparse.ArgumentParser(description='differential fuzzer: new solver vs legacy oracle')
    ap.add_argument('--cases', type=int, default=2000)
    ap.add_argument('--seed', type=int, default=1)
    ap.add_argument('--jobs', type=int, default=max(1, (os.cpu_count() or 2) - 1))
    ap.add_argument('--max-states', type=int, default=250000)
    args = ap.parse_args()

    faildir = os.path.join(HERE, 'fuzz_failures')
    tmpdir = os.environ.get('TEMP', HERE)
    seeds = [(args.seed * 1000003 + i, args.max_states, tmpdir) for i in range(args.cases)]

    counts = {'ok': 0, 'skip': 0, 'inconclusive': 0, 'mismatch': 0}
    new_gaveup = 0
    failures = []
    with ProcessPoolExecutor(max_workers=args.jobs) as pool:
        for kind, seed, info in pool.map(check_case, seeds, chunksize=8):
            counts[kind] += 1
            if kind == 'inconclusive' and info and info.get('new_gaveup'):
                new_gaveup += 1
            if kind == 'mismatch':
                failures.append((seed, info))
                if len(failures) <= 20:
                    os.makedirs(faildir, exist_ok=True)
                    base = os.path.join(faildir, f'case_{seed}')
                    with open(base + '.esn.txt', 'w', encoding='utf-8') as f:
                        f.write(info['esn'])
                    with open(base + '.diff.json', 'w', encoding='utf-8') as f:
                        json.dump({'new': info['new'], 'old': info['old'],
                                   'reason': info['reason']}, f, indent=2)

    total = sum(counts.values())
    print(f"cases: {total}  ok: {counts['ok']}  skip: {counts['skip']}  "
          f"inconclusive(oracle gave up): {counts['inconclusive']}  mismatch: {counts['mismatch']}")
    if new_gaveup:
        print(f'WARNING: new solver itself gave up on {new_gaveup} cases')
    if failures:
        print(f'FAILURES dumped to {faildir} (first 20)')
        for seed, info in failures[:5]:
            print(f'  seed {seed}: {info["reason"]}  new={info["new"]}  old={info["old"]}')
        sys.exit(1)
    print('differential: GREEN')


if __name__ == '__main__':
    main()
