# Escult Level Records (append-only)

Case log of levels that taught us something — bad, flawed, or exemplary.
Graph conventions: see `README.md`. Each record is a node addressable as
`[[<record-name>]]` and MUST link at least one `[[P*]]` principle or `[[ATOM]]`
so retrieval can reach it.

Entry format (keep each under ~25 lines; canvas optional for big levels):

```
## <name> · <date> · verdict: <taxonomy tag from design_principles.md>
links: [[P*]] / [[ATOM]] / [[V*]] / [[other-record]] · #tags
canvas: (optional, small levels only)
lesson: 1–3 sentences — what to avoid or repeat, phrased as an instruction.
```

---

## esn_worked_example · 2026-07-09 · verdict: flawed_accepted
links: [[P1]] [[THROW_LANE]] [[BRIDGE_GAP]] · #bypassable_mechanic
canvas:
```
###########
#...~~~...#
#@..~A~..X#
#C.1~~~..2#
#...~~~...#
###########
```
lesson: The intended route (open gate A, bridge through it on row 2) is bypassable:
the solver's witness bridges row 1 at the same cost and never touches gate A.
Acceptable in a tutorial-adjacent demo, a defect at medium+ (see [[P1]]). Always
diff the solver's `witness` against your intended solution; if the headline
mechanic is absent, close the bypass (wall off the free row, or price it above slack).

## test_border_gap · 2026-07-09 · verdict: rejected_invalid
links: [[V1]] · #unterminated_ray
lesson: A single missing perimeter wall cell fails [[V1]] (eastward throw never
terminates → engine hard-lock). The solver's lint catches it
("V1: right border not wall at row 1") — never ship without an empty `lint` array.

## level8_bait_bridge · 2026-07-09 · verdict: exemplar
links: [[P3]] [[P4]] [[BAIT_BRIDGE]] [[D3]] · #fair_trap #slack_calibration
lesson: The hand-made final level's signature trap: a bridgeable-looking gap
parallel to the intended throw lane, where bridging burns more souls than the
budget allows. It works because (a) the honest throw's wall backstop is visible
from the trap site, and (b) the player realizes the mistake *before* running out
of souls entirely — fair in hindsight ([[P3]]). This is the template for [[BAIT_BRIDGE]].

## level4_state_explosion · 2026-07-09 · verdict: solver_inconclusive
links: [[P11]] · #solver_intractable
lesson: A structurally-valid, lint-clean ESN reconstruction of the real Level 4
(20x13, with several rows of mostly-open pit as "sea" filler) hit the solver's
1,000,000-state cap without resolving, despite a hand-verifiable 4-soul solution
existing. Cause: wide open pit adjacent to walkable cells gives the Cat dozens of
irrelevant bridge choices at every step, and since bridge-sets are tracked
exactly, this blows up combinatorially long before the search reaches the actual
goal. Fixed by [[level4_reconstruction]] using `#` wall instead of pit for all
non-puzzle filler — see [[P11]]. A clean `lint: []` result does NOT mean the
solver will finish; state-space size is a separate concern from validity.

## level4_reconstruction · 2026-07-09 · verdict: exemplar
links: [[P11]] [[V2]] [[D7]] · #crossed_wiring #resolved_question
lesson: Compact (16x11), wall-filled reconstruction of the real Level 4's
topology (crossed altar/gate wiring, a gate with mixed pit/ground cells modeled
as two co-wired gate ids per [[README]]'s workaround pattern, a required
pre-door bridge) solved in 28k states: certified solvable, minCost 4, slack 5,
zero throws needed. It also resolved a real open question from project memory
(door reachability was never confirmed by hand) — in this reconstruction the
altar1/gate1 side turns out non-load-bearing and was honestly tagged as a decoy
rather than forced into false relevance. Caveat: this is a topology-faithful
reconstruction from documented landmarks, not a re-verified live tile dump —
treat its verdict as "the documented model is solvable," not as gospel about
every exact tile of the shipped scene.

## parity_undertow_tied_bypass · 2026-08-15 · verdict: flawed_accepted
links: [[P1]] [[THROW_LANE]] [[OVER_PIT_GATE]] [[PARITY_TWIST]] [[V4]] · #bypassable_mechanic #tied_cost_bypass
lesson: A THROW_LANE placed parallel/adjacent to an OVER_PIT_GATE strait that shares
a column with it is bypassable at a COST TIE, not just a cheaper route — the solver's
`intentOptimal` flag only fires on strictly-cheaper witnesses, so a tied bypass slips
through silently unless you diff the witness op list by hand and notice THROW_E is
missing. Root cause: if the throw-gap's pit-cell count exactly equals the portion of
the neighboring gated strait it would let you skip bridging, bridging the throw-gap
costs exactly what it saves — always a tie, regardless of gap width, as long as the
girl's launch cell sits immediately adjacent to where the gated strait begins (the two
distances are then mathematically forced equal). Fix: extend the throw-gap's pit run
one cell PAST where the girl would naturally stand if she launched flush against the
strait (i.e. make her walk to a launch cell with a pit cell backing up between her and
the strait's own start column) so the bridge-around costs strictly one soul more than
the honest throw+full-strait-bridge route. Verified by re-running `-Mode full` after
the fix: the certified witness's op list now contains `THROW_E`. General rule for any
future PARITY_TWIST/OVER_PIT_GATE/THROW_LANE combo: always diff the full witness op
list against your intent op-by-name, not just compare minCost/intentOptimal numbers —
a tie hides in the numbers but not in the ops.

## doors_always_open_redesign · 2026-07-10 · verdict: exemplar
links: [[P1]] [[V6]] [[GATE_LOCK]] [[esn_worked_example]] · #design_ruling #bypassable_mechanic
canvas:
```
###########
#...###...#
#@..~A~..O#
#C.1###..2#
#...###...#
###########
```
lesson: Design ruling (Nadav): doors are ALWAYS open — ruleset v1.1 removed door
state and altar→door wiring (the engine's door-toggle machinery is dead code:
`LevelManager.doors` is empty in every shipped level, and 8 of 12 prefabs carry a
stale `isDoorOpen: 0` that would soft-lock the level if that list were ever
populated). Lock an exit with a gate in front of the door, never the door itself.
Redesigning [[esn_worked_example]] under this rule fixed its old [[P1]] bypass
for free: de-wiring the door forced interior walls, which closed the free rows —
the witness now fires altar `1` and crosses gate `A` (minCost 4, slack 5,
6,558 states). When a rule change breaks a level's lock, rebuild the lock from
gates rather than reaching for a new mechanic.

## quiet_ferry · 2026-08-15 · verdict: exemplar
links: [[P1]] [[P5]] [[THROW_LANE]] [[REMOTE_KEY]] [[GATE_LOCK]] [[D6]] · #single_phase_remote_key #altar_blocks_corridor
canvas:
```
##############
##########1###
#...~~~~~....#
#C@.#####.####
#...A~~~....O#
##############
##############
```
lesson: Two things caught during design, before ever hitting the solver. (1) A
first draft put the altar directly in the middle of the only walkable row on
the far island — altar cells BLOCK WALK (ruleset section 1.2), so the cat
landed east of it with no way to walk around to the connector column; fix was
a 1-cell altar niche (row 1, off the main corridor) so the through-path stays
clear. (2) A first draft had the cat do a pre-throw bridge chore in the spawn
room *and* a post-throw sacrifice on the far island — two separate cat-only
segments, forcing 3 girl<->cat switches (over easy tier's D6<=2 band). Fix:
reroute the girl's blocked pit gap so its walkable approach is only reachable
from the *far* side of the throw (via a vertical connector column linking the
altar row to the gap's east edge), so the cat resolves sacrifice-then-bridge
in one uninterrupted phase after landing — 2 switches total, and the throw
stays strictly load-bearing (0 souls vs. 5 to self-bridge the wide strait) per
[[P1]]. Certified first try after the fix: minCost 4, slack 5, intentOptimal
true, statesVisited 14. Reusable shape: "single-phase remote key" — when
chaining [[THROW_LANE]] into a [[REMOTE_KEY]] altar that must also fix up
something on the girl's route, put that something on the *same side* of the
map the cat lands on, not back where it started.

## veiled_atrium · 2026-08-16 · verdict: exemplar
links: [[P1]] [[P9]] [[P11]] [[GATE_LOCK]] [[REMOTE_KEY]] [[BRIDGE_GAP]] · #medium_tier_minimal_combo #niche_isolation
canvas:
```
################
################
##.1############
##~#############
#...############
#@C..~~~~~A...O#
#...############
################
################
```
lesson: Requested a deliberately simple medium-tier GATE_LOCK+REMOTE_KEY (no
GIRL_INTERLOCK, one shared soul-cost bump via a plain BRIDGE_GAP) after
twin_altar_maze's 3-atom combo had stalled. Certified first try (minCost 6,
slack 3, intentOptimal true, statesVisited 5) by doing two things during
drafting, before ever touching the solver: (1) ordered the chain so the cat
does BRIDGE_GAP solo *before* being thrown — since the throw dead-ends the
cat (no return corridor), anything the cat must still do afterward (like
bridging) has to happen first, not after; this needs zero extra geometry,
unlike trying to route the cat back. (2) Caught a self-inflicted bypass
mid-draft: a first pass left the altar niche's approach column open on both
sides (rows 2-3-4 all walkable in the same column), which meant the niche was
reachable by plain walking and the throw was decorative — fixed by walling
that column off everywhere except the single pit cell the throw must cross
([[P1]]), leaving the niche a true one-entrance dead end. General rule:
when sketching a REMOTE_KEY niche, always trace *every* cell adjacent to the
landing cell and altar by hand before drawing pit — a corridor left open
"for later" on either side of the throw gap silently kills the mechanic.
Reusable shape: "solo-chore-before-throw" — any REMOTE_KEY combined with a
cat-only chore elsewhere on the map should sequence the chore first so the
one-way throw never needs a return path.

## hollow_reliquary · 2026-08-16 · verdict: flawed_accepted
links: [[P1]] [[P7]] [[GIRL_INTERLOCK]] [[REMOTE_KEY]] [[OVER_PIT_GATE]] [[BAIT_BRIDGE]] [[D1]] [[D6]] [[D8]] [[V4]] · #bypassable_mechanic #tier_undershoot #hidden_interlock
lesson: First hard-tier design combining GIRL_INTERLOCK + REMOTE_KEY + OVER_PIT_GATE
(previously-untested combo). Two things caught before/during certification, and one
calibration gap only visible after: (1) A first draft made the girl's throw-launch
cell double as the GIRL_INTERLOCK gate, expecting the anti-crush check to force a
reposition — but the throw ray isn't blocked by anything between the spawn room's
open floor and the pit gap, so the certified witness threw from a DIFFERENT cell
in the same room entirely, never touching the interlock gate at all ([[P1]]-class
bypass, caught by diffing witness vs. intent, not by the solver flagging anything —
`intentOptimal` stayed true because the untouched interlock cost 0 souls either
way). Fix: wall off every row-aligned cell except the interlock cell itself, so the
throw is only physically launchable from the wired gate cell — this is the
concrete, checkable form of [[P7]] ("telegraph interlocks"): if any other cell has
the same throw alignment, the interlock isn't load-bearing, no matter how visually
"natural" it looks. (2) Placed a door mid-corridor and pointed a MOVE_GIRL step past
it — doors block walk (ruleset section 1.2), so nothing can path *through* a door
to a cell beyond it, only stand adjacent; the replay gate's diagnostic
("not walkable or different region") caught this instantly. (3) Calibration gap
(not a bug, a measurement worth recording): even after both fixes, the certified
level's emitted vectors (D1=4, D6=3, D8=1) land at or below MEDIUM tier's bands,
not hard's (D1 8-14, D6 4-6, D8 2-3), despite non-trivially chaining all three
"hard-flavored" atoms with zero bypass and a genuine 3-soul-deep trap (D3=3, D2
slack=2, both correctly hard-tier-tight). Using three real atoms does not by
itself buy D1/D6/D8 — those specifically scale with chain LENGTH (more throws,
more forced alternations, more costed actions), which a single REMOTE_KEY+
OVER_PIT_GATE+GIRL_INTERLOCK chain doesn't inherently have much of. Future hard-tier
requests for this combo should budget for a second throw or a second gate+altar
hop specifically to hit D1/D6/D8, not just add narrative/geometric complexity to
one chain.

## sunlit_causeway · 2026-08-15 · verdict: exemplar
links: [[P1]] [[P11]] [[BRIDGE_GAP]] [[GATE_LOCK]] · #single_chain #easy_tier
canvas:
```
###############
#@..###.1.#...#
#...~~~...A..O#
#C..###...#...#
###############
```
lesson: Minimal single-lock-and-key easy-tier chain, certified first try (minCost 4,
slack 5, intentOptimal true, statesVisited 3). Pattern: three sealed 3x3 rooms in a
row, connected by exactly one chokepoint each — a 3-cell pit strait (row-1/row-3
walled off so the strait stays 1-cell tall per [[P11]], no wide pit sea) then a
1-cell gate column (also walled top/bottom). Sealing every non-chokepoint row on
both sides of a crossing is what makes [[BRIDGE_GAP]] and [[GATE_LOCK]] genuinely
load-bearing instead of bypassable ([[P1]]) — reuse this "walled 1-tall throat"
shape whenever chaining chokepoint atoms in open rooms.

## twin_altar_maze · 2026-08-16 · verdict: flawed_accepted
links: [[P1]] [[P7]] [[GATE_LOCK]] [[REMOTE_KEY]] [[GIRL_INTERLOCK]] [[V6]] [[V8]] [[quiet_ferry]] · #bypassable_mechanic #shared_gate_default_state #pickup_repositions_girl
lesson: Three distinct [[P1]]-class bugs caught by the solver across one medium-tier
design, each worth checking twice on any future REMOTE_KEY/GIRL_INTERLOCK level.
(1) `PICKUP` moves the GIRL onto the CAT's cell (not the reverse) when the cat is on
walkable ground — a throw lane aligned with the girl's *spawn* column silently shifted
one column off and hit an early wall once she picked the cat up. Always re-verify (or
explicitly `MOVE_GIRL` back onto) the throw column *after* PICKUP, not before.
(2) Wiring a second altar to the *same already-open* gate as the first ("2 -> A, B"
meant to re-lock A behind the girl as a [[GIRL_INTERLOCK]] flourish) is a trap: since
gates default CLOSED, firing altar 2 *alone*, first, XORs A from CLOSED to OPEN —
exactly reproducing altar 1's unlock and making the whole [[REMOTE_KEY]] chain
optional (`unusedNonDecoyAltars` flagged it immediately). Fix: give the mandatory
gate an exclusive single wire, and hang any interlock flourish off a *separate*,
functionally-inert, default-OPEN gate instead — never reuse a load-bearing gate as
parity decoration for another altar. (3) A 1-cell pit gap meant to force a
[[REMOTE_KEY]] throw is not load-bearing if a direct BRIDGE from the near side costs
the same as the throw route's total spend — here the throw was "free" but the cat
still needed a soul elsewhere, so a bridge tied it exactly and the solver preferred
bridging. Widening the gap to 2 cells (bridge cost 2 vs. the key-altar's 1) made the
throw strictly cheaper and restored `intentOptimal: true` with `unusedNonDecoyAltars: []`.
Also re-hit [[quiet_ferry]]'s altar-blocks-walk lesson independently (placed altar1
directly in a 1-wide corridor before catching it) — a reminder that grepping the
library *before* drawing the canvas (not just before running the solver) would have
caught it for free.

## drowned_choir · 2026-08-16 · verdict: flawed_accepted
links: [[P3]] [[P10]] [[DECOY_ALTAR]] [[GATE_LOCK]] [[PARITY_TWIST]] [[D3]] [[D4]] · #decoy_depth_miscalibrated #cat_leads_girl_lags
canvas:
```
####################
#.1.#...####.2.#...#
#@.CA...B~~~...D.O.#
#...#...####...#...#
####################
```
lesson: Built a clean 3-gate PARITY_TWIST+GATE_LOCK chain (altar1->{A,B} opens the
first throat and pre-opens the shared gate B; altar2, reachable only after A opens,
->{B,D} re-closes B as a genuine side effect while opening the final throat D — order
is topologically forced since altar2's room is physically behind gate A, not just
cost-preferred; certified minCost 5, slack 4, intentOptimal true). Then drafted an
optional DECOY_ALTAR (per P10, wired to the real shared gate A, plausibly placed on
the cat's own route) and, before trusting an eyeballed D3, built a "sprung" variant
(same esn, soul_budget reduced by the 2 souls a spring-and-recover costs) and
re-ran `-Mode full` on it per the workflow's step-8 instructions — confirmed it
measured D3=2, not the assumed 1. Root cause: in this level's cost-optimal play
order the CAT does all the legwork (sacrifice, bridge x3) while the GIRL doesn't
move until near the end, so a curious player firing every altar the CAT passes
will spring the decoy (closing gate A) *before* the Girl has crossed it — forcing
a 2nd soul to reopen it. A relock-type decoy that shares a gate with the honest
path is only genuinely shallow (D3=1) if the *slower* character (usually the Girl)
is guaranteed to have already crossed that gate before the *faster* character can
reach the decoy; when one character systematically leads the other (as here), the
decoy's worst case is spring+recover, not just spring. D4 also crept 1 edge over
the medium cap purely from the decoy's extra wire. Since medium tier wants D3≤1
and the user's ask was "optional... if it fits naturally," dropped the decoy
rather than force it — re-emitted decoy-free (D3=0, D4=4, all vectors mid-band).
General rule: never assume a DECOY_ALTAR's soul cost from its atom description
alone; always build the sprung-state variant and solve it (the workflow already
asks for this at step 8 — this record is a case where skipping straight to
"looks like 1 soul" would have shipped a level 1 tier-band over on two vectors
at once). Separately: found and fixed a real `solve_esn.ps1` bug while running
this design — the interpreter-detection `foreach($name in @('py',...))` loop
variable is case-insensitively the *same* PowerShell variable as the `-Name`
artifact-basename parameter, so `-Mode emit -Name <x>` silently wrote
`python.level.json` etc. instead of `<x>.level.json` every time. Fixed by
renaming the loop variable; future designers should sanity-check the emitted
filenames actually match `-Name` until this fix is confirmed merged upstream.

## silent_narthex · 2026-08-16 · verdict: exemplar
links: [[P1]] [[REMOTE_KEY]] [[BRIDGE_GAP]] [[GATE_LOCK]] [[D6]] [[D8]] [[veiled_atrium]] · #tier_undershoot #remote_key_variant_choice
canvas:
```
################
##.1############
##~#############
#...############
#@C.~~~~A...O###
#...############
################
```
lesson: Found a partially-written draft of this exact level on disk from an
interrupted prior session (never got past the replay gate to full `-Mode emit`
certification). It satisfied `REMOTE_KEY`'s literal atom definition ("altar on
an island the Cat can only reach by throw **or paid bridging**") by choosing the
paid-bridging variant exclusively — Cat bridged 2 pit cells to stand next to the
altar, no throw anywhere in the level. That is a legal reading of the atom, but
it zeroes D8 (throw complexity) and depresses D6 (interleaving), so the emitted
vectors (D6=1, D8=0) undershot medium tier's bands (D6 2-4, D8 1-2) even though
D1/D2 looked medium-plausible — the level actually played as easy tier despite
being labeled medium and technically using the requested atom. Rebuilt using the
[[veiled_atrium]] "solo-chore-before-throw" shape instead: the Cat solo-bridges
a 4-cell `BRIDGE_GAP` strait to a junction *before* being picked up and thrown
(`THROW_N`) into a one-cell-wide altar niche, which fires the `REMOTE_KEY` altar
that opens the `GATE_LOCK` gate barring the only route to the door. Certified
first try: minCost 5, slack 4, intentOptimal true, D6=3, D8=1, both correctly
mid-medium-band. General rule: when an atom's definition offers a throw-or-bridge
choice, default to the throw variant for medium tier and above unless the request
specifically wants a bridge-only/easy-flavored REMOTE_KEY — the paid-bridging
variant alone reliably undershoots D8 to 0. Also: when resuming a name that
already has on-disk artifacts from an interrupted session, don't assume the
brief's "should be empty" prediction — check the actual files and their emitted
vectors against the tier bands before reusing them wholesale.

## hollow_ford · 2026-08-16 · verdict: exemplar
links: [[P1]] [[THROW_LANE]] [[GATE_LOCK]] [[D6]] · #minimal_easy_combo #d6_pickup_quirk
canvas:
```
#################
#####.~~~.1######
#####~###########
#@C.........A..O#
#################
```
lesson: Minimal single-chain easy-tier THROW_LANE+GATE_LOCK, certified first try
(minCost 4, slack 5, intentOptimal true, statesVisited 31, lint []). Two notes for
future designs of this exact combo. (1) Guaranteed-load-bearing THROW_LANE without
relying on geometric coincidence (contrast [[parity_undertow_tied_bypass]]'s tie):
make the single connector pit cell the *only* alternative to the throw — bridging
it directly costs 1 soul, throwing it costs 0, so the throw route is always
strictly 1 soul cheaper than the bridge-only route, by construction, regardless of
what lies beyond. No alignment-dependent tie is possible when the compared routes
differ by a flat, fixed soul delta rather than a shared cell count. (2) The
mechanically emitted D6 (interleaving) classifies `PICKUP`/`DROP` tokens as
CAT-actor (see `escult_solver/artifacts.py:is_cat_actor`), not GIRL as Ruleset
section 2 defines PICKUP's actor — so any witness opening with `PICKUP` then a
`MOVE_GIRL`/`THROW_` immediately after registers as a CAT→GIRL switch on top of
the "real" girl-repositions/cat-acts/girl-exits shape, inflating D6 by 1 (here:
mechanical D6=3 vs. the ruleset-true actor-alternation count of 2). This pushed
the raw number to the edge of medium's band even though every other vector
(D1=4, D2=5, D3=0, D4=1, D5=1, D8=1) sits mid-easy-band. Don't let a lone
borderline D6 from this specific PICKUP-first shape override an otherwise clean
easy-tier read — note the discrepancy in the report's V4/D6 write-up instead of
silently bumping the tier claim, and manually re-trace the witness with the
Ruleset's real actor assignments before trusting D6 at a tier boundary.

## sunken_vestry · 2026-08-16 · verdict: flawed_accepted
links: [[P3]] [[P4]] [[BRIDGE_GAP]] [[GATE_LOCK]] [[PARITY_TWIST]] [[DECOY_ALTAR]] [[THROW_LANE]] [[D3]] [[D6]] [[D8]] [[drowned_choir]] [[hollow_reliquary]] [[hollow_ford]] · #cat_leads_girl_lags #tier_undershoot #tied_bypass_doesnt_move_vectors
lesson: Hard-tier BRIDGE_GAP+GATE_LOCK+PARITY_TWIST chain (bridge->altar1->gateA->
bridge->altar4->gateD->bridge->region2->THROW->altar2->gateB->door) with a
DECOY_ALTAR (altar3->A, sitting in region2). (1) Independently re-derived
[[drowned_choir]]'s "cat-leads-girl-lags" finding the hard way: because the Cat
solo-completes every chore (3 bridges, 2 sacrifices) before the Girl ever leaves
spawn, a curious player firing the decoy the instant Cat reaches region2 closes
gate A *behind the Girl, who hasn't crossed it yet* — with the original budget
(minCost 8, slack 1) this was an unrecoverable soft-lock, not the shallow 1-soul
relock it looked like on paper. Fixed by building the sprung variant per the
workflow's step-8 instructions (budget reduced by the verified 2-soul
spring+recover cost) and re-solving with `-Mode full`: confirmed `slack: 0` but
still certified solvable, giving a verified D3=2. General rule reinforced: never
trust an eyeballed "decoy just re-locks something already crossed" claim when the
Cat's minimal-solution route front-loads every chore before the Girl moves at
all — the race window exists any time one actor solo-completes a multi-step
prefix before the other actor's first move, not just in explicit two-room
layouts. (2) Tried to buy D6/D8 into hard's band (4-6 / 2-3) by rewriting the
*intent* to route the Cat's first BRIDGE_GAP crossing as a Girl-thrown crossing
instead (free throw + far-side bridge) — replayed fine, but `-Mode emit`'s
*certified witness* silently reverted to the plain near-side bridge anyway,
because the two routes are cost-tied (throw=0 + far-side-bridge=1 always equals
near-side-bridge=1, per [[hollow_ford]]'s "flat cost delta, not a tie" rule) and
the solver has no preference among tied-cost witnesses. D6/D8 come from the
*certified* witness, not the designer's intent, so a merely-possible bonus throw
that isn't strictly cheaper never moves the vectors — shipped as D1=8/D2=2 (both
in-band) with D6=3/D8=1 honestly under hard's floor, matching [[hollow_reliquary]]'s
precedent that 3 atoms alone doesn't buy chain-length vectors. (3) Found this
name's directory non-empty despite the brief's "should be empty" claim (a stale
draft missing the required trap entirely, `D3: null` with no decoy at all) —
verified before reusing anything, per [[silent_narthex]]'s same caution, and
rebuilt from scratch rather than patching it.

## veiled_transept · 2026-08-16 · verdict: exemplar
links: [[P1]] [[P7]] [[GIRL_INTERLOCK]] [[OVER_PIT_GATE]] [[GATE_LOCK]] [[V4]] [[V6]] [[hollow_reliquary]] [[twin_altar_maze]] [[parity_undertow_tied_bypass]] · #bypassable_mechanic #tied_cost_bypass #hidden_interlock #tier_calibration
canvas:
```
#####################
###B~~..#############
###.##D1#############
###.##.##############
#2..#.......###.....#
#.@CE.......AAA....O#
#...#.......###.....#
#####################
```
lesson: First dedicated medium-tier test of the bare OVER_PIT_GATE+GIRL_INTERLOCK
combo (previously only seen combined with REMOTE_KEY at hard tier in
[[hollow_reliquary]]). Two findings worth reusing. (1) THE CENTRAL DESIGN PROBLEM
with GIRL_INTERLOCK: since Cat has its own free MOVE and can BRIDGE any pit cell
it can reach unassisted, a gate B left `initial=OPEN` so the Girl can walk onto it
(needed for the interlock premise: she must occupy B for a real reason, then step
off before the sacrifice) is *automatically* also walkable by the Cat on its own —
meaning the Cat can walk to B's cell and self-bridge the adjacent pit gap directly,
completely bypassing the throw (and therefore the interlock, since if the Cat never
needs the Girl to carry it there, she never needs to stand on B at all). This
isn't a corner case, it's structural: nothing in the ruleset gives Girl any
terrain access Cat lacks, so any "Girl must stand here to enable a throw" premise
needs the pit-gap width, not the terrain, to make Cat's solo route strictly more
expensive than the throw. First draft priced an extra GATE_LOCK (altar2->gate E,
1 soul) in front of the honest route specifically to push D1 into the medium band,
with a 1-cell throw gap — `-Mode emit` certified it but with a cost-TIED bypass
(`BRIDGE_4,1` instead of `THROW_E`, skipping altar2/gate E entirely,
`unusedNonDecoyAltars: ["2"]`): the self-bridge cost (1) exactly offset the skipped
lock's cost (1), an exact instance of [[parity_undertow_tied_bypass]]'s lesson
applied to GIRL_INTERLOCK instead of THROW_LANE/PARITY_TWIST. Fixed by widening the
throw gap to 2 pit cells — THROW cost is always 0 regardless of gap width (rays fly
over any number of pit cells for free), while BRIDGE cost scales with pit-cell
count, so widening only punishes the bypass route (self-bridge now costs 2,
outweighing the 1-soul lock it skips) without touching the honest route's cost at
all. Re-certified with `unusedNonDecoyAltars: []`, `intentOptimal: true`, and the
witness op list matching intent exactly. General rule: whenever GIRL_INTERLOCK's
forcing mechanism is "Girl must stand at the throw-launch cell" (the only clean
forcing mechanism found so far — see next point), treat the launch-side gap as a
REMOTE_KEY-style crossing and apply [[twin_altar_maze]]'s width-vs-lock-cost check:
self-bridge cost must exceed the *total* soul cost of everything the bypass would
skip, not just be non-zero. (2) Reconfirmed [[P7]]/[[hollow_reliquary]]'s exact-cell
fix (wall off every other cell in the launch row so B is the *only* legal throw
origin) is necessary but not sufficient by itself — it stops a "stand somewhere
else and throw" bypass but not a "never throw at all" bypass, which is the failure
mode this record documents. Final certified vectors: D1=5, D2=3, D4=4, D5=1, D6=5,
D8=1 — comfortably medium on D1/D2/D4/D5/D8, D6 one point over medium's 2-4 ceiling
(reads as medium/hard boundary, consistent with [[hollow_reliquary]]'s note that
this atom pair needs deliberate extra chain length to hit D1/D6/D8 at all).

## cinder_loft · 2026-08-16 · verdict: exemplar
links: [[P1]] [[P12]] [[P11]] [[THROW_LANE]] [[PARITY_TWIST]] [[OVER_PIT_GATE]] [[GATE_LOCK]] [[drowned_choir]] [[parity_undertow_tied_bypass]] · #tied_cost_bypass_avoided #minimal_medium_combo
canvas:
```
################
#..1####...#...#
#@..AAAA...D..O#
#C..####...#...#
#########~######
#########~######
#########~######
#########~######
########2..#####
################
```
lesson: First-try certified medium-tier THROW_LANE+PARITY_TWIST (minCost 6, slack 3,
intentOptimal true, unusedNonDecoyAltars []). Applied [[P12]] proactively instead of
discovering it via a failed certification: altar 2 lives in a pocket (row 8) whose
*only* connection to the rest of the map is a straight 4-cell pit shaft with a wall
backstop directly below the throw-launch room — since THROW is always 0 soul and a
raw Cat self-BRIDGE of that same shaft would cost 4 (strictly more, not a tie),
there is no ambiguity about which route the solver prefers, and no adjacent/parallel
OVER_PIT_GATE strait was placed near the throw lane to create the kind of shared-column
tie [[parity_undertow_tied_bypass]] documents. PARITY_TWIST reused [[drowned_choir]]'s
proven shape almost exactly: altar 1 -> {A} opens the sole crossing off the spawn
island (itself an OVER_PIT_GATE, 4-cell strait, single 1-wide throat per [[P11]]);
altar 2 -> {A, D} re-closes A as a harmless side effect (already crossed) while
opening D, the only route to the door. Hand-diffing the certified witness against
the authored intent (per the mandatory V4 step) showed the exact same costed-op
sequence (SACRIFICE_1, BRIDGE x4, PICKUP, THROW_S, SACRIFICE_2) with only inert
free-move differences — confirms diffing-by-hand catches what `intentOptimal` alone
cannot (it would also pass on a tied bypass). General takeaway: when placing a
THROW_LANE, deliberately make its far side a dead-end pocket with no parallel
walkable/bridgeable strait nearby — this makes the P12 check trivially satisfiable
by construction rather than something to retrofit after a failed certification.

## still_water · 2026-08-16 · verdict: exemplar
links: [[P1]] [[P11]] [[BRIDGE_GAP]] · #single_atom #easy_tier #no_gate_needed
canvas:
```
###########
#@..###...#
#...~~~..O#
#C..###...#
###########
```
lesson: A request for "BRIDGE_GAP only, no altar/gate unless it improves the
level" is best taken literally — the minimal exemplar has zero wired elements
(D4=0, D5=0) and still certifies cleanly (minCost 3, slack 6, D1=3, D9=2), sitting
at the tier-4 easy band's edges without violating them. Two pitfalls hit while
building even this trivial shape: (1) `BRIDGE`'s actor is the Cat only — a
"girl-only" easy level literally cannot use BRIDGE_GAP, a Cat spawn is mandatory
for this atom regardless of tier. (2) The solver's `walkable0` excludes door
cells from actor pathing/region membership (`model.py` line ~286) — a door is
only ever a *destination-adjacent* cell, never a cell an actor can stand on or
path through; do not plan for the Cat to "park" on the door tile to clear a
1-wide corridor for the Girl (this replay-rejects with "not walkable or
different region"). Fix used here: give the far room 3 rows of height (not a
bare 1-wide corridor) so the Cat has a real cell to sidestep into off the
Girl's line to the door, reusing [[P11]]'s walled-1-tall-throat shape from
[[sunlit_causeway]] but dropping the altar/gate room entirely since the atom
list didn't call for one.

## quiet_landing · 2026-08-16 · verdict: exemplar
links: [[P1]] [[P11]] [[GATE_LOCK]] [[sunlit_causeway]] [[hollow_ford]] · #single_chain #easy_tier #d1_undershoot_pure_atom
canvas:
```
############
#.1.####...#
#@C.A~~~..O#
#...####...#
############
```
lesson: First draft was a *literally* bare GATE_LOCK — one room, altar directly
adjacent to the cat's spawn cell, gate opens straight onto the door room, no other
soul-cost source anywhere. It certified clean (lint [], intentOptimal true,
unusedNonDecoyAltars []) but minCost=1 -> D1=1, undershooting easy tier's D1
band (3-6) by a full tier's width; D2 slack also had to be hand-tuned to a
6-soul budget just to land in-band, which felt like fighting the design rather
than expressing it. Root cause, generalizable: in this solver's mechanical D1
computation, D1 tracks *costed actions* (souls spent), not raw witness token
count (a witness with 3 tokens — 2 MOVEs + 1 SACRIFICE — still gave D1=1,
matching minCost exactly) — so a single altar->single-gate wiring with zero
other soul sinks structurally caps at D1=1 no matter how far apart the rooms
are drawn, since MOVE costs 0 regardless of distance. [[sunlit_causeway]] and
[[hollow_ford]] both independently arrived at the same fix already (their
`links` pair GATE_LOCK with BRIDGE_GAP/THROW_LANE respectively) but neither
record stated *why* the pairing was structurally necessary rather than a
stylistic choice — now stated explicitly here. Fix applied: kept the wiring
literally minimal (still exactly 1 altar -> 1 gate, D4=1, D5=1, matching the
"single, straightforward lock-and-key chain, minimal wiring" request to the
letter) but added a 3-cell pit strait as unwired terrain between the gate and
the door room (walled 1-tall throat per [[P11]], same three-sealed-rooms shape
as [[sunlit_causeway]]) purely to give the solution a real soul cost. Result:
minCost 4, slack 5 (budget 9, no hand-tuning needed), D1=4, D2=5, D4=1, D5=1,
D6=1, D8=0 — comfortably mid-easy-band on every vector, certified first
redesign. General rule: when a request asks for exactly one atom with "minimal
wiring," don't read that as "minimal terrain too" — add unwired BRIDGE (or
THROW) terrain freely to hit the tier's D1/D2 floor; only the *wiring graph*
(altar/gate count and edges) needs to stay minimal, not the map's physical
size or soul cost.

## ember_transom · 2026-08-16 · verdict: exemplar
links: [[P1]] [[P7]] [[P10]] [[P12]] [[GIRL_INTERLOCK]] [[REMOTE_KEY]] [[PARITY_TWIST]] [[DECOY_ALTAR]] [[hollow_reliquary]] [[veiled_transept]] [[sunken_vestry]] [[drowned_choir]] [[hollow_ford]] · #tier_calibration #decoy_depth_verified #cat_leads_girl_lags
canvas:
```
###########################
#####################1.3###
#######2#5###4#####H~~.####
#@C.~~.....G...M.~~..F.N.O#
###########################
```
lesson: First hard-tier REMOTE_KEY+PARITY_TWIST+GIRL_INTERLOCK combo (found the
`ember_transom` directory empty on disk despite a brief warning of a prior
usage-limit failure — verified per [[sunken_vestry]]'s same caution before
building). (1) Reused [[hollow_reliquary]]/[[veiled_transept]]'s only proven
GIRL_INTERLOCK forcing mechanism (wire the sole throw-launch cell itself to the
altar) and merged it with REMOTE_KEY by making the island altar's OWN sacrifice
the one that re-closes that same launch gate as a harmless side effect — V8
then forces the step-off for free, no extra geometry needed. Self-bridging the
2-cell pit instead of throwing costs 2 souls and skips nothing, so it's never
cheaper (P12), confirmed via hand-diff, not just `intentOptimal`. (2) Built the
decoy (altar5 sharing altar2's gate G, per the canonical worked example) and,
per [[sunken_vestry]]/[[drowned_choir]]'s cat-leads-girl-lag finding, computed
the TRUE worst case by hand: spring (1) + recovery re-fire (1) = 2 extra souls
on top of minCost, i.e. 10 total needed — which exceeded the first-draft budget
(9) by 1, an unrecoverable soft-lock, not the shallow relock it looked like.
Fixed by bumping souls to 10 (slack 2, still hard-band) and confirmed via an
actual `-Mode full` re-run on a budget-reduced (-2) sprung variant: still
certified solvable at slack 0, giving verified D3=2. General rule sharpened:
always compute total-souls-if-sprung by hand FIRST (spring + recovery, not
just spring) and check it against budget before trusting a "looks shallow"
decoy — the sprung-variant solver run is the confirmation step, not the
discovery step. (3) Unlike [[hollow_reliquary]]/[[sunken_vestry]]'s D6/D8
*undershoot* pattern for 3-4 atom hard combos, this design's extra forced
girl-crossing (interposed between the two parity sacrifices to dodge the
G-relock) pushed D6 to 7, one point OVER hard's 4-6 ceiling (D8 still
undershot at 1, matching precedent) — first record of this combo overshooting
D6 instead; reads as hard/extreme boundary, reported honestly rather than
padded down. Final: minCost 8, slack 2, D1=8, D3=2, D4=7, D5=1, D6=7, D7=4,
D8=1, D9=3, D10=1, lint [], intentOptimal true.

## buried_causeway · 2026-08-16 · verdict: exemplar
links: [[P1]] [[P3]] [[P7]] [[P10]] [[P12]] [[THROW_LANE]] [[GATE_LOCK]] [[GIRL_INTERLOCK]] [[DECOY_ALTAR]] [[V4]] [[veiled_transept]] [[twin_altar_maze]] [[hollow_reliquary]] [[sunken_vestry]] [[drowned_choir]] · #minimal_hard_combo #decoy_wired_to_launch_gate #cat_leads_girl_lags_checked_safe
canvas:
```
##############################
###B~~.........###############
###.##1#.......###############
###.3###.......###############
###.####.......###############
#.....##.......#####2###.....#
#.@C..A.........~~~...DD....O#
#.....##.......#########.....#
##############################
```
lesson: Merged THROW_LANE+GATE_LOCK+GIRL_INTERLOCK into ONE altar the
[[veiled_transept]] way — altar1 -> [A, B] where B is *also* the Girl's only
throw-launch cell (initial=OPEN, reached via a perpendicular 1-wide corridor so
no other row-aligned cell can launch the throw, per [[hollow_reliquary]]'s
exact-cell fix). Firing altar1 opens the real lock (gate A) and, as a genuine
side effect, closes B — forcing `MOVE_GIRL` off B before the anti-crush check
allows `SACRIFICE_1`, with zero extra wiring. Two things worth reusing: (1) a
DECOY_ALTAR (altar3) wired to gate A directly and placed on the Cat's post-throw
route turned into a FREE substitute key (fireable before altar1, since both
target the same closed-by-default gate — exactly [[twin_altar_maze]]'s pitfall
#2) in an earlier draft of this same session. Fix: wire the decoy to gate B
instead (the one-time launch gate, never needed again after the throw) and
place it off the *approach corridor*, not near the real altar. This can only
ever hurt (closes the Girl's one-shot launch pad if fired before she throws)
and can never substitute for the real key, because it doesn't touch gate A at
all — sidesteps the substitution risk structurally rather than by careful
ordering. Built the sprung variant (same esn, `souls: 7` = budget-2 for the
verified spring-then-recover cost) and re-ran `-Mode full`: still certified
solvable at `slack: 0`, confirming D3=2 (matches [[sunken_vestry]]'s bound) with
no soft-lock. (2) `EXIT` requires the Girl *adjacent* to the door, not standing
on it — a first intent draft `MOVE_GIRL` straight onto the door cell failed the
replay gate instantly (doors are Wall-layer, block walk) with a precise
failing-step diagnostic; fixed by targeting the cell before the door. Certified
first try after that one fix: minCost 7, slack 2, intentOptimal true,
statesVisited 20, lint []. D6=4 lands inside hard's 4-6 band (unlike
[[hollow_reliquary]]/[[sunken_vestry]]'s D6 undershoots) — the shared-altar
merge of THROW_LANE+GIRL_INTERLOCK plus the separate OVER_PIT_GATE finale
apparently supplies enough forced alternation on its own. D1=7 (just under
hard's 8 floor) and D8=1 (under hard's 2-3 floor) still undershoot, consistent
with the established "3 atoms alone doesn't buy chain-length vectors" pattern —
reported honestly rather than padded.

## hushed_gallery · 2026-08-16 · verdict: exemplar
links: [[P1]] [[P7]] [[P12]] [[GIRL_INTERLOCK]] [[THROW_LANE]] [[quiet_landing]] [[veiled_transept]] [[ember_transom]] [[cinder_loft]] · #bare_atom_pair #free_walk_bypass #minimal_medium_combo
canvas:
```
####################
##########B~~.######
##########.##1######
#.@C~~~~.....#..D.O#
########........####
####################
```
lesson: First bare THROW_LANE+GIRL_INTERLOCK (no REMOTE_KEY/PARITY_TWIST) at medium
tier — no prior library entry tested this exact pair alone. Two findings, one caught
before ever touching the solver, one caught by the replay gate. (1) A DIFFERENT and
more severe bypass than [[P12]]'s cost-tie: in the first hand-drawn draft, altar1
(placed directly below the throw-landing pocket, per [[veiled_transept]]/
[[ember_transom]]'s proven "sole launch cell wired to the altar" shape) was *also*
adjacent to the main room's open floor on its other three sides, because that floor
was drawn as one contiguous rectangle. That makes the altar reachable by a plain
walk — zero soul, not even a self-bridge — completely free, with no pit to cross at
all. P12's gap-widening fix does nothing against this because there's no gap in the
bypass route to widen; the fix is topological, not economic: wall off every neighbor
of the altar cell except the one throw-landing cell, even if that means punching a
deliberate hole in an otherwise-rectangular room (here, walling off (13,3) inside
room2 and routing the corridor around it one row south). General rule: after placing
an altar for a GIRL_INTERLOCK/THROW_LANE pocket, manually list all 4 neighbors of the
altar cell and confirm only the intended landing cell is walkable — do this for every
such altar, not just eyeball "it's across the pit." (2) Confirmed [[quiet_landing]]'s
D1-undershoot lesson generalizes past bare GATE_LOCK: a bare 1-altar/2-gate
GIRL_INTERLOCK+THROW_LANE chain (SACRIFICE only, no other soul sink) would have
capped minCost at 1; added an unwired 4-cell [[BRIDGE_GAP]] strait between spawn and
the interlock room specifically to lift D1 into medium's 5-9 band (landed at exactly
5, the floor) without touching the wiring graph (D4=2, D5=1 stayed minimal). (3) Hit
the already-documented door-adjacency gotcha (`MOVE_GIRL` onto the door cell itself
fails — Girl must target the cell *before* it) on the first replay attempt; fixed
per the existing precedent in this file, not a new lesson, just reconfirms it recurs
easily. Certified first redesign after the altar-isolation fix: minCost 5, slack 4,
D1=5, D2=4, D4=2, D5=1, D6=3, D8=1, D9=3 — all comfortably in medium's bands.
intentOptimal true, and a hand-diff (per [[P12]]'s mandate) confirmed the only
alternate route (Cat self-bridging the 2-cell throw gap instead of THROW_E) costs 2
souls strictly on top of the unavoidable rest of the route, not a tie — the dead-end-
pocket shape from [[cinder_loft]] avoided the tied-bypass risk by construction as
intended.

## faded_cloister · 2026-08-16 · verdict: exemplar
links: [[P1]] [[P9]] [[P11]] [[P12]] [[OVER_PIT_GATE]] [[REMOTE_KEY]] [[hushed_gallery]] [[veiled_atrium]] [[quiet_ferry]] · #minimal_medium_combo #tied_cost_bypass_avoided #free_walk_bypass_avoided
canvas:
```
##################
##################
#@C..~~...AA....O#
########~#.#######
#######1...#######
##################
##################
##################
##################
```
lesson: First dedicated medium-tier bare OVER_PIT_GATE+REMOTE_KEY pair (no
GIRL_INTERLOCK/PARITY_TWIST). Certified first try (minCost 5, slack 4, intentOptimal
true, statesVisited 6) by front-loading both of hushed_gallery's/twin_altar_maze's
lessons at draft time rather than discovering them via solver iteration: (1) traced
all 4 neighbors of both the altar cell (7,4) and the throw-landing cell (8,4) by hand
before drawing any pit, confirming the pocket's only connections to the rest of the
map are the throw/bridge pit cell (8,3) on one side and gate A's near cell (10,2) on
the other — no incidental rectangular-room adjacency could leak a free walk in or out.
(2) Routed the REMOTE_KEY pocket so the Cat's post-sacrifice path continues FORWARD
toward gate A (via a connector cell (10,3) adjacent to the gate, not back through the
throw gap) — the "single-phase remote key" shape from [[quiet_ferry]], avoiding any
need for the Cat to re-cross the one-way throw lane. (3) For [[P12]]'s tied-bypass
check: unlike most OVER_PIT_GATE combos, this one needs no gap-widening trick at all —
gate A's cells are CLOSED by default, and BRIDGE's own precondition ("cell not covered
by a CLOSED gate") makes a raw self-bridge around the lock illegal, not merely
expensive, until SACRIFICE_1 opens it. This is a structural (not economic) defense
against the cost-tie class of bypass P12 warns about, worth naming as a reusable
pattern: an OVER_PIT_GATE whose pit cells are ALSO the only pit strait connecting the
two regions is inherently un-bypassable by Cat self-bridge, because the closed-gate
precondition blocks the bridge attempt outright — no width-tuning arithmetic needed,
just confirm there is no OTHER unwired pit strait in parallel. Emitted vectors
(D1=5, D2=4, D4=1, D5=1, D6=3, D7=5, D8=1, D9=4, D10=0) land comfortably inside every
medium-tier band from the first draft.

## buried_causeway_playtest · 2026-08-17 · verdict: player_feedback_bad
links: [[buried_causeway]] [[P2]] [[P9]] · #not_fun_despite_certified #best_panel_bug
lesson: Human playtest (Nadav, Review_260817_01) found the mechanically-certified
[[buried_causeway]] (hard tier, minCost 7, slack 2, intentOptimal true, zero bypasses)
"annoying... not fun and doesn't use the mechanics well in both design and practice" —
concrete proof that solver certification (V1-V9, intentOptimal) measures solvability
and bypass-freedom, never fun; a clean report is necessary but not sufficient to ship.
Separately, the same review caught a real converter bug, not a design flaw: the player
reported the in-game "Best" panel showing BEST:0 while having solved it in 7 souls
(budget 9), i.e. true best-slack is 2, not 0. Root cause: `EscultPrefabConverter.
AddBestPanel` hardcoded every ProcGen-generated level's decorative panel to `Asset
34.png` (the "BEST: 0" sprite) regardless of the level's actual slack, instead of
picking one of the 10 digit sprites in `Assets/Sprites/Best/` (`Asset 24-34.png` =
digits 9-0) the way every hand-made level already does per-level. Fixed by reading the
certified `minCost` from the sibling `.solution.json` (mirroring the existing
`TryReadTierFromReport` pattern) and computing `soulBudget - minCost` to pick the
correct digit; all already-built Generated prefabs were re-patched to the correct
digit GUID (buried_causeway now shows BEST:2, matching player's finding exactly). This
bug inflated the "feels off" impression on every ProcGen level in the roster, not just
this one — re-check any other pre-fix player feedback with that in mind. The "not fun"
verdict itself stands independent of the bug: this level merges THROW_LANE+GATE_LOCK+
GIRL_INTERLOCK+DECOY_ALTAR into one altar inside a dense multi-niche layout (several
3-4 cell rooms), consistent with the general review's separate "levels rooms are too
small" complaint — see [[P9]] (island-count cap) and the new room-size caution it
prompted.

## cinder_loft_playtest · 2026-08-17 · verdict: player_feedback_bad
links: [[cinder_loft]] [[buried_causeway_playtest]] [[P2]] · #not_fun_despite_certified #best_panel_bug
lesson: Same human playtest as [[buried_causeway_playtest]]: [[cinder_loft]] (medium
tier, minCost 6, slack 3, intentOptimal true) "falls into the same annoying design of
buried_causeway, but something about it feels better" — a softer negative than
buried_causeway's, worth noting the difference is in *degree*, not kind: both use the
same THROW_LANE+PARITY_TWIST-into-dead-end-pocket shape from a walled, compact layout.
Also hit the identical Best-panel bug (reported BEST:0, actual best is 3 souls
remaining) — same root cause and fix as [[buried_causeway_playtest]]; cinder_loft's
prefab now correctly shows BEST:3.

## drowned_choir_playtest · 2026-08-17 · verdict: player_feedback_bad
links: [[drowned_choir]] [[GATE_LOCK]] [[PARITY_TWIST]] [[P1]] · #meaningless_wiring
lesson: Human playtest found the certified [[drowned_choir]] (PARITY_TWIST+GATE_LOCK
chain, decoy dropped per the original record) structurally unsatisfying in a way the
solver cannot detect: "there is no point in the gates of the first altar — they add
nothing to the puzzle," and re-firing the second altar to re-close/re-open the shared
gate B "has no logical point" beyond busywork. This is distinct from a P1 bypass (the
solver confirms the wiring IS load-bearing, intentOptimal true) — the complaint is
that a mechanically-necessary gate can still feel arbitrary/unmotivated to a player if
its only narrative "reason to exist" is re-locking something already crossed, with no
new capability or twist attached. Player's own suggested fix: replace the second
altar's target with the new FOLDING_FLOOR mechanic (see pipeline atom library) instead
of a plain re-lock, so the same wiring slot gains a visible, motivated payoff (opening
a new floor path) rather than a purely defensive re-close. General lesson for future
PARITY_TWIST designs: a re-fire that only re-closes an already-crossed gate (no new
area, no new capability) is mechanically sound but narratively inert — prefer wiring
the "twist" half of a PARITY_TWIST to something that also opens something new,
wherever the budget allows, over a pure defensive relock.

## tutorial_folding_floor · 2026-08-17 · verdict: exemplar
links: [[P5]] [[P14]] [[FOLDING_FLOOR]] [[V4]] [[V6]] [[drowned_choir_playtest]] · #first_folding_floor_level #mechanic_isolation #throw_bypass_checked_safe
canvas:
```
###########
#...###...#
#@..aaa..O#
#C.1###...#
#...###...#
###########
```
lesson: First-ever built level for the brand-new [[FOLDING_FLOOR]] mechanic (Ruleset
section 6.3) — a solver-only sanity pass during implementation existed, but no real
design had exercised it. Kept to P5 (one unfamiliar atom per level): single altar,
single 3-cell folding floor, no gates/traps/decoys, mirroring the Ruleset's own
worked-example wall-block shape (rows above/below the crossing solid `###`, only the
crossing row open) so the floor is structurally the sole route between the two
islands — no eyeballing required. Certified first try: minCost 1, slack 8,
intentOptimal true, lint [], unusedNonDecoyAltars [], witness
`[MOVE_CAT, SACRIFICE_1, MOVE_GIRL]` with zero THROW steps. Explicitly checked the
Ruleset 6.3 throw-bypass trap this mechanic invites (FoldingFloor never blocks throw
rays): Girl and Cat both spawn collinear with the floor's row, so a Girl-carries-Cat
THROW east across the unopened floor *is* structurally legal here — but it is not a
design bypass, because only the Girl can EXIT, she can never be thrown, and the altar
sits on the near side (not gated behind the crossing), so nothing the Cat could reach
via a free throw shortens the Girl's mandatory sacrifice-then-walk route. Concluded
(and recorded here for the next FOLDING_FLOOR design) that this specific bypass class
only bites when a required Cat destination (an altar, a second gate, etc.) sits on
the far side of the gap and could be reached by throw instead of by opening the
floor — keep any such destination on the near side, or wall off collinear throw lines
with a bend, for any future FOLDING_FLOOR level with cat-only business past the gap.
Also answers a standing question about the new solver code: no V6/V4 hiccups specific
to this mechanic's first real exercise — the folding floor cell never showed up
reachable-but-unused, and `unusedNonDecoyAltars` correctly stayed empty.

## tutorial_folding_floor_scale_feedback · 2026-08-17 · verdict: player_feedback_bad
links: [[tutorial_folding_floor]] [[P13]] [[P9]] [[P11]] [[FOLDING_FLOOR]] · #room_too_small #first_party_p13_evidence
lesson: Human playtest rejected the first [[tutorial_folding_floor]] draft (11x6
canvas, one 3-cell floor strip) outright: "Level is not good. Is too small." This is
first-party evidence for [[P13]]'s room-size clause — previously that clause only had
[[buried_causeway_playtest]]/[[cinder_loft_playtest]] (dense multi-niche hard/medium
levels) as evidence; this is the first case of a *tutorial*-tier single-mechanic
isolation level getting the same complaint, proving the room-size lesson isn't
specific to compact multi-atom puzzles — even a deliberately minimal one-mechanic
teach needs to fill the actual play screen, not just be solver-minimal. The human's
own fix spec: full-screen canvas sized off the real camera math (orthographic size 5,
CellSize 0.64 → roughly a 28x16-cell screen), two full-height columns of ground on
each side for spawn/goal, and the ENTIRE wide middle as one single altar-wired
FoldingFloor block spanning the room's full height — not a thin 1-row strip. General
instruction for future tutorial/isolation designs: "small enough to isolate the
mechanic" and "small enough to feel cramped" are not the same target — pick canvas
scale from the game's actual screen framing (see `SampleScene.unity` camera +
`EscultPrefabConverter.CellSize`, and `tutorial_1_variant_1.esn.txt`'s 31x21
precedent) even when the puzzle logic itself only needs a handful of decision cells.

## tutorial_folding_floor_v2 · 2026-08-17 · verdict: exemplar
links: [[tutorial_folding_floor]] [[tutorial_folding_floor_scale_feedback]] [[P13]] [[P5]] [[P11]] [[FOLDING_FLOOR]] [[THROW_LANE]] [[V4]] · #full_screen_room #throw_then_fold #minimal_tutorial_combo
lesson: Redesign of [[tutorial_folding_floor]] per the human's explicit scale spec —
31x21 canvas (matching `tutorial_1_variant_1`'s real-screen-scale precedent, but
actually filled this time instead of using a thin strip): two full-height columns of
ground hugging the left wall (Girl+Cat spawn, row 10), two full-height columns hugging
the right wall (altar at (29,7), door at (29,15)), and the entire 25-column-wide
middle span (rows 1-19) as ONE single altar-wired FoldingFloor block (`a`, initial=PIT)
— no interior wall filler needed since the whole middle IS the intentional puzzle
element, consistent with [[P11]] (P11's tractability warning is about incidental,
non-puzzle-relevant pit, not a single toggle-bit floor spanning many cells — cell
count inside one FoldingFloor id doesn't multiply solver state the way per-cell BRIDGE
choices do). Intended/witness sequence: PICKUP → THROW_E (ray flies the full 25-cell
pit span for free since FoldingFloor never blocks throws per Ruleset 6.3, lands the
Cat on ground at (29,10) via the perimeter wall backstop, deliberately off the altar's
row so the landing cell is never illegal) → MOVE_CAT to (29,8) (a short 2-cell walk
into altar-adjacency, not a zero-length landing) → SACRIFICE_1 (opens the floor,
-1 soul) → MOVE_GIRL across the now-open floor to the door. Certified first try:
minCost 1, slack 8, intentOptimal true, lint [], unusedNonDecoyAltars [], witness
exactly matches intent with zero deviation. V4 manually confirmed non-bypassable: with
no BRIDGE/gate mechanic present and FoldingFloor never bridgeable in either state,
neither the Cat's throw nor the Girl's post-sacrifice crossing has any alternate route
— both required atoms are structurally mandatory, not merely cheapest. Reusable shape
for future large-room single-mechanic teaches: put the mechanic's entire footprint (all
of it, not a token sample) between two full-height spawn/goal strips, and size the
canvas off the engine's real camera framing rather than the puzzle's minimal decision
count — "grandiose in scale" per the request brief and "solver-tractable" are not in
tension here, since a FoldingFloor's cell count is a single toggle bit.

## tutorial_folding_floor_camera_overflow · 2026-08-17 · verdict: player_feedback_bad
links: [[P15]] [[tutorial_folding_floor]] [[tutorial_folding_floor_v2]] [[THROW_LANE]] [[FOLDING_FLOOR]] · #offscreen_content #camera_overflow
lesson: tutorial_folding_floor_v2's 31x21 "full-screen" rebuild (sized off
tutorial_1_variant_1's canvas as precedent) was independently confirmed structurally
correct - checked the shipped Assets/Prefabs/Levels/Generated/tutorial_folding_floor.prefab
directly for propertyPath: m_Name overrides and found both value: Door (line ~1144)
and value: Alter 1 (line ~10266) present and correctly wired, matching the orchestrating
session's independent finding - but it shipped invisible in play because the game's
camera is completely static: Assets/Scenes/SampleScene.unity has a Camera component
at world m_LocalPosition: {x: 0, y: 0, z: -10} with orthographic: 1 and
orthographic size: 5 (confirmed directly in the scene file, line ~4321), and neither
GameManager.cs nor LevelManager.cs contains any camera-follow/Cinemachine logic - so
exactly one fixed window is ever rendered, centered on each level's own local origin
(EscultPrefabConverter.CellOf's (c.x + 0.5f) * CellSize math, CellSize = 0.64).
Working the numbers: orthographic size 5 means a world-space viewport of 10 units
vertically; at CellSize 0.64 that is ~15.6 rows. Horizontal extent depends on the actual
render aspect (not independently pinned down here), but at a typical 16:9 aspect it
works out to roughly 27-28 columns - so ~28 columns x ~15 rows is the real hard visible
ceiling, not a number to re-derive per design. tutorial_1_variant_1's 31x21 canvas is
the WRONG precedent to copy for "full-screen scale": that level's actual playable content
is a thin strip well inside the visible window, with the rest of its 31x21 canvas sitting
off-camera as wall filler for that level's own unrelated reasons (shared coordinate-space
padding, not a viewport target) - a "big" canvas number copied from another level's file
size, without checking what fraction of THAT canvas the camera actually shows, silently
produces off-screen content that is perfectly valid on disk and invisible to the player.
Fixed by rebuilding at 24x13 (interior 18-column-wide FoldingFloor block spanning the
full 11-row interior height, same two-columns-left/two-columns-right spawn/altar/door
shape as v2, just rescaled) - safely inside the ~28x15 ceiling with margin rather than
"technically fits by half a column." Re-certified first try: minCost 1, slack 8,
intentOptimal true, lint [], unusedNonDecoyAltars [], identical D-vector profile to
tutorial_folding_floor_v2 (same shape, smaller scale doesn't change the puzzle logic).
General rule for every future "full-screen"/"grandiose scale" request: pin the actual
visible-window cell count from the camera's real numbers (quoted above) BEFORE picking a
canvas size, and never copy another level's raw canvas dimensions as a scale precedent
without first confirming how much of that level's own canvas the camera actually shows -
size validity on disk (walls/altar/door all present and wired) is necessary but not
sufficient; visibility in the fixed viewport is a separate, unchecked-by-the-solver
constraint that only a human playtest (or, cheaper, a direct camera-math check like this
one) catches.
