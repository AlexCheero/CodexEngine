using System.Text.Json.Nodes;
using CodexECS;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Scenes;
using N = System.Numerics;

namespace CodexEngine.Editor;

// New entities set down in a scene, and what is done to the images of those that are changed (Symmetry).
public sealed partial class SceneDocument
{
    /// <summary>With it on, what is placed, moved, turned, sized, copied or deleted is at its images too.</summary>
    public Symmetry Symmetry = new(SymmetryKind.Off);

    /// <summary>Images, as they stood when something was grabbed: which of the grabbed they go with, and the number of each.</summary>
    readonly List<(int Id, WorldTransform At, int With, int Image, int Of)> following = new();
    /// <summary>What <see cref="following"/> follows.</summary>
    List<(int Id, WorldTransform At)> followed;

    /// <summary>How far off its place an image may stand and still be one (metres): moved by itself it no longer follows.</summary>
    const float Off = .05f;

    /// <summary>The entity a group of images is named by, and the number of one of them: 0 the first.</summary>
    (int Key, int Image) ImageOf(int id) =>
        World.Have<SymmetryOf>(id) && World.Get<SymmetryOf>(id) is { StableId: > 0 } of ? (of.StableId, of.Index) : (int.Parse(NodeOf(id).Path), 0);

    /// <summary>
    /// The images of some entities under the present symmetry that stand where they should, and are not among them, each with
    /// the one it belongs to. Loads the cells they would be in.
    /// </summary>
    List<(int Id, WorldTransform At, int With, int Image, int Of)> Images(List<int> ids)
    {
        var found = new List<(int, WorldTransform, int, int, int)>();
        if (Symmetry.Kind == SymmetryKind.Off) return found;
        ids = ids.Where(CanLeave).ToList();
        foreach (int id in ids)
        {
            var (_, of) = ImageOf(id);
            if (of >= Symmetry.Count) continue;
            var first = Symmetry.Back(of, in World.Get<WorldTransform>(id));
            for (int k = 0; k < Symmetry.Count; k++) if (k != of) LoadAt(Symmetry.Image(k, in first).Position);
        }
        var groups = new Dictionary<int, List<(int Id, int Image)>>();
        void Join(int key, int id, int image) { if (!groups.TryGetValue(key, out var list)) groups[key] = list = new(); list.Add((id, image)); }
        foreach (int id in All()) if (World.Have<SymmetryOf>(id) && CanLeave(id) && ImageOf(id) is var (key, image)) Join(key, id, image);
        foreach (int key in groups.Keys) if (source.Find(key) is not 0 and var first && !World.Have<SymmetryOf>(first)) Join(key, first, 0);

        var taken = ids.ToHashSet();
        foreach (int id in ids)
        {
            var (key, of) = ImageOf(id);
            if (of >= Symmetry.Count || !groups.TryGetValue(key, out var group)) continue;
            var first = Symmetry.Back(of, in World.Get<WorldTransform>(id));
            foreach (var (other, k) in group)
            {
                if (k >= Symmetry.Count || taken.Contains(other)) continue;
                var at = World.Get<WorldTransform>(other);
                var should = Symmetry.Image(k, in first).Position;
                if (MathF.Abs(at.Position.X - should.X) > Off || MathF.Abs(at.Position.Z - should.Z) > Off) continue;
                taken.Add(other);
                found.Add((other, at, id, k, of));
            }
        }
        return found;
    }

    public override List<(int Id, WorldTransform At)> Grab()
    {
        var grabbed = base.Grab();
        Follow(grabbed);
        return grabbed;
    }

    void Follow(List<(int Id, WorldTransform At)> grabbed)
    {
        following.Clear();
        followed = grabbed;
        // (one in a locked layer stays where it is)
        foreach (var image in Images(grabbed.ConvertAll(g => g.Id))) if (Locked(image.Id) == null) following.Add(image);
    }

    public override void Carry(List<(int Id, WorldTransform At)> grabbed, N.Vector3 pivot, N.Vector3 to, N.Quaternion turn, float size)
    {
        base.Carry(grabbed, pivot, to, turn, size);
        if (ReferenceEquals(grabbed, followed)) BringImages();
    }

    /// <summary>Puts the images where what they follow is now. Heights are kept as they differed: the ground need not be the same there.</summary>
    void BringImages()
    {
        if (following.Count == 0) return;
        var was = followed.ToDictionary(f => f.Id, f => f.At);
        foreach (var (id, at, with, image, of) in following)
        {
            var now = World.Get<WorldTransform>(with);
            var before = was[with];
            var first = Symmetry.Back(of, in now);
            var next = Symmetry.Image(image, in first);
            next.Position.Y = at.Position.Y + now.Position.Y - before.Position.Y;
            if (now.Rotation == before.Rotation) next.Rotation = at.Rotation;
            next.Scale = before.Scale == 0 ? now.Scale : at.Scale * now.Scale / before.Scale;
            Place(id, in next);
        }
    }

    public override void Set(int id, ComponentType type, object value)
    {
        if (value is SceneLayer into && source.IsGenerated(SceneSource.LayerName(into.Name.ToString())) && !source.IsOverridable(id)) Into(SceneSource.LayerName(into.Name.ToString()));
        if (type.Type != typeof(LocalTransform) || Symmetry.Kind == SymmetryKind.Off) { base.Set(id, type, value); return; }
        Follow([(id, World.Get<WorldTransform>(id))]);
        base.Set(id, type, value);
        BringImages();
    }

    protected override List<int> Along(List<int> tops)
    {
        var images = Images(tops).ConvertAll(i => i.Id);
        // (one that hangs under another that goes is gone with it)
        return images.Where(id => !tops.Exists(t => World.IsWithin(id, t)) && !images.Exists(o => o != id && World.IsWithin(id, o))).ToList();
    }

    /// <summary>A branch without what says whose images its entities are.</summary>
    static void Single(List<PrefabNode> branch) { foreach (var node in branch) node.Components.Remove(nameof(SymmetryOf)); }
    static void Mark(PrefabNode node, int key, int image) =>
        node.Components[nameof(SymmetryOf)] = new JsonObject { [nameof(SymmetryOf.StableId)] = key, [nameof(SymmetryOf.Index)] = image };

    public override bool Duplicate()
    {
        var tops = Tops();
        if (!tops.TrueForAll(CanLeave)) return false;
        tops.ForEach(Free);
        var images = Images(tops);
        images.RemoveAll(i => Locked(i.Id) != null);
        var branches = new List<(int, List<PrefabNode>)>();
        var mine = new List<int>();
        int next = source.NextId;
        foreach (int top in tops)
        {
            // (the group is named by its first copy: the one without a mark, when it is there)
            int key = next;
            var with = images.FindAll(i => i.With == top).ConvertAll(i => (i.Id, i.Image));
            bool group = with.Count > 0;
            with.Add((top, ImageOf(top).Image));
            foreach (var (one, number) in with.OrderBy(w => w.Image))
            {
                if (one == top) mine.Add(branches.Count);
                Copy(one, number);
            }
            void Copy(int id, int image)
            {
                var branch = source.BranchOf(id);
                Single(branch);
                if (group && image > 0) Mark(branch[0], key, image);
                branches.Add((World.ParentOf(id), branch));
                next += branch.Count;
            }
        }
        var made = Make(branches);
        Revision++;
        Select(mine.ConvertAll(i => made[i]));
        return true;
    }

    /// <summary>
    /// Moves the selected entities, with all below them, to another open scene, where they stand as they stood here; they are selected there.
    /// They get ids of that scene, and it is a step to undo in each of the two. Refused as a whole when one of them has to stay.
    /// </summary>
    public int MoveTo(SceneDocument other)
    {
        if (other == this) return 0;
        var tops = Tops();
        if (!tops.TrueForAll(id => CanLeave(id) && NodeOf(id).Layer == null)) throw new InvalidOperationException("nothing moved: the root, a layer and parts of a nested prefab stay");
        tops.ForEach(Free);
        foreach (int id in tops)
            if (World.Have<SceneLayer>(id)) other.Into(SceneSource.LayerName(World.Get<SceneLayer>(id).Name.ToString()));
        Settle(); other.Settle();
        var stood = tops.ConvertAll(id => World.Get<WorldTransform>(id));
        var branches = Branches(tops);
        // (whose image it was is a matter of this scene's ids)
        foreach (var branch in branches) foreach (var node in branch) node.Components.Remove(nameof(SymmetryOf));
        var made = other.Make(branches.ConvertAll(b => (other.Root, b)));
        for (int i = 0; i < made.Count; i++) other.Place(other.Find(made[i]), stood[i]);
        other.Revision++;
        other.Select(made);
        other.Settle();
        Take(tops);
        Revision++;
        Select([]);
        Settle();
        return made.Count;
    }

    /// <summary>
    /// Sets a new entity down, or a prefab, at a place in the scene and at its images, all one change. The first is selected.
    /// Returns them.
    /// </summary>
    /// <param name="layer">The layer they go to, or null.</param>
    /// <param name="snap">They stand on the ground (<see cref="GroundSnap"/>), and the images are put on it where they are.</param>
    public List<int> PlaceNew(string prefab, in WorldTransform at, int parent, string layer = null, bool snap = false)
    {
        Free(parent);
        if (Closed(parent) is { } why) throw new InvalidOperationException(why);
        if (layer != null) Into(layer);
        int key = source.NextId;
        var branches = new List<(int, List<PrefabNode>)>();
        var stands = new List<N.Vector3>();
        var ground = snap ? Terrain?.Terrain : null;
        // (how far above the ground it was set down: on the roof of a house, say)
        float height = 0;
        // (ground that was not loaded was only seen from afar: it is set down on the ground itself)
        bool near = ground?.Covers(at.Position.X, at.Position.Z) == true;
        for (int k = 0; k < Symmetry.Count && ground != null; k++) { var its = Symmetry.Image(k, in at); Terrain.NeedAt(its.Position.X, its.Position.Z); }
        float above = near && ground.TryHeight(at.Position.X, at.Position.Z, out height) ? at.Position.Y - height : 0;
        for (int k = 0; k < Symmetry.Count; k++)
        {
            var place = Symmetry.Image(k, in at);
            // (in the middle of the symmetry several are one)
            if (stands.Exists(s => N.Vector3.Distance(s, place.Position) < Off)) continue;
            stands.Add(place.Position);
            if ((k > 0 || !near) && ground != null && ground.TryHeight(place.Position.X, place.Position.Z, out height)) place.Position.Y = height + above;
            var node = NewNode(1, prefab == null ? "New" : prefab[(prefab.LastIndexOf('/') + 1)..]);
            node.Prefab = prefab;
            node.Components[nameof(LocalTransform)] = ComponentJson.Write(Transforms.Relative(World, parent, in place)).AsObject();
            if (snap) node.Components[nameof(GroundSnap)] = ComponentJson.Write(new GroundSnap { Offset = MathF.Abs(above) < .01f ? 0 : above }).AsObject();
            if (layer != null && parent == Root) node.Components[nameof(SceneLayer)] = new JsonObject { [nameof(SceneLayer.Name)] = layer };
            if (k > 0) Mark(node, key, k);
            branches.Add((parent, [node]));
        }
        var made = Make(branches);
        Revision++;
        Select(made[0]);
        return made.ConvertAll(Find);
    }
}
