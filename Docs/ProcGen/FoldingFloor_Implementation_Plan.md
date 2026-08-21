# FoldingFloor Implementation Plan

Status: **reviewed (2026-08-17) — corrections below folded in from an independent
review pass. Ready for implementation.**

## Reviewer corrections (apply these; they supersede the conflicting text below)

1. **(High, section 5.6)** The `replay.py` SACRIFICE fix must check **both**
   characters' positions against wired FoldingFloor cells, not just the girl's
   auto-reposition check. As drafted below, section 5.6 only extends the girl
   check — verified `replay.py`'s SACRIFICE handler (lines 184-215) computes a
   `stand` cell for the **Cat** with zero interlock check today (correct for
   gates, since Cat-on-a-closing-gate/limbo is legal there per `EscultSolver.cs`
   lines 30-34) — but for FoldingFloor, per section 1's own resolved decision,
   the Cat must be blocked too, exactly like `EscultSolver.Expand()`/`search.py`'s
   `stands`-filtering already does. Add the same cat-position check to
   `replay.py`'s SACRIFICE handler, or Tier-0 replay will accept designer
   intents the Tier-1 solver would never produce — a real Tier-0-vs-Tier-1
   divergence, not a cosmetic gap.
2. **(Medium, section 5.8)** The `model.py` `walkable0()` fix as drafted assumes
   mirroring gates' closed-cell handling is sufficient. It is not: verified
   `walkable0()` (lines 282-288) opens with `if t != TER_G: return False`,
   unconditionally rejecting **any** Pit-terrain cell before the closed-cells
   check ever runs — meaning even an initially-OPEN gate-over-pit is *already*
   mis-reported non-walkable by this lint today (a pre-existing gap, not
   FoldingFloor-caused). Since FoldingFloor is always over-pit, a straight
   mirror of the gate case won't work here; the fix needs its own carve-out
   around the `t != TER_G` guard for cells covered by an initially-open
   FoldingFloor. Worth fixing alongside (same function, same trip), but scope
   it as "fix `walkable0()` for over-pit-openable cells generally," not just
   "mirror the gate pattern."
3. **(Low, section 5.1)** `GetLayer` has exactly **4** call sites (`Solve()`
   init, `Expand()` top, `Expand()`'s altar loop, `Solve()`'s lazy-h
   computation), not "~8." `HValue`, `ComputeReach`, and `ExpandBridgeSegments`
   never call `GetLayer` directly — they operate on an already-built `Layer` or
   independently of it, and need their own `floorMask` plumbing per section 5.5,
   not because they're `GetLayer` call sites.
4. **(Low, section 5.7)** Decide explicitly, before implementing, whether
   Python's artifact/JSON schema **merges** floor ids into the existing
   per-altar targets field or keeps a **separate** `floorTargets` field —
   `Altar.targets` in Python is `List[int]` of **gate indices only** (verified
   `model.py`), unlike C#'s `Altar.Targets`, which is already a flat
   `List<string>` mixing gate/door ids "for free." Pick one shape and apply it
   identically in both `artifacts.py`'s `build_level_json` and
   `EscultArtifacts.cs`'s equivalent emitter, or the two languages' level.json
   output will diverge in shape for any FoldingFloor-wired level.
5. **(Nit)** Section 7's illustrative snippet has a copy-paste typo:
   `floorFloorPrefab` should read `floorPrefab`. Section 5.7's "silently
   undercount D4/D5/D7" should read **D4/D7** only — D5 is derived purely from
   witness SACRIFICE-token counts and is unaffected by the targets/floor_targets
   split.

Everything else in the plan below was independently verified against the
current codebase (line numbers, method names, and behavioral claims all
checked out, including the section 5.5 heuristic-admissibility argument and
section 8.1's claim that no automated C#-vs-Python differential harness
currently exercises the C# solver at all).
Source: player review `Docs/ProcGen/Library/Reviews/Review_260817_01.md` (2026-08-17),
spec'd design-level in `Docs/ProcGen/01_Puzzle_Ruleset.md` section 6.3.
Produced by a Plan agent that read every file named below in full. Another agent
reviews this plan next; a third implements the reviewed version.

---

I read `Docs/ProcGen/01_Puzzle_Ruleset.md` section 6.3 in full (the authoritative spec), section 6 (mechanic registry) and 6.1 (`gate_altar_toggle`), section 5.4 (ESN), `Docs/ProcGen/02_Generation_Pipeline.md` sections 1.2/1.3/2.2, and the current implementations of every file named in the brief: `GateContoller.cs`, `AlterController.cs`, `IOpenable.cs`, `LevelManager.cs`, `CatInteractController.cs`, `CatPickupController.cs`, `DoorController.cs`, `Tags.cs`, `EscultModel.cs`, `EsnParser.cs`, `EscultValidator.cs`, `EscultSolver.cs` (all 1009 lines), `EscultPrefabConverter.cs` (all 820 lines), and the Python mirror (`model.py`, `layers.py`, `heuristic.py`, `search.py`, `replay.py`, `artifacts.py`, `cli.py`, `fuzz_differential.py`). Below is the ordered plan.

---

## 1. Resolved design decision: **option (a)**

Recommend **(a), the anti-crush-safe default**, not (b). Reasoning, grounded in what I found in the actual codebase (not just the doc):

- **Precedent already exists and is proven**: V8's girl-only interlock (`AlterController.GirlUnderGates`, checked in `CatInteractController.Update()` before `Sacrifice()`) is exactly the mechanism to extend. Zero new engine failure states, zero new animation/physics work (no fall/death sequence to build for a *floor disappearing under someone*, which is a nontrivial physics case DoorController/CatPickupController don't currently model for the Girl at all — Girl has no "fall" state machine anywhere in the codebase I read).
- **Solver tractability**: option (a) keeps FoldingFloor state a pure reachability bit (like `GateMask`), so it slots into the existing region/layer abstraction (`EscultSolver.Layer`, `layers.py`) with no new terminal/absorbing states. Option (b) would require a new Girl-death outcome the solver's state space has never had to model (today only the Cat dies; Girl death is undefined in `PuzzleState`/`EscultSolver.Node`), which is a much bigger, riskier change to a 1000-line solver that already has to stay byte-for-byte behaviorally mirrored in Python.
- **Stronger than V8, but by direct analogy, not a new concept**: because a FoldingFloor going PIT can occur under the *Cat* too (unlike a gate closing, which the solver already explicitly allows — `CAT_LIMBO`, documented in `EscultSolver.cs` lines 30-34, "the cat MAY fire an altar while standing on a wired gate cell and end up inside the closed gate"), option (a) for FoldingFloor must check **both characters**, not just the Girl. This is a real, necessary difference from V8 but it's still "extend the interlock," not "invent a hazard."
- Option (b) is more expressive design-wise, but nothing in the current design library (`design_principles.md`, `level_records.md`) or the player-review request text ("triggered by altars, switch between a pit and a walkable floor... behind the scenes can work like gates over pits, but with floor") asks for a new trap primitive — the ask is a *motivated payoff for a re-fire*, which (a) delivers fully.

**Verdict:** (a). No new V-check ID is needed (confirmed below) — V8's *scope* grows, its *number* doesn't.

---

## 2. Engine layer

### 2.1 `IOpenable` — reuse as-is, no interface changes

`IOpenable` (`Assets/Scripts/Interactables/Interfaces/IOpenable.cs`) is `SetOpen(bool)`, `GetOpenStatus()`, `SwapOpenState()`, `getName()`. `AlterController.Sacrifice()` (`Assets/Scripts/Interactables/AlterController.cs:47-58`) just XORs every wired `IOpenable` via `SwapOpenState()` — it is already fully mechanic-agnostic. **This part is clean to reuse with zero changes.**

What is **not** clean to reuse is `AlterController`'s crush-check bookkeeping, because the crush-check *semantics* genuinely differ between the two mechanics (Girl-only for gates vs. Girl-**and**-Cat for folding floors, per the design decision above). That needs new, parallel code, not a generalization of `GirlUnderGates`.

### 2.2 New component: `FoldingFloorController`

New file `Assets/Scripts/Interactables/FoldingFloorController.cs`, implementing `IOpenable`. Design:

- `[SerializeField] private List<Vector3Int> cells;` — the authored cell set (no dedicated Tilemap needed: unlike Gate, FoldingFloor has no persistent visual/collision layer of its own — it borrows the shared `groundMap`/`hellMap`, so a plain cell list is the right data structure, not a second Tilemap object).
- `[SerializeField] private bool INITIAL_FLOOR_OPEN;` — **deliberately non-inverted**, unlike `GateContoller.INITIAL_GATE_STATUS` (which actually means "gate object active = blocking", a confusing inversion baked into that class — confirmed by reading `EscultPrefabConverter.cs:197-200`, `"INITIAL_GATE_STATUS: true = tilemap active = blocking"`). For `FoldingFloorController`, `true` should mean literally "floor is open/walkable" to avoid copy-paste confusion. **Flag this naming choice explicitly in code review** — it's an easy place to introduce an inverted-logic bug by copying Gate's pattern.
- `[SerializeField] private Tilemap hellMap; [SerializeField] private Tilemap groundMap;` — injected the same way `CatInteractController.setHellmap/setGroundmap` are (see 2.4).
- `[SerializeField] private TileBase floorOpenTile;` — a *distinct* ground-tile visual from the Cat's permanent `bloodTile` (blood bridge), so players can tell "togglable floor" apart from "the Cat's permanent bridge." (Art asset TBD — flag as human decision; functionally can fall back to the plain floor tile as a placeholder, matching how `EscultPrefabConverter` already has a fallback-tile pattern for every other tile type.)
- `private List<TileBase> originalHellTiles;` — captured once at `Awake()` for exactly this controller's own `cells` (mirrors `CatInteractController.hellOriginalTiles`), so folding back to PIT restores the exact original Hell tile instead of a hardcoded one.
- Methods:
  - `SetOpen(bool floorOpen)`: for each cell in `cells`, if `floorOpen`: `hellMap.SetTile(cell, null); groundMap.SetTile(cell, floorOpenTile);` else: `hellMap.SetTile(cell, originalHellTiles[i]); groundMap.SetTile(cell, null);` — this is the exact tile-swap pattern already proven by `CatInteractController`'s blood-bridge code (lines 144-147), just made reversible.
  - `GetOpenStatus()`, `SwapOpenState()`, `getName()` — trivial, mirror `GateContoller`.
  - `ResetFloor()` — mirrors `GateContoller.ResetGate()`; calls `SetOpen(INITIAL_FLOOR_OPEN)`. **Must be wired into `LevelManager.ResetLevel()`** (see 2.4) — without this, `R` (level reset, Ruleset section 0) would leave folding floors in whatever state the player last left them, breaking V9 determinism/replayability. This is a correctness requirement, not a nice-to-have.
  - `public bool ContainsCell(Vector3Int cell) => cells.Contains(cell);` (or a `HashSet<Vector3Int>` if cell counts get large) — used by `AlterController`'s new crush check and by `LevelManager.hasFoldingFloor`.

No new Unity **Layer** is needed (Hell/Ground tilemaps are already on layer "Ground", confirmed by reading `Hell.prefab`/`Ground.prefab` — `m_Layer: 12` on both — so a FoldingFloor cell toggling between them needs no new physics layer, exactly like `BRIDGE` already needs none). No new **Tag** is strictly needed either: `AlterController.Awake()` can dispatch on `obj.GetComponent<FoldingFloorController>() != null` instead of a tag, which is simpler than adding `Tags.FoldingFloor` and avoids one more tag string to keep in sync. (Optional, low-risk polish: also reserve lowercase `c`/`o`/`x` as ESN glyphs, mirroring the existing uppercase `C`/`O`/`X` reservation, purely for hand-sketch readability — flagged as a call for the reviewer, not load-bearing.)

### 2.3 `AlterController.cs` changes

`Awake()` (lines 17-46) currently branches only on `CompareTag(Tags.Door)`. Extend to a three-way dispatch:

```csharp
private List<FoldingFloorController> foldingFloors;   // NEW
...
foreach (var obj in connectedObjects)
{
    openables.Add(obj.GetComponent<IOpenable>());
    var floorCtrl = obj.GetComponent<FoldingFloorController>();
    if (floorCtrl != null) { foldingFloors.Add(floorCtrl); /* optional: floor outlines here */ continue; }
    if (!obj.CompareTag(Tags.Door)) { /* existing gate-tilemap/outline logic, unchanged */ }
}
```

New method, parallel to `GirlUnderGates` but checking **both** characters (per the option-(a) decision):

```csharp
public bool AnyoneUnderFoldingFloors(Vector3 girlPosition, Vector3 catPosition)
{
    foreach (var floor in foldingFloors)
    {
        var cell = floor.WorldToCell(girlPosition);   // needs a Grid ref on the controller, or pass Grid in
        if (floor.ContainsCell(cell) || floor.ContainsCell(floor.WorldToCell(catPosition))) return true;
    }
    return false;
}
```

Direction-agnostic (blocks the sacrifice regardless of whether this fire would open or close the floor), exactly mirroring V8's existing "even to currently-OPEN gates" precedent — this is the literal reading of the spec's option (a) text and is simpler to reason about/implement than a direction-aware check.

### 2.4 `CatInteractController.cs` call site (line ~126-140)

```csharp
if (alterNearby)
{
    if (!alterController.GirlUnderGates(girl.position) &&
        !alterController.AnyoneUnderFoldingFloors(girl.position, transform.position))
    {
        ...Sacrifice()...
    }
    else { cantOpenGate.Play(); }
}
```

`transform.position` is valid here because `CatInteractController` lives on the Cat GameObject itself (confirmed by its use of `gameObject.layer`, `circleCollider`, etc.).

Also **must** fix the bridge-eligibility check in `catFacingPit()` (`CatInteractController.cs:169-197`): per the resolved design (section 5.2 below), bridging must never be legal on a FoldingFloor cell, in either state. Currently:

```csharp
if (gameObject.layer != Layers.Air && hellMap.HasTile(catCellLookPos) &&
    (!gameManager.getLevel().hasGates(catCellLookPos)))
```

must become:

```csharp
if (gameObject.layer != Layers.Air && hellMap.HasTile(catCellLookPos) &&
    !gameManager.getLevel().hasGates(catCellLookPos) &&
    !gameManager.getLevel().hasFoldingFloor(catCellLookPos))
```

This is **load-bearing, not cosmetic**: without it, a player could permanently blood-bridge a folding-floor cell while it's in PIT state, silently breaking the mechanic's reversibility.

### 2.5 `LevelManager.cs` changes

- New field `[SerializeField] private List<GameObject> foldingFloors;` (mirrors `gates`).
- New method `hasFoldingFloor(Vector3Int cell)`, mirroring `hasGates(Vector3Int)` (line 134-145) but without the `activeSelf` check (FoldingFloorController's GameObject is always active — it doesn't toggle its own active state, it writes tiles):
  ```csharp
  public bool hasFoldingFloor(Vector3Int cell)
  {
      foreach (var f in foldingFloors)
          if (f.GetComponent<FoldingFloorController>().ContainsCell(cell)) return true;
      return false;
  }
  ```
- `ResetLevel()` (line 57-104): add a reset loop next to the existing gate-reset loop:
  ```csharp
  foreach (var f in foldingFloors)
      f.GetComponent<FoldingFloorController>().ResetFloor();
  ```
- `SetCatTilemaps()` (or a new `SetFloorTilemaps()`): inject `groundMap`/`hellMap` into every `FoldingFloorController`, mirroring how `catInteractController.setHellmap/setGroundmap` are wired today.

No changes needed to `GirlInteractController.cs`/`ColliderGirlInteractController.cs` or `CatPickupController.cs` — confirmed by reading them: Girl movement is pure physics against `TilemapCollider2D`, and `CatPickupController.Land()` already derives pit-vs-ground purely from `hell.HasTile(pos)`, so once `FoldingFloorController.SetOpen` removes/restores the Hell tile, throw-landing behavior on a FoldingFloor cell is correct **automatically**, with no code change — landing on an OPEN floor is a normal ground-landing, landing on a PIT-state floor is a normal pit-landing (same soul cost, same recall), exactly matching the solver's model (section 5 below).

---

## 3. `EscultModel.cs` / `Topology` changes

New class, parallel to `Gate`:

```csharp
public class FoldingFloor
{
    public string Id;                        // single lowercase letter, a-z
    public List<int> Cells = new List<int>();
    public bool InitialPit = true;            // default PIT (safe-by-default, mirrors Gate's InitialClosed = true)
}
```

`Topology` additions:
- `public List<FoldingFloor> FoldingFloors = new List<FoldingFloor>();`
- `public int[] FloorAt;` (cell → floor index | -1), built in `BuildLookups()` alongside `GateAt`/`AltarAt`/`DoorAt`.
- `public int FloorIndex(string id)` mirroring `GateIndex(string id)`.

Kept **structurally distinct** from `Gates` (separate list, separate index method, separate lookup array) rather than unified with a "type" enum on `Gate` — this is the cheapest way to guarantee gate-only code paths (blocker/ray computation, `hasGates`, `GateContoller`-typed engine code) stay untouched by construction, and it mirrors how `Doors` is already its own list next to `Gates` rather than a flag on `Gate`.

`Altar.Targets` (`List<string>`) needs **no change** — it already stores raw ids as strings and both gate and door ids share that one list; floor ids (`a`-`z`) will resolve into it the same way, disambiguated later by which of `T.GateIndex`/`T.FoldingFloorIndex`/door-prefix returns non-negative (exactly the pattern `EscultSolver.Expand()`'s SACRIFICE block already uses for `tg.StartsWith("d")` vs gate).

---

## 4. ESN notation — `EsnParser.cs`

1. **Glyph set** (line 13): `CanvasGlyphs` must add `abcdefghijklmnopqrstuvwxyz`. `IsCanvasLine` needs no other change — legend lines always contain characters (`:`, spaces, `>`) outside this set, so the canvas/legend split stays unambiguous.
2. **Canvas scan** (the big `switch` in `Parse`, lines 58-108): add a branch for `ch >= 'a' && ch <= 'z'`, unconditionally forcing `t.Terrain[i] = 'P'` (FoldingFloor is *always* over Pit — no `over=` attribute needed or accepted, unlike gates, which is simpler than the gate case), and collecting into a `Dictionary<char, List<int>> floorCells` exactly parallel to `gateCells`.
3. After the scan: `foreach (var kv in floorCells) t.FoldingFloors.Add(new FoldingFloor { Id = kv.Key.ToString(), Cells = kv.Value }); t.FoldingFloors.Sort(...)`.
4. **Legend parsing** (`ParseLegend`, lines 171-269): add a branch `else if (key.Length == 1 && key[0] >= 'a' && key[0] <= 'z')` parallel to the uppercase gate branch, parsing `initial=PIT` / `initial=FLOOR` via the existing `ParseAttributes` helper (deliberately **not** reusing gates' `OPEN`/`CLOSED` vocabulary — `PIT`/`FLOOR` matches the mechanic's own terrain-state names from Ruleset section 1.1/1.2, reducing confusion between the two mechanics' legend syntax). Default (no legend line) = `InitialPit = true`, matching the spec's own example (`a: initial=PIT`) and gates' safe-default precedent.
5. **`ResolveRef`** (lines 137-169, used for both wiring targets and `decoys:`): add a branch for single lowercase letters, checking `t.FloorIndex(token) >= 0`, mirroring the uppercase-gate branch exactly.
6. **`StaticLint`**: add the analogous "floor X has no altar wiring" warning; also reasonable to add a contiguity warning like gates already get (optional).
   - **No new disjointness check is needed here**: because ESN is a single-glyph-per-cell canvas, a cell can hold at most one of `{gate letter, floor letter, altar digit, door glyph, spawn glyph}` — gate/floor cell overlap is **structurally impossible** at the ESN-parse level, same as altar/door overlap already is. (This concern *does* matter in the reverse prefab→ESN direction — see section 7.)
7. **Serializer** (`ToEsn`, lines 309-324 and `BuildCanvas`, lines 327-348): add a floor-legend-line emitter (`f.Id + ": initial=" + (f.InitialPit ? "PIT" : "FLOOR")`) and a canvas-painting loop `foreach (var f in t.FoldingFloors) foreach (var c in f.Cells) rows[...][...] = f.Id[0];`, both directly parallel to the gate case. This preserves the doc's required lossless round-trip (section 5.4's "the mapping is total and reversible").

---

## 5. Solver changes (both `EscultSolver.cs` and Python `escult_solver/`)

The two solvers must move **together** because `fuzz_differential.py` (see section 8) cross-checks the Python solver's A*+segments mode against its own blind-exact mode, and the C# solver is meant to be the same algorithm — any asymmetry here is exactly the kind of bug this pair-testing exists to catch.

### 5.1 State-space extension (both languages)

Add a **new, independent bitmask** `FloorMask` (C#: `int` field on `EscultSolver.Node`; Python: 4th tuple element in the state key `(girl, cat, gmask, br, fmask)` or, cheaper, packed with `gmask` into one combined int if gate+floor count together stay ≤31 — I recommend keeping them **separate fields**, not packed, for readability and because it avoids a subtle bit-collision risk). Convention: bit=1 means **FLOOR** (open/walkable), bit=0 means **PIT** — deliberately consistent with `GateMask`'s bit=1=OPEN convention.

Why a *separate* mask rather than reusing `GateMask`/`Gates`: FoldingFloor cells must **never** appear in the ray-blocker set (`GetRays`'s `blockerK`/`classify`) or in the gate-closed set (`Layer.ClosedCells`) — keeping it fully orthogonal to gate machinery means the ray/blocker code needs **zero changes** at all (folding floors already "don't block throw rays in either state" for free, simply by never being added to any blocker set). This is the single biggest reason the mechanic is cheap to add correctly.

- `EscultSolver.cs`: `Key(Node s)` (line 133-136) gains `+ "|" + s.FloorMask`. `Clone` (line 417-420) copies it. `GetLayer` (line 141) signature becomes `GetLayer(int gateMask, int floorMask, ulong[] bridges)`, and every call site updates (there are ~8: `Solve()` init, `Expand()`, `ExpandBridgeSegments`, `HValue`, `ComputeReach` callers). Layer cache key (line 144) becomes `gateMask + "/" + floorMask + "/" + bk`.
- Python `layers.py`: `LayerCache.layer(gate_mask, floor_mask, bridges)`, cache key `(gate_mask, floor_mask, bridges)`. `search.py`'s state tuples grow a 5th element everywhere (`expand`, `_bounded_solve`, `_cat_cells`, `_normalize_cat` unaffected since they operate on the cat token, not the whole key).

### 5.2 `Layer.Walk` computation (both)

`GetLayer`'s walk-set builder (`EscultSolver.cs` lines 153-161; `layers.py` lines 71-76) gains one more disjunct:

```
ter == 'P' && IsFoldingFloorCell(i) && FloorBitSetOpen(i, floorMask)
```

i.e. a FoldingFloor cell is walkable exactly when its floor bit is 1, independent of the bridge set (it is *never* added to `bridges`, per 5.3). No change to the altar/door exclusion or the gate-closed exclusion — those already apply generically to any cell index.

### 5.3 BRIDGE must reject FoldingFloor cells (both, and **both Python code paths**)

> **Superseded 2026-08-17** by a player correction: a PIT-state FoldingFloor
> cell must be bridgeable exactly like ordinary pit, and once bridged it is a
> *permanent* bridge (SetOpen skips it forever after). See
> `Docs/ProcGen/01_Puzzle_Ruleset.md` section 6.3 for the current rule. The
> reasoning below is kept as the historical record of why the original build
> chose the opposite design — it was a real, considered tradeoff, just not
> the one the human playtester wanted once they saw it in play.

Resolves the spec's own open question explicitly: **bridging is never legal on a FoldingFloor cell, in either state.** This is the cheapest, most consistent choice (keeps FLOOR/PIT as the only two states, as the spec's own reasoning favors) and it is what makes the ray/blocker code untouched (5.1) actually correct — if bridging were ever allowed there, a permanently-bridged FoldingFloor cell would need to interact with the fold-back-to-PIT transition, reintroducing exactly the complexity option (a) is meant to avoid.

- `EscultSolver.ExpandBridgeSegments`'s `bridgeable` lambda (line 633-634): add `&& !Bit(floorCellSet, x)`.
- Python `search.py`: **two places**, both must change or the fuzzer's internal A*+segments-vs-blind-exact self-check (`check_case`, `fuzz_differential.py` lines 149-155) will immediately flag a divergence:
  - `_expand_bridge_segments`'s `bridgeable(x)` (line 277-279).
  - the exact per-cell fallback branch inside `expand()` when `not ctx.segments` (lines 195-200) — add the same `and not ((floor_cell_set >> p) & 1)` to the `cand[p] = c` condition.
- `model.py`/`EscultModel.cs`: add `floor_cell_set`/no direct C# equivalent needed (C# checks `T.FoldingFloors` list directly via a small `IsFoldingFloorCell(int)` helper, cheapest as a precomputed `bool[]` built once in the constructor, mirroring how `T.AltarAt`/`T.DoorAt` are precomputed).

### 5.4 SACRIFICE: extend V8 for both characters (both)

`EscultSolver.Expand()`'s altar loop (lines 559-616) and `search.py`'s altar loop (lines 158-191) both need:

- A second wired-cell bitset alongside `wired` (gate cells): `wiredFloor` (folding-floor cells), built the same way, resolving each `altar.Targets` string against **both** `T.GateIndex` and `T.FoldingFloorIndex` (only one will match per target — falls out naturally from trying both).
- `girlStands` filter extended: exclude cells in `wired ∪ wiredFloor` (was `wired` only).
- **New**: filter the `stands` list (candidate cat-landing cells adjacent to the altar) to also exclude `wiredFloor` cells — this is the "Cat crushes itself" case (a folding floor could sit directly adjacent to its own trigger altar). If `stands` becomes empty after filtering, `continue` (skip this altar from this state), exactly mirroring the existing `girlStands.Count == 0 → continue` pattern.
- `ngmask`/`nfmask` both computed via XOR over the resolved targets; `GetLayer(ngmask, nfmask, s.Bridges)`.
- New `Node.FloorMask = nfmask` on every produced successor.

This directly implements the option-(a) decision precisely as scoped in section 1: direction-agnostic, both characters, altar-local (naturally scoped since `altar.Targets` only lists what *this* altar wires).

### 5.5 Heuristic (`EscultSolver.HValue`/`ComputeReach`/`PitDist`; Python `heuristic.py`)

Recommend the **full, tight extension** (not the "leave it looser but still admissible" shortcut) because it's not much extra work and avoids a real performance regression on larger/procedurally-generated levels that use several FoldingFloors:

- `ComputeReach(gatesOpen, gateMask)` → `ComputeReach(gatesOpen, gateMask, floorsOpen, floorMask)`. The `closed[]` set gains folding-floor-PIT-state cells whenever `!floorsOpen`, exactly parallel to how gate-closed cells are added when `!gatesOpen`. Two call sites:
  - `relaxedReach = ComputeReach(true, 0, true, 0)` (fully relaxed, dead-state check) — **unchanged in effect**, since P cells are already always-passable there; this just makes the "floors also relaxed" intent explicit in the signature.
  - `gateReachCache[gateMask]` → becomes keyed on `(gateMask, floorMask)` and computed as `ComputeReach(false, gateMask, false, floorMask)` — this is the actually-meaningful change: a currently-PIT wired FoldingFloor now correctly counts as a lock the heuristic knows about (renaming this conceptually to "lockLB" in code comments, since it's no longer gate-only, is good hygiene but not required).
- `PitDist`'s `weight(c)` function (line 308 in C#; `heuristic.py` line 89-91): add `&& !IsFoldingFloorCell(c)` to the "costs 1 soul" condition — a FoldingFloor pit cell must be treated as **free** (weight 0) in this relaxation, since crossing it costs a SACRIFICE (accounted for by the lock-LB term above), never a BRIDGE-soul. Getting this wrong (leaving FoldingFloor cells contributing to `pitLB`) would double-count/over-penalize and could make the heuristic **inadmissible** (overestimate), which is the one class of bug that would silently break `min_cost` correctness — call this out as the single highest-risk line in the whole solver change.

`h0`/heuristic admissibility is the one place in this plan where a subtle mistake produces a *wrong, not just slow,* answer — flag for extra scrutiny in review.

### 5.6 `replay.py` (Python-only Tier-0 gate)

`_Replay.apply()`'s `SACRIFICE` handler (lines 184-215) needs the same `wired`-set extension (girl auto-reposition check must also exclude wired-floor cells) and must actually flip `self.floor_mask` (new field) so subsequent `MOVE`/`EXIT` steps see correct walkability. The `BRIDGE` handler (lines 217-242) needs the same "reject FoldingFloor cell" check as 5.3 (`if lv.floor_at[p] >= 0: return f'{cell} is a FoldingFloor cell — cannot BRIDGE it'`). There is no C# equivalent of Tier-0 replay (`EscultValidator` calls `EscultSolver.Solve()` directly, no separate replay tier), so this is Python-only.

### 5.7 `artifacts.py` (Python; C# equivalent is `EscultArtifacts.cs`)

- `build_level_json`: add a `floors` array parallel to `gates` (`{'id', 'cells', 'initialPit'}`).
- `compute_d_vectors`: D4 (`sum(len(a.targets) ...)`) and D7 (the altar→target distance loop) currently iterate only `a.targets` (gate indices). Since I'm keeping `floor_targets` as a **separate** list on `Altar` (see 5.8), these two loops need an added pass over `a.floor_targets` or they will silently undercount D4/D5/D7 for any level using FoldingFloor wiring — this is exactly the kind of "forgot to touch a second file" bug the differential/fuzz infrastructure exists to catch, so it's worth a dedicated hand-authored test case (section 8).
- `EscultArtifacts.cs`: same shape of change — a `foldingFloors` JSON array built the same way as the existing `gates` array (line 65-68), inserted into the level.json emitter.

### 5.8 `model.py`/`EscultModel.cs` model-level additions

- Python `Level`: `floors` list, `floor_at`, `floor_cell_masks`, `initial_floor_mask` (mirrors `initial_gate_mask`), plus `Altar.floor_targets` (a **new, separate** list from `Altar.targets`, not a tagged union) — additive and non-breaking, since every existing piece of code that reads `a.targets` continues to mean "gate indices only," and nothing needs to learn to distinguish tagged union members.
- `parse_esn`: mirror the C# glyph/legend changes from section 4 (new `elif ch.islower() and ch.isalpha()` branch; legend regex branch for `initial=PIT/FLOOR`; wiring-target resolution tries `floors` dict in addition to `gates`).
- Python V5 lint's `walkable0()` helper (lines 282-288) should also treat a cell covered by an *initially-open* FoldingFloor as walkable, mirroring how it already treats gate-closed cells — currently only C# `EscultModel`/`EscultValidator` and Python's parser have *some* divergence in what V5 checks (Python checks spawn-neighbor walkability at parse time; C# doesn't do this specific neighbor check in `EscultValidator`, only in the solver's spawn-walkability guard) — this pre-existing asymmetry is out of scope to fix, but the FoldingFloor addition should be applied consistently wherever each language currently does this check, not left half-done.

---

## 6. `EscultValidator.cs`

Because the FoldingFloor mechanic was deliberately designed (both in the ruleset's registry philosophy and in my solver design above) to be fully generic from the solver's `Result` outward, **most of D1/D2/D4/D5 need zero validator changes**:

- D1 (`WitnessLength`), D2 (`SoulBudget - MinCost`), D5 (`WitnessMaxAltarFires`) are already computed purely from the witness/altar-fire-count, blind to what an altar's targets *are* — no change.
- D4 (`ComputeVectors`, lines 173-184) iterates `a.Targets` for **every** altar already, counting edges regardless of target type — no change needed; FoldingFloor wiring edges are automatically counted.
- D7 (line 188-213) has an `if/else` on `tg.StartsWith("d")` vs. gate-cell lookup — needs a **third branch** for floor targets (`T.FloorIndex(tg)` → nearest cell of `T.FoldingFloors[fi].Cells`), otherwise a FoldingFloor-wired altar's D7 contribution silently falls through to the gate branch, likely throwing or mis-measuring. This is a real, necessary change.
- D9 (ground islands, line 217-232): **no change** — it's explicitly a static-terrain measure (`t.Terrain[i] != 'G'`) that already correctly ignores bridges; FoldingFloor cells (terrain `P`) should be excluded the same way, by design, consistent with how bridges also don't inflate D9.

**V6 (element relevance, lines 112-132)**: needs a new `foreach (var f in t.FoldingFloors) if (!s.UsedFloors.Contains(f.Id) && !t.Decoys.Contains(f.Id)) irrelevant.Add("floor " + f.Id);` — which requires `EscultSolver.Result` to grow a `HashSet<string> UsedFloors`, populated in the same backward pass that already populates `UsedGates`/`UsedDoors` (`Solve()`, lines 872-889): the `if (tg.StartsWith("d")) ... else UsedGates.Add(tg);` needs a third branch resolving via `T.FloorIndex(tg)`.

**No new V-check ID is warranted**, consistent with the spec's own framing (it explicitly says option (b), not (a), is what "adds a corresponding new V-check"). What changes is text/scope only:
- V8's `Note` string (line 136) should be updated to describe the extended scope ("...and every FoldingFloor cell, checked against both characters").
- The gate/floor cell-overlap concern is **not** a new V-check either — it's structurally impossible at ESN-parse time (section 4.6) and is instead handled as a prefab-converter-time warning (section 7).

---

## 7. `EscultPrefabConverter.cs`

### Forward (`BuildPrefab`, lines 114-273)

- New required-asset consts: a `FoldingFloorPrefabPath` (recommend adding `Assets/Prefabs/FoldingFloor.prefab` — a bare GameObject + `FoldingFloorController`, no Tilemap/collider children needed, unlike `Gate.prefab`, since FoldingFloor borrows the shared Ground/Hell tilemaps rather than owning its own render/collision layer) and a `FloorOpenTilePath` (can initially alias `FloorTilePath` as a placeholder, flagged for an art pass).
- New loop, parallel to the gate loop (lines 187-202):
  ```csharp
  var floorGoById = new Dictionary<string, GameObject>();
  foreach (var f in t.FoldingFloors)
  {
      var go = (GameObject)PrefabUtility.InstantiatePrefab(floorFloorPrefab);
      go.name = "FoldingFloor " + f.Id;
      go.transform.SetParent(gridGo.transform, false);
      var ctrl = go.GetComponent<FoldingFloorController>();
      var so = new SerializedObject(ctrl);
      var cellsProp = so.FindProperty("cells");
      cellsProp.arraySize = f.Cells.Count;
      for (int k = 0; k < f.Cells.Count; k++) cellsProp.GetArrayElementAtIndex(k).vector3IntValue = CellOf(t, f.Cells[k]);
      so.FindProperty("INITIAL_FLOOR_OPEN").boolValue = !f.InitialPit;
      so.FindProperty("hellMap").objectReferenceValue = hell;
      so.FindProperty("groundMap").objectReferenceValue = ground;
      so.ApplyModifiedPropertiesWithoutUndo();
      floorGoById[f.Id] = go;
  }
  ```
- Altar-wiring loop (lines 206-225): extend the `foreach (var target in a.Targets)` body to also try `floorGoById.TryGetValue(target, out var floorGo)` before falling to the "not a gate" warning, adding `floorGo` to the same `connected` list passed to `AlterController.connectedObjects` (this is exactly where reusing `IOpenable` pays off — no separate wiring list needed on the Unity side).
- `LevelManager` wiring block (lines 241-260): add `foldingFloors` array population, mirroring `gates`.
- Terrain painting (lines 163-173): **no change** — `t.Terrain[i]` for a FoldingFloor cell is already `'P'` (forced at parse time, section 4.2), so the existing `case 'P': hell.SetTile(...)` line already paints the correct base tile; the FoldingFloor loop above then does its own independent membership bookkeeping without needing to touch terrain painting.

### Reverse (`FromInstance`, lines 371-553)

- New: `var floors = root.GetComponentsInChildren<FoldingFloorController>(true).OrderBy(...).ToList();`.
- New gate/floor cell-overlap guard, extending the existing `claimedGateCells` pattern (lines 478-509): share one `claimedCells` `HashSet<int>` between the gate-cell-claiming loop and a new floor-cell-claiming loop, so a floor stealing a gate's cell (or vice versa) produces a `res.Warnings` entry ("cell (x,y) claimed by both gate X and folding-floor a — used gate's terrain, floor id dropped from that cell") instead of silently letting the later-processed loop overwrite the terrain array. **This is the one place a real disjointness check earns its keep**, since Unity scene authoring (unlike the ESN canvas) has no structural guarantee against overlap.
- New altar-wiring read-back (in the altar loop, lines 517-533): extend the `if (gc != null ...)` chain with `else if (obj.GetComponent<FoldingFloorController>() is FoldingFloorController fc) altar.Targets.AddRange(idsByFloorController[fc]);` mirroring the gate case.
- `t.Terrain[c] = 'P'` override for floor cells after the terrain scan, mirroring the existing gate-cell terrain override (lines 510-513), but unconditional (no `OverPit` branch needed).

---

## 8. Test/verification plan

### 8.1 What actually exists today (important gap to flag)

I read `fuzz_differential.py` in full: contrary to `02_Generation_Pipeline.md`'s claim that the two solvers are "differentially tested against each other," the fuzzer as written **only** compares the Python region-abstraction solver in two internal modes (A*+segments vs. blind exact) against each other, and both against `solve_esn_legacy.py` (a retired Python oracle). **There is no automated harness that invokes `Assets/Editor/ProcGen/EscultSolver.cs` at all** — I grepped the whole `Docs/ProcGen/Tools/` tree and `Assets/Editor/ProcGen/*.cs` for any subprocess/batchmode bridge and found none; `EscultStudioWindow.cs`/`EscultLevelBrowser.cs` only expose interactive Editor UI, no `-batchmode -executeMethod` CLI entry point exists for the C# solver. This is a pre-existing infrastructure gap, not something introduced by FoldingFloor, but it directly affects how "differential testing" can realistically be exercised for this change — flag this to the human reviewer/implementer rather than silently pretending the doc's claim is currently automated.

### 8.2 Recommended test plan given that reality

1. **Python-internal differential fuzzing (the part that *is* automated today)**: extend `fuzz_differential.py`'s `gen_level` to occasionally emit lowercase FoldingFloor cells (a straight run of 1-3 cells, like the existing gate-generation code at lines 60-77) with `initial=PIT`/`initial=FLOOR` and altar wiring that mixes gate and floor targets. Run with `--cases 2000+` and confirm `A*+segments` vs. `blind exact` (both new-solver modes) agree — this is the check most likely to catch a mistake in section 5.3/5.4/5.5 (BRIDGE-rejection and heuristic correctness), since those are exactly the two code paths that must move together within Python. Since `solve_esn_legacy.py` (the third leg of today's fuzzer) has no concept of FoldingFloor and never will, it should be **excluded** from FoldingFloor-bearing generated cases (mirroring how the fuzzer already excludes `initial=OPEN` gates as a "known deliberate divergence").
2. **Manual C#-vs-Python cross-check (fills the automation gap above)**: since no batch bridge exists, hand-verify a small, fixed set of hand-authored FoldingFloor `.esn.txt` levels (see 8.3) by running `Docs/ProcGen/Tools/solve_esn.ps1` (or the Python CLI directly, `python -m escult_solver.cli --esn-path ... --mode full`) **and** opening the same ESN in `Escult/Studio` (`EscultStudioWindow.OpenWith`) to run the C# `EscultSolver` via its Editor UI, then diff `solvable`/`minCost`/witness element-usage by eye. This is a real, human-executed step (not something I can automate in this plan), and should be repeated any time either solver's FoldingFloor code changes. **Recommend, as a real follow-up (flagged as out-of-scope for this plan but worth a ticket)**: add a `-batchmode -executeMethod` entry point to `EscultCli.cs` that runs `EscultSolver` on an ESN path and prints the same JSON shape as the Python CLI, so this cross-check can eventually be automated the way the doc already claims it is.
3. **Minimal hand-authored ESN sanity level**: a small enclosed room, perimeter `#`, one FoldingFloor (`a`) of 2-3 cells separating a spawn island from the door island, one altar wired to `a` only, `a: initial=PIT`. Intended solution: Cat sacrifices the altar (opens the floor, -1 soul) → both characters walk across for free → Girl exits. A second altar wired to the *same* floor (parity re-fire, mirroring the ESN worked example's `2 -> A` bait pattern) should demonstrate the exact "motivated re-fire payoff" the player review asked for (opens a *new* crossing on the second altar, or re-closes the first — either is fine as a sanity check, the point is exercising the XOR-toggle path with a floor target). Verify: (a) both solvers agree on `min_cost`/`solvable`; (b) `V6`/`UsedFloors` correctly marks `a` used; (c) a hand-attempted `BRIDGE` intent step targeting a cell of `a` is correctly rejected by `replay.py`; (d) in-editor (via `EscultPrefabConverter.BuildPrefab` + Play mode), confirm the SACRIFICE is refused with the "can't" sound when the Cat itself stands on `a`'s only altar-adjacent cell while `a` is PIT-going-to-close (exercises the new `stands`-filtering / `AnyoneUnderFoldingFloors` code end-to-end), and that pressing `R` resets the floor to `PIT` regardless of its state when reset was pressed (exercises `FoldingFloorController.ResetFloor`/`LevelManager.ResetLevel`).
4. **Existing regression suite**: run `Docs/ProcGen/Tools/fuzz_differential.py` (unmodified generator, i.e. the pre-existing non-FoldingFloor cases) after the change to confirm zero regression in the gate-only path — since FoldingFloor state is a wholly separate bitmask/list, gate-only levels should produce byte-identical `FloorMask == 0` behavior throughout, but this is exactly the kind of assumption worth actually re-running the existing 2000-case fuzz suite to confirm rather than trusting by inspection.

---

## 9. Suggested implementation order / milestones

Ordered so each milestone is independently buildable and verifiable before the next depends on it:

1. **`EscultModel.cs`** (`FoldingFloor` class, `Topology.FoldingFloors`/`FloorAt`/`FloorIndex`) — no behavior yet, just data shape. Trivially verifiable (compiles, unit-testable in isolation).
2. **`EsnParser.cs`** (glyph, legend, `ResolveRef`, `ToEsn`/`BuildCanvas`) — verify round-trip losslessness by hand: parse a hand-written FoldingFloor ESN, re-serialize, diff. This can be fully verified with no solver changes at all (parse → topology → re-emit).
3. **Python `model.py`** mirror of step 2 (parser only) — cross-check against C# by parsing the same ESN text in both and comparing the resulting `Topology`/`Level` field-by-field (cells, initial state, wiring). Do this **before** touching either solver's search code, so a parser mismatch can't masquerade as a search-algorithm bug later.
4. **Solver state-space extension**, C# and Python **together, in the same change** (section 5.1-5.4): `FloorMask`, `Layer.Walk`, BRIDGE rejection, SACRIFICE V8 extension. Verify via the hand-authored level (8.3) in both languages before touching the heuristic.
5. **Heuristic extension** (section 5.5) — verify by re-running the hand-authored level with `--dijkstra` (heuristic off) vs. default (heuristic on) in Python and confirming identical `min_cost`; this isolates heuristic-admissibility bugs from search-correctness bugs, since a wrong-but-not-inadmissible heuristic would give a different (worse) answer under `--dijkstra` off, while an *inadmissible* heuristic would give a wrong answer only with it on.
6. **`EscultValidator.cs`** + Python `artifacts.py`/`heuristic.py` D-vector plumbing (section 6, 5.7) — verify V6/D4/D7 numbers on the hand-authored level match hand-computed expectations.
7. **Engine layer** (`FoldingFloorController`, `AlterController`, `CatInteractController`, `LevelManager`) — buildable independently of the ProcGen pipeline once step 1 exists, since a `FoldingFloorController` can be hand-wired into a test scene manually before the converter can build it automatically. Verify in Play mode against a hand-built test scene first.
8. **`EscultPrefabConverter.cs`** (forward + reverse) — last, since it depends on everything above: `Topology` shape (1), ESN parsing (2), and the engine component's serialized-field names (7) all need to be stable first.
9. **(Flagged, optional, needs human confirmation on priority)**: `EscultStudioWindow.cs`/`EscultStudioCanvas.cs`/`EscultStudioDoc.cs` interactive-editor support for placing/wiring FoldingFloor cells visually. Not required for the mechanic to function end-to-end (hand-authored `.esn.txt` + the CLI pipeline is sufficient), but the Studio GUI currently has no lowercase-glyph tool (`StudioTool` enum has no Floor case), so without this, level designers using the Studio window specifically cannot place FoldingFloors interactively — only by hand-editing ESN text. Given the task's explicit numbered scope (1-9) doesn't mention the Studio GUI, I'm treating this as an explicit **out-of-scope-but-flagged** follow-up rather than silently including or silently dropping it.

**Genuinely risky/ambiguous items a human should confirm before an implementer commits:**
- The heuristic-tightness choice in 5.5 (full lock-LB extension vs. the cheaper "leave it looser" fallback) — I recommend the full extension, but it's more code touching a part of the solver (`ComputeReach`/heuristic) that's subtle enough to get wrong in a way that's hard to catch by inspection (inadmissibility bugs don't crash, they just silently return a wrong `min_cost`).
- The direction-agnostic vs. direction-aware choice for the V8 floor-crush check (5.4) — I chose direction-agnostic to match V8's literal precedent and the spec's literal wording, but it does forbid some technically-safe sacrifices (opening a floor a character happens to stand on is harmless but currently gets blocked too); confirm this trade-off is acceptable to design.
- Art assets (`floorOpenTile` and any distinct visual for a FoldingFloor-in-PIT-state vs. an ordinary pit) don't exist yet — functionally fine to placeholder, but a real design/art decision, not mine to make.
- Whether `Assets/Prefabs/FoldingFloor.prefab` should exist as a saved asset (my recommendation, for converter-loading consistency with Gate/Alter/Door) vs. being constructed purely in code — low-risk either way, worth a quick confirm.

### Critical files for implementation
- `Assets/Editor/ProcGen/EscultSolver.cs`
- `Docs/ProcGen/Tools/escult_solver/search.py`
- `Assets/Editor/ProcGen/EsnParser.cs`
- `Assets/Scripts/Interactables/AlterController.cs`
- `Assets/Editor/ProcGen/EscultPrefabConverter.cs`
