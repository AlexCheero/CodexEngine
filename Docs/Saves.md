# Saves

`Runtime/Saves` (`CodexEngine.Saves`) writes marked components and services of a world to one checked file, and reads it back. The
game says what is saved, in what order, and what is done with it; the engine has the format, the checks and the slot's files.
It is for a game's save, at rare moments: it allocates freely. A session's snapshots are CodexNetworking's.

## Use

```csharp
[Saved] public struct Purse : IComponent { public int Coins; public Entity Owner; }   // unmanaged; Owner is written as null

public sealed class Diary : ISaved                                                    // a service with state
{
    public string SaveKey => "diary";
    public void Save(EcsWorld world, BinaryWriter w) => w.Write(pages);
    public void Load(EcsWorld world, BinaryReader r, int tick) => pages = r.ReadInt32();
}

// once; the check says whether a value read points at content this world has (null: all do)
var codecs = new SaveCodecs((world, value) => value is not Purse { Coins: < 0 }, typeof(Purse).Assembly);

// write
var body = new SaveWriter(codecs);
body.Out.Write(players.Count);
foreach (int id in players) body.Record(world, id, codecs.All, number: world.Get<Number>(id).Value);
SaveSlot.Write(path, SaveFile.Write(world, codecs, magic, version, w => { w.Write(seed); w.Write(tick); }, body, services));

// read: the whole file is checked first, and only then is anything put into the world
var records = new List<SaveRecord>();
if (!SaveFile.Parse(File.ReadAllBytes(path), codecs, magic, version, r => { seed = r.ReadUInt32(); tick = r.ReadInt32(); },
        (_, r) => { for (int i = 0, n = r.Count(); i < n; i++) records.Add(r.Record()); }, out var file, out string why)) return why;
foreach (var record in records) file.Apply(world, record, EntityOf(record.Number));
file.LoadServices(world, services, tick);
```

- `SaveWriter.Record<T>(..., in last)` writes a component the entity does not have as saved (a state changed for the file);
  `BeginRecord` and `Component` make a record of values alone. `Mark` and `PartHashes` tell which part of two saves differs.
- `SaveFile.Find<T>` reads one component of a record; `SaveCodec.Has/Copy/Remove` serve a game that carries saved components
  from one entity to another. `Copy` allocates nothing.
- A game that sorts its components further derives its attribute from `SavedAttribute` and reads it back with `SaveCodec.Mark`.
- An `Entity` in a component means nothing in another world and is written as null: write the stable id of what it named.
- `ContentHash` in the header tells a save made with other content (its indices point elsewhere).
- `SaveSlot.Write` is whole or not at all, and keeps the save before as `.bak`; `SetAside` renames one that cannot be read to `.bad`,
  so the next write does not replace the only copy. It fits a JSON profile as well (`backup: false`).

## The file

Little-endian. Strings as `BinaryWriter` writes them. Hashes are FNV-1a 64 (`Hashing.Bytes`): against damage, not tampering.

| Part | Fields |
|---|---|
| head | u32 magic, i32 version, then what the game's header writes |
| table | i32 count; each component: string full type name, i32 size |
| body | i32 length, u64 hash, the bytes: the game's order of numbers and records |
| record | u32 number, i32 count; each component: i16 place in the table, its bytes |
| services | i32 count; each: string key, i32 length, u64 hash, the bytes |
| end | u64 hash of everything before it |

A component whose type has gone or changed size is skipped on reading (`SaveFile.Skipped`) and the live one stays, so adding or
removing one needs no new version. Renaming or moving a type to another namespace loses it: the name is the key. A
meaning changed at the same size needs a new version. A file of another version is refused; there is no migration.

Limits: components are unmanaged structs without buffers outside themselves; `Entity` handles nested inside another struct or an
inline buffer are not cleared; the file is held in memory whole and is not compressed.
