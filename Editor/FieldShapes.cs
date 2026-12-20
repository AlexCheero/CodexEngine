using System.Reflection;
using CodexECS;
using CodexEngine.Runtime.Entities;
using Microsoft.Xna.Framework;
using N = System.Numerics;

namespace CodexEngine.Editor;

/// <summary>
/// The shapes that components' fields are, found by their attributes alone: a length as a sphere
/// (<see cref="SphereAttribute"/>), half extents as a box (<see cref="BoxAttribute"/>), children as the points of a line
/// (<see cref="PathAttribute"/>). Those of the selected entity have grips to drag.
/// </summary>
public sealed class FieldShapes
{
    /// <summary>A field, and which of its numbers a grip changes.</summary>
    readonly record struct Grip(ComponentType Type, FieldInfo Field, int Axis, N.Vector3 Way);

    readonly List<(ComponentType Type, FieldInfo Field)> spheres = new(), boxes = new();
    readonly List<ComponentType> paths = new();
    Grip? held;
    int heldOf;

    public FieldShapes(ComponentCatalog components)
    {
        foreach (var type in components.Types)
        {
            if (type.Type.IsDefined(typeof(PathAttribute))) paths.Add(type);
            foreach (var f in ComponentJson.FieldsOf(type.Type))
                if (f.FieldType == typeof(float) && f.IsDefined(typeof(SphereAttribute))) spheres.Add((type, f));
                else if (f.FieldType == typeof(N.Vector3) && f.IsDefined(typeof(BoxAttribute))) boxes.Add((type, f));
        }
    }

    public bool Dragging => held != null;
    /// <summary>The mouse is on a grip.</summary>
    public bool Over { get; private set; }
    public void Cancel() { held = null; Over = false; }

    /// <summary>The entity's children are the points of a line.</summary>
    public bool IsPath(EcsWorld world, int id) => paths.Exists(p => p.Have(world, id));

    static N.Vector3 Axis(int i) => i switch { 0 => N.Vector3.UnitX, 1 => N.Vector3.UnitY, _ => N.Vector3.UnitZ };

    static N.Vector3 PlaceOf(EcsWorld world, int id) => world.Get<WorldTransform>(id).Position;

    /// <summary>Draws an entity's shapes.</summary>
    /// <param name="grips">It is the one whose shapes can be dragged.</param>
    public void Lines(EditorView view, EcsWorld world, int id, Color ink, bool onTop, bool grips)
    {
        ref readonly var at = ref world.Get<WorldTransform>(id);
        foreach (var (type, field) in spheres)
            if (type.Have(world, id) && field.GetValue(type.Get(world, id)) is float r && r > 0) view.Ball(at.Position, r * at.Scale, ink * .8f, onTop);
        Span<N.Vector3> corners = stackalloc N.Vector3[8];
        foreach (var (type, field) in boxes)
        {
            if (!type.Have(world, id)) continue;
            var half = (N.Vector3)field.GetValue(type.Get(world, id)) * at.Scale;
            for (int c = 0; c < 8; c++) corners[c] = at.Position + N.Vector3.Transform(new((c & 1) != 0 ? half.X : -half.X, (c & 2) != 0 ? half.Y : -half.Y, (c & 4) != 0 ? half.Z : -half.Z), at.Rotation);
            for (int c = 0; c < 8; c++) for (int bit = 1; bit < 8; bit <<= 1) if ((c & bit) == 0) view.Line(corners[c], corners[c | bit], ink * .8f, onTop);
        }
        if (IsPath(world, id))
        {
            N.Vector3? last = null;
            foreach (int point in world.ChildrenOf(id))
            {
                var place = PlaceOf(world, point);
                if (last is { } from)
                {
                    view.Line(from, place, ink, onTop);
                    // (which way it goes)
                    var way = place - from; float length = way.Length();
                    if (length > 1e-3f)
                    {
                        way /= length;
                        var middle = (from + place) / 2; float size = Math.Min(length * .2f, view.PixelAt(middle) * 9);
                        var side = N.Vector3.Cross(way, MathF.Abs(way.Y) < .9f ? N.Vector3.UnitY : N.Vector3.UnitX) * size;
                        view.Line(middle, middle - way * size * 1.6f + side, ink, onTop); view.Line(middle, middle - way * size * 1.6f - side, ink, onTop);
                    }
                }
                last = place;
            }
        }
        if (!grips) return;
        foreach (var grip in GripsOf(world, id)) view.Dot(Where(world, id, grip), held == grip ? 12 : 9, held == grip ? Color.White : new Color(250, 160, 90));
    }

    IEnumerable<Grip> GripsOf(EcsWorld world, int id)
    {
        foreach (var (type, field) in spheres)
            if (type.Have(world, id)) for (int i = 0; i < 3; i++) { yield return new(type, field, -1, Axis(i)); yield return new(type, field, -1, -Axis(i)); }
        foreach (var (type, field) in boxes)
            if (type.Have(world, id)) for (int i = 0; i < 3; i++) { yield return new(type, field, i, Axis(i)); yield return new(type, field, i, -Axis(i)); }
    }

    static float Value(EcsWorld world, int id, Grip grip) => grip.Field.GetValue(grip.Type.Get(world, id)) switch { float r => r, N.Vector3 v => v[grip.Axis], _ => 0 };

    /// <summary>Which way a grip is pulled, in the world: a sphere is not turned with its entity.</summary>
    static N.Vector3 Way(EcsWorld world, int id, Grip grip) => grip.Axis < 0 ? grip.Way : N.Vector3.Transform(grip.Way, world.Get<WorldTransform>(id).Rotation);
    static N.Vector3 Where(EcsWorld world, int id, Grip grip) => PlaceOf(world, id) + Way(world, id, grip) * (Value(world, id, grip) * world.Get<WorldTransform>(id).Scale);

    /// <summary>The mouse on the selected entity's grips. True: it is theirs, and nothing else's.</summary>
    public bool Edit(EditorView view, EntityDocument document, int id, int mx, int my, bool click, bool down, bool steps)
    {
        var world = document.World;
        if (held is { } grip && (!down || heldOf != id || !grip.Type.Have(world, id))) held = null;
        Over = false;
        if (held == null)
        {
            float nearest = 9;
            Grip? under = null;
            foreach (var one in GripsOf(world, id))
                if (view.Project(Where(world, id, one), out var at) && Vector2.Distance(at, new Vector2(mx, my)) is var d && d < nearest) { nearest = d; under = one; }
            Over = under != null;
            if (!click || under == null) return Over;
            held = under; heldOf = id;
        }
        grip = held.Value;
        float scale = world.Get<WorldTransform>(id).Scale;
        if (scale == 0) return true;
        var (from, ray) = view.Ray(mx, my);
        if (Along(PlaceOf(world, id), Way(world, id, grip), from, ray) is not { } far) return true;
        float value = Math.Max(0, far / scale);
        if (steps) value = MathF.Round(value * 10) / 10;
        if (MathF.Abs(value - Value(world, id, grip)) < 1e-4f) return true;
        var component = grip.Type.Get(world, id);
        if (grip.Axis < 0) grip.Field.SetValue(component, value);
        else { var v = (N.Vector3)grip.Field.GetValue(component); v[grip.Axis] = value; grip.Field.SetValue(component, v); }
        try { document.Set(id, grip.Type, component); }
        catch (InvalidOperationException) { held = null; throw; }
        return true;
    }

    /// <summary>How far along a line the point nearest to a ray is; null when they run the same way.</summary>
    public static float? Along(N.Vector3 origin, N.Vector3 way, N.Vector3 from, N.Vector3 ray)
    {
        float b = N.Vector3.Dot(way, ray), c = N.Vector3.Dot(way, way), d = N.Vector3.Dot(ray, ray), under = c * d - b * b;
        if (under < 1e-5f * c * d) return null;
        var between = origin - from;
        return (b * N.Vector3.Dot(ray, between) - d * N.Vector3.Dot(way, between)) / under;
    }
}
