using System;
using System.Collections.Generic;
using System.Text;

namespace Escult.ProcGen
{
    /// <summary>
    /// Exact reference solver (Docs/ProcGen/02_Generation_Pipeline.md section 1.3),
    /// mirror of the Python certifier in Docs/ProcGen/Tools/escult_solver/.
    ///
    /// State space: (girl region, cat mode, gate mask, bridge set). Free moves are
    /// regions (connected components of the walkable grid, canonical id = min
    /// cell); souls are NOT in the key (search cost = souls spent, so the first
    /// settlement of a key dominates later, poorer arrivals); doors are stateless
    /// (ruleset v1.1). BRIDGE is a segment macro: extend a shortest bridgeable
    /// pit path to a USEFUL cell (region connector / altar / door / gate adjacency
    /// / throw-lane origin), 1 soul per cell — interior moat cells never become
    /// decision states.
    ///
    /// Search: two phases over one cached expansion graph.
    ///   Phase 1 — certification: lazy A* with an admissible, consistent heuristic
    ///   (girl pit-crossing lower bound + gate-blocked bound), dead states pruned
    ///   (h = infinity), f capped at the soul budget. Proves min_cost + witness.
    ///   Phase 2 — audit: g-ordered exhaustion (no pruning) for the reachable-state
    ///   graph, element usage over all minimal solutions, solution count, and the
    ///   dead-end/trap numbers. The g &lt;= C* prefix completes before the node cap
    ///   can truncate, so V6/solution-count stay exact even when the audit is cut
    ///   short (AuditComplete = false).
    ///
    /// Ruleset alignment: the anti-crush interlock applies to the GIRL only; the
    /// cat MAY fire an altar while standing on a wired gate cell and end up inside
    /// the closed gate ("limbo") from which it can only step out to adjacent
    /// walkable cells. (The previous solver forbade this; the Python reference
    /// solvers allow it.)
    /// </summary>
    public class EscultSolver
    {
        public const byte CAT_GROUND = 0, CAT_HELD = 1, CAT_DEAD = 2, CAT_ABSENT = 3, CAT_LIMBO = 4;
        const int INF = int.MaxValue / 4;

        public class SolveStep
        {
            public string Op;          // MOVE PICKUP DROP THROW SACRIFICE BRIDGE EXIT
            public string Actor;       // GIRL | CAT
            public int To = -1;        // MOVE target
            public string AltarId;     // SACRIFICE
            public int Cell = -1;      // BRIDGE cell / THROW origin
            public string Dir;         // THROW: N S E W
            public int Lands = -1;     // THROW landing
            public int SoulsAfter = -1;
        }

        class Edge
        {
            public int From, To;
            public int Cost;                       // souls
            public List<SolveStep> Steps;          // micro-steps incl. commitment MOVEs
            public string AltarUsed, DoorUsed;     // element usage for V6
        }

        class Node
        {
            public int Girl; public byte Cat; public int CatCell; public int GateMask; public int FloorMask;
            public ulong[] Bridges;
        }

        public class Result
        {
            public bool Solvable;
            public int MinCost;
            public List<SolveStep> Witness = new List<SolveStep>();
            public long SolutionCount; public bool SolutionCountCapped;
            public int ReachableStates, DeadStates, StructuralTrapEntries, MaxSoulsSunkInTrap;
            public HashSet<string> UsedAltars = new HashSet<string>();
            public HashSet<string> UsedGates = new HashSet<string>();
            public HashSet<string> UsedDoors = new HashSet<string>();
            public HashSet<string> UsedFloors = new HashSet<string>();
            public int WitnessThrows, WitnessMaxAltarFires, WitnessAlternations, WitnessLength, WitnessCostedActions;
            public bool RayEscape;                 // a reachable throw ray left the canvas (V1 violation witnessed)
            public bool AuditComplete = true;      // false: node cap truncated the phase-2 audit numbers
            public string Error;                   // state-space explosion etc.
        }

        readonly Topology T;
        readonly int MaxNodes;
        readonly int BridgeWords;
        readonly int[] dirDx = { 0, 0, 1, -1 };            // N S E W (row 0 = top)
        readonly int[] dirDy = { -1, 1, 0, 0 };
        static readonly string[] DirName = { "N", "S", "E", "W" };
        const int RAY_ESCAPE = -1, RAY_ILLEGAL = -2;

        List<Node> nodes = new List<Node>();
        Dictionary<string, int> keyToId = new Dictionary<string, int>();
        List<List<Edge>> outEdges = new List<List<Edge>>();       // null until expanded
        Result result = new Result();
        const int WIN = 0;                                        // reserved node id

        // caches
        Dictionary<string, Layer> layerCache = new Dictionary<string, Layer>();
        Dictionary<int, int[][]> rayCache = new Dictionary<int, int[][]>();
        Dictionary<string, int[]> pitDistCache = new Dictionary<string, int[]>();
        Dictionary<string, bool[]> gateReachCache = new Dictionary<string, bool[]>();
        bool[] relaxedReach;                                      // gates open + floors open + pits free
        ulong[] rayUsefulStatic;                                  // pit cells with a ground landing under SOME mask
        Dictionary<string, ulong[]> layerRayUseful = new Dictionary<string, ulong[]>();

        class Layer
        {
            public int GateMask; public int FloorMask; public ulong[] Bridges; public string BridgeKey;
            public bool[] Walk;
            public int[] Comp;                                    // cell -> region id (min cell) | -1
            public Dictionary<int, List<int>> Regions = new Dictionary<int, List<int>>();
            public ulong[] ClosedCells;
            public Dictionary<int, int> DoorExit;                 // region -> min door-adjacent cell
        }

        public EscultSolver(Topology t, int maxNodes = 400000) { T = t; MaxNodes = maxNodes; BridgeWords = (t.N + 63) / 64; }

        static bool Bit(ulong[] set, int i) { return set != null && (set[i >> 6] & (1UL << (i & 63))) != 0; }
        static ulong[] With(ulong[] set, int i, int words)
        {
            var n = new ulong[words];
            if (set != null) Array.Copy(set, n, words);
            n[i >> 6] |= 1UL << (i & 63);
            return n;
        }
        static string HexKey(ulong[] set)
        {
            var sb = new StringBuilder(set.Length * 3);
            for (int i = 0; i < set.Length; i++) { sb.Append(set[i].ToString("x")); sb.Append('|'); }
            return sb.ToString();
        }

        string Key(Node s)
        {
            return s.Girl + "|" + s.Cat + "|" + s.CatCell + "|" + s.GateMask + "|" + s.FloorMask + "|" + HexKey(s.Bridges);
        }

        // ------------------------------------------------------------------
        // layers and rays
        // ------------------------------------------------------------------
        Layer GetLayer(int gateMask, int floorMask, ulong[] bridges)
        {
            string bk = HexKey(bridges);
            string key = gateMask + "/" + floorMask + "/" + bk;
            Layer lay;
            if (layerCache.TryGetValue(key, out lay)) return lay;
            lay = new Layer { GateMask = gateMask, FloorMask = floorMask, Bridges = bridges, BridgeKey = bk };
            var closed = new ulong[BridgeWords];
            for (int g = 0; g < T.Gates.Count; g++)
                if (((gateMask >> g) & 1) == 0)
                    foreach (var c in T.Gates[g].Cells) closed[c >> 6] |= 1UL << (c & 63);
            // FoldingFloor cells are deliberately NEVER added to ClosedCells/closed: they must stay
            // fully orthogonal to the gate/ray-blocker machinery (plan section 5.1) — a PIT-state
            // FoldingFloor behaves like ordinary Pit (fly-over, non-walkable), not like a closed gate.
            lay.ClosedCells = closed;
            var walk = new bool[T.N];
            for (int i = 0; i < T.N; i++)
            {
                char ter = T.Terrain[i];
                int fi = T.FloorAt[i];
                bool floorOpenHere = fi >= 0 && ((floorMask >> fi) & 1) != 0;
                if (!(ter == 'G' || (ter == 'P' && Bit(bridges, i)) || (ter == 'P' && floorOpenHere))) continue;
                if (Bit(closed, i)) continue;
                if (T.AltarAt[i] >= 0 || T.DoorAt[i] >= 0) continue;
                walk[i] = true;
            }
            lay.Walk = walk;
            var comp = new int[T.N];
            for (int i = 0; i < T.N; i++) comp[i] = -1;
            var stack = new Stack<int>();
            for (int i = 0; i < T.N; i++)
            {
                if (!walk[i] || comp[i] >= 0) continue;
                var cells = new List<int>();
                comp[i] = i; stack.Push(i);          // i is min: ascending scan
                while (stack.Count > 0)
                {
                    int cur = stack.Pop();
                    cells.Add(cur);
                    foreach (var n in T.Neighbors(cur))
                        if (walk[n] && comp[n] < 0) { comp[n] = i; stack.Push(n); }
                }
                cells.Sort();
                lay.Regions[i] = cells;
            }
            lay.Comp = comp;
            layerCache[key] = lay;
            return lay;
        }

        int DoorExitCell(Layer lay, int region)
        {
            if (lay.DoorExit == null)
            {
                lay.DoorExit = new Dictionary<int, int>();
                for (int d = 0; d < T.Doors.Count; d++)
                {
                    if (!T.Doors[d].InitialOpen) continue;       // v1.1: doors always open in practice
                    foreach (var n in T.Neighbors(T.Doors[d].Cell))
                    {
                        if (!lay.Walk[n]) continue;
                        int r = lay.Comp[n];
                        int cur;
                        if (!lay.DoorExit.TryGetValue(r, out cur) || n < cur) lay.DoorExit[r] = n;
                    }
                }
            }
            int cell;
            return lay.DoorExit.TryGetValue(region, out cell) ? cell : -1;
        }

        int UsedDoorAt(int exitCell)
        {
            foreach (var n in T.Neighbors(exitCell))
                if (T.DoorAt[n] >= 0 && T.Doors[T.DoorAt[n]].InitialOpen) return T.DoorAt[n];
            return -1;
        }

        /// <summary>Ray landing tables per gate mask: land[dir][cell] (RAY_ESCAPE / RAY_ILLEGAL / cell; == origin means no-op).</summary>
        int[][] GetRays(int gateMask)
        {
            int[][] tables;
            if (rayCache.TryGetValue(gateMask, out tables)) return tables;
            var closed = new bool[T.N];
            for (int g = 0; g < T.Gates.Count; g++)
                if (((gateMask >> g) & 1) == 0)
                    foreach (var c in T.Gates[g].Cells) closed[c] = true;
            // kind: 0 = fly-over, 1 = blocker, (walls/doors/closed gates block)
            var blockerK = new bool[T.N];
            for (int i = 0; i < T.N; i++)
                blockerK[i] = T.Terrain[i] == 'W' || closed[i] || T.DoorAt[i] >= 0;

            tables = new int[4][];
            for (int di = 0; di < 4; di++)
            {
                var land = new int[T.N];
                int dx = dirDx[di], dy = dirDy[di];
                bool horiz = dx != 0;
                int lines = horiz ? T.H : T.W, len = horiz ? T.W : T.H;
                for (int li = 0; li < lines; li++)
                {
                    int specPos = -1;                             // position (index in line) of next blocker
                    for (int j = len - 1; j >= 0; j--)
                    {
                        int col = horiz ? (dx > 0 ? j : T.W - 1 - j) : li;
                        int row = horiz ? li : (dy > 0 ? j : T.H - 1 - j);
                        int cell = T.Idx(col, row);
                        if (specPos < 0) land[cell] = RAY_ESCAPE;
                        else
                        {
                            int p = specPos - 1;                  // land one before the blocker
                            int lc = horiz ? (dx > 0 ? p : T.W - 1 - p) : li;
                            int lr = horiz ? li : (dy > 0 ? p : T.H - 1 - p);
                            land[cell] = p > j ? T.Idx(lc, lr) : cell;   // == cell: no-op throw
                        }
                        if (blockerK[cell]) specPos = j;
                    }
                }
                for (int c = 0; c < T.N; c++)
                    if (land[c] >= 0 && T.AltarAt[land[c]] >= 0) land[c] = RAY_ILLEGAL;
                tables[di] = land;
            }
            rayCache[gateMask] = tables;
            return tables;
        }

        // ------------------------------------------------------------------
        // heuristic (admissible + consistent, see Python heuristic.py)
        // ------------------------------------------------------------------
        // `bridges` (may be null): a permanently-bridged cell is never a lock-blocker,
        // regardless of its floor-open bit (player correction, 2026-08-17) — exactly like
        // it's never a lock-blocker in the engine (SetOpen skips it forever). Omitting this
        // caused a real admissibility bug caught by the differential fuzzer: this relaxation
        // is cached on (gateMask, floorMask[, bridges]) and has no other way to learn that a
        // specific floor cell's crossing was already paid for by a BRIDGE rather than a
        // SACRIFICE, so without the correction it kept charging a phantom +1 lock cost after
        // the bridge already made the crossing free.
        bool[] ComputeReach(bool gatesOpen, int gateMask, bool floorsOpen, int floorMask, ulong[] bridges = null)
        {
            var closed = new bool[T.N];
            if (!gatesOpen)
                for (int g = 0; g < T.Gates.Count; g++)
                    if (((gateMask >> g) & 1) == 0)
                        foreach (var c in T.Gates[g].Cells) closed[c] = true;
            if (!floorsOpen)
                for (int f = 0; f < T.FoldingFloors.Count; f++)
                    if (((floorMask >> f) & 1) == 0)
                        foreach (var c in T.FoldingFloors[f].Cells) if (!Bit(bridges, c)) closed[c] = true;
            Func<int, bool> passable = c =>
            {
                char ter = T.Terrain[c];
                if (ter != 'G' && ter != 'P') return false;      // pits free in both relaxations
                if (T.AltarAt[c] >= 0 || T.DoorAt[c] >= 0) return false;
                return !closed[c];
            };
            var reach = new bool[T.N];
            var q = new Queue<int>();
            for (int d = 0; d < T.Doors.Count; d++)
            {
                if (!T.Doors[d].InitialOpen) continue;
                foreach (var n in T.Neighbors(T.Doors[d].Cell))
                    if (passable(n) && !reach[n]) { reach[n] = true; q.Enqueue(n); }
            }
            while (q.Count > 0)
            {
                int c = q.Dequeue();
                foreach (var n in T.Neighbors(c))
                    if (passable(n) && !reach[n]) { reach[n] = true; q.Enqueue(n); }
            }
            return reach;
        }

        int[] PitDist(ulong[] bridges, string bridgeKey)
        {
            int[] dist;
            if (pitDistCache.TryGetValue(bridgeKey, out dist)) return dist;
            dist = new int[T.N];
            for (int i = 0; i < T.N; i++) dist[i] = INF;
            Func<int, bool> passable = c =>
            {
                char ter = T.Terrain[c];
                if (ter != 'G' && ter != 'P') return false;      // gates relaxed open
                return T.AltarAt[c] < 0 && T.DoorAt[c] < 0;
            };
            // FoldingFloor pit cells stay weight 0 here even now that BRIDGE is legal on them
            // (player correction, 2026-08-17) — re-examined, not left over by oversight:
            // SACRIFICE opens every cell of a floor for a single shared soul, so the flat +1
            // lockLB term in HValue already lower-bounds "at least one more soul is needed
            // somewhere" whenever a floor blocks the only route. Charging weight 1 PER CELL
            // here as well — i.e. matching ordinary pit — would double-count against that
            // same +1 and can overestimate: a 1-cell floor blocking the only corridor would
            // score pit=1 + lockLB=1 = h=2 against a true remaining cost of 1 (either a single
            // BRIDGE or a single SACRIFICE solves it), which is INADMISSIBLE. Weight 0 remains
            // a valid lower bound regardless of which mechanism (SACRIFICE or the now-legal
            // BRIDGE) actually pays for the crossing — h only ever needs to be <= the true
            // cost, and 0 <= any nonnegative true per-cell cost. Confirmed empirically: a
            // heuristic-on run and a Dijkstra (heuristic-off) run on hand-built
            // bridge-is-the-only-route FoldingFloor test levels agree on min_cost.
            Func<int, int> weight = c => (T.Terrain[c] == 'P' && !Bit(bridges, c) && T.FloorAt[c] < 0) ? 1 : 0;
            var dq = new LinkedList<int>();
            for (int d = 0; d < T.Doors.Count; d++)
            {
                if (!T.Doors[d].InitialOpen) continue;
                foreach (var n in T.Neighbors(T.Doors[d].Cell))
                    if (passable(n) && dist[n] > 0) { dist[n] = 0; dq.AddFirst(n); }
            }
            while (dq.Count > 0)
            {
                int c = dq.First.Value; dq.RemoveFirst();
                int basew = dist[c] + weight(c);                 // entering c from a neighbor costs weight(c)
                foreach (var n in T.Neighbors(c))
                {
                    if (!passable(n) || basew >= dist[n]) continue;
                    dist[n] = basew;
                    if (basew == dist[c]) dq.AddFirst(n); else dq.AddLast(n);
                }
            }
            pitDistCache[bridgeKey] = dist;
            return dist;
        }

        /// <summary>h(state) or -1 for dead (no relaxation reaches a door).</summary>
        int HValue(Layer lay, int girlRegion)
        {
            if (relaxedReach == null) relaxedReach = ComputeReach(true, 0, true, 0);
            if (!relaxedReach[girlRegion]) return -1;
            var dist = PitDist(lay.Bridges, lay.BridgeKey);
            int pit = INF;
            foreach (var c in lay.Regions[girlRegion]) if (dist[c] < pit) pit = dist[c];
            if (pit >= INF) return -1;
            // "lockLB": is the door already reachable using only currently-open gates AND
            // currently-FLOOR (open) FoldingFloors? If not, at least one more SACRIFICE is needed —
            // a flat +1, same coarse-but-admissible bound gates already used, now covering both
            // lock kinds (plan section 5.5).
            string grKey = lay.GateMask + "/" + lay.FloorMask + "/" + lay.BridgeKey;
            bool[] gr;
            if (!gateReachCache.TryGetValue(grKey, out gr))
            {
                gr = ComputeReach(false, lay.GateMask, false, lay.FloorMask, lay.Bridges);
                gateReachCache[grKey] = gr;
            }
            return pit + (gr[girlRegion] ? 0 : 1);
        }

        // ------------------------------------------------------------------
        // useful-cell sets for the BRIDGE-SEGMENT macro
        // ------------------------------------------------------------------
        ulong[] RayUsefulStatic()
        {
            if (rayUsefulStatic != null) return rayUsefulStatic;
            var useful = new ulong[BridgeWords];
            int nGates = T.Gates.Count;
            if (nGates > 8)
            {
                for (int c = 0; c < T.N; c++)
                    if (T.Terrain[c] == 'P') useful[c >> 6] |= 1UL << (c & 63);
            }
            else
            {
                for (int mask = 0; mask < (1 << nGates); mask++)
                {
                    var tables = GetRays(mask);
                    for (int c = 0; c < T.N; c++)
                    {
                        if (T.Terrain[c] != 'P' || Bit(useful, c)) continue;
                        for (int di = 0; di < 4; di++)
                        {
                            int land = tables[di][c];
                            if (land >= 0 && T.Terrain[land] == 'G') { useful[c >> 6] |= 1UL << (c & 63); break; }
                        }
                    }
                }
            }
            rayUsefulStatic = useful;
            return useful;
        }

        ulong[] LayerRayUseful(Layer lay)
        {
            // Must include FloorMask: lay.Walk[land] now depends on which FoldingFloor
            // cells are currently open, so a cache keyed on GateMask+bridges alone would
            // return a stale usefulness bitset for a different floor state (could produce
            // a false negative — a genuinely useful bridge target masked as not-useful —
            // which risks the BRIDGE-SEGMENT macro's exactness, not just its performance).
            string key = lay.GateMask + "/" + lay.FloorMask + "/" + lay.BridgeKey;
            ulong[] u;
            if (layerRayUseful.TryGetValue(key, out u)) return u;
            u = new ulong[BridgeWords];
            var tables = GetRays(lay.GateMask);
            for (int c = 0; c < T.N; c++)
            {
                if (T.Terrain[c] != 'P') continue;
                for (int di = 0; di < 4; di++)
                {
                    int land = tables[di][c];
                    if (land >= 0 && lay.Walk[land]) { u[c >> 6] |= 1UL << (c & 63); break; }
                }
            }
            layerRayUseful[key] = u;
            return u;
        }

        // ------------------------------------------------------------------
        // node bookkeeping
        // ------------------------------------------------------------------
        int NodeId(Node s)
        {
            string k = Key(s);
            int id;
            if (keyToId.TryGetValue(k, out id)) return id;
            id = nodes.Count;
            keyToId[k] = id;
            nodes.Add(s);
            outEdges.Add(null);
            return id;
        }

        Node Clone(Node s)
        {
            return new Node { Girl = s.Girl, Cat = s.Cat, CatCell = s.CatCell, GateMask = s.GateMask, FloorMask = s.FloorMask, Bridges = s.Bridges };
        }

        /// <summary>Region reps after bridging `path`, without building the layer
        /// (bridges only merge regions adjacent to the causeway).</summary>
        void MergedReps(Layer lay, List<int> path, int girl, out int girlRep, out int catRep)
        {
            int rep = int.MaxValue;
            bool girlIn = false;
            foreach (var p in path)
            {
                if (p < rep) rep = p;
                foreach (var n in T.Neighbors(p))
                {
                    if (!lay.Walk[n]) continue;
                    int r = lay.Comp[n];
                    if (r < rep) rep = r;
                    if (r == girl) girlIn = true;
                }
            }
            girlRep = girlIn ? rep : girl;
            catRep = rep;
        }

        // ------------------------------------------------------------------
        // successor generation at commitment points (cached per node)
        // ------------------------------------------------------------------
        List<Edge> Expand(int id, int souls)
        {
            if (outEdges[id] != null) return outEdges[id];
            var s = nodes[id];
            var edges = new List<Edge>();
            var local = new HashSet<string>();

            var lay = GetLayer(s.GateMask, s.FloorMask, s.Bridges);
            var girlCells = lay.Regions[s.Girl];

            void AddEdge(Node ns, int cost, List<SolveStep> steps, string altarUsed = null)
            {
                int to = NodeId(ns);
                if (!local.Add(to + "/" + cost)) return;
                edges.Add(new Edge { From = id, To = to, Cost = cost, Steps = steps, AltarUsed = altarUsed });
            }

            List<SolveStep> Steps(params SolveStep[] arr) { return new List<SolveStep>(arr); }
            SolveStep MoveG(int to) { return new SolveStep { Op = "MOVE", Actor = "GIRL", To = to }; }
            SolveStep MoveC(int to) { return new SolveStep { Op = "MOVE", Actor = "CAT", To = to }; }

            // cat stand cells + canonical current cell
            List<int> catCells = null; int catCur = -1;
            if (s.Cat == CAT_GROUND) { catCells = lay.Regions[s.CatCell]; catCur = s.CatCell; }
            else if (s.Cat == CAT_LIMBO) { catCells = new List<int> { s.CatCell }; catCur = s.CatCell; }

            // EXIT — girl region adjacent to an open door
            {
                int exitCell = DoorExitCell(lay, s.Girl);
                if (exitCell >= 0)
                {
                    var steps = new List<SolveStep>();
                    if (exitCell != s.Girl) steps.Add(MoveG(exitCell));
                    steps.Add(new SolveStep { Op = "EXIT", Actor = "GIRL" });
                    int di = UsedDoorAt(exitCell);
                    var winEdge = new Edge { From = id, To = WIN, Cost = 0, Steps = steps, DoorUsed = di >= 0 ? T.Doors[di].Id : null };
                    if (local.Add("WIN")) edges.Add(winEdge);
                }
            }

            // PICKUP
            if (s.Cat == CAT_GROUND && s.CatCell == s.Girl)
            {
                var ns = Clone(s); ns.Cat = CAT_HELD; ns.CatCell = -1;
                AddEdge(ns, 0, Steps(new SolveStep { Op = "PICKUP", Actor = "GIRL" }));
            }
            if (s.Cat == CAT_LIMBO)
            {
                // pick up from an adjacent girl-region cell
                foreach (var n in T.Neighbors(s.CatCell))
                {
                    if (!lay.Walk[n] || lay.Comp[n] != s.Girl) continue;
                    var ns = Clone(s); ns.Cat = CAT_HELD; ns.CatCell = -1;
                    var mv = new List<SolveStep>();
                    if (n != s.Girl) mv.Add(MoveG(n));
                    mv.Add(new SolveStep { Op = "PICKUP", Actor = "GIRL" });
                    AddEdge(ns, 0, mv);
                    break;
                }
                // step out to an adjacent region (free)
                var seen = new HashSet<int>();
                foreach (var n in T.Neighbors(s.CatCell))
                {
                    if (!lay.Walk[n]) continue;
                    int r = lay.Comp[n];
                    if (!seen.Add(r)) continue;
                    var ns = Clone(s); ns.Cat = CAT_GROUND; ns.CatCell = r;
                    AddEdge(ns, 0, Steps(MoveC(n)));
                }
            }

            // HELD: DROP + THROW
            if (s.Cat == CAT_HELD)
            {
                {
                    var ns = Clone(s); ns.Cat = CAT_GROUND; ns.CatCell = s.Girl;
                    AddEdge(ns, 0, Steps(new SolveStep { Op = "DROP", Actor = "GIRL" }));
                }
                var rays = GetRays(s.GateMask);
                foreach (var o in girlCells)
                {
                    for (int di = 0; di < 4; di++)
                    {
                        int land = rays[di][o];
                        if (land == RAY_ESCAPE) { result.RayEscape = true; continue; }
                        if (land == RAY_ILLEGAL || land == o) continue;
                        if (lay.Walk[land])
                        {
                            var ns = Clone(s); ns.Cat = CAT_GROUND; ns.CatCell = lay.Comp[land];
                            var mv = new List<SolveStep>();
                            if (o != s.Girl) mv.Add(MoveG(o));
                            mv.Add(new SolveStep { Op = "THROW", Actor = "GIRL", Cell = o, Dir = DirName[di], Lands = land });
                            AddEdge(ns, 0, mv);
                        }
                        else if (T.Terrain[land] == 'P' && !Bit(s.Bridges, land) && souls >= 1)
                        {
                            var ns = Clone(s);
                            if (souls == 1) { ns.Cat = CAT_DEAD; ns.CatCell = -1; }
                            else { ns.Cat = CAT_GROUND; ns.CatCell = s.Girl; }
                            var mv = new List<SolveStep>();
                            if (o != s.Girl) mv.Add(MoveG(o));
                            mv.Add(new SolveStep { Op = "THROW", Actor = "GIRL", Cell = o, Dir = DirName[di], Lands = land, SoulsAfter = -2 });
                            AddEdge(ns, 1, mv);
                        }
                    }
                }
            }

            // GROUND/LIMBO cat: SACRIFICE + BRIDGE segments
            if (catCells != null && souls >= 1)
            {
                var catSet = new HashSet<int>(catCells);

                for (int a = 0; a < T.Altars.Count; a++)
                {
                    var altar = T.Altars[a];
                    var stands = new List<int>();
                    foreach (var n in T.Neighbors(altar.Cell)) if (catSet.Contains(n)) stands.Add(n);
                    if (stands.Count == 0) continue;
                    stands.Sort();

                    var wired = new ulong[BridgeWords];
                    var wiredFloor = new ulong[BridgeWords];
                    int ngmask = s.GateMask;
                    int nfmask = s.FloorMask;
                    foreach (var tg in altar.Targets)
                    {
                        if (tg.StartsWith("d")) continue;         // v1.1: door wiring rejected upstream
                        int gi = T.GateIndex(tg);
                        if (gi >= 0)
                        {
                            ngmask ^= 1 << gi;
                            foreach (var cell in T.Gates[gi].Cells) wired[cell >> 6] |= 1UL << (cell & 63);
                            continue;
                        }
                        int fi = T.FloorIndex(tg);
                        if (fi < 0) continue;
                        nfmask ^= 1 << fi;
                        foreach (var cell in T.FoldingFloors[fi].Cells) wiredFloor[cell >> 6] |= 1UL << (cell & 63);
                    }

                    // Cat-crush check (option (a), plan section 1/5.4): a FoldingFloor wired to this
                    // altar could sit directly adjacent to its own trigger — filter it out of the
                    // candidate cat-landing cells exactly like V8 already filters the girl's cells.
                    // (No-op when this altar has no floor targets.) A cell that's already
                    // permanently bridged is exempted: SetOpen() skips bridged cells forever now,
                    // so it's ordinary safe ground with no fold-under risk (player correction,
                    // 2026-08-17 — mirrors AlterController.AnyoneUnderFoldingFloors' IsCellBridged
                    // exemption on the engine side).
                    {
                        var standsFiltered = new List<int>();
                        foreach (var x in stands) if (!Bit(wiredFloor, x) || Bit(s.Bridges, x)) standsFiltered.Add(x);
                        if (standsFiltered.Count == 0) continue;
                        stands = standsFiltered;
                    }

                    var girlStands = new List<int>();
                    foreach (var y in girlCells) if (!Bit(wired, y) && (!Bit(wiredFloor, y) || Bit(s.Bridges, y))) girlStands.Add(y);
                    if (girlStands.Count == 0) continue;          // V8: girl has nowhere to stand (gate or floor)

                    var nlay = GetLayer(ngmask, nfmask, s.Bridges);
                    bool catDies = souls == 1;
                    var outcomes = new Dictionary<string, Tuple<int, int, Node>>();
                    foreach (var y in girlStands)
                    {
                        int ngirl = nlay.Comp[y];
                        if (catDies)
                        {
                            var ns = Clone(s); ns.GateMask = ngmask; ns.FloorMask = nfmask; ns.Girl = ngirl; ns.Cat = CAT_DEAD; ns.CatCell = -1;
                            string ok = ngirl + "/D";
                            if (!outcomes.ContainsKey(ok)) outcomes[ok] = Tuple.Create(y, stands[0], ns);
                        }
                        else
                        {
                            foreach (var x in stands)
                            {
                                var ns = Clone(s); ns.GateMask = ngmask; ns.FloorMask = nfmask; ns.Girl = ngirl;
                                if (nlay.Walk[x]) { ns.Cat = CAT_GROUND; ns.CatCell = nlay.Comp[x]; }
                                else { ns.Cat = CAT_LIMBO; ns.CatCell = x; }
                                string ok = ngirl + "/" + ns.Cat + "/" + ns.CatCell;
                                if (!outcomes.ContainsKey(ok)) outcomes[ok] = Tuple.Create(y, x, ns);
                            }
                        }
                    }
                    foreach (var kv in outcomes)
                    {
                        int y = kv.Value.Item1, x = kv.Value.Item2;
                        var ns = kv.Value.Item3;
                        var mv = new List<SolveStep>();
                        if (x != catCur) mv.Add(MoveC(x));
                        if (y != s.Girl) mv.Add(MoveG(y));
                        mv.Add(new SolveStep { Op = "SACRIFICE", Actor = "CAT", AltarId = altar.Id });
                        AddEdge(ns, 1, mv, altar.Id);
                    }
                }

                // BRIDGE-SEGMENT macro
                ExpandBridgeSegments(s, lay, catCells, catCur, souls, AddEdge, MoveC);
            }

            outEdges[id] = edges;
            return edges;
        }

        void ExpandBridgeSegments(Node s, Layer lay, List<int> catCells, int catCur, int souls,
                                  Action<Node, int, List<SolveStep>, string> addEdge, Func<int, SolveStep> moveC)
        {
            var rayUseful = RayUsefulStatic();
            var layUseful = LayerRayUseful(lay);
            int catRegion = lay.Walk[catCells[0]] ? lay.Comp[catCells[0]] : -1;

            // FoldingFloor cells are bridgeable under the exact same rule as ordinary pit
            // (player correction, 2026-08-17 — supersedes plan section 5.3's original
            // "never bridgeable" design): not already bridged, not covered by a closed gate.
            // The one extra wrinkle vs. ordinary pit is `!lay.Walk[x]`: a currently-OPEN
            // FoldingFloor cell (FLOOR state) is solid ground, not a pit right now — exactly
            // mirroring the engine, where CatInteractController.catFacingPit() gates on
            // hellMap.HasTile (only true in PIT state). For a non-floor pit cell this clause
            // is always true already (Terrain=='P' && !bridged && !gate-closed ⇒ never in
            // lay.Walk), so it changes nothing there — the rule really is identical.
            Func<int, bool> bridgeable = x =>
                T.Terrain[x] == 'P' && !Bit(s.Bridges, x) && !Bit(lay.ClosedCells, x) && !lay.Walk[x];

            Func<int, bool> useful = t =>
            {
                if (Bit(rayUseful, t) || Bit(layUseful, t)) return true;
                foreach (var n in T.Neighbors(t))
                {
                    if (lay.Walk[n]) { if (catRegion < 0 || lay.Comp[n] != catRegion) return true; }
                    else if (T.Terrain[n] == 'G') return true;                    // altar/door/closed gate
                    else if (T.Terrain[n] == 'P' && Bit(lay.ClosedCells, n)) return true;   // gate over pit
                }
                return false;
            };

            var dist = new Dictionary<int, int>();
            var parent = new Dictionary<int, int>();               // -1 = first cell of segment
            var standOf = new Dictionary<int, int>();
            var frontier = new List<int>();
            foreach (var c in catCells)
                foreach (var p in T.Neighbors(c))
                    if (bridgeable(p) && !dist.ContainsKey(p))
                    { dist[p] = 1; parent[p] = -1; standOf[p] = c; frontier.Add(p); }
            int depth = 1;
            while (frontier.Count > 0 && depth < souls)
            {
                var nxt = new List<int>();
                foreach (var p in frontier)
                    foreach (var q in T.Neighbors(p))
                        if (bridgeable(q) && !dist.ContainsKey(q))
                        { dist[q] = depth + 1; parent[q] = p; standOf[q] = standOf[p]; nxt.Add(q); }
                frontier = nxt;
                depth++;
            }

            var targets = new List<int>(dist.Keys);
            targets.Sort();
            foreach (var t in targets)
            {
                int k = dist[t];
                if (k > souls || !useful(t)) continue;
                var path = new List<int>();
                int x = t;
                while (x >= 0) { path.Add(x); x = parent[x]; }
                path.Reverse();
                int stand = standOf[t];
                var nbr = s.Bridges;
                foreach (var p in path) nbr = With(nbr, p, BridgeWords);
                int girlRep, catRep;
                MergedReps(lay, path, s.Girl, out girlRep, out catRep);
                var ns = Clone(s);
                ns.Bridges = nbr; ns.Girl = girlRep;
                if (k == souls) { ns.Cat = CAT_DEAD; ns.CatCell = -1; }
                else if (path.Count == 1 && !lay.Walk[stand]) { ns.Cat = CAT_LIMBO; ns.CatCell = stand; }
                else { ns.Cat = CAT_GROUND; ns.CatCell = catRep; }
                var mv = new List<SolveStep>();
                if (stand != catCur) mv.Add(moveC(stand));
                mv.Add(new SolveStep { Op = "BRIDGE", Actor = "CAT", Cell = path[0] });
                for (int i = 1; i < path.Count; i++)
                {
                    mv.Add(moveC(path[i - 1]));
                    mv.Add(new SolveStep { Op = "BRIDGE", Actor = "CAT", Cell = path[i] });
                }
                addEdge(ns, k, mv, null);
            }
        }

        // ------------------------------------------------------------------
        // solve: phase-1 lazy A* certification, phase-2 g-ordered audit
        // ------------------------------------------------------------------
        public Result Solve()
        {
            nodes.Add(new Node()); outEdges.Add(new List<Edge>()); keyToId["WIN"] = WIN;

            var init = new Node
            {
                Cat = T.CatInLevel ? CAT_GROUND : CAT_ABSENT,
                CatCell = -1,
                Bridges = new ulong[BridgeWords]
            };
            for (int g = 0; g < T.Gates.Count; g++) if (!T.Gates[g].InitialClosed) init.GateMask |= 1 << g;
            for (int f = 0; f < T.FoldingFloors.Count; f++) if (!T.FoldingFloors[f].InitialPit) init.FloorMask |= 1 << f;

            var lay0 = GetLayer(init.GateMask, init.FloorMask, init.Bridges);
            if (T.GirlSpawn < 0 || !lay0.Walk[T.GirlSpawn]) { result.Error = "girl spawn is not on a walkable cell"; return result; }
            init.Girl = lay0.Comp[T.GirlSpawn];
            if (init.Cat == CAT_GROUND)
            {
                if (!lay0.Walk[T.CatSpawn]) { result.Error = "cat spawn is not on a walkable cell"; return result; }
                init.CatCell = lay0.Comp[T.CatSpawn];
            }
            int start = NodeId(init);
            int budget = T.SoulBudget;

            var distS = new List<int> { INF, INF };
            var distT = new List<int> { INF, INF };
            var predEdge = new List<Edge> { null, null };
            var hCache = new List<int> { 0, -9 };                 // -9 = unknown; -1 = dead
            var settled = new List<bool> { false, false };
            Action grow = () =>
            {
                while (distS.Count < nodes.Count) { distS.Add(INF); distT.Add(INF); predEdge.Add(null); hCache.Add(-9); settled.Add(false); }
            };
            grow();
            distS[start] = 0; distT[start] = 0;

            int h0 = HValue(lay0, init.Girl);
            if (h0 < 0 || h0 > budget)
            {
                result.ReachableStates = 1;
                return result;                                     // provably unsolvable from the start
            }
            hCache[start] = h0;

            // ---- phase 1: lazy A* (f = g + h, deeper first on ties) ----
            var pq = new MinHeap();
            pq.Push(h0, 0, 0, start);
            bool capped = false;

            while (pq.Count > 0)
            {
                int f, negg, dt, u;
                pq.Pop(out f, out negg, out dt, out u);
                int g = -negg;
                grow();
                if (settled[u] || g != distS[u] || dt != distT[u]) continue;
                if (u == WIN) { settled[u] = true; break; }

                int h = hCache[u];
                if (h == -9)
                {
                    var layU = GetLayer(nodes[u].GateMask, nodes[u].FloorMask, nodes[u].Bridges);
                    h = HValue(layU, nodes[u].Girl);
                    hCache[u] = h;
                }
                if (h < 0 || g + h > budget) continue;             // dead / over budget
                if (g + h > f) { pq.Push(g + h, negg, dt, u); continue; }

                settled[u] = true;
                result.ReachableStates++;
                if (result.ReachableStates > MaxNodes)
                { result.Error = $"state space exceeded {MaxNodes} nodes during certification"; return result; }

                foreach (var e in Expand(u, budget - g))
                {
                    grow();
                    int ns = g + e.Cost, nt = dt + e.Steps.Count;
                    if (ns > budget || settled[e.To]) continue;
                    if (ns < distS[e.To] || (ns == distS[e.To] && nt < distT[e.To]))
                    {
                        distS[e.To] = ns; distT[e.To] = nt; predEdge[e.To] = e;
                        pq.Push(Math.Max(f, ns), -ns, nt, e.To);   // parent f lower-bounds child f
                    }
                }
            }

            result.Solvable = distS[WIN] < INF && settled[WIN];
            result.MinCost = result.Solvable ? distS[WIN] : -1;

            // ---- phase 2: g-ordered exhaustion for the audit (no pruning) ----
            {
                var pq2 = new MinHeap();
                var settled2 = new List<bool>();
                var dist2 = new List<int>();
                var dist2T = new List<int>();
                Action grow2 = () => { while (settled2.Count < nodes.Count) { settled2.Add(false); dist2.Add(INF); dist2T.Add(INF); } };
                grow2();
                dist2[start] = 0; dist2T[start] = 0;
                pq2.Push(0, 0, 0, start);
                int expanded = 0;
                while (pq2.Count > 0)
                {
                    int gk, z, dt, u;
                    pq2.Pop(out gk, out z, out dt, out u);
                    grow2();
                    if (settled2[u] || gk != dist2[u] || dt != dist2T[u]) continue;
                    settled2[u] = true;
                    if (u == WIN) continue;
                    expanded++;
                    if (expanded > MaxNodes) { capped = true; break; }
                    foreach (var e in Expand(u, budget - gk))
                    {
                        grow2(); grow();
                        int ns = gk + e.Cost, nt = dt + e.Steps.Count;
                        if (ns > budget || settled2[e.To]) continue;
                        if (ns < dist2[e.To] || (ns == dist2[e.To] && nt < dist2T[e.To]))
                        { dist2[e.To] = ns; dist2T[e.To] = nt; pq2.Push(ns, 0, nt, e.To); }
                    }
                }
                result.AuditComplete = !capped;
                result.ReachableStates = expanded;

                // rem: min souls from each node to WIN (backward over discovered edges)
                var rem = new int[nodes.Count];
                for (int i = 0; i < rem.Length; i++) rem[i] = INF;
                var revEdges = new List<Edge>[nodes.Count];
                for (int i = 0; i < nodes.Count; i++) revEdges[i] = new List<Edge>();
                for (int u = 1; u < nodes.Count; u++)
                    if (outEdges[u] != null)
                        foreach (var e in outEdges[u]) revEdges[e.To].Add(e);
                {
                    var bpq = new MinHeap();
                    rem[WIN] = 0; bpq.Push(0, 0, 0, WIN);
                    while (bpq.Count > 0)
                    {
                        int ds, z1, z2, v; bpq.Pop(out ds, out z1, out z2, out v);
                        if (ds > rem[v]) continue;
                        foreach (var e in revEdges[v])
                            if (rem[v] + e.Cost < rem[e.From]) { rem[e.From] = rem[v] + e.Cost; bpq.Push(rem[e.From], 0, 0, e.From); }
                    }
                }

                // dead-end / trap audit (D3) over the reduced macro graph
                int deadStates = 0, structEntries = 0, maxSunk = 0;
                var structDead = new HashSet<int>();
                for (int u = 1; u < nodes.Count; u++)
                {
                    if (dist2[u] >= INF || !settled2[u]) continue;
                    if (rem[u] < INF) continue;
                    deadStates++;
                    int soulsLeft = budget - dist2[u];
                    if (soulsLeft > 0)
                    {
                        structDead.Add(u);
                        if (dist2[u] > maxSunk) maxSunk = dist2[u];
                    }
                }
                var countedEntries = new HashSet<int>();
                for (int u = 1; u < nodes.Count; u++)
                {
                    if (dist2[u] >= INF || rem[u] >= INF || outEdges[u] == null) continue;
                    foreach (var e in outEdges[u])
                        if (structDead.Contains(e.To) && countedEntries.Add(e.To)) structEntries++;
                }
                result.DeadStates = deadStates;
                result.StructuralTrapEntries = structEntries;
                result.MaxSoulsSunkInTrap = maxSunk;

                if (!result.Solvable) return result;

                // element usage over ALL soul-minimal solutions (V6)
                for (int u = 1; u < nodes.Count; u++)
                {
                    if (dist2[u] >= INF || rem[u] >= INF || outEdges[u] == null) continue;
                    foreach (var e in outEdges[u])
                    {
                        if (rem[e.To] >= INF) continue;
                        if (dist2[u] + e.Cost + rem[e.To] != result.MinCost) continue;
                        if (e.AltarUsed != null)
                        {
                            result.UsedAltars.Add(e.AltarUsed);
                            var altar = T.Altars.Find(x => x.Id == e.AltarUsed);
                            foreach (var tg in altar.Targets)
                            {
                                if (tg.StartsWith("d")) { result.UsedDoors.Add(tg); continue; }
                                if (T.FloorIndex(tg) >= 0) { result.UsedFloors.Add(tg); continue; }
                                result.UsedGates.Add(tg);
                            }
                        }
                        if (e.DoorUsed != null) result.UsedDoors.Add(e.DoorUsed);
                        // A FoldingFloor cell crossed via BRIDGE (player correction, 2026-08-17)
                        // is just as "relevant" as one crossed via its altar's SACRIFICE — without
                        // this, V6 would falsely flag a floor as irrelevant/decoy-worthy whenever
                        // the minimal solution bridges it instead of ever firing its altar.
                        foreach (var st in e.Steps)
                        {
                            if (st.Op != "BRIDGE" || st.Cell < 0) continue;
                            int fi = T.FloorAt[st.Cell];
                            if (fi >= 0) result.UsedFloors.Add(T.FoldingFloors[fi].Id);
                        }
                    }
                }

                // count (souls, steps)-minimal solutions on the shortest-path DAG
                {
                    var order = new List<int>();
                    for (int u = 0; u < nodes.Count; u++) if (dist2[u] < INF) order.Add(u);
                    order.Sort((a, b) => dist2[a] != dist2[b] ? dist2[a] - dist2[b] : dist2T[a] - dist2T[b]);
                    var count = new long[nodes.Count];
                    count[start] = 1;
                    bool ccap = false;
                    const long CAP = 1000000;
                    foreach (var u in order)
                    {
                        if (count[u] == 0 || outEdges[u] == null) continue;
                        foreach (var e in outEdges[u])
                        {
                            if (dist2[u] + e.Cost == dist2[e.To] && dist2T[u] + e.Steps.Count == dist2T[e.To])
                            {
                                count[e.To] += count[u];
                                if (count[e.To] > CAP) { count[e.To] = CAP; ccap = true; }
                            }
                        }
                    }
                    result.SolutionCount = count[WIN];
                    result.SolutionCountCapped = ccap || capped;
                }
            }

            // ---- witness reconstruction (phase-1 predecessors) ----
            {
                var chain = new List<Edge>();
                int cur = WIN;
                while (cur != start)
                {
                    var e = predEdge[cur];
                    if (e == null) break;
                    chain.Add(e);
                    cur = e.From;
                }
                chain.Reverse();
                int souls = budget;
                foreach (var e in chain)
                {
                    foreach (var st in e.Steps)
                    {
                        if (st.Op == "SACRIFICE" || st.Op == "BRIDGE" || (st.Op == "THROW" && st.SoulsAfter == -2))
                        {
                            souls -= 1;
                            st.SoulsAfter = souls;
                        }
                        result.Witness.Add(st);
                    }
                }

                var fires = new Dictionary<string, int>();
                string lastActor = null;
                foreach (var st in result.Witness)
                {
                    if (st.Op == "THROW") result.WitnessThrows++;
                    if (st.Op == "SACRIFICE")
                    {
                        int fc; fires.TryGetValue(st.AltarId, out fc); fires[st.AltarId] = fc + 1;
                    }
                    if (st.Op == "SACRIFICE" || st.Op == "BRIDGE" || (st.Op == "THROW" && st.SoulsAfter >= 0)) result.WitnessCostedActions++;
                    if (st.Actor != null && st.Op != "EXIT")
                    {
                        if (lastActor != null && st.Actor != lastActor) result.WitnessAlternations++;
                        lastActor = st.Actor;
                    }
                }
                foreach (var kv in fires) if (kv.Value > result.WitnessMaxAltarFires) result.WitnessMaxAltarFires = kv.Value;
                result.WitnessLength = result.Witness.Count > 0 ? result.Witness.Count - 1 : 0;   // exclude EXIT
            }

            return result;
        }

        /// <summary>Binary min-heap over (a, b, c, id) — lexicographic.</summary>
        class MinHeap
        {
            struct Item { public int A, B, C, Id; }
            Item[] heap = new Item[256];
            public int Count;

            public void Push(int a, int b, int c, int id)
            {
                if (Count == heap.Length) Array.Resize(ref heap, heap.Length * 2);
                heap[Count] = new Item { A = a, B = b, C = c, Id = id };
                int i = Count++;
                while (i > 0)
                {
                    int p = (i - 1) >> 1;
                    if (Less(heap[i], heap[p])) { var tmp = heap[i]; heap[i] = heap[p]; heap[p] = tmp; i = p; }
                    else break;
                }
            }

            public void Pop(out int a, out int b, out int c, out int id)
            {
                a = heap[0].A; b = heap[0].B; c = heap[0].C; id = heap[0].Id;
                heap[0] = heap[--Count];
                int i = 0;
                while (true)
                {
                    int l = 2 * i + 1, r = l + 1, m = i;
                    if (l < Count && Less(heap[l], heap[m])) m = l;
                    if (r < Count && Less(heap[r], heap[m])) m = r;
                    if (m == i) break;
                    var tmp = heap[i]; heap[i] = heap[m]; heap[m] = tmp; i = m;
                }
            }

            static bool Less(Item x, Item y)
            {
                if (x.A != y.A) return x.A < y.A;
                if (x.B != y.B) return x.B < y.B;
                return x.C < y.C;
            }
        }
    }
}
