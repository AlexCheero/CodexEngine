using CodexEngine.Runtime.Entities;
using Microsoft.Xna.Framework;

namespace CodexEngine.Editor;

/// <summary>What is loaded of a scene and how it is looked through: the cells, the layers, and looking for entities in all the files.</summary>
public sealed class ScenePanels
{
    const int MostShown = 200;

    readonly EditorProject project;
    readonly EditorUi ui;
    readonly EntityEditor entities;
    readonly EditorView view;
    readonly Action<string, bool> say;

    SceneDocument document;
    string layer = "", words = "", component = "";
    Task<List<SceneHit>> looking;
    CancellationTokenSource cancel;
    List<SceneHit> hits;
    string lookedFor;

    internal const string OverrideHelp = "A tool writes this layer. From now on this scene keeps what you change and delete in it, in scene.json; the layer's file stays the tool's";
    List<(int Id, PrefabChange Change)> gone = [];

    /// <summary>The run-time cells are drawn.</summary>
    public bool Baked { get; private set; }

    /// <summary>The layer new entities go to, or null.</summary>
    public string Target => Runtime.Scenes.SceneSource.LayerName(layer) is { Length: > 0 } name ? name : null;

    public ScenePanels(EditorProject project, EditorUi ui, EntityEditor entities, EditorView view, Action<string, bool> say)
    {
        this.project = project; this.ui = ui; this.entities = entities; this.view = view; this.say = say;
    }

    public void Show(SceneDocument shown)
    {
        document = shown;
        cancel?.Cancel();
        looking = null; hits = null; layer = "";
    }

    void Try(Action what)
    {
        try { what(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or FormatException or System.Text.Json.JsonException) { say(e.Message, true); }
    }

    public int Height => ui.Row * (Math.Clamp(document?.Layers.Sum(l => document.IsGenerated(l) ? 2 : 1) ?? 0, 0, 8) + Math.Min(document?.LostOverrides().Count() + 1 ?? 0, 6) + (document?.CellSize > 0 ? 7 : 4) + (hits != null ? 8 : 0)) + 30;

    public void Draw(Rectangle at)
    {
        ui.BeginPanel("scene panels", at);
        if (document != null) Try(() => { Lost(); Layers(); if (document.CellSize > 0) Cells(); Find(); });
        ui.EndPanel();
    }

    void Layers()
    {
        if (!ui.Section("LAYERS", help: "Each layer is a file of its own. h: hide, l: lock; both are only how the editor shows it")) return;
        foreach (string name in document.Layers.ToArray())
        {
            bool hidden = document.IsHidden(name), locked = document.IsLocked(name);
            ui.Columns(3);
            if (ui.Button(name, Target == name, $"{name}: new entities go there, and MOVE TO LAYER; again: no longer")) layer = Target == name ? "" : name;
            if (ui.Button(hidden ? "HIDDEN" : "SHOWN", hidden, hidden ? "Shows it" : "Hides it")) document.Hide(name, !hidden);
            if (ui.Button(locked ? "LOCKED" : "FREE", locked, locked ? "Lets it be changed" : "Locks it: it is seen, and not clicked on or changed")) document.Lock(name, !locked);
            if (!document.IsGenerated(name)) continue;
            if (document.IsInCells(name))
            {
                ui.Label("generated, in cells: select a thing of it to OVERRIDE its cell", EditorUi.Dim);
                foreach (string part in document.PartsOverridden(name).ToArray()) if (!Overridden(part, locked)) return;
                continue;
            }
            if (!document.IsOverridden(name))
            {
                ui.Columns(2);
                ui.Label("generated", EditorUi.Dim);
                if (ui.Button("OVERRIDE HERE", help: OverrideHelp, enabled: !locked)) document.Override(name);
                continue;
            }
            if (!Overridden(name, locked)) return;
        }
        ui.Text("layer name", ref layer, "layer for new entities");
        if (ui.Button("MOVE TO LAYER", help: Target == null ? "Takes the selected out of their layer" : $"Puts the selected into {Target}"))
            say($"{document.MoveToLayer(layer)} moved {(Target == null ? "out of their layer" : "to the layer " + Target)}", false);

        // False: the scene is another now.
        bool Overridden(string name, bool locked)
        {
            var deleted = document.DeletedOf(name);
            if (name.Contains('/')) ui.Label(name, EditorUi.Dim);
            ui.Columns(2);
            if (ui.Button($"DELETED {deleted.Count}", showDeleted == name, "The entities of the layer that are deleted in this scene, to put back", enabled: deleted.Count > 0)) showDeleted = showDeleted == name ? null : name;
            if (ui.Button("AS GENERATED", help: "Gives up all this scene changed and deleted in the layer (undo brings it back)", enabled: !locked)) { document.DropOverrides(name); say($"{name} is as its tool wrote it", false); return false; }
            if (showDeleted == name) foreach (string id in deleted.Take(MostShown)) if (ui.Item($"put back entity {id}", false)) { document.PutBack(name, id); return false; }
            return true;
        }
    }

    /// <summary>The layer whose deleted entities are listed.</summary>
    string showDeleted;

    /// <summary>What was changed in prefabs and layers that no longer have it.</summary>
    void Lost()
    {
        gone.Clear();
        gone.AddRange(document.LostOverrides());
        if (gone.Count == 0) return;
        if (!ui.Section($"LOST OVERRIDES {gone.Count}", EditorUi.Red, "Changes this scene makes to entities that their prefab or generated layer no longer has. They do nothing, and are kept until let go: should the entity come back, so do they",
            [('x', "Lets go of all of them (undo brings them back)")], out char sign)) return;
        if (sign == 'x') { foreach (var (id, change) in gone) document.DropLost(id, change); say($"{gone.Count} let go", false); return; }
        foreach (var (id, change) in gone.Take(MostShown))
        {
            string what = change.Removed.Contains(PrefabChange.Everything) ? "deleted" : string.Join(", ", change.Components.Keys.Concat(change.Removed.Select(r => "no " + r)));
            ui.Columns(2);
            if (ui.Button($"{document.Title(id)} {change.Node}: {what}", help: $"{document.Title(id)} ({document.NodeOf(id).Prefab}) has no entity {change.Node} any more. Here it was: {what}. A click selects {document.Title(id)}")) { document.Selected = document.NodeOf(id).Path; entities.Reveal(id); }
            if (ui.Button("LET GO", help: "Takes this change out of the scene")) { document.DropLost(id, change); return; }
        }
        if (gone.Count > MostShown) ui.Label($"and {gone.Count - MostShown} more");
    }

    void Cells()
    {
        int all = document.AllCells.Count, loaded = 0;
        foreach (var (x, z) in document.AllCells) if (document.IsLoaded(x, z)) loaded++;
        ui.Columns(2);
        ui.Label($"CELLS {loaded} of {all}", EditorUi.Ink);
        float reach = document.Reach;
        if (ui.Number("scene reach", "REACH", ref reach, 1, 10, 20000, "0", help: "How far from the view cells are loaded, in metres. One with changes not saved, or with something selected, stays")) document.Reach = reach;
        ui.Columns(2);
        if (ui.Button("LOAD ALL", help: "All cells now; those far away go again as the view moves, unless REACH is wide", enabled: loaded < all)) document.LoadCells(document.AllCells.ToArray());
        ui.Columns(1);
        bool any = document.Far != null;
        if (ui.Button(any ? "FAR VIEW" : "FAR VIEW (nothing baked)", document.ShowsFar, document.FarProblem ?? "Beyond the loaded cells: what the stock bake with far levels (Far in codex.project.json, or --bake --far 8,30) made to be seen from far away. It is only looked at; amber is out of date")) document.ShowsFar = !document.ShowsFar;
        ui.Columns(2);
        if (ui.Button("BAKED CELLS", Baked, "The borders of the cells the stock bake made of it, in violet")) Baked = !Baked;
    }

    void Find()
    {
        ui.Columns(2);
        ui.Text("find words", ref words, "name, prefab, id");
        ui.Text("find component", ref component, "component");
        string type = component.Trim();
        if (type.Length > 0 && project.Components.Find(type) == null)
            type = project.Components.Types.Select(t => t.Name).FirstOrDefault(n => n.StartsWith(type, StringComparison.OrdinalIgnoreCase)) ?? type;
        ui.Columns(2);
        bool any = words.Trim().Length + type.Length > 0;
        if (ui.Button(looking != null ? "LOOKING" : "FIND", looking != null, "Looks through all the scene's files, loaded or not" + (type.Length > 0 ? $", for {type}" : ""), enabled: any)) Look(type);
        if (ui.Button("SELECT THEM", help: "Selects all that were found, and loads their cells", enabled: hits is { Count: > 0 })) Take(hits);
        if (looking is { IsCompleted: true } done)
        {
            looking = null;
            if (done.IsCompletedSuccessfully) { hits = done.Result; say($"{hits.Count} found for {lookedFor}", false); }
            else if (done.IsFaulted) say(done.Exception.InnerException.Message, true);
        }
        if (hits == null) return;
        if (!ui.Section($"FOUND {hits.Count}", EditorUi.Amber, lookedFor, [('x', "Close the list")], out char sign)) return;
        if (sign == 'x') { hits = null; return; }
        foreach (var hit in hits.Take(MostShown))
            if (ui.Item($"{hit.Title}  {hit.Path}", document.Selected == hit.Path, help: $"{hit.Title}, {(hit.Prefab == null ? "" : hit.Prefab + ", ")}{hit.File}")) { Take([hit]); break; }
        if (hits.Count > MostShown) ui.Label($"and {hits.Count - MostShown} more");
    }

    void Look(string type)
    {
        cancel?.Cancel();
        cancel = new();
        lookedFor = string.Join(", ", new[] { words.Trim(), type }.Where(w => w.Length > 0));
        looking = document.Find(words.Trim(), type.Length > 0 ? type : null, cancel.Token);
    }

    void Take(List<SceneHit> chosen)
    {
        document.Select(chosen);
        if (document.Selected == document.NodeOf(document.Root).Path && chosen[0].Path != document.Selected) { say("no longer there: FIND again", true); return; }
        entities.Reveal(entities.Selected);
        view.Frame(entities.Bounds(document.Tops()));
        say(chosen.Count == 1 ? $"{chosen[0].Title}: in {chosen[0].File}" : $"{document.Selection.Count} selected", false);
    }
}
