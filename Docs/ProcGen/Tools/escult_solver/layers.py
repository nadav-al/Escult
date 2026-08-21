"""Layer and ray caches.

A *layer* is everything derivable from (gate_mask, bridges): the walkable
set, its connected regions (canonical id = min cell of the region), and
per-region facts. Free movement never changes the layer, so layers are
shared by every search state with the same gate mask and bridge set —
this is what makes the region abstraction cheap.

Rays depend on gate_mask alone (walls/doors are static; bridges and
characters do not block throws), so they get their own cache.

Ray landing encoding: land >= 0 cell, RAY_ESCAPE = ray never terminates
(off-grid or unrecognized-glyph cell, a V1 violation), RAY_ILLEGAL =
lands on an altar (skip that throw).
"""
from .model import TER_G, TER_P, TER_W, TER_U, DIRS, DIRVECS

RAY_ESCAPE = -1
RAY_ILLEGAL = -2


class Layer:
    __slots__ = ('gate_mask', 'floor_mask', 'bridges', 'walk', 'comp', 'regions',
                 '_door_cells_of_region', 'closed_cells')

    def __init__(self, gate_mask, floor_mask, bridges):
        self.gate_mask = gate_mask
        self.floor_mask = floor_mask
        self.bridges = bridges
        self.walk = 0                # int bitset of walkable cells
        self.comp = {}               # walkable cell -> region id (min cell)
        self.regions = {}            # region id -> sorted list of cells
        self.closed_cells = 0        # int bitset of closed-gate cells (gates only — see model.py)
        self._door_cells_of_region = None

    def is_walk(self, c):
        return (self.walk >> c) & 1

    def door_exit_cell(self, level, region):
        """Min walkable cell of `region` adjacent to a door, or -1.
        (Doors are always open in v1.1; win = girl adjacent to a door.)"""
        if self._door_cells_of_region is None:
            m = {}
            for d in level.doors:
                for n in level.neighbors[d.cell]:
                    if self.is_walk(n):
                        r = self.comp[n]
                        if r not in m or n < m[r]:
                            m[r] = n
            self._door_cells_of_region = m
        return self._door_cells_of_region.get(region, -1)


class LayerCache:
    def __init__(self, level):
        self.level = level
        self._layers = {}

    def layer(self, gate_mask, floor_mask, bridges):
        key = (gate_mask, floor_mask, bridges)
        lay = self._layers.get(key)
        if lay is not None:
            return lay
        lv = self.level
        lay = Layer(gate_mask, floor_mask, bridges)
        closed = 0
        for gi in range(len(lv.gates)):
            if not ((gate_mask >> gi) & 1):
                closed |= lv.gate_cell_masks[gi]
        # FoldingFloor cells are deliberately NEVER added to closed_cells: they
        # must stay fully orthogonal to the gate/ray-blocker machinery (plan
        # section 5.1) — a PIT-state FoldingFloor behaves like ordinary Pit
        # (fly-over, non-walkable), not like a closed gate.
        lay.closed_cells = closed
        blocked_overlay = lv.altar_cell_set | lv.door_cell_set | closed
        floor_open_mask = 0          # union of currently-FLOOR (open) FoldingFloor cells
        for fi in range(len(lv.floors)):
            if (floor_mask >> fi) & 1:
                floor_open_mask |= lv.floor_cell_masks[fi]
        walk = 0
        for c in range(lv.N):
            t = lv.terrain[c]
            if t == TER_G or (t == TER_P and ((bridges >> c) & 1 or (floor_open_mask >> c) & 1)):
                if not ((blocked_overlay >> c) & 1):
                    walk |= 1 << c
        lay.walk = walk
        comp = lay.comp
        neighbors = lv.neighbors
        for c in range(lv.N):
            if not ((walk >> c) & 1) or c in comp:
                continue
            cells = [c]
            comp[c] = c              # provisional; c is min because we scan ascending
            stack = [c]
            while stack:
                cur = stack.pop()
                for n in neighbors[cur]:
                    if ((walk >> n) & 1) and n not in comp:
                        comp[n] = c
                        cells.append(n)
                        stack.append(n)
            cells.sort()
            lay.regions[c] = cells
        self._layers[key] = lay
        return lay


class RayCache:
    """land[dir_index][cell] for each gate mask; lazy per mask."""

    def __init__(self, level):
        self.level = level
        self._by_mask = {}

    def rays(self, gate_mask):
        r = self._by_mask.get(gate_mask)
        if r is not None:
            return r
        lv = self.level
        W, H = lv.W, lv.H
        closed = 0
        for gi in range(len(lv.gates)):
            if not ((gate_mask >> gi) & 1):
                closed |= lv.gate_cell_masks[gi]

        def classify(c):
            t = lv.terrain[c]
            if t == TER_W or ((closed >> c) & 1) or ((lv.door_cell_set >> c) & 1):
                return 'B'           # blocker: ray stops, lands one before
            if t == TER_U:
                return 'E'           # unrecognized cell: ray escapes (legacy)
            return '.'               # ray flies over (G, P, altars, open gates)

        kind = [classify(c) for c in range(lv.N)]
        tables = []
        for d in DIRS:
            vx, vy = DIRVECS[d]
            land = [RAY_ESCAPE] * lv.N
            # cells of each grid line ordered along the ray direction
            if vx:
                lines = [[y * W + (x if vx > 0 else W - 1 - x) for x in range(W)] for y in range(H)]
            else:
                lines = [[(y if vy > 0 else H - 1 - y) * W + x for y in range(H)] for x in range(W)]
            for line in lines:
                nextspec = None      # (pos, kind) of first special cell at position > current
                for j in range(len(line) - 1, -1, -1):
                    if nextspec is None or nextspec[1] == 'E':
                        res = RAY_ESCAPE
                    else:
                        p = nextspec[0]          # blocker position; land one before it
                        res = line[p - 1] if p - 1 > j else line[j]   # == origin ⇒ no-op throw
                    land[line[j]] = res
                    k = kind[line[j]]
                    if k != '.':
                        nextspec = (j, k)
            # illegal altar landings
            for c in range(lv.N):
                if land[c] >= 0 and ((lv.altar_cell_set >> land[c]) & 1):
                    land[c] = RAY_ILLEGAL
            tables.append(land)
        self._by_mask[gate_mask] = tables
        return tables
