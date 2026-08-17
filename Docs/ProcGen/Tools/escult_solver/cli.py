"""CLI for the region-abstraction Escult solver.

Output schema is a strict superset of solve_esn_legacy.py's: every legacy
field is present with the same meaning; new fields are additive
(`algorithm`, `rayEscape`). `statesVisited` now counts expanded macro
states (regions/commitments), not per-cell micro states — expect it to be
orders of magnitude smaller for the same level.
"""
import argparse
import json
import os
import re
import sys

from .model import parse_esn, ParseError
from .search import solve
from .replay import parse_intent_steps, replay_intent
from .artifacts import build_level_json, build_solution_json, build_report_json

ALGORITHM = 'regions-dijkstra-v2'


def fail(msg):
    print(json.dumps({'ok': False, 'error': msg}, indent=2))
    sys.exit(1)


def main(argv=None):
    ap = argparse.ArgumentParser(description='Escult ESN reference solver (region abstraction)')
    ap.add_argument('--esn-path', required=True)
    ap.add_argument('--max-cost', type=int, default=30)
    ap.add_argument('--max-states', type=int, default=300000)
    ap.add_argument('--dijkstra', action='store_true',
                    help='disable the A* heuristic (blind uniform-cost search)')
    ap.add_argument('--no-segments', action='store_true',
                    help='disable the BRIDGE-SEGMENT macro (exact per-cell bridging)')
    ap.add_argument('--intent', default=None,
                    help='path to the designed solution (solution.json steps or '
                         'witness-string list) — replayed as the Tier-0 gate')
    ap.add_argument('--mode', choices=['replay', 'certify', 'full', 'emit'], default='full',
                    help="replay: intent gate only (O(steps), the designer inner loop); "
                         "certify/full: exact search (uses a valid intent as upper bound); "
                         "emit: certify, then mechanically write level.json/solution.json/"
                         "report.json next to the esn file (saves the agent from hand-"
                         "composing boilerplate JSON) — requires --intent, --tier")
    ap.add_argument('--tier', default=None, help='required for --mode emit')
    ap.add_argument('--name', default=None, help='artifact basename for --mode emit (default: esn filename stem)')
    ap.add_argument('--seed', type=int, default=0, help='seed field for level.json (--mode emit); 0 for hand-authored levels')
    args = ap.parse_args(argv)
    if args.mode == 'replay' and not args.intent:
        fail('--mode replay requires --intent')
    if args.mode == 'emit' and not (args.intent and args.tier):
        fail('--mode emit requires --intent and --tier')

    if not os.path.isfile(args.esn_path):
        fail(f'file not found: {args.esn_path}')
    with open(args.esn_path, encoding='utf-8-sig') as f:
        raw = f.read().splitlines()

    try:
        lv = parse_esn(raw)
    except ParseError as e:
        fail(str(e))

    out = {
        'ok': True,
        'file': os.path.abspath(args.esn_path),
        'bounds': {'w': lv.W, 'h': lv.H},
        'soulBudget': lv.souls,
        'gates': [g.id for g in lv.gates],
        'altars': [a.id for a in lv.altars],
        'doors': [d.id for d in lv.doors],
        'decoys': lv.decoys,
        'lint': lv.lints,
        'algorithm': ALGORITHM + ('-blind' if args.dijkstra else '-astar'),
        'mode': args.mode,
    }

    # ---- Tier 0: intent replay gate ----
    upper_bound = None
    if args.intent:
        if not os.path.isfile(args.intent):
            fail(f'intent file not found: {args.intent}')
        with open(args.intent, encoding='utf-8-sig') as f:
            try:
                steps = parse_intent_steps(json.load(f))
            except (ValueError, json.JSONDecodeError) as e:
                fail(f'cannot parse intent: {e}')
        rep = replay_intent(lv, steps)
        out['intent'] = rep
        if not rep['ok']:
            # pipeline contract: replay FAIL returns diagnostics to the
            # designer; certification does not run
            out['solvable'] = None
            out['verdictLevel'] = 'intent-rejected'
            out['error'] = (f"intent replay failed at step {rep['failedStep']} "
                            f"({rep['op']}): {rep['reason']}")
            print(json.dumps(out, indent=2))
            sys.exit(0)
        upper_bound = rep['cost']
        if args.mode == 'replay':
            out['solvable'] = True
            out['verdictLevel'] = 'replayed'          # V2 proven; minCost NOT certified
            out['intentCost'] = rep['cost']
            out['slack'] = lv.souls - rep['cost']     # upper-bound slack
            print(json.dumps(out, indent=2))
            return

    # ---- Tier 1: exact certification ----
    result = solve(lv, max_cost=args.max_cost, max_states=args.max_states,
                   use_heuristic=not args.dijkstra, segments=not args.no_segments,
                   upper_bound=upper_bound)
    out['solvable'] = result.solvable
    out['rayEscape'] = result.ray_escape
    out['verdictLevel'] = 'certified'
    if not result.solvable and upper_bound is None and result.error:
        # a state/cost-cap error without an intent upper bound is an
        # inconclusive search, not a proof of unsolvability
        out['verdictLevel'] = 'inconclusive'
        out['solvable'] = None
    if result.solvable:
        out['minCost'] = result.min_cost
        out['slack'] = lv.souls - result.min_cost
        out['witness'] = result.witness
        out['statesVisited'] = result.states_visited
        used = []
        for step in result.witness:
            m = re.match(r'^SACRIFICE_(.+)$', step)
            if m and m.group(1) not in used:
                used.append(m.group(1))
        out['altarsUsedInWitness'] = used
        out['unusedNonDecoyAltars'] = [a for a in lv.altar_ids_reading_order
                                       if a not in lv.decoys and a not in used]
        if upper_bound is not None:
            out['intentOptimal'] = result.min_cost == upper_bound
            if result.min_cost < upper_bound:
                # design-bypass counterexample: a cheaper solution exists
                out['cheaperThanIntent'] = upper_bound - result.min_cost
    else:
        # with a valid intent the level IS solvable; certification can only
        # have run out of search budget
        if upper_bound is not None:
            out['solvable'] = True
            out['verdictLevel'] = 'replayed'
            out['intentCost'] = upper_bound
        out['error'] = result.error
        out['statesVisited'] = result.states_visited

    if args.mode == 'emit':
        if not result.solvable:
            fail('cannot emit: exact certification did not succeed (verdictLevel is '
                 f'{out.get("verdictLevel")!r}, not "certified" with solvable=true) — '
                 'emit needs a real witness from exact search, not just a replayed upper '
                 'bound. Try raising --max-states, or fall back to hand-authoring the '
                 'artifacts for this level.')
        name = args.name or os.path.splitext(os.path.basename(args.esn_path))[0].split('.')[0]
        out_dir = os.path.dirname(os.path.abspath(args.esn_path))
        min_cost = result.min_cost
        witness = result.witness
        level_doc = build_level_json(lv, raw[:raw.index('') if '' in raw else len(raw)],
                                      name, args.tier, seed=args.seed)
        solution_doc = build_solution_json(lv, witness)
        report_doc = build_report_json(lv, args.tier, min_cost, witness,
                                        out.get('altarsUsedInWitness', []),
                                        out.get('unusedNonDecoyAltars', []),
                                        out.get('intentOptimal', False))
        paths = {}
        for suffix, doc in (('level.json', level_doc), ('solution.json', solution_doc), ('report.json', report_doc)):
            p = os.path.join(out_dir, f'{name}.{suffix}')
            with open(p, 'w', encoding='utf-8') as f:
                json.dump(doc, f, indent=2)
            paths[suffix] = p
        out['emitted'] = paths
        out['emittedVectors'] = report_doc['vectors']
        out['emitNote'] = ('Mechanically generated — REVIEW before trusting: D3 (trap depth) is '
                            'left null (needs a manual sprung-trap solver re-run if decoys exist), '
                            'V4 is left TODO (needs a manual witness-vs-intent diff, see '
                            'parity_undertow_tied_bypass), D6/D7/D9 are reasonable mechanical '
                            'approximations, not hand-verified.')
    print(json.dumps(out, indent=2))


if __name__ == '__main__':
    main()
