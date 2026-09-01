using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Tilemaps;

namespace Escult.ProcGen
{
    /// <summary>
    /// Two-way converter between the ProcGen Topology (ESN) and playable level prefabs.
    ///
    /// Forward  (Topology → prefab): builds the exact hierarchy the hand-made levels use —
    /// root (LevelManager) → "Grid - name" (Grid) → nested Ground/Hell/Walls/Gate tilemap
    /// prefabs + Alter/Door prefab instances — paints BasicTiles, wires every serialized
    /// reference, and saves under <see cref="GeneratedPrefabFolder"/>.
    ///
    /// Reverse  (prefab → Topology): reads any level prefab back into a Topology so it can
    /// be linted, solved, edited in the Studio and re-emitted as ESN artifacts.
    /// </summary>
    public static class EscultPrefabConverter
    {
        // ---------- project assets the converter builds from ----------
        // Terrain uses the shipped "Tiles Final" tileset (tile sheet.psd) — the same tiles the
        // released levels render — with a graceful fall back to the old BasicTiles placeholders.
        const string FloorTilePath  = "Assets/Prefabs/TileMaps/Tiles Final/tile sheet_5.asset";
        const string PitTilePath    = "Assets/Prefabs/TileMaps/Tiles Final/Hell Tile 1.asset";
        const string WallTilePath   = "Assets/Prefabs/TileMaps/Tiles Final/tile sheet_60.asset";
        const string GateTilePath   = "Assets/Prefabs/TileMaps/Tiles Final/tile sheet_42.asset";
        const string FloorTileFallback = "Assets/Sprites/BasicTiles/floor.asset";
        const string PitTileFallback   = "Assets/Sprites/BasicTiles/pit.asset";
        const string WallTileFallback  = "Assets/Sprites/BasicTiles/walls.asset";
        const string GateTileFallback  = "Assets/Sprites/BasicTiles/gate.asset";
        const string GroundPrefabPath = "Assets/Prefabs/TileMaps/Ground.prefab";
        const string HellPrefabPath   = "Assets/Prefabs/TileMaps/Hell.prefab";
        const string WallsPrefabPath  = "Assets/Prefabs/TileMaps/Collision - Walls.prefab";
        const string GatePrefabPath   = "Assets/Prefabs/TileMaps/Gate.prefab";
        const string AlterPrefabPath  = "Assets/Prefabs/Alter.prefab";
        const string DoorPrefabPath   = "Assets/Prefabs/Door.prefab";
        // FoldingFloor needs no saved prefab of its own: unlike Gate/Alter/Door it has no
        // Tilemap/collider/art of its own to carry (it borrows the shared Ground/Hell tilemaps),
        // so its GameObject is built directly with AddComponent<FoldingFloorController>(), the
        // same way AddBestPanel() below builds a plain SpriteRenderer GameObject with no prefab.
        // Its cell-highlight outline reuses the existing bridgeOutline.prefab (a folding floor is
        // bridge-like terrain) rather than needing a bespoke new outline asset.
        const string BridgeOutlinePrefabPath = "Assets/Prefabs/bridgeOutline.prefab";
        // Floor-open tile: a *distinct* ground-tile visual from the Cat's permanent blood-bridge
        // tile (art asset TBD, human decision — plan section 9). Aliases the plain floor tile as
        // a functional placeholder for now, exactly like every other tile type's fallback pattern.
        const string FloorOpenTilePath = FloorTilePath;
        const string FloorOpenTileFallback = FloorTileFallback;
        // "BEST: n" panel every shipped level carries (child of the Grid, sorting layer
        // "Props", fixed top-left placement) — hand-made levels pick one of 10 digit sprites
        // (Assets/Sprites/Best/Asset {24..34}.png, digits 9..0) to show soulBudget - minCost,
        // i.e. the fewest souls the player can finish with left over. Index = digit (0-9).
        static readonly string[] BestDigitSpriteFiles =
        {
            "Asset 34.png", // 0
            "Asset 33.png", // 1
            "Asset 32.png", // 2
            "Asset 31.png", // 3
            "Asset 30.png", // 4
            "Asset 29.png", // 5
            "Asset 28.png", // 6
            "Asset 26.png", // 7
            "Asset 25.png", // 8
            "Asset 24.png", // 9
        };
        const string BestPanelSpriteFolder = "Assets/Sprites/Best/";
        static readonly Vector3 BestPanelLocalPos = new Vector3(-2.55f, 4.55f, 0f);

        public const string GeneratedPrefabFolder = "Assets/Prefabs/Levels/Generated";
        public const float CellSize = 0.64f;   // matches every existing level Grid

        public class ConvertResult
        {
            public GameObject Root;             // temp object (forward) or inspected root (reverse)
            public string PrefabPath;
            public Topology Topology;
            public List<string> Warnings = new List<string>();
            public string Error;
            public bool Ok { get { return Error == null; } }
        }

        static T LoadRequired<T>(string path, ConvertResult res) where T : UnityEngine.Object
        {
            var a = AssetDatabase.LoadAssetAtPath<T>(path);
            if (a == null) res.Error = $"required asset missing: {path}";
            return a;
        }

        static TileBase LoadTile(string path, string fallback, ConvertResult res)
        {
            var a = AssetDatabase.LoadAssetAtPath<TileBase>(path);
            if (a == null) a = AssetDatabase.LoadAssetAtPath<TileBase>(fallback);
            if (a == null) res.Error = $"required tile missing: {path} (and fallback {fallback})";
            return a;
        }

        // =====================================================================
        //  FORWARD:  Topology → prefab
        // =====================================================================

        /// <summary>ESN cell (col,row row0=top) → Unity tilemap cell, centered on the grid origin.</summary>
        public static Vector3Int CellOf(Topology t, int i)
        {
            return new Vector3Int(t.Col(i) - t.W / 2, (t.H - 1 - t.Row(i)) - t.H / 2, 0);
        }

        static Vector3 CenterOf(Topology t, int i)
        {
            var c = CellOf(t, i);
            return new Vector3((c.x + 0.5f) * CellSize, (c.y + 0.5f) * CellSize, 0f);
        }

        /// <summary>Build a playable level prefab from a topology. Returns the saved prefab path.</summary>
        /// <param name="tier">Optional difficulty tier (e.g. "easy") to stamp onto the LevelManager
        /// for the in-game debug overlay — callers typically read this from the sibling report.json.</param>
        /// <param name="minCost">Optional certified minCost (souls to solve optimally) — callers
        /// typically read this from the sibling solution.json. Combined with the topology's
        /// soulBudget to pick the correct "BEST: n" digit sprite (n = soulBudget - minCost).
        /// Null (unsolved/unknown) falls back to "BEST: 0" with a warning, since 0 is always a
        /// safe lower bound on the true best.</param>
        public static ConvertResult BuildPrefab(Topology t, string prefabPath = null, string tier = null, int? minCost = null)
        {
            var res = new ConvertResult { Topology = t };

            var floorTile = LoadTile(FloorTilePath, FloorTileFallback, res);
            var pitTile   = LoadTile(PitTilePath, PitTileFallback, res);
            var wallTile  = LoadTile(WallTilePath, WallTileFallback, res);
            var gateTile  = LoadTile(GateTilePath, GateTileFallback, res);
            var groundPrefab = LoadRequired<GameObject>(GroundPrefabPath, res);
            var hellPrefab   = LoadRequired<GameObject>(HellPrefabPath, res);
            var wallsPrefab  = LoadRequired<GameObject>(WallsPrefabPath, res);
            var gatePrefab   = LoadRequired<GameObject>(GatePrefabPath, res);
            var alterPrefab  = LoadRequired<GameObject>(AlterPrefabPath, res);
            var doorPrefab   = LoadRequired<GameObject>(DoorPrefabPath, res);
            if (!res.Ok) return res;

            // Only loaded when the level actually uses the mechanic — kept lazy (not in the
            // required-asset block above) so gate-only levels never regress on account of assets
            // a FoldingFloor-less level has no reason to need.
            GameObject bridgeOutlinePrefabAsset = null;
            TileBase floorOpenTile = null;
            if (t.FoldingFloors.Count > 0)
            {
                bridgeOutlinePrefabAsset = LoadRequired<GameObject>(BridgeOutlinePrefabPath, res);
                floorOpenTile = LoadTile(FloorOpenTilePath, FloorOpenTileFallback, res);
                if (!res.Ok) return res;
            }

            string safeName = Sanitize(t.Name);
            if (prefabPath == null)
                prefabPath = $"{GeneratedPrefabFolder}/{safeName}.prefab";

            GameObject root = null;
            try
            {
                root = new GameObject(safeName);
                root.SetActive(false);                       // GameManager activates the current level
                var lm = root.AddComponent<LevelManager>();

                var gridGo = new GameObject("Grid - " + safeName);
                gridGo.tag = Tags.Grid;
                var grid = gridGo.AddComponent<Grid>();
                grid.cellSize = new Vector3(CellSize, CellSize, 0f);
                gridGo.transform.SetParent(root.transform, false);

                Tilemap NewLayer(GameObject prefab)
                {
                    var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
                    go.transform.SetParent(gridGo.transform, false);
                    var tm = go.GetComponent<Tilemap>();
                    tm.ClearAllTiles();          // the source prefabs ship with baked example tiles
                    return tm;
                }

                var ground = NewLayer(groundPrefab);
                var hell   = NewLayer(hellPrefab);
                var walls  = NewLayer(wallsPrefab);

                int? bestSlack = minCost.HasValue ? t.SoulBudget - minCost.Value : (int?)null;
                AddBestPanel(gridGo, res, bestSlack);

                // ---- terrain (Topology.Terrain already has over=PIT gates resolved to 'P') ----
                for (int i = 0; i < t.N; i++)
                {
                    var cell = CellOf(t, i);
                    switch (t.Terrain[i])
                    {
                        case 'G': ground.SetTile(cell, floorTile); break;
                        case 'P': hell.SetTile(cell, pitTile); break;
                        case 'W': walls.SetTile(cell, wallTile); break;
                    }
                }

                // ---- auto-tile polish: replace the flat placeholders above with the same
                // wall/pit/floor variants + WallTops/Props decoration the shipped levels use,
                // learned from those levels themselves (there are no RuleTiles in this project) ----
                try
                {
                    EscultAutoTiler.Decorate(t, gridGo, ground, hell, walls, res.Warnings);
                }
                catch (Exception ex)
                {
                    res.Warnings.Add("auto-tiler polish failed (" + ex.Message + ") — kept flat placeholder tiles");
                }

                // ---- gates: one Gate prefab instance (tilemap + GateContoller) per id ----
                var gateGoById = new Dictionary<string, GameObject>();
                foreach (var g in t.Gates)
                {
                    var go = (GameObject)PrefabUtility.InstantiatePrefab(gatePrefab);
                    go.name = "Gate " + g.Id;
                    go.transform.SetParent(gridGo.transform, false);
                    var tm = go.GetComponent<Tilemap>();
                    tm.ClearAllTiles();          // Gate.prefab also ships with baked tiles
                    foreach (var c in g.Cells) tm.SetTile(CellOf(t, c), gateTile);
                    // INITIAL_GATE_STATUS: true = tilemap active = blocking (ESN initial=CLOSED)
                    var so = new SerializedObject(go.GetComponent<GateContoller>());
                    so.FindProperty("INITIAL_GATE_STATUS").boolValue = g.InitialClosed;
                    so.ApplyModifiedPropertiesWithoutUndo();
                    gateGoById[g.Id] = go;
                }

                // ---- folding floors: plain GameObject + AddComponent (borrows shared tilemaps, no prefab needed) per id ----
                var floorGoById = new Dictionary<string, GameObject>();
                foreach (var f in t.FoldingFloors)
                {
                    var go = new GameObject("FoldingFloor " + f.Id);
                    go.transform.SetParent(gridGo.transform, false);
                    var ctrl = go.AddComponent<FoldingFloorController>();
                    var so = new SerializedObject(ctrl);
                    var cellsProp = so.FindProperty("cells");
                    cellsProp.arraySize = f.Cells.Count;
                    for (int k = 0; k < f.Cells.Count; k++) cellsProp.GetArrayElementAtIndex(k).vector3IntValue = CellOf(t, f.Cells[k]);
                    // INITIAL_FLOOR_OPEN is deliberately non-inverted (unlike gate's INITIAL_GATE_STATUS):
                    // true = floor starts open/walkable, i.e. NOT InitialPit.
                    so.FindProperty("INITIAL_FLOOR_OPEN").boolValue = !f.InitialPit;
                    so.FindProperty("hellMap").objectReferenceValue = hell;
                    so.FindProperty("groundMap").objectReferenceValue = ground;
                    so.FindProperty("floorOpenTile").objectReferenceValue = floorOpenTile;
                    so.ApplyModifiedPropertiesWithoutUndo();
                    floorGoById[f.Id] = go;
                }

                // ---- altars ----
                var altarGos = new List<GameObject>();
                foreach (var a in t.Altars)
                {
                    var go = (GameObject)PrefabUtility.InstantiatePrefab(alterPrefab);
                    go.name = "Alter " + a.Id;
                    go.transform.SetParent(gridGo.transform, false);
                    go.transform.position = CenterOf(t, a.Cell);
                    var connected = new List<GameObject>();
                    foreach (var target in a.Targets)
                    {
                        if (gateGoById.TryGetValue(target, out var gateGo)) connected.Add(gateGo);
                        else if (floorGoById.TryGetValue(target, out var floorGo)) connected.Add(floorGo);
                        else res.Warnings.Add($"altar {a.Id}: target '{target}' is not a gate or folding-floor (door wiring is retired in ruleset v1.1) — skipped");
                    }
                    var so = new SerializedObject(go.GetComponent<AlterController>());
                    var listProp = so.FindProperty("connectedObjects");
                    listProp.arraySize = connected.Count;
                    for (int k = 0; k < connected.Count; k++)
                        listProp.GetArrayElementAtIndex(k).objectReferenceValue = connected[k];
                    // Only set when this altar actually wires a folding floor — Alter.prefab's own
                    // default leaves this field unassigned (it predates the mechanic), and other
                    // altars have no use for it.
                    if (bridgeOutlinePrefabAsset != null && a.Targets.Any(tg => floorGoById.ContainsKey(tg)))
                        so.FindProperty("bridgeOutlinePrefab").objectReferenceValue = bridgeOutlinePrefabAsset;
                    so.ApplyModifiedPropertiesWithoutUndo();
                    altarGos.Add(go);
                }

                // ---- doors (always open per design law; never listed in LevelManager.doors) ----
                foreach (var d in t.Doors)
                {
                    var go = (GameObject)PrefabUtility.InstantiatePrefab(doorPrefab);
                    go.name = t.Doors.Count == 1 ? "Door" : "Door " + d.Id;
                    go.transform.SetParent(gridGo.transform, false);
                    go.transform.position = CenterOf(t, d.Cell);
                    if (!d.InitialOpen)
                        res.Warnings.Add($"door {d.Id} marked CLOSED in ESN — the engine treats doors as always open (v1.1); prefab keeps it open");
                    var so = new SerializedObject(go.GetComponent<DoorController>());
                    so.FindProperty("openStatus").boolValue = true;
                    so.ApplyModifiedPropertiesWithoutUndo();
                }

                // ---- LevelManager wiring ----
                var lmSo = new SerializedObject(lm);
                lmSo.FindProperty("girlPos").vector3Value = CenterOf(t, t.GirlSpawn);
                lmSo.FindProperty("catPos").vector3Value = t.CatInLevel ? CenterOf(t, t.CatSpawn) : CenterOf(t, t.GirlSpawn);
                lmSo.FindProperty("isCatInLevel").boolValue = t.CatInLevel;
                lmSo.FindProperty("hellTile").objectReferenceValue = pitTile;
                lmSo.FindProperty("groundMap").objectReferenceValue = ground;
                lmSo.FindProperty("hellMap").objectReferenceValue = hell;
                lmSo.FindProperty("isDoorOpen").boolValue = true;    // doors list stays empty by design — this must never matter
                if (!string.IsNullOrEmpty(tier)) lmSo.FindProperty("tier").stringValue = tier;
                var gatesProp = lmSo.FindProperty("gates");
                gatesProp.arraySize = t.Gates.Count;
                for (int k = 0; k < t.Gates.Count; k++)
                    gatesProp.GetArrayElementAtIndex(k).objectReferenceValue = gateGoById[t.Gates[k].Id];
                var floorsProp = lmSo.FindProperty("foldingFloors");
                floorsProp.arraySize = t.FoldingFloors.Count;
                for (int k = 0; k < t.FoldingFloors.Count; k++)
                    floorsProp.GetArrayElementAtIndex(k).objectReferenceValue = floorGoById[t.FoldingFloors[k].Id];
                var altarsProp = lmSo.FindProperty("altars");
                altarsProp.arraySize = altarGos.Count;
                for (int k = 0; k < altarGos.Count; k++)
                    altarsProp.GetArrayElementAtIndex(k).objectReferenceValue = altarGos[k];
                lmSo.FindProperty("doors").arraySize = 0;
                lmSo.ApplyModifiedPropertiesWithoutUndo();

                Directory.CreateDirectory(Path.GetFullPath(Path.GetDirectoryName(prefabPath)));
                AssetDatabase.Refresh();
                var saved = PrefabUtility.SaveAsPrefabAsset(root, prefabPath, out bool ok);
                if (!ok) { res.Error = "PrefabUtility.SaveAsPrefabAsset failed for " + prefabPath; return res; }
                res.PrefabPath = prefabPath;
                return res;
            }
            finally
            {
                if (root != null) UnityEngine.Object.DestroyImmediate(root);
            }
        }

        /// <summary>Add the "BestSoulsRemaining" panel every shipped level has, showing the fewest
        /// souls left over on an optimal clear (soulBudget - minCost), clamped to the available
        /// digit sprites [0-9].</summary>
        static void AddBestPanel(GameObject gridGo, ConvertResult res, int? bestSlack)
        {
            if (!bestSlack.HasValue)
                res.Warnings.Add("Best panel: no certified minCost supplied — defaulting to BEST:0 (may not reflect the level's true best; solve it and pass minCost to fix)");
            int digit = Mathf.Clamp(bestSlack ?? 0, 0, 9);
            string spritePath = BestPanelSpriteFolder + BestDigitSpriteFiles[digit];
            var sprite = AssetDatabase.LoadAssetAtPath<Sprite>(spritePath);
            if (sprite == null) { res.Warnings.Add("Best decoration sprite missing: " + spritePath + " — panel skipped"); return; }
            var go = new GameObject("BestSoulsRemaining");
            go.transform.SetParent(gridGo.transform, false);
            go.transform.localPosition = BestPanelLocalPos;
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = sprite;
            sr.sortingLayerName = "Props";
            sr.sortingOrder = 0;
        }

        static string Sanitize(string name)
        {
            var sb = new StringBuilder();
            foreach (char c in name)
                sb.Append(char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == ' ' ? c : '_');
            string s = sb.ToString().Trim();
            return s.Length == 0 ? "level" : s;
        }

        // =====================================================================
        //  SCENE INSERTION
        // =====================================================================

        /// <summary>
        /// Instantiate a level prefab into the open scene, parent it under the GameManager,
        /// inject the scene Girl/Cat into its LevelManager and append it to GameManager.levels.
        /// Marks the scene dirty; the caller/designer decides when to save.
        /// </summary>
        public static string InsertIntoOpenScene(string prefabPath, int levelIndex = -1)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            if (prefab == null) return "ERROR: prefab not found: " + prefabPath;

            var gm = UnityEngine.Object.FindAnyObjectByType<GameManager>(FindObjectsInactive.Include);
            if (gm == null)
                return "ERROR: no GameManager in the open scene — open Assets/Scenes/SampleScene.unity first.";

            var gmSo = new SerializedObject(gm);
            var girl = gmSo.FindProperty("girl").objectReferenceValue;
            var cat = gmSo.FindProperty("cat").objectReferenceValue;
            if (girl == null || cat == null)
                return "ERROR: GameManager has no girl/cat references to inject.";

            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, gm.transform);
            Undo.RegisterCreatedObjectUndo(instance, "Insert Escult level");
            instance.SetActive(false);

            var lm = instance.GetComponent<LevelManager>();
            var lmSo = new SerializedObject(lm);
            lmSo.FindProperty("girl").objectReferenceValue = girl;
            lmSo.FindProperty("cat").objectReferenceValue = cat;
            lmSo.ApplyModifiedPropertiesWithoutUndo();

            var levels = gmSo.FindProperty("levels");
            int at = (levelIndex < 0 || levelIndex > levels.arraySize) ? levels.arraySize : levelIndex;
            levels.InsertArrayElementAtIndex(at);
            levels.GetArrayElementAtIndex(at).objectReferenceValue = lm;
            gmSo.ApplyModifiedProperties();

            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(gm.gameObject.scene);
            return $"OK: '{instance.name}' inserted as level index {at} of {levels.arraySize} (scene not saved yet — Ctrl+S to keep).";
        }

        // =====================================================================
        //  REVERSE:  prefab → Topology
        // =====================================================================

        /// <summary>Read a level prefab asset back into a Topology (ESN model).</summary>
        public static ConvertResult FromPrefabAsset(string prefabPath)
        {
            var res = new ConvertResult();
            if (!File.Exists(Path.GetFullPath(prefabPath))) { res.Error = "prefab not found: " + prefabPath; return res; }
            var root = PrefabUtility.LoadPrefabContents(prefabPath);
            try
            {
                FromInstance(root, res, Path.GetFileNameWithoutExtension(prefabPath));
                return res;
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
                res.Root = null;                              // contents are unloaded — never hand this out
            }
        }

        /// <summary>Read a level root (scene instance or loaded prefab contents) into a Topology.</summary>
        public static void FromInstance(GameObject root, ConvertResult res, string name)
        {
            res.Root = root;
            var lm = root.GetComponentInChildren<LevelManager>(true);
            if (lm == null) { res.Error = "no LevelManager found under " + root.name; return; }
            var lmSo = new SerializedObject(lm);

            var grid = root.GetComponentInChildren<Grid>(true);
            if (grid == null) { res.Error = "no Grid found under " + root.name; return; }

            // ---- classify tilemaps ----
            var groundMap = lmSo.FindProperty("groundMap").objectReferenceValue as Tilemap;
            var hellMap = lmSo.FindProperty("hellMap").objectReferenceValue as Tilemap;
            var gates = root.GetComponentsInChildren<GateContoller>(true)
                            .OrderBy(g => g.gameObject.name, StringComparer.OrdinalIgnoreCase).ToList();
            var gateMaps = new HashSet<Tilemap>(gates.Select(g => g.GetComponent<Tilemap>()).Where(m => m != null));
            Tilemap wallsMap = null;
            foreach (var tm in root.GetComponentsInChildren<Tilemap>(true))
            {
                if (tm == groundMap || tm == hellMap || gateMaps.Contains(tm)) continue;
                if (tm.gameObject.CompareTag(Tags.Wall)) { wallsMap = tm; break; }
            }
            if (wallsMap == null)   // fall back to name match (some hand-made levels use odd tags)
                wallsMap = root.GetComponentsInChildren<Tilemap>(true)
                               .FirstOrDefault(tm => tm != groundMap && tm != hellMap && !gateMaps.Contains(tm)
                                                     && tm.gameObject.name.IndexOf("wall", StringComparison.OrdinalIgnoreCase) >= 0);
            if (groundMap == null || hellMap == null)
            {
                foreach (var tm in root.GetComponentsInChildren<Tilemap>(true))
                {
                    if (gateMaps.Contains(tm) || tm == wallsMap) continue;
                    if (groundMap == null && tm.gameObject.name.IndexOf("ground", StringComparison.OrdinalIgnoreCase) >= 0) groundMap = tm;
                    if (hellMap == null && tm.gameObject.name.IndexOf("hell", StringComparison.OrdinalIgnoreCase) >= 0) hellMap = tm;
                }
            }
            if (groundMap == null) { res.Error = "could not identify the Ground tilemap"; return; }
            if (hellMap == null) { res.Error = "could not identify the Hell tilemap"; return; }
            if (wallsMap == null) res.Warnings.Add("no walls tilemap identified — level will have no '#' cells (V1 will fail)");

            var altars = root.GetComponentsInChildren<AlterController>(true)
                             .OrderBy(a => a.gameObject.name, StringComparer.OrdinalIgnoreCase).ToList();
            var doors = root.GetComponentsInChildren<DoorController>(true)
                            .OrderBy(d => d.gameObject.name, StringComparer.OrdinalIgnoreCase).ToList();
            var floors = root.GetComponentsInChildren<FoldingFloorController>(true)
                             .OrderBy(f => f.gameObject.name, StringComparer.OrdinalIgnoreCase).ToList();

            // ---- bounds over everything that exists ----
            int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
            void Grow(Vector3Int c)
            {
                minX = Math.Min(minX, c.x); maxX = Math.Max(maxX, c.x);
                minY = Math.Min(minY, c.y); maxY = Math.Max(maxY, c.y);
            }
            void GrowMap(Tilemap tm)
            {
                if (tm == null) return;
                tm.CompressBounds();
                foreach (var p in tm.cellBounds.allPositionsWithin)
                    if (tm.HasTile(p)) Grow(p);
            }
            GrowMap(groundMap); GrowMap(hellMap); GrowMap(wallsMap);
            foreach (var g in gateMaps) GrowMap(g);
            foreach (var a in altars) Grow(grid.WorldToCell(a.transform.position));
            foreach (var d in doors) Grow(grid.WorldToCell(d.transform.position));
            // FoldingFloor has no Tilemap of its own (borrows Ground/Hell) — its cells are read
            // from the controller's own serialized `cells` list, not from tile scanning, so grow
            // bounds over them explicitly too (usually already covered by Ground/Hell, but this
            // stays correct even if the scene was captured mid-toggle).
            foreach (var f in floors)
            {
                var fso = new SerializedObject(f);
                var fcellsProp = fso.FindProperty("cells");
                for (int k = 0; k < fcellsProp.arraySize; k++)
                    Grow(fcellsProp.GetArrayElementAtIndex(k).vector3IntValue);
            }
            Vector3 girlPos = lmSo.FindProperty("girlPos").vector3Value;
            Vector3 catPos = lmSo.FindProperty("catPos").vector3Value;
            bool catInLevel = lmSo.FindProperty("isCatInLevel").boolValue;
            Grow(grid.WorldToCell(girlPos));
            if (catInLevel) Grow(grid.WorldToCell(catPos));

            if (minX > maxX) { res.Error = "level appears empty (no tiles, no interactables)"; return; }

            var t = new Topology
            {
                Name = Sanitize(name).Replace(' ', '_').ToLowerInvariant(),
                W = maxX - minX + 1,
                H = maxY - minY + 1,
            };
            if ((long)t.W * t.H > 80 * 60)
            {
                res.Error = $"level bounds {t.W}x{t.H} are unreasonably large for ESN — is this really a grid level?";
                return;
            }
            t.Terrain = new char[t.N];

            int IdxOfCell(Vector3Int c) { return t.Idx(c.x - minX, maxY - c.y); }

            // ---- terrain, precedence wall > pit > ground > void('.') ----
            int voidCells = 0, conflicts = 0;
            for (int r = 0; r < t.H; r++)
                for (int c = 0; c < t.W; c++)
                {
                    var cell = new Vector3Int(minX + c, maxY - r, 0);
                    bool w = wallsMap != null && wallsMap.HasTile(cell);
                    bool p = hellMap.HasTile(cell);
                    bool g = groundMap.HasTile(cell);
                    if (w) { t.Terrain[t.Idx(c, r)] = 'W'; if (p || g) conflicts++; }
                    else if (p) { t.Terrain[t.Idx(c, r)] = 'P'; if (g) conflicts++; }
                    else if (g) t.Terrain[t.Idx(c, r)] = 'G';
                    else { t.Terrain[t.Idx(c, r)] = 'G'; voidCells++; }   // void = walkable, throw-transparent ≈ ground
                }
            if (voidCells > 0) res.Warnings.Add($"{voidCells} empty cell(s) inside bounds mapped to ground '.' (engine treats void as walkable) — review them");
            if (conflicts > 0) res.Warnings.Add($"{conflicts} cell(s) had overlapping terrain tiles; used precedence wall > pit > ground");

            // ---- gates (split mixed over-pit/over-ground gate objects into co-wired ids) ----
            string letters = "ABDEFGHIJKLMNPQRSTUVWYZ";   // C, O, X are reserved glyphs
            int nextLetter = 0;
            var idsByController = new Dictionary<GateContoller, List<string>>();
            // Shared between the gate loop AND the new floor loop below (plan section 7): ESN is
            // a single-glyph-per-cell canvas, so a cell can hold at most one of {gate, floor,
            // altar, door, spawn} — unlike the ESN-parse direction, Unity scene authoring has no
            // structural guarantee against a floor stealing a gate's cell (or vice versa), so
            // this is the one place that disjointness guard actually earns its keep.
            var claimedCells = new HashSet<int>();          // one gate/floor per cell in ESN
            foreach (var gc in gates)
            {
                var tm = gc.GetComponent<Tilemap>();
                if (tm == null) { res.Warnings.Add($"gate '{gc.gameObject.name}' has no Tilemap — skipped"); continue; }
                var overPit = new List<int>(); var overGround = new List<int>();
                int stolen = 0;
                tm.CompressBounds();
                foreach (var p in tm.cellBounds.allPositionsWithin)
                {
                    if (!tm.HasTile(p)) continue;
                    int idx = IdxOfCell(p);
                    if (!claimedCells.Add(idx)) { stolen++; continue; }
                    (hellMap.HasTile(p) ? overPit : overGround).Add(idx);
                }
                if (stolen > 0)
                    res.Warnings.Add($"gate '{gc.gameObject.name}': {stolen} cell(s) already claimed by another gate/folding-floor — ESN allows one such element per cell, dropped");
                if (overPit.Count + overGround.Count == 0) { res.Warnings.Add($"gate '{gc.gameObject.name}' has no tiles — skipped"); continue; }
                bool initialClosed = new SerializedObject(gc).FindProperty("INITIAL_GATE_STATUS").boolValue;

                var ids = new List<string>();
                foreach (var (cells, isPit) in new[] { (overGround, false), (overPit, true) })
                {
                    if (cells.Count == 0) continue;
                    if (nextLetter >= letters.Length) { res.Error = "more than 23 gate segments — out of ESN gate letters"; return; }
                    string id = letters[nextLetter++].ToString();
                    t.Gates.Add(new Gate { Id = id, Cells = cells, InitialClosed = initialClosed, OverPit = isPit });
                    ids.Add(id);
                }
                if (ids.Count > 1)
                    res.Warnings.Add($"gate '{gc.gameObject.name}' spans pit AND ground — split into co-wired ESN gates {string.Join("+", ids)}");
                idsByController[gc] = ids;
            }
            // gate cells override terrain: ESN wants the *underlying* terrain there
            foreach (var g in t.Gates)
                foreach (var c in g.Cells)
                    t.Terrain[c] = g.OverPit ? 'P' : 'G';

            // ---- folding floors (no Tilemap of their own — cells come from the controller's
            // own serialized list, claimed against the SAME claimedCells set as gates above) ----
            string floorLetters = "abcdefghijklmnopqrstuvwxyz";
            int nextFloorLetter = 0;
            var idsByFloorController = new Dictionary<FoldingFloorController, string>();
            foreach (var fc in floors)
            {
                var fso = new SerializedObject(fc);
                var fcellsProp = fso.FindProperty("cells");
                var cellIdxs = new List<int>();
                int stolen = 0;
                for (int k = 0; k < fcellsProp.arraySize; k++)
                {
                    int idx = IdxOfCell(fcellsProp.GetArrayElementAtIndex(k).vector3IntValue);
                    if (!claimedCells.Add(idx)) { stolen++; continue; }
                    cellIdxs.Add(idx);
                }
                if (stolen > 0)
                    res.Warnings.Add($"folding-floor '{fc.gameObject.name}': {stolen} cell(s) already claimed by another gate/folding-floor — used the earlier-processed element's terrain, floor id dropped from those cells");
                if (cellIdxs.Count == 0) { res.Warnings.Add($"folding-floor '{fc.gameObject.name}' has no cells — skipped"); continue; }
                if (nextFloorLetter >= floorLetters.Length) { res.Error = "more than 26 folding-floor segments — out of ESN floor letters"; return; }
                string fid = floorLetters[nextFloorLetter++].ToString();
                bool initialOpen = fso.FindProperty("INITIAL_FLOOR_OPEN").boolValue;
                t.FoldingFloors.Add(new FoldingFloor { Id = fid, Cells = cellIdxs, InitialPit = !initialOpen });
                idsByFloorController[fc] = fid;
            }
            // folding-floor cells override terrain: always Pit (unconditional — no over= branch,
            // unlike gates), regardless of whichever toggle state the scene happened to be
            // captured in.
            foreach (var f in t.FoldingFloors)
                foreach (var c in f.Cells)
                    t.Terrain[c] = 'P';

            // ---- altars ----
            if (altars.Count > 9) { res.Error = $"{altars.Count} altars — ESN supports at most 9"; return; }
            for (int i = 0; i < altars.Count; i++)
            {
                var a = altars[i];
                var altar = new Altar { Id = (i + 1).ToString(), Cell = IdxOfCell(grid.WorldToCell(a.transform.position)) };
                var so = new SerializedObject(a);
                var list = so.FindProperty("connectedObjects");
                for (int k = 0; k < list.arraySize; k++)
                {
                    var obj = list.GetArrayElementAtIndex(k).objectReferenceValue as GameObject;
                    if (obj == null) continue;
                    var gc = obj.GetComponent<GateContoller>();
                    var fc = obj.GetComponent<FoldingFloorController>();
                    if (gc != null && idsByController.TryGetValue(gc, out var ids)) altar.Targets.AddRange(ids);
                    else if (fc != null && idsByFloorController.TryGetValue(fc, out var fid)) altar.Targets.Add(fid);
                    else if (obj.GetComponent<DoorController>() != null)
                        res.Warnings.Add($"altar '{a.gameObject.name}' is wired to a door — retired in ruleset v1.1, dropped from ESN");
                    else res.Warnings.Add($"altar '{a.gameObject.name}' wired to unrecognized object '{obj.name}' — dropped");
                }
                t.Altars.Add(altar);
            }

            // ---- doors ----
            for (int i = 0; i < doors.Count; i++)
                t.Doors.Add(new Door { Id = "d" + (i + 1), Cell = IdxOfCell(grid.WorldToCell(doors[i].transform.position)), InitialOpen = true });
            if (doors.Count == 0) res.Warnings.Add("no door found — the resulting ESN cannot be won (parser will flag it)");

            // ---- spawns ----
            t.GirlSpawn = IdxOfCell(grid.WorldToCell(girlPos));
            t.CatSpawn = catInLevel ? IdxOfCell(grid.WorldToCell(catPos)) : -1;

            // interactable cells must sit on ground in ESN
            foreach (var a in t.Altars) t.Terrain[a.Cell] = 'G';
            foreach (var d in t.Doors) t.Terrain[d.Cell] = 'G';
            t.Terrain[t.GirlSpawn] = 'G';
            if (t.CatSpawn >= 0) t.Terrain[t.CatSpawn] = 'G';

            t.BuildLookups();
            res.Topology = t;
        }

        /// <summary>Convert a prefab to ESN text (canvas + legend).</summary>
        public static ConvertResult PrefabToEsn(string prefabPath)
        {
            var res = FromPrefabAsset(prefabPath);
            return res;
        }

        // =====================================================================
        //  Menu items
        // =====================================================================

        static readonly System.Text.RegularExpressions.Regex TierRegex =
            new System.Text.RegularExpressions.Regex("\"tier\"\\s*:\\s*\"([^\"]+)\"");
        static readonly System.Text.RegularExpressions.Regex MinCostRegex =
            new System.Text.RegularExpressions.Regex("\"minCost\"\\s*:\\s*(-?\\d+)");

        /// <summary>Best-effort read of the "tier" field from a level's sibling report.json
        /// (e.g. Levels/foo/foo.report.json next to foo.esn.txt), for stamping onto the
        /// generated prefab's LevelManager. Returns null if there's no report.json or no
        /// tier field — hand-authored/pre-pipeline levels simply won't show a tier.</summary>
        static string TryReadTierFromReport(string esnPath, string name)
        {
            string reportPath = Path.Combine(Path.GetDirectoryName(esnPath) ?? "", name + ".report.json");
            if (!File.Exists(reportPath)) return null;
            var m = TierRegex.Match(File.ReadAllText(reportPath));
            return m.Success ? m.Groups[1].Value : null;
        }

        /// <summary>Best-effort read of the certified "minCost" field from a level's sibling
        /// solution.json, for the "BEST: n" panel (n = soulBudget - minCost). Returns null if
        /// there's no solution.json, no minCost field, or the level was certified unsolvable (-1).</summary>
        static int? TryReadMinCostFromSolution(string esnPath, string name)
        {
            string solutionPath = Path.Combine(Path.GetDirectoryName(esnPath) ?? "", name + ".solution.json");
            if (!File.Exists(solutionPath)) return null;
            var m = MinCostRegex.Match(File.ReadAllText(solutionPath));
            if (!m.Success) return null;
            int v = int.Parse(m.Groups[1].Value);
            return v >= 0 ? v : (int?)null;
        }

        [MenuItem("Escult/Convert/ESN File → Level Prefab...")]
        static void MenuEsnToPrefab()
        {
            string start = Directory.Exists(EscultCli.LevelsRoot) ? EscultCli.LevelsRoot : EscultCli.ProjectRoot;
            string path = EditorUtility.OpenFilePanel("Choose an .esn.txt level", start, "txt");
            if (string.IsNullOrEmpty(path)) return;
            string name = Path.GetFileName(path);
            name = name.EndsWith(".esn.txt") ? name.Substring(0, name.Length - ".esn.txt".Length) : Path.GetFileNameWithoutExtension(path);
            var parse = EsnParser.Parse(File.ReadAllText(path), name);
            if (parse.HasErrors || parse.Topology == null)
            {
                EditorUtility.DisplayDialog("Escult", "ESN does not parse:\n" + string.Join("\n", parse.Lints), "OK");
                return;
            }
            var res = BuildPrefab(parse.Topology, tier: TryReadTierFromReport(path, name), minCost: TryReadMinCostFromSolution(path, name));
            string msg = res.Ok ? "Prefab saved: " + res.PrefabPath : "FAILED: " + res.Error;
            if (res.Warnings.Count > 0) msg += "\n\n" + string.Join("\n", res.Warnings);
            Debug.Log("Escult converter: " + msg);
            EditorUtility.DisplayDialog("Escult", msg, "OK");
        }

        [MenuItem("Escult/Convert/Level Prefab → ESN Artifacts...")]
        static void MenuPrefabToEsn()
        {
            string abs = EditorUtility.OpenFilePanel("Choose a level prefab", Path.GetFullPath("Assets/Prefabs/Levels"), "prefab");
            if (string.IsNullOrEmpty(abs)) return;
            string rel = FileUtil.GetProjectRelativePath(abs.Replace('\\', '/'));
            if (string.IsNullOrEmpty(rel)) { EditorUtility.DisplayDialog("Escult", "Pick a prefab inside this project.", "OK"); return; }

            var res = FromPrefabAsset(rel);
            if (!res.Ok) { EditorUtility.DisplayDialog("Escult", "FAILED: " + res.Error, "OK"); return; }

            string esn = EsnParser.ToEsn(res.Topology);
            string folder = Path.Combine(EscultCli.LevelsRoot, res.Topology.Name);
            Directory.CreateDirectory(folder);
            string esnPath = Path.Combine(folder, res.Topology.Name + ".esn.txt");
            File.WriteAllText(esnPath, esn, new UTF8Encoding(false));
            string report = EscultCli.Check(esnPath);          // lints, solves, emits all artifacts next to it
            string msg = $"ESN + artifacts written to {folder}\n\n"
                       + (res.Warnings.Count > 0 ? "Conversion warnings:\n- " + string.Join("\n- ", res.Warnings) + "\n\n" : "")
                       + report;
            Debug.Log("Escult converter: " + msg);
            EditorUtility.DisplayDialog("Escult", msg.Length > 900 ? msg.Substring(0, 900) + "\n… (full report in Console)" : msg, "OK");
        }

        [MenuItem("Escult/Convert/All ESN → Prefabs")]
        static void MenuAllEsnToPrefabs()
        {
            if (!Directory.Exists(EscultCli.LevelsRoot))
            {
                EditorUtility.DisplayDialog("Escult", $"No levels folder yet ({EscultCli.LevelsRoot}).", "OK");
                return;
            }
            var files = Directory.GetFiles(EscultCli.LevelsRoot, "*.esn.txt", SearchOption.AllDirectories);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            if (files.Length == 0)
            {
                EditorUtility.DisplayDialog("Escult", $"No *.esn.txt files under {EscultCli.LevelsRoot}.", "OK");
                return;
            }
            if (!EditorUtility.DisplayDialog("Escult",
                    $"Convert all {files.Length} ESN level(s) to prefabs under {GeneratedPrefabFolder}?\n\n"
                    + "Existing prefabs with the same name will be overwritten.", "Convert All", "Cancel"))
                return;

            var sb = new StringBuilder();
            int ok = 0;
            for (int i = 0; i < files.Length; i++)
            {
                string f = files[i];
                string name = Path.GetFileName(f);
                name = name.EndsWith(".esn.txt") ? name.Substring(0, name.Length - ".esn.txt".Length) : Path.GetFileNameWithoutExtension(f);
                EditorUtility.DisplayProgressBar("Escult: ESN → Prefabs", name, (float)i / files.Length);

                var parse = EsnParser.Parse(File.ReadAllText(f), name);
                if (parse.HasErrors || parse.Topology == null)
                {
                    sb.AppendLine($"- {name}: PARSE FAILED — {string.Join("; ", parse.Lints)}");
                    continue;
                }
                var res = BuildPrefab(parse.Topology, tier: TryReadTierFromReport(f, name), minCost: TryReadMinCostFromSolution(f, name));
                if (res.Ok)
                {
                    ok++;
                    sb.AppendLine($"- {name}: OK → {res.PrefabPath}"
                        + (res.Warnings.Count > 0 ? "  [" + string.Join("; ", res.Warnings) + "]" : ""));
                }
                else
                {
                    sb.AppendLine($"- {name}: FAILED — {res.Error}");
                }
            }
            EditorUtility.ClearProgressBar();
            string msg = $"{ok}/{files.Length} converted.\n\n" + sb;
            Debug.Log("Escult batch ESN → Prefab:\n" + msg);
            EditorUtility.DisplayDialog("Escult", msg.Length > 900 ? msg.Substring(0, 900) + "\n… (full report in Console)" : msg, "OK");
        }

        [MenuItem("Escult/Convert/All Prefabs → ESN")]
        static void MenuAllPrefabsToEsn()
        {
            const string scanRoot = "Assets/Prefabs/Levels";
            var guids = AssetDatabase.FindAssets("t:Prefab", new[] { scanRoot });
            var levelPaths = new List<string>();
            foreach (var guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (go != null && go.GetComponentInChildren<LevelManager>(true) != null)
                    levelPaths.Add(path);
            }
            levelPaths.Sort(StringComparer.OrdinalIgnoreCase);
            if (levelPaths.Count == 0)
            {
                EditorUtility.DisplayDialog("Escult", $"No level prefabs (with a LevelManager) found under {scanRoot}.", "OK");
                return;
            }
            if (!EditorUtility.DisplayDialog("Escult",
                    $"Convert all {levelPaths.Count} level prefab(s) under {scanRoot} to ESN artifacts under {EscultCli.LevelsRoot}?\n\n"
                    + "Existing ESN artifacts with the same name will be overwritten.", "Convert All", "Cancel"))
                return;

            var sb = new StringBuilder();
            int ok = 0;
            for (int i = 0; i < levelPaths.Count; i++)
            {
                string path = levelPaths[i];
                string name = Path.GetFileNameWithoutExtension(path);
                EditorUtility.DisplayProgressBar("Escult: Prefabs → ESN", name, (float)i / levelPaths.Count);

                var res = FromPrefabAsset(path);
                if (!res.Ok)
                {
                    sb.AppendLine($"- {name}: FAILED — {res.Error}");
                    continue;
                }
                string esn = EsnParser.ToEsn(res.Topology);
                string folder = Path.Combine(EscultCli.LevelsRoot, res.Topology.Name);
                Directory.CreateDirectory(folder);
                string esnPath = Path.Combine(folder, res.Topology.Name + ".esn.txt");
                File.WriteAllText(esnPath, esn, new UTF8Encoding(false));
                EscultCli.Check(esnPath);   // lints, solves, emits level/solution/report.json next to it
                ok++;
                sb.AppendLine($"- {name}: OK → {folder}"
                    + (res.Warnings.Count > 0 ? "  [" + string.Join("; ", res.Warnings) + "]" : ""));
            }
            EditorUtility.ClearProgressBar();
            EscultCli.RefreshIfInsideAssets(EscultCli.LevelsRoot);
            string msg = $"{ok}/{levelPaths.Count} converted.\n\n" + sb;
            Debug.Log("Escult batch Prefab → ESN:\n" + msg);
            EditorUtility.DisplayDialog("Escult", msg.Length > 900 ? msg.Substring(0, 900) + "\n… (full report in Console)" : msg, "OK");
        }

        [MenuItem("Escult/Convert/Insert Level Prefab Into Open Scene...")]
        static void MenuInsertIntoScene()
        {
            string abs = EditorUtility.OpenFilePanel("Choose a level prefab", Path.GetFullPath(GeneratedPrefabFolder), "prefab");
            if (string.IsNullOrEmpty(abs)) return;
            string rel = FileUtil.GetProjectRelativePath(abs.Replace('\\', '/'));
            if (string.IsNullOrEmpty(rel)) { EditorUtility.DisplayDialog("Escult", "Pick a prefab inside this project.", "OK"); return; }
            string msg = InsertIntoOpenScene(rel);
            Debug.Log("Escult converter: " + msg);
            EditorUtility.DisplayDialog("Escult", msg, "OK");
        }

        [MenuItem("Escult/Convert/Insert All Generated Levels Into Open Scene")]
        static void MenuInsertAllIntoScene()
        {
            var gm = UnityEngine.Object.FindAnyObjectByType<GameManager>(FindObjectsInactive.Include);
            if (gm == null)
            {
                EditorUtility.DisplayDialog("Escult", "No GameManager in the open scene — open Assets/Scenes/SampleScene.unity first.", "OK");
                return;
            }
            if (!Directory.Exists(GeneratedPrefabFolder))
            {
                EditorUtility.DisplayDialog("Escult", $"No generated prefabs yet ({GeneratedPrefabFolder}). Run \"All ESN → Prefabs\" first.", "OK");
                return;
            }
            var prefabPaths = Directory.GetFiles(GeneratedPrefabFolder, "*.prefab", SearchOption.AllDirectories);
            Array.Sort(prefabPaths, StringComparer.OrdinalIgnoreCase);
            if (prefabPaths.Length == 0)
            {
                EditorUtility.DisplayDialog("Escult", $"No *.prefab files under {GeneratedPrefabFolder}.", "OK");
                return;
            }

            // Skip prefabs whose name already appears in GameManager.levels, so re-running this
            // is safe and doesn't pile up duplicate level entries.
            var already = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var levelsProp = new SerializedObject(gm).FindProperty("levels");
            for (int i = 0; i < levelsProp.arraySize; i++)
            {
                var lm = levelsProp.GetArrayElementAtIndex(i).objectReferenceValue as LevelManager;
                if (lm != null) already.Add(lm.gameObject.name);
            }

            if (!EditorUtility.DisplayDialog("Escult",
                    $"Insert all {prefabPaths.Length} generated level prefab(s) into the open scene "
                    + $"({already.Count} already present will be skipped)?", "Insert All", "Cancel"))
                return;

            var sb = new StringBuilder();
            int inserted = 0, skipped = 0;
            foreach (var abs in prefabPaths)
            {
                string rel = FileUtil.GetProjectRelativePath(abs.Replace('\\', '/'));
                string name = Path.GetFileNameWithoutExtension(abs);
                if (already.Contains(name))
                {
                    skipped++;
                    sb.AppendLine($"- {name}: skipped (already in GameManager.levels)");
                    continue;
                }
                string msg = InsertIntoOpenScene(rel);
                if (msg.StartsWith("OK")) inserted++;
                sb.AppendLine($"- {name}: {msg}");
            }
            string summary = $"{inserted} inserted, {skipped} skipped, {prefabPaths.Length} total.\n"
                            + "Scene not saved yet — Ctrl+S to keep.\n\n" + sb;
            Debug.Log("Escult batch scene insert:\n" + summary);
            EditorUtility.DisplayDialog("Escult", summary.Length > 900 ? summary.Substring(0, 900) + "\n… (full report in Console)" : summary, "OK");
        }
    }
}
