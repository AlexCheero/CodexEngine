using CodexECS;

namespace CodexEngine.Runtime.Entities;

/// <summary>A handle's plain id, for the runtime's own code (the ECS keeps its own helpers to itself).</summary>
static class EntityIds
{
    public static int GetId(this Entity entity) => (int)(uint)entity.Val;
    /// <summary>The slot an entity handle names: check it with IsEntityValid first.</summary>
    internal static int Slot(this in Entity entity) => (int)(uint)entity.Val;
    public static bool IsNull(this Entity entity) => (uint)entity.Val == 0;
}
