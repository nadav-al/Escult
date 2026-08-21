using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;

public class LevelManager : MonoBehaviour
{
    [SerializeField] private GameObject girl;
    [SerializeField] public Vector3 girlPos;
    private GirlInteractController girlInteractController;
    [SerializeField] private GameObject cat;
    [SerializeField] private bool isCatInLevel = true;
    [SerializeField] private Vector3 catPos;
    private Animator catAnimator; 
    private Animator girlAnimator;
    [SerializeField] private CatInteractController catInteractController;
    [SerializeField] private CatPickupController catPickupController;
    [SerializeField] private TileBase hellTile;
    [SerializeField] private Tilemap groundMap;
    [SerializeField] private Tilemap hellMap;
    private SoulsController soulsController;
    [SerializeField] private List<GameObject> gates;
    [SerializeField] private List<GameObject> doors;
    [SerializeField] private List<GameObject> altars;
    [SerializeField] private List<GameObject> foldingFloors;
    [SerializeField] private bool isDoorOpen;
    private GraphicCatSoulsController catGraphicSoulsController;
    [SerializeField] private string tier = "";   // difficulty tier, e.g. "easy"/"medium"/"hard" — populated by the ESN->prefab converter from report.json when available; empty for hand-authored levels

    public string GetTier()
    {
        return string.IsNullOrEmpty(tier) ? "unknown" : tier;
    }


    // Start is called before the first frame update
    void Awake()
    {
        catInteractController = cat.GetComponent<CatInteractController>();
        catPickupController = cat.GetComponent<CatPickupController>();
        soulsController = cat.GetComponent<SoulsController>();
        girlInteractController = girl.GetComponent<GirlInteractController>();
        catAnimator = cat.GetComponent<Animator>();
        girlAnimator = girl.GetComponent<Animator>();
        catGraphicSoulsController = cat.GetComponent<GraphicCatSoulsController>();
        if (!isCatInLevel)
        {
            cat.SetActive(false);
        }
    }

    public void SetActive(bool isActive)
    {
        gameObject.SetActive(isActive);
        ResetComponents();
        
    }

    public void ResetLevel()
    {
        // Reset Cat
        soulsController.ResetSouls();
        if (isCatInLevel)
        {
            catInteractController.ResetBloodBridgeOutline();
            catInteractController.getRidOfMovingBridges();
            cat.transform.position = catPos;
            catPickupController.dropCat(catPos);
            cat.SetActive(true);
            catAnimator.Rebind();
            catGraphicSoulsController.ShowHealthBar(true);
        }
        else
        {
            cat.SetActive(false);
            catGraphicSoulsController.ShowHealthBar(false);
        }
        

        // Reset Girl
        girl.transform.position = girlPos;
        girl.SetActive(true); 
        girlInteractController.SetHoldsCat(false);
        girlAnimator.Rebind();

        GateContoller gateCtrl;
        // Reset Gates
        foreach (var gate in gates)
        {
            gate.SetActive(true);
            gateCtrl = gate.GetComponent<GateContoller>();
            gateCtrl.ResetGate();
        }

        // Reset FoldingFloors — required for V9 determinism/replayability: without this, 'R'
        // would leave folding floors in whatever state the player last left them.
        foreach (var floor in foldingFloors)
        {
            floor.GetComponent<FoldingFloorController>().ResetFloor();
        }

        // Reset Tilemaps
        resetBloodTiles();
        
        // Reset Doors
        foreach (var door in doors)
        {
            IOpenable doorCtrl = door.GetComponent<DoorController>();
            doorCtrl.SetOpen(isDoorOpen);
        }
        
        catAnimator.Play(AnimationNames.ReviveState);
    }

    private void ResetComponents()
    {
        catPickupController = cat.GetComponent<CatPickupController>();
        catInteractController = cat.GetComponent<CatInteractController>();
        soulsController = cat.GetComponent<SoulsController>();
        catAnimator = cat.GetComponent<Animator>();
        girlAnimator = girl.GetComponent<Animator>();
        girlInteractController = girl.GetComponent<GirlInteractController>();
    }

    private void SetCatTilemaps()
    {
        catPickupController.setHellmap(hellMap);
        catInteractController.setHellmap(hellMap);
        catInteractController.setGroundmap(groundMap);
        catInteractController.setGates(gates);
    }

    private void SetFloorTilemaps()
    {
        foreach (var floor in foldingFloors)
        {
            floor.GetComponent<FoldingFloorController>().SetTilemaps(groundMap, hellMap);
        }
    }

    public void StartNewLevel()
    {
        // Reset Components
        cat.SetActive(true);
        girl.SetActive(true);
        ResetComponents();
        SetCatTilemaps();
        SetFloorTilemaps();
        ResetLevel();
    }

    public bool hasGates(Vector3Int catCellLookPos)
    {
        foreach (var gate in gates)
        {
            if (gate.activeSelf && gate.GetComponent<Tilemap>().HasTile(catCellLookPos))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Mirrors hasGates(Vector3Int) but without the activeSelf check: a
    /// FoldingFloorController's GameObject is always active — it doesn't toggle its own
    /// active state, it writes tiles directly into the shared Ground/Hell tilemaps.</summary>
    public bool hasFoldingFloor(Vector3Int cell)
    {
        foreach (var f in foldingFloors)
        {
            if (f.GetComponent<FoldingFloorController>().ContainsCell(cell))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Called by CatInteractController right after it commits a permanent bridge:
    /// if `cell` belongs to one of this level's FoldingFloors, that controller must stop
    /// touching the cell's tiles forever (mirrors hasFoldingFloor's iterate-and-find pattern).
    /// No-op for a cell that isn't part of any FoldingFloor (i.e. an ordinary pit bridge).</summary>
    public void MarkFoldingFloorCellBridged(Vector3Int cell)
    {
        foreach (var f in foldingFloors)
        {
            var ctrl = f.GetComponent<FoldingFloorController>();
            if (ctrl.ContainsCell(cell))
            {
                ctrl.MarkCellBridged(cell);
                return;
            }
        }
    }

    public bool getCatInLevel()
    {
        return isCatInLevel;
    }

    public void resetBloodTiles()
    {
        List<Vector3Int> bridgeLocations = catInteractController.GetBridgeList();
        List<TileBase> hellOrigTiles = catInteractController.GetOriginalHellTileList();
        for (int i = 0; i < bridgeLocations.Count; ++i)
        {
            hellMap.SetTile(bridgeLocations[i], hellOrigTiles[i]);
            groundMap.SetTile(bridgeLocations[i], null);
        }
    }

    public void DestroyLevelOutlines()
    {
        foreach (var altar in altars)
        {
            altar.GetComponent<AlterController>().DestroyOutlines();
        }
    }
}