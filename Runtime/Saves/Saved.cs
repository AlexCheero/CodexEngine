using CodexECS;

namespace CodexEngine.Saves;

/// <summary>
/// A component a save keeps: written by its type's full name and size as its raw bytes (<see cref="SaveCodecs"/>), so it is
/// unmanaged and holds no resource handle; an <see cref="Entity"/> field directly in it is written as null, as handles mean
/// nothing in another world. A game that sorts its components further derives its own attribute from this one
/// (<see cref="SaveCodec.Mark"/> gives it back).
/// </summary>
[AttributeUsage(AttributeTargets.Struct)]
public class SavedAttribute : Attribute { }

/// <summary>A service whose state a save keeps: written under its <see cref="SaveKey"/>, read back after the components.</summary>
public interface ISaved
{
    string SaveKey { get; }
    void Save(EcsWorld world, BinaryWriter w);
    /// <param name="tick">The tick the save was made at.</param>
    void Load(EcsWorld world, BinaryReader r, int tick);
}
