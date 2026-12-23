using CodexEngine.Rendering;
using CodexEngine.Runtime.Terrains;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using N = System.Numerics;

namespace CodexEngine.Editor;

/// <summary>The terrain mode of the scene view: the brushes, their numbers in the top bar, and the panel on the right.</summary>
public sealed class TerrainTools
{
    static readonly (BrushKind Kind, string Name, float Strength, string Help)[] Brushes =
    [
        (BrushKind.Raise, "RAISE", 6, "Lifts the ground; the strength is in metres a second"),
        (BrushKind.Lower, "LOWER", 6, "Digs; the strength is in metres a second"),
        (BrushKind.Smooth, "SMOOTH", 6, "Evens out what is rough"),
        (BrushKind.Flatten, "FLATTEN", 5, "Brings the ground to the height under the first click"),
        (BrushKind.Height, "HEIGHT", 5, "Brings the ground to the height given below"),
        (BrushKind.Noise, "NOISE", 4, "Hills and hollows as long as it is held; how far apart is set below"),
        (BrushKind.Stamp, "STAMP", 8, "Lays the picture loaded below on the ground at each click; the strength is the height of white in metres"),
        (BrushKind.Plateau, "PLATEAU", 1, "Snaps the ground to a level: the one chosen below, or the nearest"),
        (BrushKind.Ramp, "RAMP", 1, "Two clicks: an even slope from the one to the other, twice the size wide"),
        (BrushKind.Cliff, "CLIFF", 5, "Steepens the border between two levels"),
        (BrushKind.Material, "MATERIAL", 6, "Paints the material chosen below"),
        (BrushKind.Layer, "LAYER", 1, "Paints the value of a layer chosen below, shown as colours"),
        (BrushKind.Plain, "PLAIN", 8, "Takes the finer ground away again, down to the coarse samples under it"),
    ];

    readonly EditorProject project;
    readonly EditorUi ui;
    readonly EditorView view;
    readonly EditorInput input;
    readonly Action<string, bool> say;
    readonly float[] strengths = Brushes.Select(b => b.Strength).ToArray();

    SceneDocument document;
    TerrainStroke stroke;
    N.Vector2? rampFrom;
    TerrainBrush brush = new() { Height = 0 };
    /// <summary>For the brushes and for the entities alike.</summary>
    public Symmetry Symmetry => symmetry;
    Symmetry symmetry = new(SymmetryKind.Off);
    float level = float.NaN;
    string material, layer, stampName;
    byte value = 1;

    string picture = "", materialName = "", materialPicture = "";
    float addedLevel, size = 512, spacing = 1;
    int cells = 128;

    /// <summary>The terrain mode is on: the mouse in the view is the brush's.</summary>
    public bool On { get; private set; }
    /// <summary>A stroke is being made.</summary>
    public bool Busy => stroke != null;
    /// <summary>The layer to show over the ground, or null.</summary>
    public string Overlay => On && brush.Kind == BrushKind.Layer ? layer : null;

    public TerrainTools(EditorProject project, EditorUi ui, EditorView view, EditorInput input, Action<string, bool> say)
    {
        this.project = project; this.ui = ui; this.view = view; this.input = input; this.say = say;
    }

    public void Show(SceneDocument shown) { End(); document = shown; rampFrom = null; chosen = null; folding = false; overlapsFrom = 0; }
    public void Switch() { End(); On = !On; rampFrom = null; }

    void Try(Action what)
    {
        try { what(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or ArgumentException) { say(e.Message, true); }
    }

    void Use(BrushKind kind) { End(); brush = brush with { Kind = kind }; rampFrom = null; }

    /// <summary>The brush as it is used: what belongs to its kind filled in.</summary>
    TerrainBrush Ready() => brush with
    {
        Strength = strengths[(int)brush.Kind], Height = brush.Kind == BrushKind.Plateau ? level : brush.Height, Name = brush.Kind == BrushKind.Layer ? layer : material, Value = value,
    };

    // ---------------------------------------------------------------- the mouse
    /// <summary>The brush in the view, and its ring.</summary>
    public void Edit(bool inView, float dt)
    {
        if (document?.Terrain?.Terrain is not { } terrain) { stroke = null; return; }
        if (!ui.Typing)
        {
            if (input.Held(Keys.OemOpenBrackets)) Resize(-dt);
            if (input.Held(Keys.OemCloseBrackets)) Resize(dt);
            if (input.Pressed(Keys.Escape)) rampFrom = null;
        }
        var (from, way) = view.Ray(input.Mouse.X, input.Mouse.Y);
        N.Vector3 found = default;
        bool hit = (inView || Busy) && document.TryGround(from, way, 8000, out found, holes: false);
        var at = hit ? Flat(found) : default;
        if (inView && input.LeftPressed && hit)
        {
            if (brush.Kind == BrushKind.Ramp)
            {
                if (rampFrom is not { } begun) rampFrom = at;
                else { stroke = new TerrainStroke(terrain, Ready(), symmetry, begun, document.Terrain.Need); stroke.Press(at, 0); rampFrom = null; End(); }
            }
            else stroke = new TerrainStroke(terrain, Ready(), symmetry, at, document.Terrain.Need);
        }
        if (stroke != null && hit) stroke.Press(at, Math.Min(dt, .1f));
        if (stroke != null && !input.LeftDown) End();
        if (hit) Rings(terrain, at);
        if (rampFrom != null) view.Corner("the ramp's other end   Esc: no ramp");
    }

    static N.Vector2 Flat(N.Vector3 at) => new(at.X, at.Z);
    void Resize(float by) => brush = brush with { Radius = Math.Clamp(brush.Radius * MathF.Exp(by * 1.6f), .25f, 500) };

    void End()
    {
        if (stroke == null) return;
        var done = stroke; stroke = null;
        int seated = document.Stroke(done.Finish());
        if (done.Refused != null) say(done.Refused, true);
        else if (seated > 0) say($"{seated} entities put back on the ground", false);
    }

    /// <summary>The brush's edge on the ground, and where it begins to fade, at each image.</summary>
    void Rings(Terrain terrain, N.Vector2 at)
    {
        for (int k = 0; k < symmetry.Count; k++)
        {
            var ink = k == 0 ? EditorUi.Amber : EditorUi.Amber * .6f;
            Ring(symmetry.Image(k, at), brush.Radius, ink);
            if (brush.Falloff is > .02f and < .98f && brush.Kind != BrushKind.Layer) Ring(symmetry.Image(k, at), brush.Radius * (1 - brush.Falloff), ink * .5f);
            if (rampFrom is not { } begun) continue;
            var start = symmetry.Image(k, begun); var end = symmetry.Image(k, at);
            var side = end - start;
            if (side.LengthSquared() < 1e-4f) continue;
            side = N.Vector2.Normalize(new(-side.Y, side.X)) * brush.Radius;
            Ring(start, brush.Radius, ink * .5f);
            foreach (var off in new[] { side, -side }) view.Line(On(start + off, start), On(end + off, end), ink, onTop: true);
        }

        void Ring(N.Vector2 centre, float radius, Color ink)
        {
            const int Steps = 72;
            N.Vector3? last = null;
            for (int i = 0; i <= Steps; i++)
            {
                var (sin, cos) = MathF.SinCos(MathF.Tau * i / Steps);
                var place = centre + new N.Vector2(cos, sin) * radius;
                N.Vector3? next = terrain.TryHeight(place.X, place.Y, out float height) ? new(place.X, height + .03f, place.Y) : null;
                if (last is { } a && next is { } b) view.Line(a, b, ink, onTop: true);
                last = next;
            }
        }
        // (a ramp's sides are as high as its middle)
        N.Vector3 On(N.Vector2 place, N.Vector2 middle) { terrain.TryHeight(middle.X, middle.Y, out float height); return new(place.X, height + .05f, place.Y); }
    }

    // ---------------------------------------------------------------- the panels
    /// <summary>Three controls for the top bar.</summary>
    public void Bar()
    {
        float radius = brush.Radius, falloff = brush.Falloff;
        // (a cell of the bar has room for two digits: the exact number is in the line below)
        static string Short(float number) => number < .95f ? ".0" : "0";
        if (ui.Number("terrain size", "SIZE", ref radius, .1f, .25f, 500, Short(radius), help: $"{radius:0.##} m: the brush's radius ([ and ])")) brush = brush with { Radius = radius };
        ui.Number("terrain strength", "PUSH", ref strengths[(int)brush.Kind], .05f, 0, 200, Short(strengths[(int)brush.Kind]), help: $"{strengths[(int)brush.Kind]:0.##}: the brush's strength. " + Brushes[(int)brush.Kind].Help);
        if (ui.Number("terrain falloff", "SOFT", ref falloff, .005f, 0, 1, ".00", help: $"{falloff:0.##}: the share of the brush over which it fades out; 0 has a hard edge")) brush = brush with { Falloff = falloff };
    }

    /// <summary>One control more: the symmetry; and while it turns, how often.</summary>
    public int SymmetryCells => symmetry.Kind == SymmetryKind.Turns ? 2 : 1;
    public void SymmetryButton()
    {
        if (ui.Button("SYM " + symmetry switch { { Kind: SymmetryKind.Off } => "OFF", { Kind: SymmetryKind.MirrorX } => "X", { Kind: SymmetryKind.MirrorZ } => "Z", { Kind: SymmetryKind.Both } => "BOTH", _ => symmetry.Turns.ToString() },
            symmetry.Kind != SymmetryKind.Off, "What is done here is done there too: off, mirrored in X, in Z, in both, or turned about the origin"))
            symmetry = symmetry with { Kind = (SymmetryKind)(((int)symmetry.Kind + 1) % 5) };
        float turns = symmetry.Turns;
        if (symmetry.Kind == SymmetryKind.Turns && ui.Number("symmetry turns", "TURNS", ref turns, .05f, 2, 16, "0", help: "How many there are in a full turn")) symmetry = symmetry with { Turns = (int)MathF.Round(turns) };
    }

    public void Panel()
    {
        if (document == null) return;
        ui.Label("TERRAIN", EditorUi.Ink);
        if (document.Terrain is not { } terrain)
        {
            if (document.TerrainProblem is { } wrong) ui.Paragraph(wrong, EditorUi.Amber);
            else ui.Paragraph("This scene has none.");
            NewTerrain();
            return;
        }
        ui.Label(terrain.Key + (terrain.Dirty ? " *" : ""));
        for (int i = 0; i < Brushes.Length; i++)
        {
            if (i % 3 == 0) ui.Columns(3);
            if (ui.Button(Brushes[i].Name, brush.Kind == Brushes[i].Kind, Brushes[i].Help)) Use(Brushes[i].Kind);
        }
        int detail = terrain.Settings.Detail;
        if (brush.Kind is not (BrushKind.Material or BrushKind.Layer or BrushKind.Plain)
            && ui.Button("FINE", brush.Fine && detail > 0, detail > 0 ? $"The brush shapes samples {terrain.Settings.Spacing / detail:0.###} m apart; only the blocks it touches get them" : "terrain.json says no Detail: the ground is nowhere finer", enabled: detail > 0))
            brush = brush with { Fine = !brush.Fine };
        float height = brush.Height, grain = brush.Grain;
        if (brush.Kind == BrushKind.Height && ui.Number("terrain height", "height (m)", ref height, .05f, -9000, 9000, "0.00")) brush = brush with { Height = height };
        if (brush.Kind == BrushKind.Noise && ui.Number("terrain grain", "apart (m)", ref grain, .1f, .1f, 1000, "0.0")) brush = brush with { Grain = grain };
        if (brush.Kind == BrushKind.Noise && ui.Button("OTHER HILLS", help: "The next pattern")) brush = brush with { Seed = brush.Seed + 1 };
        Levels(terrain);
        Materials(terrain);
        Layers(terrain);
        Picture(terrain);
        Hand(terrain);
    }

    bool folding;
    int overlapsFrom;

    /// <summary>Hand edits kept apart from generated ground, and what becomes of those that lie over ground that is another now.</summary>
    void Hand(TerrainDocument terrain)
    {
        if (!ui.Section("HAND EDITS", help: "For ground that a generator makes: what is changed here is kept apart from it, in the terrain's folder hand/")) return;
        if (!terrain.HasHand)
        {
            ui.Paragraph("Kept in the ground itself: a generator would write over them.");
            if (ui.Button("KEEP THEM APART", help: "Begins the hand layer. The ground as it is in its files counts as generated; from here on every SAVE writes what differs from it"))
                Try(() => { terrain.StartHand(); say("hand edits are kept apart from the ground from now on", false); });
            return;
        }
        ui.Label($"{terrain.TilesByHand} tiles with hand edits");
        Try(() =>
        {
            if (terrain.Overlaps is not { } open) { ui.Label("looking for overlaps ..."); return; }
            if (open.Count == 0) ui.Label("none over ground generated anew");
            else
            {
                ui.Paragraph($"{open.Count} lie over ground that was generated anew. They stand as they were made until you say.", EditorUi.Amber);
                const int Page = 8;
                overlapsFrom = Math.Clamp(overlapsFrom, 0, (open.Count - 1) / Page * Page);
                for (int i = overlapsFrom; i < Math.Min(open.Count, overlapsFrom + Page); i++)
                {
                    var one = open[i];
                    if (ui.Item($"{one.TileX}_{one.TileZ}  {one.Count} {(one.Part == HandPart.Layer ? one.Layer : one.Part.ToString().ToLowerInvariant())}", chosen == one, help: one + ". Click: go there")) { chosen = one; Go(terrain, one); }
                }
                if (open.Count > Page)
                {
                    ui.Columns(2);
                    if (ui.Button("BEFORE", enabled: overlapsFrom > 0)) overlapsFrom -= Page;
                    if (ui.Button("NEXT", enabled: overlapsFrom + Page < open.Count)) overlapsFrom += Page;
                }
                (int X, int Z)[] tile = chosen is { } c && open.Contains(c) ? [(c.TileX, c.TileZ)] : null;
                Answers(tile != null ? $"tile {tile[0].X}_{tile[0].Z}" : "choose one above for its tile", tile, tile != null);
                Answers("all of them", null, true);
            }
            if (ui.Button(folding ? "FOLD: SURE?" : "FOLD INTO THE GROUND", folding, "For ground that is generated no more: the edits become the ground itself and the hand layer ends. Not undone", enabled: open.Count == 0))
            {
                if (!folding) { folding = true; return; }
                folding = false;
                say($"{terrain.Fold()} tiles with hand edits are the ground itself now", false);
            }
        });

        void Answers(string of, (int, int)[] tiles, bool enabled)
        {
            ui.Label(of);
            ui.Columns(3);
            if (ui.Button("KEEP", help: "The ground as it was made by hand, over the new ground", enabled: enabled)) Say(HandAnswer.Keep);
            if (ui.Button("CARRY", help: "Heights go up and down with the ground below them; everything else as with KEEP", enabled: enabled)) Say(HandAnswer.Carry);
            if (ui.Button("DROP", help: "The ground as it is generated now: these edits go", enabled: enabled)) Say(HandAnswer.Drop);

            void Say(HandAnswer answer)
            {
                folding = false;
                var step = terrain.Answer(answer, tiles);
                if (step != null) document.Changed(step);
                chosen = null;
                say($"{of}: {answer.ToString().ToLowerInvariant()}{(step == null ? ", nothing changed" : "")}", false);
            }
        }
    }
    HandOverlap? chosen;

    void Go(TerrainDocument terrain, in HandOverlap to)
    {
        float x = (to.X0 + to.X1) / 2, z = (to.Z0 + to.Z1) / 2;
        view.Frame((new(x, terrain.Has(x, z) && terrain.Terrain.TryHeight(x, z, out float height) ? height : 0, z), Math.Max(10, Math.Max(to.X1 - to.X0, to.Z1 - to.Z0))));
    }

    void Levels(TerrainDocument terrain)
    {
        if (!ui.Section("LEVELS", help: "Heights for PLATEAU and CLIFF, kept in terrain.json")) return;
        if (ui.Item("the nearest", float.IsNaN(level))) Take(float.NaN);
        foreach (float l in terrain.Settings.Levels) if (ui.Item($"{l:0.##} m", level == l)) Take(l);
        ui.Columns(3);
        ui.Number("terrain level", "", ref addedLevel, .05f, -9000, 9000, "0.00", help: "A height in metres");
        if (ui.Button("+ LEVEL")) Change(terrain.Settings.Materials, terrain.Settings.Levels.Append(addedLevel).Distinct().Order().ToArray());
        if (ui.Button("- LEVEL", enabled: terrain.Settings.Levels.Contains(level))) { Change(terrain.Settings.Materials, terrain.Settings.Levels.Where(l => l != level).ToArray()); level = float.NaN; }

        void Take(float l) { level = l; if (brush.Kind != BrushKind.Plateau) Use(BrushKind.Plateau); }
        void Change(TerrainMaterial[] materials, float[] levels) => document.Changed(terrain.Change(materials, levels));
    }

    void Materials(TerrainDocument terrain)
    {
        if (!ui.Section("MATERIALS", help: "Up to four in a tile; each is in terrain.json with its pictures and how many metres they cover")) return;
        var all = terrain.Settings.Materials;
        for (int i = 0; i < all.Length; i++)
            if (ui.Item(all[i].Name, material == all[i].Name, dot: string.IsNullOrEmpty(all[i].Albedo) ? TerrainRenderer.PlainColor(i) : null, help: all[i].Albedo ?? "no picture: drawn in one colour"))
            { material = all[i].Name; Use(BrushKind.Material); }
        ui.Text("terrain material", ref materialName, "name of a new one");
        ui.Text("terrain picture", ref materialPicture, "its picture, under the content");
        if (!ui.Button("+ MATERIAL", help: "Adds it to terrain.json; its normal map and scale are set there")) return;
        string name = materialName.Trim(), path = materialPicture.Trim().Replace('\\', '/');
        if (name.Length == 0 || all.Any(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) { say(name.Length == 0 ? "type its name first" : $"{name} is there already", true); return; }
        if (path.Length > 0 && !File.Exists(Path.Combine(project.Content, path))) { say($"no {path} under {project.Content}", true); return; }
        document.Changed(terrain.Change([.. all, new TerrainMaterial { Name = name, Albedo = path.Length > 0 ? path : null, Scale = 4 }], terrain.Settings.Levels));
        material = name; materialName = materialPicture = "";
        Use(BrushKind.Material);
    }

    void Layers(TerrainDocument terrain)
    {
        if (!ui.Section("LAYERS", help: "Grids the game declares in terrain.json")) return;
        if (terrain.Settings.Layers.Length == 0) ui.Label("none in terrain.json");
        if (terrain.Settings.Layers.Any(l => l.Shape == TerrainLayerSettings.Diagonals && !l.Derived)
            && ui.Button("FIT DIAGONALS", help: "Cuts every cell of the terrain along the diagonal that follows its ridges and valleys best"))
        {
            Try(() =>
            {
                var (changed, step) = terrain.FitDiagonals();
                int seated = document.Stroke(step);
                say($"{changed} cells cut the other way" + (seated > 0 ? $"; {seated} entities put back on the ground" : ""), false);
            });
        }
        foreach (var declared in terrain.Settings.Layers)
        {
            if (ui.Item($"{declared.Name}  ({declared.Cell:0.##} m{(declared.Derived ? ", baked" : "")})", layer == declared.Name && brush.Kind == BrushKind.Layer)) { layer = declared.Name; Use(BrushKind.Layer); }
            if (layer != declared.Name || brush.Kind != BrushKind.Layer) continue;
            var colours = Palette(declared);
            if (ui.Item("  0", value == 0, help: "Takes the paint off")) value = 0;
            foreach (var (name, number) in declared.Values ?? []) if (number != 0 && ui.Item($"  {number} {name}", value == number, dot: new Color(colours[number].R, colours[number].G, colours[number].B))) value = number;
            if (declared.Values is { Count: > 0 }) continue;
            float typed = value;
            if (ui.Number("terrain value", "value", ref typed, .1f, 0, 255, "0")) value = (byte)MathF.Round(typed);
        }
    }

    /// <summary>The colours a layer is shown in: each of its values one, 0 none. A value that has no name is grey.</summary>
    public static Color[] Palette(TerrainLayerSettings layer)
    {
        var colours = new Color[256];
        for (int i = 1; i < 256; i++) colours[i] = new Color((byte)(60 + i / 2), (byte)(60 + i / 2), (byte)(60 + i / 2), (byte)150);
        int at = 0;
        foreach (byte number in (layer.Values ?? []).Values.Order())
        {
            if (number == 0) continue;
            // (hues as far apart as they can be, however many there are)
            float hue = at++ * .618034f % 1 * 6;
            byte Part(float from) => (byte)(255 * Math.Clamp(MathF.Abs((hue + from) % 6 - 3) - 1, .12f, 1));
            colours[number] = new Color(Part(0), Part(4), Part(2), (byte)150);
        }
        return colours;
    }

    (Terrain, int) extentOf;
    (int, int, int, int)? extent;

    void Picture(TerrainDocument terrain)
    {
        if (!ui.Section("PICTURE", help: "The heights as a 16-bit grey PNG")) return;
        if (extentOf != (terrain.Terrain, terrain.AllTiles.Count)) (extentOf, extent) = ((terrain.Terrain, terrain.AllTiles.Count), TerrainImage.Extent(terrain.Settings, terrain.AllTiles));
        if (extent is var (_, _, width, height)) ui.Label($"the whole: {width} x {height} samples");
        ui.Text("terrain file", ref picture, "file.png, from the project's folder");
        ui.Columns(3);
        bool import = ui.Button("IMPORT", help: "Gives the terrain the heights of the picture, which is of the whole's size");
        bool export = ui.Button("EXPORT", help: "Writes the whole terrain as one picture");
        bool stamp = ui.Button("AS STAMP", help: "The picture is what STAMP lays down");
        if (stampName != null) ui.Label("stamp: " + stampName);
        if (!(import || export || stamp)) return;
        if (picture.Trim().Length == 0) { say("type the picture's file first", true); return; }
        string path = Path.Combine(project.Root, picture.Trim());
        Try(() =>
        {
            if (export)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
                File.WriteAllBytes(path, terrain.Export().Encode());
                say("wrote " + path, false);
                return;
            }
            var image = Runtime.PngImage.Load(path);
            if (stamp)
            {
                brush = brush with { Stamp = TerrainImage.Samples(image), StampWidth = image.Width };
                stampName = Path.GetFileName(path);
                Use(BrushKind.Stamp);
                return;
            }
            int seated = document.Stroke(terrain.Import(image));
            say($"heights of {Path.GetFileName(path)}" + (seated > 0 ? $"; {seated} entities put back on the ground" : ""), false);
        });
    }

    void NewTerrain()
    {
        ui.Number("new terrain size", "size (m)", ref size, 1, 1, 20000, "0", help: "The whole's side; the middle is at the origin");
        ui.Number("new terrain spacing", "spacing (m)", ref spacing, .01f, .05f, 50, "0.00", help: "From one height to the next");
        ui.Label("cells along a tile's side");
        ui.Columns(4);
        foreach (int n in new[] { 32, 64, 128, 256 }) if (ui.Button(n.ToString(), cells == n)) cells = n;
        // (an even number of tiles has its middle between them, at the origin)
        float tile = cells * spacing;
        int across = 2 * Math.Max(1, (int)MathF.Ceiling(size / (2 * tile) - 1e-4f));
        ui.Label($"{across} x {across} tiles, {across * tile:0.##} m");
        if (!ui.Button("NEW TERRAIN", help: "Flat ground at height 0, written with SAVE into the scene's folder")) return;
        if (across > 64) { say($"{across} x {across} tiles are too many: more cells a tile, or a wider spacing", true); return; }
        Try(() =>
        {
            var settings = new TerrainSettings
            {
                Spacing = spacing, Step = .01f, Base = -200, TileSamples = cells + 1, Materials = [new() { Name = "ground", Scale = 4 }],
                // (grids that nobody paints take no room)
                Layers =
                [
                    new() { Name = "Hole", Cell = spacing, Shape = TerrainLayerSettings.Holes, Values = new() { ["Covered"] = 3, ["Open"] = 12 } },
                    new() { Name = "Diagonal", Cell = spacing, Shape = TerrainLayerSettings.Diagonals, Values = new() { ["Other"] = 1 } },
                ],
            };
            settings.Detail = settings.SpacingMillimetres % 4 == 0 ? 4 : settings.SpacingMillimetres % 2 == 0 ? 2 : 0;
            document.NewTerrain(settings, across);
            say("flat ground: its levels, materials and brushes are on the right", false);
        });
    }
}
