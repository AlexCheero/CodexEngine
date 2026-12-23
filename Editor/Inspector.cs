using System.Reflection;
using System.Text.Json.Nodes;
using CodexECS;
using CodexEngine.Runtime.Content;
using CodexEngine.Runtime.Entities;
using Microsoft.Xna.Framework;
using N = System.Numerics;

namespace CodexEngine.Editor;

/// <summary>
/// The components of one entity as controls, made from the component types alone: a field's type says which control it
/// gets, its attributes (<see cref="Runtime.Entities.RangeAttribute"/> and the others) only refine that. A component a game adds shows here with no
/// editor code.
/// </summary>
public sealed class Inspector
{
    readonly EditorProject project;
    readonly EditorUi ui;
    string wanted = "";
    /// <summary>The angles last typed for a rotation, kept while it is the one they give: worked out afresh they would jump where they are not unique.</summary>
    readonly Dictionary<string, (N.Quaternion Rotation, N.Vector3 Angles)> angles = new();

    /// <summary>The component copied last and its values, for any entity of any open prefab.</summary>
    (ComponentType Type, JsonNode Value) copied;

    /// <summary>The controls that extensions bring, or null.</summary>
    public ExtensionHost Extensions;

    readonly Action<string, bool> say;
    readonly Action<string> openMaterial, materialsChanged;

    /// <param name="openMaterial">Shows a material in its own editor.</param>
    /// <param name="materialsChanged">Told of a file written that says which materials a mesh has.</param>
    public Inspector(EditorProject project, EditorUi ui, Action<string, bool> say, Action<string> openMaterial, Action<string> materialsChanged)
    { this.project = project; this.ui = ui; this.say = say; this.openMaterial = openMaterial; this.materialsChanged = materialsChanged; }

    /// <summary>What was read of the meshes' materials may have changed.</summary>
    public void Forget() => surfacesOf.Clear();

    static int Order(string name) => name switch { nameof(Name) => 0, nameof(LocalTransform) => 1, nameof(MeshRef) => 2, _ => 3 };

    public void Draw(EntityDocument document, int id)
    {
        var node = document.NodeOf(id);
        ui.Label(document.Title(id), EditorUi.Ink);
        ui.Label(node is { Inside: true, Layer: not null } ? $"entity {node.Path[(node.Path.IndexOf('/') + 1)..]} of {node.Layer}: changes are kept in this scene" : node.Inside ? $"part of {NestedIn(document, id)}: changes are kept here only" : node.Prefab != null ? $"the prefab {node.Prefab}" : $"entity {node.Path}");
        int picked = document.Selection.Count;
        if (picked > 1) ui.Label($"{picked} selected, this is the last: only v (paste) changes all", EditorUi.Amber);
        var changed = document.ChangedHere(id);
        foreach (var type in project.Components.Types.OrderBy(t => Order(t.Name)).ThenBy(t => t.Name, StringComparer.Ordinal))
        {
            if (!type.Have(document.World, id)) continue;
            bool mine = changed.Contains(type.Name);
            if (mine && ui.RightClickNext()) { document.Revert(id, type); return; }
            var help = (type.Type.GetCustomAttribute<TooltipAttribute>()?.Text ?? type.Type.FullName) + (mine ? "  [changed here; right click: back to the prefab's]" : "");
            (char, string)[] signs = [('x', "Remove it"), ('c', "Copy its values, to paste on another entity, also of another prefab"), ('v', picked > 1 ? "Paste the values copied, on all the selected" : "Paste the values copied")];
            bool open = ui.Section(type.Name, mine ? EditorUi.Amber : null, help, signs.AsSpan(0, copied.Type == type ? 3 : 2), out char sign);
            if (sign == 'x') { document.Remove(id, type); return; }
            if (sign == 'c') copied = (type, ComponentJson.Write(type.Get(document.World, id)));
            if (sign == 'v') { Paste(document); return; }
            if (!open) continue;
            var value = type.Get(document.World, id);
            string its = document.Key + "#" + node.Path + "." + type.Name;
            bool fields = true;
            if (Extensions?.Inspect(its, id, type.Type, ref value, out fields) == true) { document.Set(id, type, value); return; }
            // (its own controls may have taken it away)
            if (!type.Have(document.World, id)) return;
            if (!fields) continue;
            if (type.IsTag) { ui.Label("a tag: no fields"); continue; }
            if (Fields(its, "", ref value)) document.Set(id, type, value);
            else if (value is MeshRef shows && Surfaces(document, id, node.Path, shows.Mesh)) return;
        }
        foreach (var name in node.Unknown.Keys) { ui.Space(4); ui.Label(name + ": no such component (kept as it is)", EditorUi.Red); }
        foreach (var name in changed.Where(c => node.Base.ContainsKey(c)))
            if (project.Components.Find(name) is { } gone && !gone.Have(document.World, id) && ui.Button($"put {name} back", help: "Removed here; the prefab has it")) { document.Revert(id, gone); return; }

        ui.Space(8);
        if (copied.Type is { } held && !held.Have(document.World, id)
            && ui.Button($"PASTE {held.Name}", help: "Adds the component copied, with its values" + (picked > 1 ? ", to all the selected" : ""))) { Paste(document); return; }
        if (!ui.Fold("add", "ADD COMPONENT")) return;
        ui.Text("component", ref wanted, "search components");
        foreach (var type in project.Components.Types)
        {
            if (type.Have(document.World, id) || !type.Name.Contains(wanted.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            if (!ui.Item(type.Name, false, help: type.Type.GetCustomAttribute<TooltipAttribute>()?.Text ?? type.Type.FullName)) continue;
            document.Set(id, type, type.Default());
            return;
        }
    }

    void Paste(EntityDocument document)
    {
        foreach (int id in document.Picked()) document.Set(id, copied.Type, ComponentJson.Read(copied.Value, copied.Type.Default()));
    }

    /// <summary>A component's fields of no document's: one of the running game (<see cref="LiveView"/>). True when one was changed; the value is changed in place.</summary>
    public bool Edit(string id, ref object value) => Fields(id, "", ref value);

    // ---------------------------------------------------------------- the materials of a mesh's surfaces
    /// <summary>A mesh's surfaces: the texture and the material each has of its own, and which materials were chosen by hand.</summary>
    sealed record MeshSurfaces(string[] Textures, string[] Materials, string[] Chosen);
    readonly Dictionary<int, MeshSurfaces> surfacesOf = new();

    MeshSurfaces SurfacesOf(Symbol mesh)
    {
        if (surfacesOf.TryGetValue(mesh.Id, out var known)) return known;
        MeshSurfaces found = null;
        string name = mesh.ToString(), path = Path.Combine(project.Content, name);
        if (name.EndsWith(".brm", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
            try
            {
                string own = Path.Combine(project.Content, MeshMaterials.FileOf(name));
                found = new(Foundry.Content.Geometry.ReadHead(path).Surfaces.Select(s => s.Texture).ToArray(), MeshMaterials.Of(project.Content, name), File.Exists(own) ? MeshMaterials.Load(own).Materials : []);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException) { say(e.Message, true); }
        return surfacesOf[mesh.Id] = found;
    }

    /// <summary>Each surface with its material and a choice of others, for this entity alone or for the mesh wherever it is. True when the document changed.</summary>
    bool Surfaces(EntityDocument document, int id, string path, Symbol mesh)
    {
        if (mesh.IsEmpty || !ui.Fold(document.Key + "#" + path + ".surfaces", "MATERIALS OF ITS SURFACES") || SurfacesOf(mesh) is not { } its) return false;
        var kind = project.Components.Find(nameof(MaterialOverride));
        var change = kind.Have(document.World, id) ? (MaterialOverride)kind.Get(document.World, id) : default;
        for (int i = 0; i < its.Textures.Length; i++)
        {
            bool canSlot = i < MaterialOverride.MostSlots;
            Symbol here = canSlot && !change.Slots[i].IsEmpty ? change.Slots[i] : change.Material;
            string meshHas = i < its.Materials.Length ? its.Materials[i] : "", now = here.IsEmpty ? meshHas : here.ToString();
            string fold = $"{document.Key}#{path}.surface{i}";
            if (!ui.Fold(fold, $"{i}: {(now.Length > 0 ? Path.GetFileName(now)[..^(now.EndsWith(MaterialFile.Extension, StringComparison.OrdinalIgnoreCase) ? MaterialFile.Extension.Length : 0)] : "its own texture")}{(here.IsEmpty ? "" : " (here)")}")) continue;
            ui.Label(its.Textures[i].Length > 0 ? "  texture " + its.Textures[i] : "  no texture");
            bool everywhere = forMesh.Contains(fold);
            ui.Columns(3);
            if (ui.Button("HERE", !everywhere, canSlot ? "What is chosen below is for this entity only (MaterialOverride)" : $"An entity can change its first {MaterialOverride.MostSlots} surfaces only", enabled: canSlot)) { forMesh.Remove(fold); everywhere = false; }
            if (ui.Button("THE MESH", everywhere, $"What is chosen below is for the mesh wherever it is, written at once into {MeshMaterials.FileOf(mesh.ToString())}")) { forMesh.Add(fold); everywhere = true; }
            if (ui.Button("EDIT IT", help: now, enabled: now.Length > 0)) { openMaterial(now); return false; }
            if (!everywhere && !canSlot) continue;

            string chosen = null, set = everywhere ? i < its.Chosen.Length ? its.Chosen[i] ?? "" : "" : change.Slots[i].ToString();
            if (ui.Item(everywhere ? "as the import has it" : "as the mesh has it", set.Length == 0)) chosen = "";
            string search = searches.GetValueOrDefault(fold, "");
            ui.Text(fold + ".search", ref search, "search materials");
            searches[fold] = search;
            int shown = 0;
            foreach (string material in project.Assets(MaterialFile.Extension))
            {
                if (!material.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                if (++shown > 40) { ui.Label("more: search for them"); break; }
                if (ui.Item(material, material == set)) chosen = material;
            }
            if (chosen == null || chosen == set) continue;
            if (everywhere) { Choose(mesh, its, i, chosen); return false; }
            change.Slots[i] = Symbol.Of(chosen);
            bool empty = change.Material.IsEmpty;
            for (int k = 0; k < MaterialOverride.MostSlots; k++) empty &= change.Slots[k].IsEmpty;
            if (empty) document.Remove(id, kind); else document.Set(id, kind, change);
            return true;
        }
        return false;
    }
    /// <summary>The surfaces whose choice goes to the mesh, not the entity.</summary>
    readonly HashSet<string> forMesh = new();

    void Choose(Symbol mesh, MeshSurfaces its, int surface, string material)
    {
        string name = MeshMaterials.FileOf(mesh.ToString()), file = Path.Combine(project.Content, name);
        var all = new string[Math.Max(its.Textures.Length, its.Chosen.Length)];
        for (int i = 0; i < all.Length; i++) all[i] = i == surface ? material : i < its.Chosen.Length ? its.Chosen[i] ?? "" : "";
        if (Array.TrueForAll(all, m => m.Length == 0)) File.Delete(file); else new MeshMaterials { Materials = all }.Save(file);
        materialsChanged(name);
        say($"{(material.Length > 0 ? material : "the import's own")} on surface {surface} of {mesh}, wherever it is: written to {name}", false);
    }

    static string NestedIn(EntityDocument document, int id)
    {
        while (document.NodeOf(id).Inside) id = document.World.ParentOf(id);
        return document.NodeOf(id).Prefab;
    }

    bool Fields(string id, string indent, ref object value)
    {
        bool changed = false;
        foreach (var f in ComponentJson.FieldsOf(value.GetType()))
        {
            var v = f.GetValue(value);
            if (!Field($"{id}.{f.Name}", indent + f.Name, f, ref v)) continue;
            f.SetValue(value, v);
            changed = true;
        }
        return changed;
    }

    /// <summary>One value; true when it was changed.</summary>
    bool Field(string id, string label, FieldInfo info, ref object value)
    {
        var type = value.GetType();
        var help = info?.GetCustomAttribute<TooltipAttribute>()?.Text;
        if (type == typeof(Entity)) { ui.Label(label + ": a link made at run time"); return false; }
        if (!ComponentJson.Kept(type)) { ui.Label($"{label}: {type.Name}, not shown"); return false; }
        if (Extensions?.Field(id, label, info, ref value, out bool drawn) == true) return drawn;
        switch (value)
        {
            case bool b:
                if (!ui.Toggle(label, b, help)) return false;
                value = !b;
                return true;
            case float f:
            {
                if (!Number(id, label, info, ref f, help)) return false;
                value = f;
                return true;
            }
            case double d:
            {
                float f = (float)d;
                if (!Number(id, label, info, ref f, help)) return false;
                value = (double)f;
                return true;
            }
            case N.Vector2 v: { if (!Row(id, label, info, 2, i => v[i], (i, x) => v[i] = x, help)) return false; value = v; return true; }
            case N.Vector3 v: { if (!Row(id, label, info, 3, i => v[i], (i, x) => v[i] = x, help)) return false; value = v; return true; }
            case N.Vector4 v: { if (!Row(id, label, info, 4, i => v[i], (i, x) => v[i] = x, help)) return false; value = v; return true; }
            case N.Quaternion q:
            {
                var a = angles.TryGetValue(id, out var known) && known.Rotation == q ? known.Angles : Angles(q);
                if (!Row(id, label + " (degrees)", null, 3, i => a[i], (i, x) => a[i] = x, help ?? "Pitch about X, yaw about Y, roll about Z", .25f)) return false;
                var r = N.Quaternion.CreateFromYawPitchRoll(a.Y * MathF.PI / 180, a.X * MathF.PI / 180, a.Z * MathF.PI / 180);
                angles[id] = (r, a);
                value = r;
                return true;
            }
            case Symbol s: return Text(id, label, info, ref value, s, help);
            case Enum e: return Choice(id, label, ref value, e, help);
            case IConvertible c:
            {
                decimal whole = c.ToDecimal(null);
                // (a number past this is an id, not something to drag; a float would not hold it either)
                if (Math.Abs(whole) > 1 << 24) { ui.Label($"{label}: {whole}"); return false; }
                float f = (float)whole, was = f;
                var (least, most) = Limits(type);
                if (info?.GetCustomAttribute<RangeAttribute>() is { } range) { least = range.Min; most = range.Max; }
                ui.Number(id, label, ref f, .05f, least, most, "0", help: help);
                f = MathF.Round(f);
                if (f == was) return false;
                value = Convert.ChangeType((long)f, type);
                return true;
            }
        }
        if (ComponentJson.InlineArray(type) is { } buffer)
        {
            if (!ui.Fold(id, $"{label} [{buffer.Length}]")) return false;
            bool any = false;
            for (int i = 0; i < buffer.Length; i++)
            {
                var v = ComponentJson.GetElement(value, i);
                if (!Field($"{id}[{i}]", $"  {i}", info, ref v)) continue;
                ComponentJson.SetElement(value, i, v);
                any = true;
            }
            return any;
        }
        if (!type.IsValueType || ComponentJson.FieldsOf(type).Length == 0) { ui.Label($"{label}: {type.Name}"); return false; }
        return ui.Fold(id, label) && Fields(id, "  ", ref value);
    }

    static (float, float) Limits(Type type) => Type.GetTypeCode(type) switch
    {
        TypeCode.Byte => (0, 255), TypeCode.SByte => (-128, 127), TypeCode.Int16 => (short.MinValue, short.MaxValue),
        TypeCode.UInt16 or TypeCode.Char => (0, ushort.MaxValue), TypeCode.UInt32 or TypeCode.UInt64 => (0, 1 << 24), _ => (-(1 << 24), 1 << 24),
    };

    bool Number(string id, string label, FieldInfo info, ref float value, string help)
    {
        var range = info?.GetCustomAttribute<RangeAttribute>();
        // (angles are shown in degrees, their range is given in them too)
        float unit = info?.IsDefined(typeof(DegreesAttribute)) == true ? 180 / MathF.PI : 1;
        float least = range?.Min ?? -1e6f, most = range?.Max ?? 1e6f;
        float shown = value * unit;
        float step = unit != 1 ? .25f : range != null ? Math.Max(.0005f, (most - least) / 400) : .005f;
        if (!ui.Number(id, label, ref shown, step, least, most, unit != 1 ? "0.0" : "0.###", help: help)) return false;
        value = shown / unit;
        return true;
    }

    bool Row(string id, string label, FieldInfo info, int cells, Func<int, float> get, Action<int, float> set, string help, float step = .002f)
    {
        var range = info?.GetCustomAttribute<RangeAttribute>();
        ui.Label(label);
        ui.Columns(cells);
        bool changed = false;
        for (int i = 0; i < cells; i++)
        {
            float v = get(i);
            if (!ui.Number($"{id}.{i}", "XYZW"[i].ToString(), ref v, step, range?.Min ?? -1e6f, range?.Max ?? 1e6f, help: help)) continue;
            set(i, v);
            changed = true;
        }
        return changed;
    }

    bool Text(string id, string label, FieldInfo info, ref object value, Symbol symbol, string help)
    {
        ui.Label(label);
        var text = symbol.ToString();
        bool changed = ui.Text(id, ref text, help ?? "empty", clears: false);
        if (changed) value = Symbol.Of(text);
        if (info?.GetCustomAttribute<AssetPathAttribute>() is not { } asset || !ui.Fold(id + ".pick", asset.Extension == "" ? "choose a folder" : "choose a file")) return changed;
        string search = searches.GetValueOrDefault(id, "");
        ui.Text(id + ".search", ref search, asset.Extension == "" ? "search folders" : "search files");
        searches[id] = search;
        int shown = 0;
        foreach (var path in project.Assets(asset.Extension))
        {
            if (!path.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            if (++shown > 60) { ui.Label("more: search for them"); break; }
            if (ui.Item(path, path == text)) { value = Symbol.Of(path); changed = true; }
        }
        return changed;
    }
    readonly Dictionary<string, string> searches = new();

    bool Choice(string id, string label, ref object value, Enum now, string help)
    {
        var type = now.GetType();
        var names = Enum.GetNames(type);
        bool flags = type.IsDefined(typeof(FlagsAttribute));
        if (!ui.Fold(id, $"{label}: {now}")) return false;
        bool changed = false;
        foreach (var name in names)
        {
            var one = (Enum)Enum.Parse(type, name);
            if (!flags)
            {
                if (ui.Item("  " + name, one.Equals(value), help: help)) { value = one; changed = true; }
                continue;
            }
            ulong bits = Bits(one), all = Bits((Enum)value);
            if (bits == 0 || !ui.Toggle(name, (all & bits) == bits, help)) continue;
            value = Enum.ToObject(type, (all & bits) == bits ? all & ~bits : all | bits);
            changed = true;
        }
        return changed;
    }

    static ulong Bits(Enum value) => Convert.GetTypeCode(value) is TypeCode.UInt64 ? Convert.ToUInt64(value) : unchecked((ulong)Convert.ToInt64(value));

    /// <summary>Pitch, yaw and roll (degrees) that make a rotation.</summary>
    internal static N.Vector3 Angles(N.Quaternion q)
    {
        float sine = 2 * (q.W * q.X - q.Y * q.Z);
        float pitch = MathF.Asin(Math.Clamp(sine, -1, 1)), yaw, roll;
        // (looking straight up or down, yaw and roll turn the same way: all of it is yaw)
        if (MathF.Abs(sine) > .9999f) { yaw = 2 * MathF.Atan2(q.Y, q.W); roll = 0; }
        else
        {
            yaw = MathF.Atan2(2 * (q.X * q.Z + q.W * q.Y), 1 - 2 * (q.X * q.X + q.Y * q.Y));
            roll = MathF.Atan2(2 * (q.X * q.Y + q.W * q.Z), 1 - 2 * (q.X * q.X + q.Z * q.Z));
        }
        return new N.Vector3(pitch, yaw, roll) * (180 / MathF.PI);
    }
}
