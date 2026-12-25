# Templates and generated code

What C++ templates would buy the engine, what C# gives already, what is generated and why, and what is left. Measured
2026-12 on a shared 4-core Linux container (.NET 10.0.16, x64 with AVX2): read the ratios, not the nanoseconds, and measure again
on the machine that matters before building on a small difference.

Contents: 1 the short answer, 2 what C# does by itself, 3 what was changed, 4 the numbers, 5 `filter.ForEach`, 6 the generators,
7 tried and not worth it, 8 what is left, 9 rules for new code.

## 1. The short answer

- A C++ template is compiled anew for each set of arguments. **C# does the same for a generic whose arguments are structs.** The
  ECS had that already; what cost time was code that left the generic for a delegate, a dictionary or a type check.
- So the gains came from keeping the facts of a component type where the JIT can fold them, and not from emitting more source.
- Source generation pays in three places: loops over 1 to 6 component types (C# has no variadic generics), network serializers,
  and tables. All three exist (section 6).
- Loops written with `Rows` or `Chunks` were near the limit of scalar code. `filter.ForEach` with a struct job reaches it. Beyond
  that only SIMD helps, about 2.4 times on arithmetic over full pages, and the JIT never does it by itself.

## 2. What C# does by itself

| C++ | C# | Holds while |
| --- | --- | --- |
| `template<class T>` per type | a generic method or class with a struct `T` is compiled per `T` | `T` is a struct. All reference types share one body with a lookup |
| a functor inlined in a loop | `where TJob : struct, IJob`, called on the struct | the call is through the type parameter, not through an interface variable |
| `constexpr` traits | `static readonly` fields of `ComponentMeta<T>`: constants in optimized code, branches on them vanish | tiered compilation is on (`DOTNET_TieredCompilation=0` turns the folding off) and the class is initialized before the method is optimized |
| `if constexpr` | `typeof(T) == typeof(float)`, `RuntimeHelpers.IsReferenceOrContainsReferences<T>()` | |
| variadic templates | nothing: write or generate each arity | |
| auto-vectorized loops | nothing: `Vector128/256`, or a kernel such as `ChunkMath` | |
| compiled before it runs | the JIT, at first use; Native AOT otherwise | |

## 3. What was changed

In `CodexECS` (the network's bit streams, which now move whole words, are in section 4); no public name went away except the setters of `ComponentMeta<T>` (nothing outside may write them).

1. `ComponentMeta<T>`: get-only, with `HasInit`, `HasCleanup`, `HasCopy` as constants. A component without a static `Cleanup` pays
   nothing for the possibility.
2. `Bits`, `BitMask`: hardware bit instructions always. They sat behind a symbol no project defined, so loops walked bit by bit.
3. `world.Get<T>` and its like reach the pool without a checked cast. Debug builds still check.
4. `CreateWithComponents` leaves out the reactive steps when nobody listens.
5. A removal recorded in a command buffer goes to its type by id, not through three dictionaries.
6. A component type registers itself without `MakeGenericType`, so the ECS core runs under Native AOT.
7. New: `filter.ForEach` and `batch.ForEach` (section 5).

## 4. The numbers

60,000 entities, the least of three runs, nanoseconds for one entity or one call.

| | Before | After |
| --- | --- | --- |
| `world.Get<T>(id)`, random ids | 1.76 | 1.40 |
| `world.Have<Tag>(id)` | 5.61 | 5.26 |
| `Add(value)` + `Remove` | 15.2 | 12.7 |
| `Add<T>()` + `Remove` | 16.5 | 12.9 |
| the same with a static `Cleanup` | 14.9 | 13.9 |
| create with 4 components + delete | 145 | 132 |

`position += velocity * dt` over two components:

| Loop | ns |
| --- | --- |
| `foreach` id and `world.Get` | 3.94 (was 4.52) |
| `foreach` id and cached pools | 3.13 |
| `filter.Rows<A, B>()` | 1.64 |
| `filter.ForEach(pool, reader, ref job)` | 1.11 |
| `filter.Chunks()` and spans | 1.10 |
| two plain arrays, no ECS | 1.03 |
| `filter.Chunks()` and `Vector<float>` | 0.46 |

The network's bit streams, with the bits on the wire unchanged (`BenchNetSerializers`), nanoseconds for each call:

| | Before | After |
| --- | --- | --- |
| `BlitSerializer.WriteDelta`, a 48-byte component with 3 words changed | 159 | 49 |
| `BlitSerializer.ReadDelta` of it | 97 | 57 |
| `WriteBits(32)`, `ReadBits(32)` | 3.1, 3.1 | 1.4, 1.4 |
| `WriteRange(0..1023)` | 5.8 | 1.9 |

The framework's matrices (`BenchMatrix`) now use vector registers through `System.Numerics`: `a * b` 19.5 before, 7.0 after;
`Matrix.Multiply(ref, ref, out)` 13.6 before, 7.0 after. They belong to the picture; the simulation does not use them, so a changed last bit is harmless.

Flow fields (`FlowIntegrator.Integrate`, `BenchFlowIntegrator`): 710 microseconds before, 500 after for 96 x 96 cells; with penalties 840 and 690. "Is there
a penalty" is a struct type parameter now, and the steps to the neighbours are fixed offsets in place of tables. The distances are the same to the last unit
(`FlowIntegratorTests`). What is left is mostly the queue.

Paths, crowds, snapshots and effects (`OptimizationBench`, `BenchGeneratedDelta`; its effects part needs `--gpu`). Each bench prints a digest of what came
out, the same before and after: routes, directions and packets did not change.

| | Before | After | How |
| --- | --- | --- | --- |
| `GridPathfinder.FindPath`, a cell; open, a fifth blocked, a third blocked | 234, 212, 206 ns | 175, 146, 140 ns | a cell's facts side by side in one struct, fixed offsets, a heap with four children a node |
| `ChunkedFlowGrid.Sample` | 71 ns | 36 ns | the chunk looked up once, directions from a table |
| `DynamicFlowField.Sample` | 76 ns | 23 ns | the same |
| `FlowIntegrator.Directions`, a cell | 22 ns | 7 to 10 ns | fixed offsets for inner cells |
| a flee field over 64 chunks | 18 to 20 ms | 14 to 15 ms | rows copied, not cells |
| `WriteSnapshot`, 1500 ghosts, 1200 bytes, a client | 56 us | 35 us | only the ghosts that may fit are sorted |
| `WriteSnapshot`, all that changed, a client | 308 us | 254 us | no entry copied from the registry, components found at once |
| a generated `ReadDelta` | 29 to 57 ns | 12 to 35 ns | the change bits read as one number |
| a generated `WriteDelta` | 35 to 64 ns | 25 to 76 ns | the same; within the noise |
| `Effect.Apply`, one matrix changed | 119 ns | 85 ns | parameters side by side copied in one go |
Run them with `dotnet run --project Tests/CodexEngine.Tests -c Release -- BenchLoops` on a quiet machine. A real tick spends most of
its time in what a system computes, so expect less than these ratios from a whole game: profile first (`pipeline.Profile`).

**Start-up.** The first use of 199 component types took 90 to 160 ms to register them and 190 to 250 ms for their first add,
read and removal. It is JIT time: ReadyToRun did not lower it, Native AOT did, to 2 ms and 0.5 ms.

## 5. `filter.ForEach`

```csharp
struct Move : IForEachRead1<Position, Velocity>          // the last 1 type is read only
{
    public float Dt;
    public void Run(int id, ref Position position, in Velocity velocity) => position.Value += velocity.Value * Dt;
}

var move = new Move { Dt = dt };
movers.ForEach(positions, velocities, ref move);         // a ComponentsPool<Position> and a ComponentsReader<Velocity>
```

- 1 to 4 component types. `IForEach<...>` gives all by `ref`; in `IForEachReadN<...>` the last N come from a `ComponentsReader` by `in`.
- `batch.ForEach` does the same in an `EcsBatchSystem`. **A job of its own for each batch**: sums are merged in `End`.
- What the job sums up is in it afterwards. It holds no reference types unless you accept their cost.
- The world is locked during the loop, as in `foreach`. Do not add or remove a component the filter tests.
- Use `Rows` when the body is long or needs locals of the system: the difference is half a nanosecond for each entity.

## 6. The generators

| Generator | Makes | Run it |
| --- | --- | --- |
| `Tools/EcsCodeGen` | `CodexECS/Structures/FilterRows.cs`, `FilterForEach.cs` from the `.template` files beside it | `dotnet run --project Tools/EcsCodeGen`; `-- --check` says whether they are current. `EcsLoopTests` checks it too |
| `Tools/NetSerializerGen` (`codex-netgen`), over `NetSerializerGenerator` in `CodexNetworking/Serialization/Generation` | one C# file with an `INetSerializer<T>` for each `[Replicated]` struct of a built game, by reflection | `dotnet run --project Tools/NetSerializerGen -c Release -- Game.dll Net.g.cs`; `--check` returns 1 when the file is not current; `--help` has the rest. When a changed component stops the game from building, `--empty` writes a file it builds with |
| shader graphs (`Runtime/ShaderGraphs`) | Slang from `*.shadergraph.json` | with the game's build (`Docs/ShaderGraph.md`) |
| `Tools/Unicode` | `Runtime/Typography/UnicodeTables.cs` | by hand, for a new Unicode version |

Generated files are committed. Change the template, never the output. A Roslyn source generator was not chosen for them: they
change once a year, and a generator would run in every build and hide the code from search and the debugger.

## 7. Tried and not worth it

- **ReadyToRun** for `CodexECS`: no gain at start, as generics over a game's types are compiled in the game's process anyway.
- **More arities, or pages passed as pointers**: `Chunks` and `ForEach` are within a tenth of plain arrays.
- **Generated accessors for each component type**: the generic compiles to the same code.
- **Interfaces to delegates or function pointers in pools**: the static facts make most of those calls vanish instead.
- **The flag `atlas.Raster`** (`Runtime/Navigation/LayeredFlowField.cs`) as a type parameter: it is asked once a query or when a field is made, not
  in the loop over cells. Read out of the code, not measured.

## 8. What is left

By what it would bring. None is started.

1. **SIMD kernels.** The one large factor for arithmetic over many entities. Add kernels to `ChunkMath` where a profile shows a hot
   page loop. The simulation needs the scalar code's bits: `Docs/EcsFirstPlaybook.md`, 8, rule 9.
2. **A generated replication table for each game.** Replication reaches every component of every ghost for every client through a delegate, an
   interface and a type test (`ReplicationRegistry`, called by `SnapshotWriter` and `SnapshotReader`). Generated code could name the types
   directly. Nobody has profiled a full server: do that first. Smaller steps of the same kind, without a generator, are struct type parameters in place
   of `IRelevance`, `IPriorityWeight`, `IOffsetMath` and `IInterpolator`.
3. **Native AOT for a whole game.** The ECS core works when the game's assembly is a `TrimmerRootAssembly`; without that, trimming
   drops the fields of components and types become tags. `ComponentCatalog`, `ComponentField`, `SaveCodecs`, `SimulationRegistry` and
   `PipelineAsset` still find types by reflection, and `FieldLayout` emits code; each needs a generated table of the game's types.
   One generator that lists a game's components and systems would serve all of them, and shorten the start under the JIT as well.
4. **Typed effect parameters from the `.slang` files.** `effect.Parameters["Name"]` is a string: a misspelled one fails at run time. This is
   for safety: a lookup costs 16 ns, and `Effect.Apply` already copies parameters that lie side by side in one go.

## 9. Rules for new code

- Facts about a type go in a `static readonly` field of a generic class, not in a dictionary by `Type`.
- A callback in a hot loop is a struct with an interface constraint, not a delegate.
- Keep `T` a struct on hot paths. A reference type brings back shared code and lookups.
- Measure with the optimized code warm (several dozen calls and a pause) on a quiet machine, before and after, and check that the
  build under test holds the change: MSBuild may take an older `CodexECS.dll` lying below a project's folder.
- Generate source only for what the language cannot say once. Commit the output, and let a test compare it with its template.
