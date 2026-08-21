"""Exact solver over region-abstracted commitment states.

State key: (girl_region, cat_token, gate_mask, floor_mask, bridges)
  girl_region : canonical region id (min cell) of the girl's region
  cat_token   : region id (int >= 0) when on ground, CAT_HELD, CAT_DEAD,
                CAT_ABSENT, or ('L', cell) when in "limbo" — standing on a
                cell a sacrifice just closed a gate over (legal per ruleset:
                only the GIRL is interlocked, so the legacy solver allows the
                cat to fire from a wired cell; it may then be inside a closed
                gate and can only step out to adjacent walkable cells)
  gate_mask   : int bitset, bit=1 means gate OPEN
  floor_mask  : int bitset, bit=1 means FoldingFloor cell currently FLOOR (open)
                — a separate, orthogonal bitmask from gate_mask (never merged: a
                FoldingFloor cell is never a ray/BRIDGE blocker in either state,
                see FoldingFloor_Implementation_Plan.md section 5.1)
  bridges     : int bitset of bridged pit cells (may include FoldingFloor cells since the
                2026-08-17 player correction — a bridged FoldingFloor cell is a permanent,
                ordinary bridge, exactly like bridged non-floor pit)

Souls are NOT in the key: the search metric is souls spent, so the first
settlement of a key has minimal spend = maximal remaining souls, and any
later arrival is dominated (every action legal with fewer souls is legal
with more, with an equal-or-better successor).

Free moves never appear as states — they are absorbed into regions
(layers.py); successors exist only at commitment points: PICKUP, DROP,
THROW, SACRIFICE, BRIDGE, and the win check (girl region adjacent to a
door). Witness steps use the legacy string format (MOVE_GIRL:x,y, PICKUP,
DROP, THROW_E, THROW_E(pit), SACRIFICE_1, BRIDGE_x,y).
"""
import heapq

from .model import TER_G, TER_P, DIRS
from .layers import LayerCache, RayCache, RAY_ESCAPE, RAY_ILLEGAL
from .heuristic import Heuristic

CAT_HELD = -1
CAT_DEAD = -2
CAT_ABSENT = -3


class Result:
    def __init__(self):
        self.solvable = False
        self.min_cost = -1
        self.witness = []
        self.states_visited = 0
        self.ray_escape = False
        self.error = None


class _Ctx:
    def __init__(self, level, segments=True):
        self.level = level
        self.layers = LayerCache(level)
        self.rays = RayCache(level)
        self.ray_escape = False
        self.segments = segments
        self._ray_useful_static = None       # bitset: pit cells with a G-landing ray under SOME mask
        self._layer_useful = {}              # (gate_mask, floor_mask, bridges) -> bitset of useful pit cells

    def ray_useful_static(self):
        """Pit cells from which, under at least one gate mask, some throw ray
        lands on ground terrain. Union over all 2^G masks (sound for any
        future mask); over-approximates to 'all pit cells' past 8 gates."""
        if self._ray_useful_static is not None:
            return self._ray_useful_static
        lv = self.level
        useful = 0
        n_gates = len(lv.gates)
        if n_gates > 8:
            for c in range(lv.N):
                if lv.terrain[c] == TER_P:
                    useful |= 1 << c
        else:
            for mask in range(1 << n_gates):
                tables = self.rays.rays(mask)
                for c in range(lv.N):
                    if lv.terrain[c] != TER_P or ((useful >> c) & 1):
                        continue
                    for di in range(4):
                        land = tables[di][c]
                        if land >= 0 and lv.terrain[land] == TER_G:
                            useful |= 1 << c
                            break
        self._ray_useful_static = useful
        return useful


def _cat_cells(ctx, lay, cat):
    """Concrete cells the cat can stand on for adjacency checks, plus its
    canonical 'current' cell for witness MOVE_CAT emission."""
    if isinstance(cat, int) and cat >= 0:
        return lay.regions[cat], cat
    if isinstance(cat, tuple):          # limbo
        return [cat[1]], cat[1]
    return None, None


def _normalize_cat(lay, cell):
    """Ground cat at `cell` -> canonical token for this layer."""
    if lay.is_walk(cell):
        return lay.comp[cell]
    return ('L', cell)


def expand(ctx, key, souls):
    """Yield (cost, steps, new_key) successor edges, deduped per target."""
    lv = ctx.level
    girl, cat, gmask, fmask, br = key
    lay = ctx.layers.layer(gmask, fmask, br)
    girl_cells = lay.regions[girl]
    girl_set = set(girl_cells)
    edges = {}

    def emit(cost, steps, nkey):
        k = (nkey, cost)
        if k not in edges:
            edges[k] = (cost, steps, nkey)

    cat_cells, cat_cur = _cat_cells(ctx, lay, cat)

    # ---- PICKUP ----
    if isinstance(cat, int) and cat >= 0 and cat == girl:
        # same region (region ids are canonical cells, so equal ids = same region)
        emit(0, ['PICKUP'], (girl, CAT_HELD, gmask, fmask, br))
    if isinstance(cat, tuple):            # limbo cat: pick up from an adjacent girl cell
        for n in sorted(lv.neighbors[cat[1]]):
            if n in girl_set:
                mv = [] if n == girl else [f'MOVE_GIRL:{lv.cell_name(n)}']
                emit(0, mv + ['PICKUP'], (girl, CAT_HELD, gmask, fmask, br))
                break
        # limbo cat steps out to an adjacent region (free)
        seen = set()
        for n in sorted(lv.neighbors[cat[1]]):
            if lay.is_walk(n):
                r = lay.comp[n]
                if r not in seen:
                    seen.add(r)
                    emit(0, [f'MOVE_CAT:{lv.cell_name(n)}'], (girl, r, gmask, fmask, br))

    # ---- HELD: DROP and THROW ----
    if cat == CAT_HELD:
        emit(0, ['DROP'], (girl, girl, gmask, fmask, br))
        rays = ctx.rays.rays(gmask)
        for o in girl_cells:
            mv = [] if o == girl else [f'MOVE_GIRL:{lv.cell_name(o)}']
            for di, d in enumerate(DIRS):
                land = rays[di][o]
                if land == RAY_ESCAPE:
                    ctx.ray_escape = True
                    continue
                if land == RAY_ILLEGAL or land == o:
                    continue
                if lay.is_walk(land):
                    emit(0, mv + [f'THROW_{d}'], (girl, lay.comp[land], gmask, fmask, br))
                elif lv.terrain[land] == TER_P and not ((br >> land) & 1) and souls >= 1:
                    ncat = CAT_DEAD if souls == 1 else girl   # paid recall to girl's cell
                    emit(1, mv + [f'THROW_{d}(pit)'], (girl, ncat, gmask, fmask, br))

    # ---- GROUND/LIMBO cat: SACRIFICE and BRIDGE ----
    if cat_cells is not None and souls >= 1:
        cat_set = set(cat_cells)

        for ai, altar in enumerate(lv.altars):
            stands = sorted(n for n in lv.neighbors[altar.cell] if n in cat_set)
            if not stands:
                continue
            wired = 0
            wired_floor = 0
            ngmask = gmask
            nfmask = fmask
            for t in altar.targets:
                wired |= lv.gate_cell_masks[t]
                ngmask ^= 1 << t
            for t in altar.floor_targets:
                wired_floor |= lv.floor_cell_masks[t]
                nfmask ^= 1 << t
            # Cat-crush check (option (a), plan section 1/5.4): a FoldingFloor
            # wired to this altar could sit directly adjacent to its own
            # trigger — filter it out of the candidate cat-landing cells
            # exactly like V8 already filters the girl's cells. No-op when
            # this altar has no floor targets. A cell that's already
            # permanently bridged is exempted (player correction, 2026-08-17):
            # it's ordinary safe ground now, never touched by SetOpen again.
            stands = [x for x in stands
                      if not ((wired_floor >> x) & 1) or ((br >> x) & 1)]
            if not stands:
                continue
            girl_stands = [y for y in girl_cells
                           if not ((wired >> y) & 1)
                           and (not ((wired_floor >> y) & 1) or ((br >> y) & 1))]
            if not girl_stands:
                continue                  # V8 anti-crush: girl has nowhere to stand (gate or floor)
            nlay = ctx.layers.layer(ngmask, nfmask, br)
            cat_dies = souls == 1
            outcomes = {}
            for y in girl_stands:
                ngirl = nlay.comp[y]      # y is off all toggled gates/floors ⇒ still walkable
                if cat_dies:
                    ok = (ngirl, CAT_DEAD)
                    if ok not in outcomes:
                        outcomes[ok] = (y, stands[0])
                else:
                    for x in stands:
                        ok = (ngirl, _normalize_cat(nlay, x))
                        if ok not in outcomes:
                            outcomes[ok] = (y, x)
            for (ngirl, ncat), (y, x) in outcomes.items():
                steps = []
                if x != cat_cur:
                    steps.append(f'MOVE_CAT:{lv.cell_name(x)}')
                if y != girl:
                    steps.append(f'MOVE_GIRL:{lv.cell_name(y)}')
                steps.append(f'SACRIFICE_{altar.id}')
                emit(1, steps, (ngirl, ncat, ngmask, nfmask, br))

        if not ctx.segments:
            # exact per-cell BRIDGE (M1 baseline / fallback mode)
            cand = {}
            for c in cat_cells:
                for p in lv.neighbors[c]:
                    if lv.terrain[p] == TER_P and not ((br >> p) & 1) \
                            and not ((lay.closed_cells >> p) & 1) \
                            and not lay.is_walk(p) and p not in cand:
                        cand[p] = c       # cat_cells ascending ⇒ min stand cell
            for p, x in sorted(cand.items()):
                ngirl, catrep = _merged_reps(lv, lay, [p], girl)
                if souls == 1:
                    ncat = CAT_DEAD
                elif isinstance(cat, tuple):
                    ncat = cat            # limbo cell unaffected by a new bridge
                else:
                    ncat = catrep
                steps = []
                if x != cat_cur:
                    steps.append(f'MOVE_CAT:{lv.cell_name(x)}')
                steps.append(f'BRIDGE_{lv.cell_name(p)}')
                emit(1, steps, (ngirl, ncat, gmask, fmask, br | (1 << p)))
        else:
            _expand_bridge_segments(ctx, lay, cat, cat_cells, cat_cur,
                                    girl, gmask, fmask, br, souls, emit)

    return edges.values()


def _merged_reps(lv, lay, path, girl):
    """Region reps after bridging `path`, WITHOUT building the new layer.
    Bridges only merge: the causeway unions the regions adjacent to any of
    its cells; every other region is untouched. Returns (girl_rep, causeway
    region rep). The successor's layer is built lazily if/when it is popped."""
    merged = set(path)
    for p in path:
        for n in lv.neighbors[p]:
            if lay.is_walk(n):
                merged.add(lay.comp[n])
    rep = min(merged)
    girl_rep = rep if girl in merged else girl
    return girl_rep, rep


def _layer_ray_useful(ctx, lay):
    """Bitset of pit cells with a throw ray landing on a currently walkable
    cell (per layer, cached). Covers bridged-pit landings the static
    ground-landing set can't see."""
    # Must include floor_mask: lay.is_walk(land) now depends on which FoldingFloor
    # cells are currently open, so a cache keyed on gate_mask+bridges alone would
    # return a stale usefulness bitset for a different floor state (a false negative
    # here — a genuinely useful bridge target masked as not-useful — risks the
    # BRIDGE-SEGMENT macro's exactness, not just its performance).
    key = (lay.gate_mask, lay.floor_mask, lay.bridges)
    u = ctx._layer_useful.get(key)
    if u is not None:
        return u
    lv = ctx.level
    tables = ctx.rays.rays(lay.gate_mask)
    u = 0
    for c in range(lv.N):
        if lv.terrain[c] != TER_P:
            continue
        for di in range(4):
            land = tables[di][c]
            if land >= 0 and lay.is_walk(land):
                u |= 1 << c
                break
    ctx._layer_useful[key] = u
    return u


def _expand_bridge_segments(ctx, lay, cat, cat_cells, cat_cur,
                            girl, gmask, fmask, br, souls, emit):
    """BRIDGE-SEGMENT macro: extend a shortest bridgeable pit path from the
    cat's region to each USEFUL pit cell, paying 1 soul per cell. Exactness
    rests on the every-bridged-cell-is-used lemma: minimal solutions never
    end a causeway on a useless cell, and segment interiors between used
    cells are interchangeable, so one canonical shortest path per target
    suffices. The useful set over-approximates 'usable someday':
      - adjacent to a walkable cell outside the cat's region (connector)
      - adjacent to non-walkable ground terrain (altar / door / closed gate)
      - adjacent to a closed gate-over-pit cell (bridgeable after opening)
      - static ray-useful (ground landing under SOME gate mask)
      - dynamic ray-useful (walkable landing under the current layer)
    Verified against the exact per-cell mode by fuzz_differential.py."""
    lv = ctx.level
    ray_useful = ctx.ray_useful_static() | _layer_ray_useful(ctx, lay)
    cat_region = lay.comp[cat_cells[0]] if lay.is_walk(cat_cells[0]) else None

    def bridgeable(x):
        # FoldingFloor cells are bridgeable under the exact same rule as
        # ordinary pit (player correction, 2026-08-17 — supersedes plan
        # section 5.3's original "never bridgeable" design): not already
        # bridged, not covered by a closed gate, and — the one extra wrinkle
        # vs. ordinary pit — not currently walkable via an OPEN floor (solid
        # ground right now is not a pit to bridge; mirrors the engine's
        # hellMap.HasTile gate in CatInteractController.catFacingPit()). For
        # a non-floor pit cell `not lay.is_walk(x)` is always true already
        # given the first two clauses, so the rule is genuinely identical.
        return lv.terrain[x] == TER_P and not ((br >> x) & 1) \
            and not ((lay.closed_cells >> x) & 1) \
            and not lay.is_walk(x)

    def useful(t):
        if (ray_useful >> t) & 1:
            return True
        for n in lv.neighbors[t]:
            if lay.is_walk(n):
                if cat_region is None or lay.comp[n] != cat_region:
                    return True           # connects to another region
            elif lv.terrain[n] == TER_G:
                return True               # altar / door / closed gate over ground
            elif lv.terrain[n] == TER_P and ((lay.closed_cells >> n) & 1):
                return True               # closed gate over pit: bridgeable later
        return False

    # multi-source BFS through bridgeable pit cells from the cat's cells
    dist = {}
    parent = {}                           # pit cell -> previous pit cell | stand cell
    stand_of = {}
    frontier = []
    for c in cat_cells:
        for p in lv.neighbors[c]:
            if bridgeable(p) and p not in dist:
                dist[p] = 1
                parent[p] = None
                stand_of[p] = c
                frontier.append(p)
    depth = 1
    while frontier and depth < souls:
        nxt = []
        for p in frontier:
            for q in lv.neighbors[p]:
                if bridgeable(q) and q not in dist:
                    dist[q] = depth + 1
                    parent[q] = p
                    stand_of[q] = stand_of[p]
                    nxt.append(q)
        frontier = nxt
        depth += 1

    for t in sorted(dist):
        k = dist[t]
        if k > souls or not useful(t):
            continue
        path = []
        x = t
        while x is not None:
            path.append(x)
            x = parent[x]
        path.reverse()
        stand = stand_of[t]
        nbr = br
        for p in path:
            nbr |= 1 << p
        ngirl, catrep = _merged_reps(lv, lay, path, girl)
        if k == souls:
            ncat = CAT_DEAD               # last soul: bridge completes, cat dies
        elif len(path) == 1 and not lay.is_walk(stand):
            ncat = ('L', stand)           # limbo cat bridged without stepping off
        else:
            ncat = catrep                 # cat stands on the causeway
        steps = []
        if stand != cat_cur:
            steps.append(f'MOVE_CAT:{lv.cell_name(stand)}')
        steps.append(f'BRIDGE_{lv.cell_name(path[0])}')
        for i in range(1, len(path)):
            steps.append(f'MOVE_CAT:{lv.cell_name(path[i - 1])}')
            steps.append(f'BRIDGE_{lv.cell_name(path[i])}')
        emit(k, steps, (ngirl, ncat, gmask, fmask, nbr))


def solve(level, max_cost=30, max_states=300000, use_heuristic=True, segments=True,
          upper_bound=None):
    """Exact solve with iterative deepening on the f-bound (IDA*-flavored):
    sweep the cost bound from h(start) upward so a solvable level is found
    inside the tight f <= C* shell instead of the full-budget shell. Caches
    (layers, rays, heuristic fields) persist across sweeps, so re-expansion
    is cheap. A sweep hitting the state cap aborts as inconclusive (higher
    bounds only grow). upper_bound: verified solution cost (e.g. from intent
    replay) — caps the sweep; exactness is preserved (C* <= upper_bound).
    """
    ctx = _Ctx(level, segments=segments)
    heur = Heuristic(level) if use_heuristic else None
    max_cost = min(max_cost, level.souls)
    if upper_bound is not None:
        max_cost = min(max_cost, upper_bound)

    if heur is None:
        return _bounded_solve(level, ctx, None, max_cost, max_states)

    total_visited = 0
    first = _bounded_solve(level, ctx, heur, None, max_states)   # bound=None: probe h0
    if first is not None:
        return first                                             # spawn error / dead start
    h0 = ctx.h0
    res = None
    for bound in range(h0, max_cost + 1):
        res = _bounded_solve(level, ctx, heur, bound, max_states)
        total_visited += res.states_visited
        res.states_visited = total_visited
        if res.solvable or (res.error and 'state space exceeded' in res.error):
            return res
    if res is None:                                              # h0 > max_cost: no sweep ran
        res = Result()
        res.error = f'no solution found within soul/cost budget {max_cost}'
    else:
        res.error = f'no solution found within soul/cost budget {max_cost}'
    return res


def _bounded_solve(level, ctx, heur, max_cost, max_states):
    """One A*/Dijkstra sweep with f capped at max_cost.
    Special probe call (heur set, max_cost None): validates the start state
    and stores h(start) in ctx.h0; returns a Result only on start errors."""
    res = Result()
    lay0 = ctx.layers.layer(level.initial_gate_mask, level.initial_floor_mask, 0)

    if not lay0.is_walk(level.girl):
        res.error = 'girl spawn is not on a walkable cell'
        return res
    girl0 = lay0.comp[level.girl]
    if level.cat >= 0:
        if not lay0.is_walk(level.cat):
            res.error = 'cat spawn is not on a walkable cell'
            return res
        cat0 = lay0.comp[level.cat]
    else:
        cat0 = CAT_ABSENT
    start = (girl0, cat0, level.initial_gate_mask, level.initial_floor_mask, 0)

    if heur is not None and max_cost is None:      # probe call: h(start) only
        h0 = heur.h(lay0, girl0)
        if h0 is None:
            res.error = f'no solution found within soul/cost budget {level.souls}'
            return res
        ctx.h0 = h0
        return None
    if max_cost is None:
        max_cost = level.souls
    h0 = ctx.h0 if heur is not None else 0
    if h0 > max_cost:
        res.error = f'no solution found within soul/cost budget {max_cost}'
        return res

    dist = {start: (0, 0)}
    pred = {start: None}
    hval = {start: h0}
    settled = set()
    # heap entry: (f = g + h, -g, steps, seq, key) — deeper states first on
    # f-ties. Lazy A*: successors are pushed with the parent's f (a valid
    # lower bound by consistency); the true h is computed once at pop and the
    # entry re-queued if its f rises. Layers are only ever built at pop.
    heap = [(h0, 0, 0, 0, start)]
    seq = 1

    while heap:
        f, negg, nsteps, _, key = heapq.heappop(heap)
        cost = -negg
        if key in settled or dist.get(key) != (cost, nsteps):
            continue

        lay = ctx.layers.layer(key[2], key[3], key[4])
        if heur is not None:
            h = hval.get(key)
            if h is None:
                h = heur.h(lay, key[0])
                if h is None or cost + h > max_cost:
                    hval[key] = -1                 # dead / over budget: prune
                    continue
                hval[key] = h
            elif h < 0:
                continue
            if cost + h > f:                       # true f is higher: re-queue
                heapq.heappush(heap, (cost + h, negg, nsteps, seq, key))
                seq += 1
                continue

        settled.add(key)
        res.states_visited += 1
        if res.states_visited > max_states:
            res.error = (f'state space exceeded {max_states} - level likely malformed '
                         '(e.g. unterminated throw) or too large for exhaustive search')
            res.ray_escape = ctx.ray_escape
            return res
        exit_cell = lay.door_exit_cell(level, key[0])
        if exit_cell >= 0:
            # reconstruct witness
            chain = []
            k = key
            while pred[k] is not None:
                k, steps = pred[k]
                chain.append(steps)
            chain.reverse()
            witness = [s for steps in chain for s in steps]
            if exit_cell != key[0]:
                witness.append(f'MOVE_GIRL:{level.cell_name(exit_cell)}')
            res.solvable = True
            res.min_cost = cost
            res.witness = witness
            res.ray_escape = ctx.ray_escape
            return res

        souls = level.souls - cost
        for c, steps, nkey in expand(ctx, key, souls):
            ncost = cost + c
            if ncost > max_cost or nkey in settled:
                continue
            if hval.get(nkey, 0) < 0:
                continue                              # known dead / over budget
            nn = (ncost, nsteps + len(steps))
            cur = dist.get(nkey)
            if cur is None or nn < cur:
                dist[nkey] = nn
                pred[nkey] = (key, steps)
                # parent's f lower-bounds the successor's f (consistency)
                heapq.heappush(heap, (max(f, ncost), -ncost, nn[1], seq, nkey))
                seq += 1

    res.error = f'no solution found within soul/cost budget {max_cost}'
    res.ray_escape = ctx.ray_escape
    return res
