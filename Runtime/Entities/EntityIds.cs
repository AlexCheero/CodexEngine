using CodexECS;

namespace CodexEngine.Runtime.Entities;

/// <summary>A handle's plain id, for the runtime's own code (the ECS keeps its own helpers to itself).</summary>
static class EntityIds
{
    public static int GetId(this Entity entity) => (int)(uint)entity.Val;
    public static bool IsNull(this Entity entity) => (uint)entity.Val == 0;
}
