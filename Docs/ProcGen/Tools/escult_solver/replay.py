"""Intent replay gate (Tier 0 of the certification pipeline).

Replays the designer's intended solution against the ruleset in O(steps).
A valid replay proves solvability with ZERO search and yields a verified
upper bound for the exact certifier. A failed replay returns a
machine-readable diagnostic (step index, violated precondition, state
summary) for the designer to fix — the solver never auto-repairs.

Tolerant input: MOVE steps are optional pins (validated against free-move
reachability when present); commitment steps auto-position the actor
inside its current region when unpinned. Two formats are accepted:
  - solution.json step objects: {"op": "MOVE", "actor": "CAT", "to": [x,y]},
    {"op": "SACRIFICE", "altar": "1"}, {"op": "BRIDGE", "cell": [x,y]},
    {"op": "THROW", "dir": "E"}, {"op": "PICKUP"}, {"op": "DROP"}, {"op": "EXIT"}
  - legacy witness strings: "MOVE_GIRL:x,y", "SACRIFICE_1", "THROW_E",
    "THROW_E(pit)", "BRIDGE_x,y", "PICKUP", "DROP"
"""
from .model import TER_P, DIRS
from .layers import LayerCache, RayCache, RAY_ESCAPE, RAY_ILLEGAL


def parse_intent_steps(data):
    """Normalize either accepted format to a list of step dicts."""
    if isinstance(data, dict):
        data = data.get('steps', [])
    steps = []
    for s in data:
        if isinstance(s, dict):
            steps.append(dict(s))
            continue
        if not isinstance(s, str):
            raise ValueError(f'unrecognized intent step: {s!r}')
        if s.startswith('MOVE_GIRL:') or s.startswith('MOVE_CAT:'):
            actor = 'GIRL' if s.startswith('MOVE_GIRL:') else 'CAT'
            x, y = s.split(':', 1)[1].split(',')
            steps.append({'op': 'MOVE', 'actor': actor, 'to': [int(x), int(y)]})
        elif s.startswith('SACRIFICE_'):
            steps.append({'op': 'SACRIFICE', 'altar': s[len('SACRIFICE_'):]})
        elif s.startswith('BRIDGE_'):
            x, y = s[len('BRIDGE_'):].split(',')
            steps.append({'op': 'BRIDGE', 'cell': [int(x), int(y)]})
        elif s.startswith('THROW_'):
            d = s[len('THROW_'):]
            if d.endswith('(pit)'):
                d = d[:-len('(pit)')]
            steps.append({'op': 'THROW', 'dir': d})
        elif s in ('PICKUP', 'DROP', 'EXIT'):
            steps.append({'op': s})
        else:
            raise ValueError(f'unrecognized intent step: {s!r}')
    return steps


class _Replay:
    def __init__(self, level):
        self.lv = level
        self.layers = LayerCache(level)
        self.rays = RayCache(level)
        self.girl = level.girl
        self.cat = level.cat if level.cat >= 0 else None    # cell | 'HELD' | 'DEAD' | None
        self.souls = level.souls
        self.gmask = level.initial_gate_mask
        self.fmask = level.initial_floor_mask
        self.bridges = 0
        self.spent = 0

    # -- helpers ---------------------------------------------------------
    def layer(self):
        return self.layers.layer(self.gmask, self.fmask, self.bridges)

    def state_summary(self):
        lv = self.lv
        cat = self.cat
        if isinstance(cat, int):
            cat = lv.cell_name(cat)
        return {
            'girl': lv.cell_name(self.girl),
            'cat': cat,
            'souls': self.souls,
            'gates': {g.id: ('OPEN' if (self.gmask >> gi) & 1 else 'CLOSED')
                      for gi, g in enumerate(lv.gates)},
            'floors': {f.id: ('FLOOR' if (self.fmask >> fi) & 1 else 'PIT')
                       for fi, f in enumerate(lv.floors)},
            'bridges': [lv.cell_name(c) for c in range(lv.N) if (self.bridges >> c) & 1],
        }

    def _region_cells(self, cell):
        lay = self.layer()
        if lay.is_walk(cell):
            return lay.regions[lay.comp[cell]]
        return [cell]                        # limbo: stuck on a closed-gate cell

    def _reachable(self, frm, to):
        lay = self.layer()
        if lay.is_walk(frm):
            return lay.is_walk(to) and lay.comp[frm] == lay.comp[to]
        # limbo: may step to an adjacent walkable cell's region
        if not lay.is_walk(to):
            return to == frm
        return any(lay.is_walk(n) and lay.comp[n] == lay.comp[to]
                   for n in self.lv.neighbors[frm])

    def _cat_stand_for(self, target_cell):
        """A cell adjacent to target_cell the cat can reach, or None."""
        lay = self.layer()
        cand = sorted(n for n in self.lv.neighbors[target_cell]
                      if self._reachable(self.cat, n) or n == self.cat)
        return cand[0] if cand else None

    # -- ops -------------------------------------------------------------
    def apply(self, s):
        """Returns None on success, or a failure reason string."""
        lv = self.lv
        op = s.get('op', '').upper()
        if op == 'MOVE':
            actor = s.get('actor', 'GIRL').upper()
            to = s.get('to')
            if not to:
                return "MOVE step has no 'to' cell"
            cell = lv.idx(int(to[0]), int(to[1]))
            if actor == 'GIRL':
                if not self._reachable(self.girl, cell):
                    return (f'girl cannot reach {lv.cell_name(cell)} from '
                            f'{lv.cell_name(self.girl)} (not walkable or different region)')
                self.girl = cell
            else:
                if not isinstance(self.cat, int):
                    return f'cat is {self.cat}, cannot MOVE'
                if not self._reachable(self.cat, cell):
                    return (f'cat cannot reach {lv.cell_name(cell)} from '
                            f'{lv.cell_name(self.cat)} (not walkable or different region)')
                self.cat = cell
            return None

        if op == 'PICKUP':
            if not isinstance(self.cat, int):
                return f'cat is {self.cat}, cannot PICKUP'
            lay = self.layer()
            if lay.is_walk(self.cat):
                if not self._reachable(self.girl, self.cat):
                    return 'girl and cat are in different regions'
                self.girl = self.cat
            else:                            # limbo cat: girl stands adjacent
                adj = sorted(n for n in lv.neighbors[self.cat]
                             if self._reachable(self.girl, n))
                if not adj:
                    return 'cat is inside a closed gate and girl cannot reach an adjacent cell'
                self.girl = adj[0]
            self.cat = 'HELD'
            return None

        if op == 'DROP':
            if self.cat != 'HELD':
                return 'cat is not held'
            self.cat = self.girl
            return None

        if op == 'THROW':
            if self.cat != 'HELD':
                return 'cat is not held'
            d = s.get('dir', '').upper()
            if d not in DIRS:
                return f"THROW has invalid dir {s.get('dir')!r}"
            tables = self.rays.rays(self.gmask)
            land = tables[DIRS.index(d)][self.girl]
            if land == RAY_ESCAPE:
                return f'throw ray {d} from {lv.cell_name(self.girl)} never terminates (V1 violation)'
            if land == RAY_ILLEGAL:
                return f'throw ray {d} from {lv.cell_name(self.girl)} lands on an altar (illegal)'
            want = s.get('lands')
            if want and lv.idx(int(want[0]), int(want[1])) != land:
                return (f'throw {d} from {lv.cell_name(self.girl)} lands at '
                        f'{lv.cell_name(land)}, intent claims {want[0]},{want[1]}')
            lay = self.layer()
            if lay.is_walk(land):
                self.cat = land
            elif lv.terrain[land] == TER_P and not ((self.bridges >> land) & 1):
                if self.souls < 1:
                    return 'pit-landing throw with no souls left'
                self.souls -= 1
                self.spent += 1
                self.cat = 'DEAD' if self.souls == 0 else self.girl
            else:
                return f'throw {d} lands on unusable cell {lv.cell_name(land)}'
            return None

        if op == 'SACRIFICE':
            aid = str(s.get('altar', ''))
            altar = next((a for a in lv.altars if a.id == aid), None)
            if altar is None:
                return f'unknown altar {aid!r}'
            if not isinstance(self.cat, int):
                return f'cat is {self.cat}, cannot SACRIFICE'
            if self.souls < 1:
                return 'no souls left'
            stand = self.cat if altar.cell in lv.neighbors[self.cat] else self._cat_stand_for(altar.cell)
            if stand is None:
                return (f"cat cannot reach any cell adjacent to altar {aid} "
                        f"from {lv.cell_name(self.cat)}")
            wired = 0
            for t in altar.targets:
                wired |= lv.gate_cell_masks[t]
            wired_floor = 0
            for t in altar.floor_targets:
                wired_floor |= lv.floor_cell_masks[t]
            # V8 anti-crush, extended to FoldingFloor cells for BOTH characters
            # (option (a), plan section 1/5.4/5.6 reviewer correction #1): unlike
            # a gate closing under the cat (legal "limbo"), a FoldingFloor cell
            # the cat itself is standing on must never be allowed to fold under
            # it — same rule search.py's `stands` filtering already enforces.
            # A permanently-bridged cell is exempted (player correction,
            # 2026-08-17): it's ordinary safe ground now, never touched by
            # SetOpen again, so standing on it carries no crush risk.
            if (wired_floor >> stand) & 1 and not ((self.bridges >> stand) & 1):
                return (f'V8 anti-crush: cat would be standing on FoldingFloor cell wired to '
                        f'altar {aid} when it fires — crush-blocked (cat side)')
            girl = self.girl
            girl_wired = wired | (wired_floor & ~self.bridges)
            if (girl_wired >> girl) & 1:                 # V8: auto-reposition if possible
                cand = sorted(c for c in self._region_cells(girl)
                              if not ((girl_wired >> c) & 1))
                if not cand:
                    return (f'V8 anti-crush: girl is standing on a gate/floor wired to altar {aid} '
                            'and her region has no free cell')
                girl = cand[0]
            self.cat = stand
            self.girl = girl
            for t in altar.targets:
                self.gmask ^= 1 << t
            for t in altar.floor_targets:
                self.fmask ^= 1 << t
            self.souls -= 1
            self.spent += 1
            if self.souls == 0:
                self.cat = 'DEAD'
            return None

        if op == 'BRIDGE':
            cell = s.get('cell')
            if not cell:
                return "BRIDGE step has no 'cell'"
            p = lv.idx(int(cell[0]), int(cell[1]))
            if not isinstance(self.cat, int):
                return f'cat is {self.cat}, cannot BRIDGE'
            if self.souls < 1:
                return 'no souls left'
            if lv.terrain[p] != TER_P:
                return f'{lv.cell_name(p)} is not a pit cell'
            if (self.bridges >> p) & 1:
                return f'{lv.cell_name(p)} is already bridged'
            lay = self.layer()
            if (lay.closed_cells >> p) & 1:
                return f'{lv.cell_name(p)} is covered by a CLOSED gate'
            # FoldingFloor cells are bridgeable under the exact same rule as ordinary pit
            # (player correction, 2026-08-17 — supersedes the original "never bridgeable"
            # design). The one extra wrinkle: a currently-OPEN floor cell is solid ground
            # right now, not a pit — mirrors the engine's hellMap.HasTile gate.
            if lv.floor_at[p] >= 0 and lay.is_walk(p):
                return (f'{lv.cell_name(p)} is a FoldingFloor cell currently in FLOOR '
                         '(open) state — not a pit right now, cannot BRIDGE it')
            stand = self.cat if p in lv.neighbors[self.cat] else self._cat_stand_for(p)
            if stand is None:
                return f'cat cannot reach any cell adjacent to {lv.cell_name(p)}'
            self.cat = stand
            self.bridges |= 1 << p
            self.souls -= 1
            self.spent += 1
            if self.souls == 0:
                self.cat = 'DEAD'
            return None

        if op == 'EXIT':
            lay = self.layer()
            cells = self._region_cells(self.girl)
            for d in lv.doors:
                for n in lv.neighbors[d.cell]:
                    if lay.is_walk(n) and n in set(cells):
                        self.girl = n
                        return 'WIN'
            return 'girl cannot reach any cell adjacent to a door'

        return f'unknown op {op!r}'


def replay_intent(level, steps):
    """Replay intent steps. Returns a dict:
    ok=True: {'ok', 'cost', 'soulsLeft', 'steps'} — solvability proven.
    ok=False: {'ok', 'failedStep', 'op', 'reason', 'state'} — designer diagnostics.
    """
    rp = _Replay(level)
    won = False
    for i, s in enumerate(steps):
        r = rp.apply(s)
        if r == 'WIN':
            won = True
            break
        if r is not None:
            return {'ok': False, 'failedStep': i, 'op': s.get('op'),
                    'reason': r, 'state': rp.state_summary()}
    if not won:
        # tolerate a missing final EXIT
        r = rp.apply({'op': 'EXIT'})
        if r != 'WIN':
            return {'ok': False, 'failedStep': len(steps), 'op': 'EXIT',
                    'reason': 'intent ends without reaching the door: ' + str(r),
                    'state': rp.state_summary()}
    return {'ok': True, 'cost': rp.spent, 'soulsLeft': rp.souls}
