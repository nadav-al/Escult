using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;

public class AlterController : MonoBehaviour
{
    [SerializeField] private List<GameObject> connectedObjects;
    private List<IOpenable> openables;
    private List<Tilemap> gatesTilemaps;
    private List<FoldingFloorController> foldingFloors;   // NEW: anti-crush check needs these separately
    [SerializeField] private GameObject gateOutlinePrefab;
    private List<GameObject> gatesOutlines;
    // FoldingFloor has no Tilemap/prefab of its own to source an outline from, so it reuses the
    // existing bridgeOutline prefab (Assets/Prefabs/bridgeOutline.prefab) — a folding floor is
    // bridge-like terrain (pit that becomes crossable), so its hover/highlight visual language
    // fits without needing a bespoke new outline asset.
    [SerializeField] private GameObject bridgeOutlinePrefab;
    private List<GameObject> floorOutlines;
    [SerializeField] private GameObject altarOutlinePrefab;
    private GameObject altarOutline;
    [SerializeField] private AudioSource gateSound;
    [SerializeField] private AudioSource altarSound;

    private void Awake()
    {
        openables = new List<IOpenable>();
        gatesTilemaps = new List<Tilemap>();
        foldingFloors = new List<FoldingFloorController>();
        gatesOutlines = new List<GameObject>();
        floorOutlines = new List<GameObject>();
        foreach (var obj in connectedObjects)
        {
            openables.Add(obj.GetComponent<IOpenable>());
            var floorCtrl = obj.GetComponent<FoldingFloorController>();
            if (floorCtrl != null)
            {
                foldingFloors.Add(floorCtrl);
                if (bridgeOutlinePrefab != null)
                {
                    foreach (var cell in floorCtrl.Cells)
                    {
                        GameObject currOutline = Instantiate(bridgeOutlinePrefab);
                        currOutline.transform.position = floorCtrl.GetCellCenterWorld(cell);
                        currOutline.SetActive(false);
                        floorOutlines.Add(currOutline);
                    }
                }
                continue;    // no Tilemap of its own — cell outlines come from the shared maps above
            }
            if(!obj.CompareTag(Tags.Door))
            {
                var currGateTilemap = obj.GetComponent<Tilemap>();
                gatesTilemaps.Add(currGateTilemap);
                foreach (var position in currGateTilemap.cellBounds.allPositionsWithin)
                {
                    if (!currGateTilemap.HasTile(position))
                    {
                        continue;
                    }

                    GameObject currOutline = Instantiate(gateOutlinePrefab);
                    currOutline.transform.position = currGateTilemap.GetCellCenterWorld(position);
                    currOutline.SetActive(false);
                    gatesOutlines.Add(currOutline);
                }
            }
        }
        altarOutline = Instantiate(altarOutlinePrefab);
        altarOutline.transform.position = transform.position;
        altarOutline.SetActive(false);
    }
    public void Sacrifice()
    {
        if (openables.Count != 0)
        {
            gateSound.Play();
            altarSound.Play();
        }
        foreach (var openable in openables)
        {
            openable.SwapOpenState();
        }
    }


    public bool GirlUnderGates(Vector3 girlPosition)
    {
        foreach (var gate in gatesTilemaps)
        {
            if (gate.HasTile(gate.WorldToCell(girlPosition)))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Anti-crush interlock extended to FoldingFloor cells (Ruleset section 6.3, option (a)):
    /// unlike a gate (which only interlocks the Girl — the Cat may legally end up "in limbo"
    /// inside a gate its own sacrifice just closed), a FoldingFloor toggling under the Cat
    /// itself is also illegal, since a PIT-state floor is not a place either character can
    /// stand. Checked against BOTH characters, direction-agnostically (blocks the sacrifice
    /// regardless of whether it would open or close the floor) — mirrors the solver's
    /// `stands`/`girlStands` filtering in EscultSolver.Expand()/search.py exactly.
    ///
    /// A permanently-bridged cell is excluded from this check: it's ordinary safe ground now
    /// (SetOpen() skips it forever), so there is no risk of it folding under whoever is
    /// standing there — same as standing on an ordinary bridged pit cell was never interlocked.
    /// </summary>
    public bool AnyoneUnderFoldingFloors(Vector3 girlPosition, Vector3 catPosition)
    {
        foreach (var floor in foldingFloors)
        {
            var girlCell = floor.WorldToCell(girlPosition);
            var catCell = floor.WorldToCell(catPosition);
            if ((floor.ContainsCell(girlCell) && !floor.IsCellBridged(girlCell)) ||
                (floor.ContainsCell(catCell) && !floor.IsCellBridged(catCell)))
            {
                return true;
            }
        }
        return false;
    }

    public void ShowOutlines(bool displayMode)
    {
        altarOutline.SetActive(displayMode);
        foreach (var gOutline in gatesOutlines)
        {
            gOutline.SetActive(displayMode);
        }
        foreach (var fOutline in floorOutlines)
        {
            fOutline.SetActive(displayMode);
        }
    }

    public void DestroyOutlines()
    {
        foreach (var gOutline in gatesOutlines)
        {
            Destroy(gOutline);
        }
        foreach (var fOutline in floorOutlines)
        {
            Destroy(fOutline);
        }
        Destroy(altarOutline);
    }
}