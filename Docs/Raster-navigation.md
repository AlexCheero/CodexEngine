# Raster navigation and the integer API

Lockstep-safe routing over a blocked/open raster, beside the float, multi-storey `LayeredNavigationGrid`. Everything is in
`Runtime/Navigation/` (namespace `CodexEngine.Navigation`): `NavUnits.cs` (`NavPoint`, `NavUnits`, `NavMath`,
`ClearanceClasses`), `NavigationRaster.cs`, `LayeredNavigationGrid.Raster.cs` (units, `FromRaster`) and
`LayeredNavigation.Integer.cs` (integer queries). Checks: `Tests/CodexEngine.Tests/RasterNavTests.cs`.

## Units

- A `NavPoint(X, Y, Z)` is in integer units, X/Z on the ground plane, Y up. `NavUnits(PerMetre, Cell, OriginX, OriginY,
  OriginZ)` is a grid's frame; `PerMetre` 0 means the grid only takes float queries.
- A raster grid takes its units from its raster. A constructor-built grid takes them from the constructor overload with
  `unitsPerMetre`, which throws unless the cell size and origin are whole numbers of units. Its floors are rounded to units.
- Grid queries in units: `Cell(x, z)`, `Support(column, y)`, `CenterOf(node)` (cell centre at the floor; odd cells round
  down), `FloorUnits(node)`.

## The integer router API (`LayeredNavigation`)

The float queries' rules on `NavPoint`, with exact tie rules, so every machine gets the same answer:

| Query | Rule |
|---|---|
| `Resolve(feet, profile)` | the float rule; the support tolerance floored to units |
| `ClearWalkSegment(from, to, profile[, node, end])` | integer grid walk; the next boundary by a `long` cross-multiplied compare; an exact tie (the segment crosses a cell corner) steps diagonally |
| `Seek(from, to, profile, lookAhead, side, out dirX, out dirZ)` | the float probes in 30° steps from a Q14 table, unit vector by integer square root; returns the step (0 straight, odd toward `side`, -1 none) and a Q14 heading |
| `SnapGoal(target, profile)` | the float goal search and ledge approach; ties go to the smallest `long` squared distance, then row-major order |
| `Rebuild(target, mask[, workers])` | as the float rebuild, goals from `SnapGoal`; `Target(profile)` returns the target last used |
| `ClearSweep(a, b, radius[, ignoredOwner])`, `ClearProfileSweep(a, b, profile[, ignoredOwner])` | raster grids only: the exact capsule sweep below, at a radius or at a class's radius |

They allocate nothing once warm. The read-only ones are safe from any number of jobs while nobody rebuilds.
Parity with the float API on a grid whose units are exact floats (128 per metre): `Resolve`, `ClearWalkSegment` and goal
snapping agree on 10,000 random queries; `ClearWalkSegment` may differ only where the float walk's 1e-5 tie test
meets a cell corner. `Seek` differs on under 1% of queries, where an integer probe point rounds across a cell boundary
(its probe lengths and headings are whole units).

## `NavigationRaster`

- `new NavigationRaster(width, length, cellUnits, originX, originZ, terrain)`: one terrain byte per cell, row-major (Z
  outer), non-zero blocked. Cells must be an even number of units, so cell centres are integral. The outside counts as
  blocked.
- Stamps: `Stamp(owner, cx0, cz0, w, h, mask)` / `Unstamp(...)` with a non-zero owner key. A cell keeps a `ushort`
  stamp count and the XOR of its stampers' keys, so `Owner(cx, cz)` (the single stamper, else 0) and unstamping are
  exact for any blocker shape. `Version` rises on every change. Clearance is brought up to date around a stamp; grids
  built from the raster are not (incremental grid refresh is a later step).
- `Clearance(cx, cz)`: the exact distance from the cell centre to the nearest blocked cell (or the outside), floored, at
  most `ClearanceCap` (16 cells). Computed separably: the nearest blocked cell per row, then rows outward.
- `DiscClear(x, z, r)`, `ClearSweep(ax, az, bx, bz, r, ignoredOwner)`: the exact capsule-box test (`CapsuleHitsBox`,
  `Int128` cross products). For r > 0 touching is not a hit; r = 0 is a segment, which hits any blocked cell it touches,
  so it never slips between two diagonal cells. Cells whose single owner is `ignoredOwner` are left out (a body leaving
  its own footprint). The sweep goes in one-cell pieces; a piece is accepted at once when the clearance under its middle
  covers the radius plus its farther end, otherwise every blocked cell near it is tested exactly against the whole
  segment, so the result does not depend on the pieces. Both paths agree bit for bit (checked).
- `SweepLimit(...)`: the clear prefix in 1024ths of the sweep (largest k whose sweep to a + (b - a)·k / 1024 is clear).
- Read-only queries are safe from any number of jobs; stamping is not.

## Raster grids (`LayeredNavigationGrid.FromRaster`)

```csharp
var classes = new int[radii.Length]; var classRadius = new int[radii.Length];
int count = ClearanceClasses.Collapse(raster.CellUnits, radii, classes, classRadius);   // radii in units, any order
var grid = LayeredNavigationGrid.FromRaster(raster, heights, classRadius[..count], perMetre, jobs);
```

- One span per cell at `heights` (units; empty = 0), eight links per span in a fixed slot order (ascending neighbour
  index; `RasterSlots`), so node and edge numbering never moves. Slots off the grid link a span to itself with no class.
- Body class p stands where the cell is open and `Clearance >= radius[p]` (ascending, at most 8 classes, 0 = any open
  cell); `ProfileRadius(p)` returns it. Links: `occ[a] & occ[b]`, a diagonal also needs both side cells.
- On square cells a centre's clearance only takes the values (cell / 2)·√(u² + v²), u and v 0 or odd, so
  `ClearanceClasses.Collapse` merges radii that erode the same cells. On 100 cm cells the 25 cm bands from 50 to 250 cm
  become 4 classes (50, 150, 212, 250); on 50 cm cells 7 (75, 106, 125, 175, 215, 225, 257).
- Transit costs are integers: link costs as the float rule (40 per cell of rise, half to even) and region distances from
  exact integer centres, so routes are the same on every machine. A raster grid routes exactly like the same spans and
  links passed to the constructor (checked on every node). Legacy grids keep their float costs.
- No gates, one storey; the routing tables of every class are built in `FromRaster` (on `jobs` when given), so routers
  never take the lock of the gate-state cache. `Save` writes a raster grid as a plain grid.
- Cost on a shared 12-thread PC (`SweepAndBuildCost`): the 256² raster with its clearance about 5 ms; `FromRaster` with
  4 classes 120-170 ms on one thread, 60-90 ms on 12; a sweep of up to 15 m at 60 cm about 0.2 µs (0.25 µs without the
  clearance skips).
