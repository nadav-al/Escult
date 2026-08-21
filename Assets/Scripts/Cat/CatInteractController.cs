using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Tilemaps;

public class CatInteractController : MonoBehaviour
{
    [SerializeField] private KeyCode interactButtonOpt1 = KeyCode.E;
    [SerializeField] private KeyCode interactButtonOpt2 = KeyCode.J;
    private bool isFocused = false;
    private bool alterNearby;
    [SerializeField] private AlterController alterController;
    [SerializeField] private SoulsController soulsCtrl;
    [SerializeField] private Transform girl;
    private FaceDirection catDirection;
    [SerializeField] private MovementController movementCtrl;
    [SerializeField] private Tilemap hellMap;
    [SerializeField] private Tilemap groundMap;
    [SerializeField] private TileBase bloodTile;
    private List<Vector3Int> catBridgePositions;
    private List<TileBase> hellOriginalTiles;
    [SerializeField] private GameObject gameManagerObj;
    [SerializeField] private GameManager gameManager;
    private List<GameObject> gates;
    [SerializeField] private Animator animator;
    private bool isSacrificeAnimationPlaying;
    private List<String> animNames;
    private bool isDeathAfterBridgeAnimationPlaying;
    [SerializeField] private CircleCollider2D circleCollider;
    private Vector3Int catCellLookPos;
    [SerializeField] private GameObject bloodOutline;
    [SerializeField] private GameObject movingBridgePrefab;
    [SerializeField] private List<GameObject> movingBridges;
    [SerializeField] private AudioSource deathSound;
    [SerializeField] private AudioSource bloodBridgeSound;
    [SerializeField] private AudioSource cantOpenGate;

    public List<Vector3Int> GetBridgeList()
    {
        return catBridgePositions;
    }

    public List<TileBase> GetOriginalHellTileList()
    {
        return hellOriginalTiles;
    }

    private void Awake()
    {
        gates = new List<GameObject>();
        movingBridges = new List<GameObject>();
        catBridgePositions = new List<Vector3Int>();
        hellOriginalTiles = new List<TileBase>();
        animNames = new List<String>
        {
            AnimationNames.Death, AnimationNames.Revive
        };
        bloodOutline.SetActive(false);

    }

    void Update()
    {
        animator.SetInteger("CatSouls", soulsCtrl.getSouls());
        
        if (isSacrificeAnimationPlaying)
        {
            var animStateInfo1 = animator.GetCurrentAnimatorStateInfo(0);
            var animName1 = animator.GetCurrentAnimatorClipInfo(0)[0].clip.name;

            if (animNames.Contains(animName1) && animStateInfo1.normalizedTime > 1.0f)
            {
                isSacrificeAnimationPlaying = false;
                // gameManager.down();
                animator.SetBool("CatSacrificed", false);
                if (soulsCtrl.IsDead())
                {
                    gameManager.SetFocusedCharacter(true);
                    gameManager.ApplyFocusToCharacters();
                    bloodOutline.SetActive(false);
                    gameObject.SetActive(false);
                }
            }
        }    
        
        if (isDeathAfterBridgeAnimationPlaying)
        {
            var animStateInfo2 = animator.GetCurrentAnimatorStateInfo(0);
            var animName2 = animator.GetCurrentAnimatorClipInfo(0)[0].clip.name;
        
            if (animName2.Equals(AnimationNames.Death) && animStateInfo2.normalizedTime > 1.0f)
            {
                isDeathAfterBridgeAnimationPlaying = false;
                // gameManager.down();
                gameObject.SetActive(false);
                gameManager.SetFocusedCharacter(true);
                gameManager.ApplyFocusToCharacters();
            }    
        }

        if (!isFocused)
        {
            if (alterNearby)
            {
                alterController.ShowOutlines(false);
            }
            bloodOutline.SetActive(false);
            
            return;
        }

        if (gameManager.isImportantAnimationsPlaying())
        {
            return;
        }
        catDirection = movementCtrl.faceDirection;
        bool catPitIndicator = catFacingPit();
        if (alterNearby)
        {
            alterController.ShowOutlines(true);
        }
        if (gameObject.layer != Layers.Air && 
            (Input.GetKeyDown(interactButtonOpt1) || Input.GetKeyDown(interactButtonOpt2)))
        {
            if (alterNearby)
            {
                if (!alterController.GirlUnderGates(girl.position) &&
                    !alterController.AnyoneUnderFoldingFloors(girl.position, transform.position))
                {
                    animator.SetBool("CatSacrificed", true);
                    isSacrificeAnimationPlaying = true;
                    // gameManager.up();
                    alterController.Sacrifice();
                    soulsCtrl.DecreaseSoul();
                    deathSound.Play();
                }
                else
                {
                    cantOpenGate.Play();
                }
            }
            else if (catPitIndicator)
            {
                addLocationToBridges();
                soulsCtrl.DecreaseSoul();
                hellMap.SetTile(catBridgePositions.Last(), null);
                groundMap.SetTile(catBridgePositions.Last(), bloodTile);
                // If this cell belongs to a FoldingFloor, it just graduated out of that
                // floor's tile control permanently — same as ordinary pit, a bridge never
                // reverts, so the owning controller must stop touching it on future toggles.
                gameManager.getLevel().MarkFoldingFloorCellBridged(catBridgePositions.Last());
                if (soulsCtrl.IsDead())
                {
                    bloodOutline.SetActive(false);
                    animator.SetInteger("CatSouls", 0);
                    isDeathAfterBridgeAnimationPlaying = true;
                    // gameManager.up();
                    deathSound.Play();
                }
                else
                {
                    bloodBridgeSound.Play();
                }
            } 
        }

        
    }


    // This function also adds the gate to the list and as such, we must make sure here that we can build
    // The gate.
    private bool catFacingPit()
    {
        catCellLookPos = groundMap.WorldToCell(circleCollider.bounds.center);
        switch (catDirection)
        {
            case FaceDirection.Up:
                catCellLookPos += Vector3Int.up;
                break;
            case FaceDirection.Right:
                catCellLookPos += Vector3Int.right;
                break;
            case FaceDirection.Down:
                catCellLookPos += Vector3Int.down;
                break;
            case FaceDirection.Left:
                catCellLookPos += Vector3Int.left;
                break;
        }

        // A FoldingFloor cell is bridgeable exactly like ordinary pit whenever it is
        // currently showing as a PIT (hellMap.HasTile is only true in that state —
        // FoldingFloorController.SetOpen clears the Hell tile the moment it opens), so
        // there is deliberately no extra hasFoldingFloor() exclusion here anymore.
        if (gameObject.layer != Layers.Air && hellMap.HasTile(catCellLookPos) &&
            !gameManager.getLevel().hasGates(catCellLookPos))
        {
            bloodOutline.SetActive(true);
            bloodOutline.transform.position = hellMap.GetCellCenterWorld(catCellLookPos);
            return true;
        }
        bloodOutline.SetActive(false);
        return false;
    }
    
    
    private void addLocationToBridges()
    {
        catBridgePositions.Add(catCellLookPos);
        hellOriginalTiles.Add(hellMap.GetTile(catCellLookPos));
        GameObject movingBridge = Instantiate(movingBridgePrefab);
        movingBridge.transform.position = hellMap.GetCellCenterWorld(catCellLookPos);
        movingBridges.Add(movingBridge);
    }

    public void SetFocus(bool isFocused)
    {
        this.isFocused = isFocused;
    }

    private void OnCollisionEnter2D(Collision2D col)
    {
        if (col.gameObject.CompareTag(Tags.Alter))
        {
            alterNearby = true;
            alterController = col.gameObject.GetComponent<AlterController>();
            alterController.ShowOutlines(true);
        }
    }

    private void OnCollisionExit2D(Collision2D col)
    {
        if (col.gameObject.CompareTag(Tags.Alter))
        {
            alterController.ShowOutlines(false);
            alterNearby = false;
            alterController = null;
        }
    }

    public void setHellmap(Tilemap tilemap)
    {
        hellMap = tilemap;
    }
    
    public void setGroundmap(Tilemap tilemap)
    {
        groundMap = tilemap;
    }

    public void ResetBridgeList()
    {
        catBridgePositions.Clear();
        hellOriginalTiles.Clear();
    }

    public void ResetBloodBridgeOutline()
    {
        bloodOutline.SetActive(false);
    }
    public void getRidOfMovingBridges()
    {
        foreach (var bridge in movingBridges)
        {
            Destroy(bridge);
        }
        movingBridges.Clear();
    }

    public void setGates(List<GameObject> gatesList)
    {
        gates = gatesList;
    }
    
    public bool isImportantAnimationPlaying()
    {
        return isSacrificeAnimationPlaying || isDeathAfterBridgeAnimationPlaying;
    }
    
    public void ResetImportantAnimation()
    {
        isSacrificeAnimationPlaying = false;
        isDeathAfterBridgeAnimationPlaying = false;
    }
}
