"""Admissible, consistent heuristics on remaining souls.

h(state) = pitLB + gateLB, where the two terms lower-bound *disjoint*
soul sinks (bridge souls vs sacrifice souls), so their sum stays
admissible:

- pitLB: minimum number of unbridged pit cells the girl must enter to
  reach any door-adjacent cell, with every gate relaxed OPEN. She can only
  cross pit on bridges and each bridge cell costs 1 soul, whoever builds
  it. 0-1 BFS with per-cell entry weights, cached per bridge set; the
  state's value is the min over the girl's region (she moves freely there).
- gateLB: 1 if, with every pit relaxed free but closed gates kept as
  walls, the girl cannot reach any door-adjacent cell — then at least one
  sacrifice must open something. Cached per gate mask.
- dead state (returns None = infinity): girl cannot reach any
  door-adjacent cell even with gates open AND pits free. No amount of
  souls can win from here; prune, and label for the trap audit.

Consistency (h drops by at most the action's cost): sacrifices toggle
only the gate mask (pitLB ignores gates; gateLB ≤ 1 and the action costs
1); bridging one cell lowers any pit path by at most 1; throws/pickups
don't move the girl's region. Consistent h ⇒ A* never reopens settled
states and the first goal pop is optimal.
"""
from collections import deque

from .model import TER_G, TER_P


class Heuristic:
    def __init__(self, level):
        self.level = level
        self._pit_dist = {}          # bridges -> list[int] dist per cell (or None)
        self._gate_reach = {}        # (gate_mask, floor_mask) -> int bitset of cells that reach a door
        self._region_min = {}        # (bridges, region_rep) -> pitLB for that region
        self._relaxed_reach = self._compute_reach(all_gates_open=True, pits_free=True, all_floors_open=True)

    # ---- goal cells: walkable-ish cells adjacent to a door ----
    def _goal_cells(self, passable):
        lv = self.level
        goals = []
        for d in lv.doors:
            for n in lv.neighbors[d.cell]:
                if passable(n):
                    goals.append(n)
        return goals

    def _compute_reach(self, all_gates_open, pits_free, gate_mask=0,
                        all_floors_open=True, floor_mask=0, bridges=0):
        """Bitset of cells from which a door-adjacent cell is reachable
        under the given relaxation. Cells: not wall/altar/door; pits count
        as passable iff pits_free; closed-gate cells block unless
        all_gates_open; PIT-state FoldingFloor cells block unless
        all_floors_open (mirrors gates — this is the "lockLB" extension,
        plan section 5.5) — UNLESS the specific cell is already permanently
        bridged (player correction, 2026-08-17): a bridged floor cell is
        never a lock-blocker regardless of its floor-open bit, exactly like
        it's never a lock-blocker in the engine (SetOpen skips it forever).
        Omitting this caused a real admissibility bug caught by the
        differential fuzzer: this term is cached on (gate_mask, floor_mask)
        alone and has no other way to learn that a specific floor cell's
        crossing was already paid for by a BRIDGE rather than a SACRIFICE,
        so without the `bridges` correction it kept charging a phantom +1
        lock cost after the bridge already made the crossing free."""
        lv = self.level
        closed = 0
        if not all_gates_open:
            for gi in range(len(lv.gates)):
                if not ((gate_mask >> gi) & 1):
                    closed |= lv.gate_cell_masks[gi]
        if not all_floors_open:
            for fi in range(len(lv.floors)):
                if not ((floor_mask >> fi) & 1):
                    closed |= lv.floor_cell_masks[fi]
        closed &= ~bridges
        blocked = lv.altar_cell_set | lv.door_cell_set | closed

        def passable(c):
            t = lv.terrain[c]
            if t == TER_G or (t == TER_P and pits_free):
                return not ((blocked >> c) & 1)
            return False

        reach = 0
        q = deque()
        for g in self._goal_cells(passable):
            if not ((reach >> g) & 1):
                reach |= 1 << g
                q.append(g)
        while q:
            c = q.popleft()
            for n in lv.neighbors[c]:
                if passable(n) and not ((reach >> n) & 1):
                    reach |= 1 << n
                    q.append(n)
        return reach

    def _pit_dist_for(self, bridges):
        dist = self._pit_dist.get(bridges)
        if dist is not None:
            return dist
        lv = self.level
        blocked = lv.altar_cell_set | lv.door_cell_set   # gates relaxed open
        INF = 1 << 30

        def weight(c):
            # cost of entering c: 1 if it's a non-floor pit cell still needing
            # a bridge; 0 for FoldingFloor pit cells, even now that BRIDGE is
            # legal on them (player correction, 2026-08-17) — re-examined,
            # not left over by oversight. SACRIFICE opens every cell of a
            # floor for one shared soul, so the flat +1 lockLB term in h()
            # already lower-bounds "at least one more soul is needed
            # somewhere" whenever a floor blocks the only route. Charging
            # weight 1 PER CELL here too (matching ordinary pit) would
            # double-count against that same +1: a 1-cell floor blocking the
            # only corridor would score pit=1 + lockLB=1 = h=2 against a true
            # remaining cost of 1 (a single BRIDGE or a single SACRIFICE both
            # solve it) — INADMISSIBLE. Weight 0 stays a valid lower bound
            # regardless of which mechanism (SACRIFICE or the now-legal
            # BRIDGE) actually pays for the crossing: h only needs to be <=
            # the true cost, and 0 <= any nonnegative per-cell cost.
            # Confirmed empirically: heuristic-on vs. Dijkstra (heuristic-off)
            # agree on min_cost on hand-built bridge-is-only-route levels.
            return 1 if (lv.terrain[c] == TER_P and not ((bridges >> c) & 1)
                         and lv.floor_at[c] < 0) else 0

        def passable(c):
            t = lv.terrain[c]
            return (t == TER_G or t == TER_P) and not ((blocked >> c) & 1)

        dist = [INF] * lv.N
        dq = deque()
        for g in self._goal_cells(passable):
            if dist[g] > 0:
                dist[g] = 0
                dq.appendleft(g)
        while dq:
            c = dq.popleft()
            for n in lv.neighbors[c]:
                if not passable(n):
                    continue
                # path n -> ... -> goal: entering c from n charges weight(c)
                nd = dist[c] + weight(c)
                if nd < dist[n]:
                    dist[n] = nd
                    (dq.appendleft if nd == dist[c] else dq.append)(n)
        self._pit_dist[bridges] = dist
        return dist

    def _gate_reach_for(self, gate_mask, floor_mask, bridges):
        key = (gate_mask, floor_mask, bridges)
        r = self._gate_reach.get(key)
        if r is None:
            r = self._compute_reach(all_gates_open=False, pits_free=True, gate_mask=gate_mask,
                                     all_floors_open=False, floor_mask=floor_mask, bridges=bridges)
            self._gate_reach[key] = r
        return r

    def h(self, layer, girl_region):
        """Admissible remaining-souls bound for a state, or None if dead."""
        if not ((self._relaxed_reach >> girl_region) & 1):
            return None                                   # dead: no relaxation wins
        key = (layer.bridges, girl_region)
        pit = self._region_min.get(key)
        if pit is None:
            dist = self._pit_dist_for(layer.bridges)
            pit = min(dist[c] for c in layer.regions[girl_region])
            self._region_min[key] = pit
        # "lockLB": is the door already reachable using only currently-open gates
        # AND currently-FLOOR (open) FoldingFloors? If not, at least one more
        # SACRIFICE is needed — a flat +1, same coarse-but-admissible bound
        # gates already used, now covering both lock kinds (plan section 5.5).
        gate = 0 if ((self._gate_reach_for(layer.gate_mask, layer.floor_mask, layer.bridges)
                      >> girl_region) & 1) else 1
        return pit + gate
