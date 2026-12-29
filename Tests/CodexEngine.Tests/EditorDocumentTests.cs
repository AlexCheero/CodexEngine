using CodexECS;
using CodexEngine.Editor;
using CodexEngine.Diagnostics;
using CodexEngine.EditorApi;
using CodexEngine.Runtime;
using CodexEngine.Runtime.Content;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Terrains;
using CodexEngine.Timelines;
using N = System.Numerics;

namespace CodexEngine.Tests;

/// <summary>The editor's documents without a window: prefabs under very many random edits, the project's files, a layout's units, the ground's command line.</summary>
static class EditorDocumentTests
{
    sealed class Place : IDisposable
    {
        public readonly string Root = Directory.CreateTempSubdirectory("codex-editor-").FullName;
        public EditorProject Project;
        public Place(string settings = "{}") { Write(EditorProject.FileName, settings); Project = new EditorProject(Root); }
        public string At(string path) => Path.Combine(Root, path);
        public void Write(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(At(path))); File.WriteAllText(At(path), text); }
        public void Prefab(string key, string nodes) => PrefabFile.Parse($$"""{"Version": 1, "Nodes": [{{nodes}}]}""").Save(Project.Prefabs.PathOf(key));
        public void Dispose() => Directory.Delete(Root, true);
    }

    /// <summary>An editor older than the game's build is told by the types it lacks, one of the same version by none.</summary>
    [Test]
    public static void AnEditorOfAnotherEngineIsTold()
    {
        string dll = typeof(EditorDocumentTests).Assembly.Location;
        List<(string Type, string Assembly)> Missing(Func<string, System.Reflection.Assembly> provided) { using var file = File.OpenRead(dll); return EngineCheck.Missing(file, provided); }
        var none = Missing(EngineCheck.Own);
        Check.That(none.Count == 0, "the same version: " + string.Join(", ", none));
        // (an engine with none of the types)
        var all = Missing(name => name == "CodexEngine.Runtime" ? typeof(string).Assembly : null);
        Check.That(all.Contains((typeof(PrefabFile).FullName, "CodexEngine.Runtime")) && all.All(m => m.Assembly == "CodexEngine.Runtime"), "what is missing is named, and from where");
    }

    const string Box = """{"Id": 1, "Components": {"Name": {"Value": "box"}, "LocalTransform": {}}}, {"Id": 2, "Parent": "1", "Components": {"Name": {"Value": "lid"}, "LocalTransform": {"Position": [0, 1, 0]}}}""";

    static string Picture(EntityDocument d) => string.Join("\n", d.All().Select(id => $"{d.NodeOf(id).Path} < {(id == d.Root ? "" : d.NodeOf(d.World.ParentOf(id)).Path)} {d.Title(id)} {d.World.Get<WorldTransform>(id).Position} {d.World.Get<WorldTransform>(id).Scale}").Order(StringComparer.Ordinal));

    /// <summary>Whatever is done, every step back gives exactly what was there, and every step forward again what came of it; the file holds the same.</summary>
    [Test]
    public static void AnyEditsAreUndoneAndDoneAgain()
    {
        using var place = new Place();
        place.Prefab("box", Box);
        var name = place.Project.Components.Find("Name");
        for (int seed = 0; seed < 2; seed++)
        {
            var random = new Random(seed);
            var d = new PrefabDocument(place.Project, "thing" + seed);
            Check.That(d.Dirty && !d.CanUndo, "a new one: something to save, nothing to undo");
            var texts = new List<string> { d.Now() }; var pictures = new List<string> { Picture(d) };
            for (int i = 0; i < 110; i++)
            {
                var all = d.All().ToArray();
                int one = all[random.Next(all.Length)];
                d.Selected = d.NodeOf(one).Path;
                if (random.Next(3) == 0) d.Pick(d.NodeOf(all[random.Next(all.Length)]).Path);
                switch (random.Next(9))
                {
                    case 0: case 1: d.AddChild(one, random.Next(2) == 0 ? "box" : null); break;
                    case 2: d.Set(one, name, new Name { Value = "n" + i }); break;
                    case 3: d.Reparent(all[random.Next(all.Length)]); break;
                    case 4: if (all.Length > 12) d.Delete(); break;
                    case 5: if (all.Length < 60) d.Duplicate(); break;
                    case 6: if (one != d.Root) d.Carry(d.Grab(), default, new(random.Next(5), 1, 0), N.Quaternion.CreateFromAxisAngle(N.Vector3.UnitY, random.Next(3)), random.Next(2) == 0 ? 1 : 2); break;
                    case 7: if (d.NodeOf(one).Base != null) d.Revert(one, name); break;
                    case 8: if (d.CanLeave(one)) d.Remove(one, name); break;
                }
                d.Settle();
                if (d.Now() == texts[^1]) continue;
                texts.Add(d.Now()); pictures.Add(Picture(d));
                if (random.Next(8) == 0)
                {
                    int back = random.Next(1, Math.Min(5, texts.Count));
                    for (int k = 0; k < back; k++) d.Undo();
                    Check.That(d.Now() == texts[^(back + 1)], $"{seed}: {back} back");
                    if (random.Next(2) == 0) for (int k = 0; k < back; k++) d.Redo();
                    else { texts.RemoveRange(texts.Count - back, back); pictures.RemoveRange(pictures.Count - back, back); }
                    Check.That(d.Now() == texts[^1], $"{seed}: as it was");
                }
            }
            Check.That(texts.Count > 25, "it was edited");
            var (saved, _) = d.Save(false);
            Check.That(saved && !d.Dirty && File.ReadAllText(place.Project.Prefabs.PathOf(d.Key)) == texts[^1], "saved it is not dirty");
            Check.That(Picture(new PrefabDocument(place.Project, d.Key)) == pictures[^1], "opened again it is the same");
            for (int k = texts.Count - 2; k >= 0; k--)
            {
                d.Undo();
                Check.That(d.Now() == texts[k] && Picture(d) == pictures[k], $"{seed}: step {k} back:\n{Picture(d)}\nnot\n{pictures[k]}");
                Check.That(d.Dirty == (texts[k] != texts[^1]), "dirty where it differs from its file");
            }
            Check.That(!d.CanUndo && d.CanRedo, "back at the first");
            for (int k = 1; k < texts.Count; k++) d.Redo();
            Check.That(d.Now() == texts[^1] && Picture(d) == pictures[^1] && !d.Dirty, "and forward to the last");
        }
    }

    [Test]
    public static void APrefabMeetsItsFileAndItsNested()
    {
        using var place = new Place();
        place.Prefab("box", Box);
        place.Prefab("stack", """{"Id": 1, "Components": {"Name": {"Value": "stack"}, "LocalTransform": {}}}, {"Id": 2, "Parent": "1", "Prefab": "box", "Components": {"LocalTransform": {"Position": [0, 2, 0]}}}""");
        var project = place.Project;
        var name = project.Components.Find("Name");
        var d = new PrefabDocument(project, "stack");
        Check.That(!d.Dirty && d.Nests && d.Uses("box") && !d.Uses("stack"), "as it is in its file");
        Check.That(!d.CanLeave(d.Find("2/2")) && d.IsPart(d.Find("2/2")) && d.CanLeave(d.Find("2")) && !d.CanDelete(d.Root), "a nested one's part stays in it");
        // A change to a nested one's part, and back to what it has.
        d.Set(d.Find("2/2"), name, new Name { Value = "cover" }); d.Settle();
        Check.That(d.ChangedHere(d.Find("2/2")).SetEquals(["Name"]) && d.Title(d.Find("2/2")) == "cover", "it differs here");
        d.Revert(d.Find("2/2"), name); d.Settle();
        Check.That(d.ChangedHere(d.Find("2/2")).Count == 0 && d.Title(d.Find("2/2")) == "lid" && !d.Dirty, "and no more");
        d.Remove(d.Find("2/2"), name); d.Settle();
        Check.That(d.ChangedHere(d.Find("2/2")).Contains("Name"), "taken away it differs too"); d.Undo();
        // The nested one is saved with another height: it is taken up, and what is changed here stays.
        d.Set(d.Root, name, new Name { Value = "mine" }); d.Settle();
        var box = new PrefabDocument(project, "box"); box.Place(box.Find("2"), new WorldTransform { Position = new(0, 5, 0), Rotation = N.Quaternion.Identity, Scale = 1 });
        Check.That(box.Save(false).Done, "saved"); project.Prefabs.Reload();
        d.Refresh();
        Check.Near(d.World.Get<WorldTransform>(d.Find("2/2")).Position.Y, 7, 1e-4f, "the new height"); Check.That(d.Title(d.Root) == "mine" && d.Dirty, "with what was changed here");
        // Its own file is changed by another program.
        place.Write("Content/Prefabs/stack.prefab.json", PrefabFile.Parse(d.Now()).ToText().Replace("mine", "theirs"));
        var (done, say) = d.Save(false);
        Check.That(!done && say.Contains("outside"), "not written over");
        d.Reload(); Check.That(d.Title(d.Root) == "theirs" && !d.Dirty, "read again"); d.Undo(); Check.That(d.Title(d.Root) == "mine" && d.Dirty, "and had back");
        Check.That(d.Save(true).Done && !d.Dirty, "written when told so");
        // Another key for the nested one, in the steps back too.
        PrefabFiles.Rename(project.Prefabs, "box", "crates/box", []); project.Prefabs.Reload();
        d.Renamed("box", "crates/box");
        Check.That(d.Uses("crates/box") && !d.Uses("box") && !d.Dirty && d.Save(false).Done, "it goes on with the new one"); d.Undo(); d.Undo();
        Check.That(d.Uses("crates/box"), "a step back too"); d.Renamed("stack", "pile"); Check.That(d.Key == "pile", "and its own");
        Check.That(new PrefabDocument(project, "none").Reload() == "no file yet", "one never saved cannot be read");
        // A part made a prefab of its own stands where it stood.
        var e = new PrefabDocument(project, "house"); e.AddChild(e.Root); e.Settle(); int top = e.Find(e.Selected);
        e.Place(top, new WorldTransform { Position = new(3, 0, 0), Rotation = N.Quaternion.CreateFromAxisAngle(N.Vector3.UnitY, 1), Scale = 2 }); e.AddChild(e.Find(e.Selected)); e.Place(e.Find(e.Selected), new WorldTransform { Position = new(4, 1, 0), Rotation = N.Quaternion.Identity, Scale = 1 }); e.Settle();
        var were = e.All().Select(id => e.World.Get<WorldTransform>(id).Position).ToArray();
        Check.That(!e.MakePrefab(e.Root, "all") && e.MakePrefab(e.Find("2"), "part") && e.Uses("part"), "made");
        var now = e.All().Select(id => e.World.Get<WorldTransform>(id).Position).ToArray();
        Check.That(now.Length == were.Length && now.Zip(were).All(p => (p.First - p.Second).Length() < 1e-4f), "nothing moved"); e.Settle(); e.Undo(); Check.That(!e.Uses("part"), "undone");
    }

    [Test]
    public static void AProjectFindsItsFiles()
    {
        var here = typeof(EditorDocumentTests).Assembly;
        using var place = new Place($$"""
            { // comments and commas are allowed
              "Name": "yard", "Assemblies": ["{{here.Location}}"], "EditorAssemblies": ["bin/Tools.dll"], "Textures": ["Shared"], "Far": [], "Bake": "bake {scene}", }
            """);
        var p = place.Project;
        Check.That(p.Name == "yard" && p.Assemblies.Single() == here && p.Components.Find("Crate") != null && p.Far == null && p.Bake == "bake {scene}" && p.EditorAssemblies.Single() == place.At("bin/Tools.dll"), "what its file says");
        Check.That(p.SymbolsOf(here) is var pdb && (pdb == null || File.Exists(pdb)), "its symbols");
        place.Write("Content/b.brm", ""); place.Write("Content/a/a.brm", "");
        Check.That(p.Assets(".brm").SequenceEqual(["a/a.brm", "b.brm"]) && p.Assets("").SequenceEqual(["a"]), "files as components name them, and folders");
        place.Write("Content/c.brm", ""); Check.That(p.Assets(".brm").Length == 2, "known until told"); p.AssetsChanged(".brm"); Check.That(p.Assets(".brm").Length == 3, "then looked for again");
        place.Write("Content/d.brm", ""); p.ForgetAssets(); Check.That(p.Assets(".brm").Length == 4, "all of them");
        string mesh = place.At("Content/Set/Models/wall.brm");
        Check.That(p.TextureFile(mesh, "brick.tga|glow") == null && p.TextureFile(mesh, "") == null, "no picture");
        foreach (string at in new[] { "Content/Textures/brick.png", "Shared/brick.png", "Shared/brick.btex", "Content/Set/Textures/brick.png" })
        {
            place.Write(at, "");
            Check.That(Path.GetFullPath(p.TextureFile(mesh, "brick.tga|glow")) == place.At(at), $"{at} goes before the ones before it");
        }
        p.KeepView("scenes/yard", new List<int> { 1, 2 }); Check.That(p.KeptView<List<int>>("scenes/yard").SequenceEqual([1, 2]) && p.KeptView<List<int>>("x").Count == 0, "how it was looked at");
        place.Write(".codex/view/bad.json", "{"); Check.That(p.KeptView<List<int>>("bad").Count == 0, "what cannot be read is no loss");
        foreach (string text in new[] { """{"Assemblies": ["none.dll"]}""", null })
        {
            string root = place.At("other" + (text == null)); Directory.CreateDirectory(root); if (text != null) File.WriteAllText(Path.Combine(root, EditorProject.FileName), text);
            bool refused = false; try { _ = new EditorProject(root); } catch (FileNotFoundException) { refused = true; }
            Check.That(refused, "what is not there is named");
        }
        // Who names a material.
        place.Write("Content/Materials/red" + MaterialFile.Extension, "{}"); place.Write("Content/Materials/child" + MaterialFile.Extension, """{"Parent": "Materials/red""" + MaterialFile.Extension + "\"}");
        place.Write("Content/notes.json", "\"Materials/red" + MaterialFile.Extension + "\""); place.Prefab("wall", """{"Id": 1, "Components": {"X": {"Material": "materials/RED""" + MaterialFile.Extension + "\"}}}");
        Check.That(MaterialUsers.Of(p, "Materials/red" + MaterialFile.Extension).SequenceEqual(["Content/Materials/child" + MaterialFile.Extension, "Content/Prefabs/wall.prefab.json"]), string.Join(" ", MaterialUsers.Of(p, "Materials/red" + MaterialFile.Extension)));
        // The command that looks through pipelines.
        var catalog = new PipelineCatalog(p);
        Check.That(PipelineTools.Check(catalog, "nothing of that name") == 1, "none is a mistake");
        foreach (var source in catalog.Sources.Take(6))
        {
            bool good; try { good = !new PipelineRows(source.Open(), catalog).All.Exists(r => r.Wrong); } catch (Exception) { good = false; }
            if (catalog.Sources.Count(s => s.Name.StartsWith(source.Name, StringComparison.OrdinalIgnoreCase)) == 1) Check.That(PipelineTools.Check(catalog, source.Name) == (good ? 0 : 1), $"{source.Name}: its exit code says it");
        }
    }

    /// <summary>The number of a place is what leaves it there: so moving by as much as a drag and asking again must give the same as the drag's own sum.</summary>
    [Test]
    public static void UnitsAgreeWithEachOther()
    {
        var random = new Random(4);
        for (int i = 0; i < 2000; i++)
        {
            float start = random.Next(-200, 200), size = random.Next(1, 300), parent = random.Next(1, 800), by = random.Next(-50, 50);
            int origin = random.Next(3);
            foreach (var (unit, _) in LayoutUnits.Across.Concat(LayoutUnits.Down))
            {
                float was = LayoutUnits.Position(unit, origin, start, size, parent), now = LayoutUnits.Position(unit, origin, start + by, size, parent);
                if (float.IsNaN(was)) { Check.That(unit == 9, "only from a baseline it cannot be said"); continue; }
                Check.Near(now - was, LayoutUnits.Moved(unit, by, parent), .01f, $"unit {unit}");
            }
            foreach (int unit in new[] { 0, 1, 2, 8 }) Check.Near(LayoutUnits.SizeFor(unit, size + by, parent) - LayoutUnits.SizeFor(unit, size, parent), LayoutUnits.Grown(unit, by, parent), .01f, $"size {unit}");
        }
        Check.That(LayoutUnits.Position(6, 1, 40, 20, 100) == 0 && LayoutUnits.Position(4, 2, 80, 20, 100) == 0 && LayoutUnits.Position(2, 0, 25, 9, 100) == 25, "the middle, the right edge, a quarter");
        Check.That(LayoutUnits.Moved(2, 5, 0) == 0 && LayoutUnits.SizeFor(1, 5, 0) == 100 && LayoutUnits.Grown(1, 5, 0) == 0, "in a parent of no size");
        Check.That(float.IsNaN(LayoutUnits.Grown(3, 1, 1)) && LayoutUnits.SizeFor(4, 50, 100) == 0 && LayoutUnits.SizeFor(7, 50, 100) == 1, "sizes that are not its own");
        Check.That(LayoutUnits.Names("XUnits", "PositionUnitType") == LayoutUnits.Across && LayoutUnits.Names("YUnits", "PositionUnitType") == LayoutUnits.Down && LayoutUnits.Names("XOrigin", "HorizontalAlignment") == LayoutUnits.Left && LayoutUnits.Names("HorizontalAlignment", "HorizontalAlignment") == LayoutUnits.TextAcross
            && LayoutUnits.Names("YOrigin", "VerticalAlignment") == LayoutUnits.Top && LayoutUnits.Names("Red", "int") == null && LayoutUnits.Names("Width", "DimensionUnitType").Length == 11, "their names");
    }

    [Test]
    public static void ATimelinesTracksAreMovedCopiedAndReadAgain()
    {
        string folder = Directory.CreateTempSubdirectory("codex-timeline").FullName;
        try
        {
            var d = new TimelineDocument(new ComponentCatalog(typeof(TimelinePlayer).Assembly), folder, "a");
            Check.That(!d.OnKey && d.Clip == null && d.Selected == null, "nothing in it"); d.Move(1); d.Shift(3); d.Duplicate(1); d.Change(default); d.Undo();
            d.Add(TimelineTrackKind.Shots); d.Add(TimelineTrackKind.Parameter); d.Settle();
            var parameter = d.Selected;
            d.Move(5); Check.That(d.Track == 1, "not past the end"); d.Move(-1); Check.That(d.Track == 0 && d.Selected == parameter, "up, still selected"); d.Settle();
            d.Put(TimelineKey.Of(1, 5f)); d.Duplicate(3); Check.That(d.Keys.Count == 2 && d.Keys[1].At == 3 && d.Keys[1].Value.X == 5 && d.Item == 1, "a key's copy"); d.Change(TimelineKey.Of(3, 8f)); Check.That(d.Keys[1].Value.X == 8 && d.Keys[0].Value.X == 5, "is its own"); d.Settle();
            d.Track = 1; d.Lane = TimelineLane.Clips;
            d.Put(new TimelineClip { At = 1, Length = 2, Name = "Camera" }); d.Duplicate(4); Check.That(d.Selected.Clips.Count == 2 && d.Clip.At == 4 && d.Clip.Name == "Camera", "a clip's copy");
            d.Shift(0); Check.That(d.Clip.At == 0 && d.Item == 0, "dragged before the first it stays selected"); d.Settle();
            bool refused = false; try { d.Reload(); } catch (FileNotFoundException) { refused = true; } Check.That(refused, "never saved");
            d.Save(); string kept = d.Pending(); d.Delete(); d.Settle(); d.Reload();
            Check.That(kept == null && !d.Dirty && d.Asset.Tracks[1].Clips.Count == 2, "read again"); d.Undo(); Check.That(d.Asset.Tracks[1].Clips.Count == 1 && d.Pending() != null, "and what was there had back");
        }
        finally { Directory.Delete(folder, true); }
    }

    [Test]
    public static void TheGroundIsAnsweredFromTheCommandLine()
    {
        using var place = new Place();
        place.Write("Content/Scenes/yard/scene.json", """{"Version": 1, "NextId": 9, "Nodes": [{"Id": 1, "Components": {"Name": {"Value": "yard"}, "LocalTransform": {}, "SceneGrid": {"CellSize": 10}, "TerrainRef": {"Folder": "ground"}}}]}""");
        place.Write("Content/Scenes/bare/scene.json", """{"Version": 1, "NextId": 9, "Nodes": [{"Id": 1, "Components": {"Name": {"Value": "bare"}, "LocalTransform": {}, "SceneGrid": {"CellSize": 10}}}]}""");
        string ground = place.At("Content/ground");
        TerrainTile Tile(ushort height) { var h = new ushort[17 * 17]; Array.Fill(h, height); return new() { X = 0, Z = 0, Heights = h, Materials = ["grass"], Layers = [] }; }
        var files = TerrainFiles.Create(ground, new TerrainSettings { Spacing = 1, Step = .01f, Base = -10, TileSamples = 17, Levels = [0], Materials = [new() { Name = "grass" }] });
        files.Save(Tile(1000));
        int Run(string what, string tiles = null, string scene = "yard") => HandTools.Run(place.Project, scene, what, tiles, false);
        int bad = Run(null, scene: null);
        Check.That(bad != 0 && bad != 2 && Run(null, scene: "none") == bad && Run(null, scene: "bare") == bad && Run("keep") == bad && Run("eat") == bad && Run("start", "1-2") == bad, "mistakes are told, not thrown");
        Check.That(Run(null) == 0 && Run("start") == 0 && new TerrainFiles(ground).HasHand, "a hand layer is begun");
        var edited = new TerrainFiles(ground); var tile = edited.Load(0, 0); tile.Heights[40] = 1500; edited.Save(tile);
        Check.That(Run(null) == 0, "an edit alone is no overlap");
        new TerrainFiles(ground).WriteGenerated([Tile(1200)]);
        Check.That(Run(null) == 2 && Run(null, "5_5") == 0 && Run(null, "0_0") == 2, "ground made anew under it is");
        Check.That(Run("keep", "0_0") == 0 && new TerrainFiles(ground).Load(0, 0).Heights[40] == 1500 && new TerrainFiles(ground).Load(0, 0).Heights[41] == 1200, "kept as the hand left it");
        Check.That(Run("fold") == 0 && !new TerrainFiles(ground).HasHand && new TerrainFiles(ground).Load(0, 0).Heights[40] == 1500, "folded in, it is the ground itself");
    }

    // ---------------------------------------------------------------- extensions
    sealed class CrateInspector : ComponentInspector<Crate> { public bool Changes; public override bool Draw(IEditor e, IEditorControls ui, int entity, ref Crate value) { value.Count++; return Changes; } }
    sealed class CrateGizmo : ViewGizmo<Crate> { public int Seen, Count; public override void Draw(IEditor e, DebugShapes shapes, int entity, in Crate value, bool selected) { Seen++; Count = value.Count; } }
    sealed class SphereDrawer : FieldDrawer<SphereAttribute> { public override bool Draw(IEditorControls ui, string label, System.Reflection.FieldInfo field, ref object value) => false; }

    [Test]
    public static void ExtensionsSeeTheComponentItself()
    {
        var inspector = new CrateInspector(); object boxed = new Crate { Count = 4 };
        Check.That(inspector.Component == typeof(Crate) && inspector.ShowsFields && !inspector.DrawBoxed(null, null, 1, ref boxed) && ((Crate)boxed).Count == 4, "one that says nothing changed changes nothing");
        inspector.Changes = true; Check.That(inspector.DrawBoxed(null, null, 1, ref boxed) && ((Crate)boxed).Count == 5, "else its value is taken");
        var world = new EcsWorld(); int with = world.Create(), without = world.Create(); world.Add(with, new Crate { Count = 7 });
        var gizmo = new CrateGizmo(); gizmo.DrawOf(null, null, world, with, false); gizmo.DrawOf(null, null, world, without, false);
        Check.That(gizmo.Component == typeof(Crate) && gizmo.Seen == 1 && gizmo.Count == 7, "lines for those that have it"); Check.That(new SphereDrawer().Marks == typeof(SphereAttribute), "by an attribute");
    }
}
