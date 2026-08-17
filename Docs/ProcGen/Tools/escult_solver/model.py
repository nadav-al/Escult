"""ESN parsing and level topology for the Escult solver.

Faithful port of the solve_esn_legacy.py parser (same lint messages, same
glyph semantics) with integer cell indices (idx = y * W + x, row 0 = top).

One deliberate semantic fix over legacy: gate `initial=OPEN` is honored
(legacy parsed it but always started every gate CLOSED). This matches the
ruleset (01_Puzzle_Ruleset.md section 5.1) and the C# solver.
"""
import re

RESERVED = ('C', 'O', 'X')
DIRS = ('N', 'S', 'E', 'W')          # legacy DIRVECS insertion order
DIRVECS = {'N': (0, -1), 'S': (0, 1), 'E': (1, 0), 'W': (-1, 0)}

TER_G, TER_P, TER_W, TER_U = 'G', 'P', 'W', 'U'   # U = unrecognized glyph


class ParseError(Exception):
    pass


class Gate:
    __slots__ = ('id', 'cells', 'initial_closed', 'over_pit')

    def __init__(self, gid):
        self.id = gid
        self.cells = []
        self.initial_closed = True
        self.over_pit = False


class Altar:
    __slots__ = ('id', 'cell', 'targets')     # targets: gate indices, dups kept (legacy XORs sequentially)

    def __init__(self, aid, cell):
        self.id = aid
        self.cell = cell
        self.targets = []


class Door:
    __slots__ = ('id', 'cell')

    def __init__(self, did, cell):
        self.id = did
        self.cell = cell


class Level:
    def __init__(self):
        self.W = 0
        self.H = 0
        self.terrain = []            # list[str] of TER_* per cell
        self.gates = []              # sorted by id
        self.altars = []             # sorted by id
        self.doors = []              # canvas reading order
        self.girl = -1
        self.cat = -1                # -1 = girl-only level
        self.souls = 9
        self.decoys = []
        self.lints = []
        # derived
        self.N = 0
        self.neighbors = []          # tuple[int,...] per cell
        self.gate_at = []            # cell -> gate index | -1
        self.altar_at = []
        self.door_at = []
        self.gate_cell_masks = []    # per gate: int bitset of cells
        self.altar_cell_set = 0      # int bitset
        self.door_cell_set = 0
        self.initial_gate_mask = 0   # bit set = OPEN

    def idx(self, x, y):
        return y * self.W + x

    def xy(self, i):
        return i % self.W, i // self.W

    def cell_name(self, i):
        x, y = self.xy(i)
        return f'{x},{y}'

    def build_derived(self):
        self.N = self.W * self.H
        W, H = self.W, self.H
        self.neighbors = []
        for i in range(self.N):
            x, y = i % W, i // W
            n = []
            # legacy adj() order: E, W, S, N
            if x + 1 < W:
                n.append(i + 1)
            if x - 1 >= 0:
                n.append(i - 1)
            if y + 1 < H:
                n.append(i + W)
            if y - 1 >= 0:
                n.append(i - W)
            self.neighbors.append(tuple(n))
        self.gate_at = [-1] * self.N
        self.altar_at = [-1] * self.N
        self.door_at = [-1] * self.N
        self.gate_cell_masks = []
        for gi, g in enumerate(self.gates):
            m = 0
            for c in g.cells:
                self.gate_at[c] = gi
                m |= 1 << c
            self.gate_cell_masks.append(m)
        self.altar_cell_set = 0
        for ai, a in enumerate(self.altars):
            self.altar_at[a.cell] = ai
            self.altar_cell_set |= 1 << a.cell
        self.door_cell_set = 0
        for di, d in enumerate(self.doors):
            self.door_at[d.cell] = di
            self.door_cell_set |= 1 << d.cell
        self.initial_gate_mask = 0
        for gi, g in enumerate(self.gates):
            if not g.initial_closed:
                self.initial_gate_mask |= 1 << gi


def parse_esn(raw_lines):
    """Parse ESN text lines -> Level. Raises ParseError on fatal problems
    (same conditions as legacy fail()); recoverable issues become lints."""
    lv = Level()
    lint = lv.lints

    blank = next((i for i, l in enumerate(raw_lines) if l.strip() == ''), None)
    if blank is None:
        raise ParseError('esn file must have a blank line separating canvas from legend')
    canvas = [l for l in raw_lines[:blank] if l.strip()]
    legend = raw_lines[blank + 1:]

    if not canvas:
        raise ParseError('empty canvas')
    W = len(canvas[0])
    H = len(canvas)
    for l in canvas:
        if len(l) != W:
            raise ParseError(f"canvas rows must be equal width (expected {W}, got {len(l)} on '{l}')")
    lv.W, lv.H = W, H

    terrain = [TER_U] * (W * H)
    gates = {}                      # id -> Gate
    altar_by_id = {}                # id -> cell
    girl0 = cat0 = None
    for y, row in enumerate(canvas):
        for x, ch in enumerate(row):
            c = y * W + x
            if ch == '#':
                terrain[c] = TER_W
            elif ch == '~':
                terrain[c] = TER_P
            elif ch == '.':
                terrain[c] = TER_G
            elif ch == '@':
                terrain[c] = TER_G
                if girl0 is not None:
                    lint.append("multiple '@' girl spawns")
                girl0 = c
            elif ch == 'C':
                terrain[c] = TER_G
                if cat0 is not None:
                    lint.append("multiple 'C' cat spawns")
                cat0 = c
            elif ch == 'X':
                terrain[c] = TER_G
                lv.doors.append(Door(f'd{len(lv.doors) + 1}', c))
                lint.append("'X' (closed door) is retired in ruleset v1.1 — doors are always open; draw the door as 'O'")
            elif ch == 'O':
                terrain[c] = TER_G
                lv.doors.append(Door(f'd{len(lv.doors) + 1}', c))
            elif ch.isdigit():
                terrain[c] = TER_G
                if ch in altar_by_id:
                    lint.append(f"duplicate altar id '{ch}'")
                altar_by_id[ch] = c
            elif ch.isupper() and ch.isalpha() and ch not in RESERVED:
                terrain[c] = TER_G          # over=PIT legend line can flip below
                gates.setdefault(ch, Gate(ch)).cells.append(c)
            else:
                lint.append(f"unrecognized glyph '{ch}' at ({x},{y})")

    if girl0 is None:
        raise ParseError("no '@' girl spawn found")
    lv.girl = girl0
    lv.cat = cat0 if cat0 is not None else -1

    # V1 lint: perimeter must be all '#'
    for x in range(W):
        if terrain[x] != TER_W:
            lint.append(f'V1: top border not wall at col {x}')
        if terrain[(H - 1) * W + x] != TER_W:
            lint.append(f'V1: bottom border not wall at col {x}')
    for y in range(H):
        if terrain[y * W] != TER_W:
            lint.append(f'V1: left border not wall at row {y}')
        if terrain[y * W + W - 1] != TER_W:
            lint.append(f'V1: right border not wall at row {y}')

    door_ids = [d.id for d in lv.doors]

    # ---- legend (ruleset v1.1: wiring targets are gates only) ----
    wiring = {}                     # altar id -> list of gate ids (dups kept)
    decoy_ids = []
    for line in legend:
        l = line.split('#', 1)[0].strip()
        if not l:
            continue
        m = re.match(r'^souls\s*:\s*(\d+)$', l)
        if m:
            lv.souls = int(m.group(1))
            continue
        m = re.match(r'^decoys\s*:\s*(.+)$', l)
        if m:
            decoy_ids = [t.strip() for t in m.group(1).split(',')]
            continue
        m = re.match(r'^(\d)\s*->\s*(.+)$', l)
        if m:
            aid = m.group(1)
            raw_targets = [t.strip() for t in m.group(2).split(',')]
            if aid not in altar_by_id:
                lint.append(f"wiring references undefined altar '{aid}'")
            resolved = []
            for t in raw_targets:
                if t in gates:
                    resolved.append(t)
                elif t in door_ids or t in ('X', 'O'):
                    lint.append(f"altar {aid} wired to door '{t}' — doors are always open and cannot be wired (ruleset v1.1)")
                else:
                    lint.append(f"altar {aid} targets undefined element '{t}'")
            wiring.setdefault(aid, []).extend(resolved)
            continue
        m = re.match(r'^([A-Za-z0-9]+)\s*:\s*(.+)$', l)
        if m:
            gid, rest = m.group(1), m.group(2)
            if gid in ('X', 'O') or gid in door_ids:
                lint.append(f"door config line '{gid}: ...' is retired — doors are always open (ruleset v1.1)")
                continue
            if gid not in gates:
                lint.append(f"legend configures undefined gate '{gid}'")
                continue
            if re.search(r'initial\s*=\s*OPEN', rest):
                gates[gid].initial_closed = False
            elif re.search(r'initial\s*=\s*CLOSED', rest):
                gates[gid].initial_closed = True
            if re.search(r'over\s*=\s*PIT', rest):
                gates[gid].over_pit = True
                for cell in gates[gid].cells:
                    terrain[cell] = TER_P
            continue
        lint.append(f"unparsed legend line: '{l}'")

    for a in sorted(altar_by_id):
        if a not in wiring:
            lint.append(f"altar '{a}' has no wiring (fires with no effect)")
    for i in decoy_ids:
        if i not in altar_by_id and i not in gates and i not in door_ids:
            lint.append(f"decoy id '{i}' does not match any altar/gate/door")

    lv.terrain = terrain
    lv.gates = [gates[g] for g in sorted(gates)]
    gate_index = {g.id: i for i, g in enumerate(lv.gates)}
    lv.altars = []
    for aid in sorted(altar_by_id):
        a = Altar(aid, altar_by_id[aid])
        a.targets = [gate_index[t] for t in wiring.get(aid, [])]
        lv.altars.append(a)
    lv.decoys = decoy_ids
    lv.altar_ids_reading_order = list(altar_by_id.keys())   # legacy output ordering
    lv.build_derived()

    # V5 lint: each spawn has ≥1 legal initial move (true initial gate mask)
    closed_cells = 0
    for gi, g in enumerate(lv.gates):
        if not ((lv.initial_gate_mask >> gi) & 1):
            closed_cells |= lv.gate_cell_masks[gi]

    def walkable0(c):
        t = lv.terrain[c]
        if t != TER_G:
            return False
        if (lv.altar_cell_set >> c) & 1 or (lv.door_cell_set >> c) & 1:
            return False
        return not ((closed_cells >> c) & 1)

    if not any(walkable0(n) for n in lv.neighbors[lv.girl]):
        lint.append('V5: girl spawn has no legal initial move')
    if lv.cat >= 0 and not any(walkable0(n) for n in lv.neighbors[lv.cat]):
        lint.append('V5: cat spawn has no legal initial move')

    return lv
