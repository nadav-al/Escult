using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;

/// <summary>
/// FoldingFloor (Ruleset section 6.3): an altar-triggered cell set that toggles between
/// PIT (ordinary impassable pit, Cat flies over on a throw) and FLOOR (free, reversible
/// walkable ground) — a gate that flips the terrain itself instead of adding a wall.
///
/// Unlike Gate, FoldingFloor has no Tilemap/collider of its own: it borrows the shared
/// Ground/Hell tilemaps (same pattern CatInteractController's blood-bridge tile-swap
/// already uses), so a plain cell list is the right data structure here.
/// </summary>
public class FoldingFloorController : MonoBehaviour, IOpenable
{
    [SerializeField] private List<Vector3Int> cells;

    // Deliberately NON-inverted, unlike GateContoller.INITIAL_GATE_STATUS (which actually
    // means "gate object active = blocking" — see EscultPrefabConverter.cs's comment
    // "INITIAL_GATE_STATUS: true = tilemap active = blocking", a confusing inversion baked
    // into that class from how ResetGate()/SetOpen() interact with gameObject.SetActive).
    // Here `true` means literally "the floor starts open/walkable" — no inversion.
    [SerializeField] private bool INITIAL_FLOOR_OPEN;

    [SerializeField] private Tilemap hellMap;
    [SerializeField] private Tilemap groundMap;

    // Distinct ground-tile visual from the Cat's permanent blood-bridge tile, so players can
    // tell "togglable floor" apart from "the Cat's permanent bridge". Art asset TBD (human
    // decision, see plan section 9) — functionally falls back fine to whatever the converter
    // wires here (it currently aliases the plain floor tile as a placeholder).
    [SerializeField] private TileBase floorOpenTile;

    private bool floorOpen;
    private List<TileBase> originalHellTiles;

    // Cells the Cat has permanently bridged (see CatInteractController.MarkFoldingFloorCellBridged
    // path): a bridge never reverts, exactly like bridging ordinary pit — once a specific cell is
    // in here, this controller must never write its tiles again. Walkability of a FoldingFloor
    // cell is therefore floorOpenBit(cell) OR isBridged(cell), a plain OR, not a 3-state machine.
    private HashSet<Vector3Int> bridgedCells = new HashSet<Vector3Int>();

    /// <summary>
    /// Injected by LevelManager at runtime (mirrors CatInteractController.setHellmap/
    /// setGroundmap) — NOT captured in Awake(): hellMap/groundMap aren't wired yet at that
    /// point for a converter-built level, so the "restore the exact original Hell tile"
    /// capture has to happen here, on first injection, before any ResetFloor()/SetOpen()
    /// call can run.
    /// </summary>
    public void SetTilemaps(Tilemap ground, Tilemap hell)
    {
        groundMap = ground;
        hellMap = hell;
        CaptureOriginalTiles();
    }

    private void CaptureOriginalTiles()
    {
        if (originalHellTiles != null || hellMap == null || cells == null) return;
        originalHellTiles = new List<TileBase>(cells.Count);
        foreach (var c in cells) originalHellTiles.Add(hellMap.GetTile(c));
    }

    /// <summary>Cell membership is a fixed, authored set — independent of the floor's
    /// current open/PIT state, so callers (the anti-crush check) get the same
    /// direction-agnostic behavior V8 already has for gates.</summary>
    public bool ContainsCell(Vector3Int cell)
    {
        return cells != null && cells.Contains(cell);
    }

    /// <summary>Called by LevelManager.MarkFoldingFloorCellBridged once the Cat commits a
    /// permanent bridge on one of this floor's cells. From this point on SetOpen() leaves
    /// that cell's tiles alone forever — it has graduated out of this floor's tile control,
    /// exactly like ordinary pit that got bridged.</summary>
    public void MarkCellBridged(Vector3Int cell)
    {
        bridgedCells.Add(cell);
    }

    /// <summary>True once MarkCellBridged has been called for this cell. Used by AlterController's
    /// anti-crush interlock: a bridged cell is ordinary safe ground now — SetOpen() will never
    /// fold it back to PIT under anyone, so it no longer needs the "under a folding floor" check.</summary>
    public bool IsCellBridged(Vector3Int cell)
    {
        return bridgedCells.Contains(cell);
    }

    /// <summary>Read-only view of the authored cell set — used by AlterController to place one
    /// outline instance per cell, mirroring how it walks a gate's Tilemap.cellBounds.</summary>
    public IReadOnlyList<Vector3Int> Cells => cells;

    /// <summary>World-space center of a cell, for outline placement (mirrors
    /// Tilemap.GetCellCenterWorld, which gate outlines use directly since a gate owns its own
    /// Tilemap — FoldingFloor has none, so it exposes the same lookup via its shared maps).</summary>
    public Vector3 GetCellCenterWorld(Vector3Int cell)
    {
        var tm = hellMap != null ? hellMap : groundMap;
        return tm != null ? tm.GetCellCenterWorld(cell) : Vector3.zero;
    }

    /// <summary>Cell-space conversion helper for callers that only have a world position
    /// (mirrors how gate tilemaps expose WorldToCell for AlterController.GirlUnderGates).
    /// groundMap/hellMap share one Grid, so either can supply the conversion.</summary>
    public Vector3Int WorldToCell(Vector3 worldPosition)
    {
        var tm = hellMap != null ? hellMap : groundMap;
        return tm != null ? tm.WorldToCell(worldPosition) : Vector3Int.zero;
    }

    public void SetOpen(bool openStatus)
    {
        floorOpen = openStatus;
        if (hellMap == null || groundMap == null || cells == null) return;   // not yet wired
        CaptureOriginalTiles();
        for (int i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            // A permanently-bridged cell has graduated out of this floor's tile control —
            // leave its tiles alone entirely, it's not this controller's concern anymore.
            if (bridgedCells.Contains(cell)) continue;
            if (openStatus)
            {
                hellMap.SetTile(cell, null);
                groundMap.SetTile(cell, floorOpenTile);
            }
            else
            {
                var original = (originalHellTiles != null && i < originalHellTiles.Count) ? originalHellTiles[i] : null;
                hellMap.SetTile(cell, original);
                groundMap.SetTile(cell, null);
            }
        }
    }

    public bool GetOpenStatus()
    {
        return floorOpen;
    }

    public void SwapOpenState()
    {
        SetOpen(!floorOpen);
    }

    /// <summary>Mirrors GateContoller.ResetGate(); must be wired into LevelManager.ResetLevel()
    /// (V9 determinism/replayability — 'R' must reset every FoldingFloor to its authored
    /// initial state regardless of what the player last left it in).</summary>
    public void ResetFloor()
    {
        SetOpen(INITIAL_FLOOR_OPEN);
    }

    public string getName()
    {
        return gameObject.name;
    }
}
