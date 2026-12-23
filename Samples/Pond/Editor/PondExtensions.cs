using System.Numerics;
using CodexEngine.Diagnostics;
using CodexEngine.Dynamics;
using CodexEngine.EditorApi;
using CodexEngine.Runtime.Entities;

namespace PondSample.Editor;

// One of each kind of extension, all small: what a game's own look like.

/// <summary>A panel beside the open scene that puts a pile of crates at the selected entity, with settings kept between runs.</summary>
[EditorExtension(Name = "Pile of crates", Help = "Puts crates in a pile where the selected entity stands")]
public sealed class PilePanel : EditorPanel
{
    public sealed class Settings
    {
        public float Rows { get; set; } = 3;
        public float Gap { get; set; } = .04f;
        public bool Turned { get; set; } = true;
    }

    const float Side = .8f;
    Settings settings;

    public override bool Beside => true;

    public override void Draw(IEditor editor, IEditorControls ui)
    {
        settings ??= editor.Kept<Settings>("pile");
        if (editor.Document is not { IsScene: true } scene) { ui.Label("Open a scene"); return; }
        float rows = settings.Rows, gap = settings.Gap;
        bool turned = settings.Turned;
        bool changed = ui.Number("Rows", ref rows, 1, 8, 1, "How many crates the lowest row has");
        changed |= ui.Number("Gap", ref gap, 0, .5f, .01f);
        changed |= ui.Toggle("Turned a little", ref turned);
        if (changed)
        {
            settings.Rows = MathF.Round(rows); settings.Gap = gap; settings.Turned = turned;
            editor.Keep("pile", settings);
        }
        bool can = scene.Selected != 0 && scene.World.Have<WorldTransform>(scene.Selected);
        if (ui.Button("PILE THEM UP", "At the selected entity's place", enabled: can)) Pile(editor, scene);
    }

    void Pile(IEditor editor, IEditorDocument scene)
    {
        var at = scene.World.Get<WorldTransform>(scene.Selected);
        int made = 0;
        for (int row = 0; row < (int)settings.Rows; row++)
            for (int i = 0; i < (int)settings.Rows - row; i++)
            {
                int crate = scene.Add(scene.Root, "Crate");
                if (crate == 0) return;
                float along = (i + row * .5f - (settings.Rows - 1) * .5f) * (Side + settings.Gap);
                // (numbers that look chosen by hand and are the same each time)
                float turn = settings.Turned ? .12f * MathF.Sin(17 * row + 5 * i) : 0;
                scene.Set(crate, new LocalTransform
                {
                    Position = at.Position + Vector3.Transform(new(along, Side * (row + .5f) + .01f * (row + 1), 0), at.Rotation),
                    Rotation = Quaternion.Normalize(at.Rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitY, turn)), Scale = 1,
                });
                made++;
            }
        editor.Say($"{made} crates");
    }
}

/// <summary>Over a door's fields: a button for each way, and what is wrong with it.</summary>
[EditorExtension]
public sealed class DoorInspector : ComponentInspector<Door>
{
    static readonly DebugColor Bad = new(240, 120, 90);

    public override bool Draw(IEditor editor, IEditorControls ui, int entity, ref Door door)
    {
        bool changed = false;
        ui.Columns(3);
        foreach (int angle in Angles)
            if (ui.Button($"{angle} deg", on: door.OpenAngle == angle)) { door.OpenAngle = angle; changed = true; }
        var world = editor.Document.World;
        if (!world.Have<HingeJoint>(entity)) ui.Paragraph("It needs a HingeJoint beside it to move.", Bad);
        else if (world.Get<HingeJoint>(entity) is var hinge && (door.OpenAngle < hinge.Min || door.OpenAngle > hinge.Max)) ui.Paragraph($"Its hinge stops at {hinge.Min:0} and {hinge.Max:0} degrees.", Bad);
        return changed;
    }
    static readonly int[] Angles = [-95, 95, 60];
}

/// <summary>Where the walker starts and which way they look: the entity has no mesh to see.</summary>
[EditorExtension]
public sealed class SpawnPointGizmo : ViewGizmo<SpawnPoint>
{
    public override void Draw(IEditor editor, DebugShapes shapes, int entity, in SpawnPoint value, bool selected)
    {
        ref readonly var at = ref editor.Document.World.Get<WorldTransform>(entity);
        var color = selected ? new DebugColor(255, 200, 90) : new DebugColor(120, 210, 255);
        shapes.AddCapsule(at.Position + new Vector3(0, .3f, 0), at.Position + new Vector3(0, 1.5f, 0), .3f, color);
        var eyes = at.Position + new Vector3(0, 1.65f, 0);
        shapes.AddArrow(eyes, eyes + Vector3.Transform(-Vector3.UnitZ, at.Rotation) * .9f, color);
    }
}

public static class PondCommands
{
    /// <summary>Under TOOLS: looks for what would make the scene unplayable.</summary>
    [EditorCommand("Check the open scene", Help = "One start, and a hinge at every door")]
    public static void Check(IEditor editor)
    {
        if (editor.Document is not { IsScene: true } scene) { editor.Say("Open a scene first", bad: true); return; }
        int starts = 0;
        foreach (int id in scene.All())
        {
            if (scene.World.Have<SpawnPoint>(id)) starts++;
            if (!scene.World.Have<Door>(id) || scene.World.Have<HingeJoint>(id)) continue;
            scene.Select(id);
            editor.Say($"{scene.TitleOf(id)} is a door without a hinge", bad: true);
            return;
        }
        if (starts == 1) editor.Say("The scene is in order"); else editor.Say($"The scene has {starts} places to start; it needs one", bad: true);
    }
}
