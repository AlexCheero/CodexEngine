# Pathfinding and utility AI

Two pieces for agents' brains. Both are allocation-free once warm, safe on any thread, and deterministic: the result
depends only on the data and the inputs, never on the thread or the timing.

## Pathfinding (`Runtime/Navigation/Pathfinding.cs`, namespace `CodexEngine.Navigation`)

`IPathfinder` is one interface over the engine's two kinds of walkable data, so a game picks its data and keeps its
agents' code:

```csharp
PathStatus FindPath(Vector3 from, Vector3 to, Span<Vector3> corners, out int count); // Complete, Partial, None
bool Walkable(Vector3 from, Vector3 to);                                            // a straight walk stays on walkable ground
```

The corners come after the start and end at the goal. With `Partial` they end at the reachable point nearest the goal.
A route with more corners than the span holds gives the first ones; plan again from the last of them.

| Data | Class | Notes |
|---|---|---|
| Walk grid (`ChunkedFlowGrid`, see Streaming-and-flowfields.md) | `GridPathfinder` | 8-connected A*. A step costs the cell's cost (×√2 diagonally, the flow integrator's prices), never cuts a blocked corner, octile heuristic. Searches a window round the start and goal (`Margin`, at most `MaxWindow` cells a side) and expands at most `MaxExpanded` cells; past either it returns `Partial`. A blocked start or goal moves to the nearest open cell within `SnapCells`. String-pulled (`Smooth`): a corner is skipped where the line to the next stays on open cells, `Clearance` metres to each side, and no dearer than the cells the route took. Corner heights are blended from the start's and goal's. |
| Navigation mesh (`NavigationMesh`) | `NavMeshPathfinder` | The mesh's own A* and string-pulling (`NavigationMesh.Path`) with route buffers lent from a pool. `SampleRange` moves a start or goal onto the mesh. |

To choose:
1. Build the data: a `ChunkedFlowGrid` whose chunks your streamer adds and removes, or `NavigationMesh.Load(path)` for a
   mesh (JSON `vertices` and `indices`).
2. Make one finder for the world and register it as a service:
   `world.SetService<IPathfinder>(new GridPathfinder(grid))` or `world.SetService<IPathfinder>(new NavMeshPathfinder(mesh))`.
3. Agents read `world.Service<IPathfinder>()` and call it from systems or batch jobs. A query borrows scratch from the
   finder's pool and gives it back: one is made only when more queries run at once than ever before. Per-thread scratch
   would allocate each time a batch landed on a worker it had not used yet.

Store routes in components (a fixed buffer of corners), not in the finder. Plan again when the goal moves or the agent
stalls; between plans, steer at the next corner and skip it once `Walkable` says the one after it is in plain walk.

## Utility AI (`Runtime/AI/Utility.cs`, namespace `CodexEngine.AI`)

- `ResponseCurve`: maps a consideration's input (0..1, `Utility.Normalize`) to a score (0..1).
  - Kinds: `Linear`, `Polynomial`, `Logistic`, `Logit`, `Step`, `Constant`.
  - Shortcuts: `Rising`, `Falling`, `Accelerating(k)`, `Saturating(k)`, `Above(middle)`, `Below(middle)`, `Floor(floor)`
    (`Floor` tempers an option instead of vetoing it).
  - It is unmanaged, so curves can live in components or tables.
- `UtilityScore`: one option's score.
  - `Add` multiplies in a consideration; `Require(false)` vetoes the option.
  - `Value` is the product, compensated for how many considerations there were (`Utility.Compensate`, Dave Mark's
    make-up), times the option's weight.
- `UtilitySelector.Choose(scores, needs, gives, facts, current, inertia, enablerShare, out wanted)`: picks the option.
  - The highest score wins; the option under way is raised by `inertia`.
  - When the winner's `needs` (fact bits) do not hold, the best option that `gives` a missing fact is taken, at
    `enablerShare` of the winner's score when that is more than its own (one level, no search).
  - When nothing gives the missing fact, the best option whose needs hold is taken. Ties go to the lower index.
- `Utility.Noise(seed, counter)`: deterministic noise in [-1, 1), so agents of one kind do not decide in step.

A worked user: GTA-Like's `NpcBrainSystem.Combat.cs` (ten fight tactics, facts `GunReady`, `Sight`, `Hidden`).

## GOAP (`Runtime/AI/Goap.cs`, namespace `CodexEngine.AI`)

- `GoapAction`: an unmanaged action over fact bits (`ulong`): `Requires`, `Forbids`, `Adds`, `Removes`, `Cost` (at least 1).
  Fill a table of them (an array kept and reused) with the costs of the moment before each plan.
- `GoapPlanner(maxNodes)`: `Plan(actions, state, want, unwanted, plan, out length, out cost)` is A* over fact sets, forwards
  from `state`, estimate half the unsatisfied bits. It writes the first steps into `plan` (as many as fit), returns false
  when the goal cannot be reached within `maxNodes`; a goal already met is a plan of length 0. Allocation-free after
  construction, deterministic (ties to the older node); one planner per thread. `LastNodes`, `LastExpanded` for checks.
- Ported from FpsDeathmatch's bot planner (`Brains/GoapBrain.cs`, which keeps its own copy with delegates and lists).
- Plan at a low rate (a squad's plan every 0.5-1 s), and let the plan bias a utility AI rather than replace it:
  GTA-Like's `NpcBrainSystem.Squad.cs` plans for a squad of fighters (suppress, flank, surround, grenade, bound, search,
  assault, retreat) and hands each member a role that weights its own utility scores.
