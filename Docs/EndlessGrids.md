# Endless grids

`CodexEngine.Numbers.LatticeState` (`Runtime/Math/LatticeState.cs`) is the random numbers of a generated world that has no seed and no coordinates. A cell
(a chunk) is known by its state only, and a neighbour's state is worked out from it:

```csharp
LatticeState here = ...;                 // any 256 bits: where the game begins
LatticeState east = here.East;           // one step; here.East.West == here, here.East.South == here.South.East
float height = here.Unit(salt: 1);       // 0 to 1, always the same for this cell; another salt for another purpose
HashStream luck = here.Stream(salt: 2);  // as many numbers as are needed: luck.Range(0, 64), luck.Between(2, 5), luck.Chance(.3f)
```

- No number of the game grows as the player travels, so nothing overflows or gets coarse. The row repeats after 2^128 cells on each axis.
- What spans several cells (hills, regions) hangs on a block of cells: `PhaseX(bits)` and `PhaseZ(bits)` say where in its block of 2^bits a cell is,
  `Corner(bits)` is the block's first cell, the same for all cells in it. Blend the numbers of four corners for a smooth height.
- What crosses an edge (a road, a river) is drawn from the cell west or north of the edge, so both sides get the same.
- `Step(x, z)` leaps any distance at once: a goal far away is a state to compare with, not a place.
- It is a struct without references: a key of a dictionary of what was changed, a field of a save, a component.

Keep positions small beside it: count them from a chunk near the player and, when the player has left it, move everything by whole chunks.
