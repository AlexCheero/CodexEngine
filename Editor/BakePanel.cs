using Microsoft.Xna.Framework;

namespace CodexEngine.Editor;

/// <summary>BAKE and PLAY HERE: runs the project's commands for the open scene, and shows over the foot of the view what the bake says.</summary>
public sealed class BakePanel
{
    const int Rows = 12;

    readonly EditorProject project;
    readonly EditorUi ui;
    readonly Action<string, bool> say;
    ProjectCommand bake;
    SceneDocument baking;
    /// <summary>Where the game is to start once the bake is done, or null.</summary>
    string playAt;
    /// <summary>Starts the game's command line, so that the editor can look into it.</summary>
    public Action<string> Starter;
    bool ended, shown;
    int lines;

    public BakePanel(EditorProject project, EditorUi ui, Action<string, bool> say) { this.project = project; this.ui = ui; this.say = say; }

    public bool Running => bake?.Running == true;
    /// <summary>How many bakes have ended.</summary>
    public int Done { get; private set; }

    /// <summary>What BAKE runs when the project names nothing: this program's own bake.</summary>
    string StockBake => $"\"{Environment.ProcessPath}\" --project \"{project.Root}\" --bake \"{{scene}}\"";

    /// <summary>The two buttons beside NEW. Returns what is to be done: 'b', 'p' or 0.</summary>
    public char Buttons(bool any)
    {
        char clicked = '\0';
        if (ui.Button(Running ? "BAKING" : "BAKE", Running, "Runs " + (project.Bake ?? "the stock bake") + " on the scene's files, as they are saved", enabled: any && !Running)) clicked = 'b';
        if (ui.Button("PLAY HERE", help: project.Play == null ? $"The project's {EditorProject.FileName} has no Play, the command that starts the game" : "Saves, bakes and runs " + project.Play, enabled: any && !Running && project.Play != null)) clicked = 'p';
        return clicked;
    }

    /// <param name="at">Where the view stands, as --at takes it.</param>
    /// <param name="play">The game is started when the bake went well.</param>
    public void Start(SceneDocument document, string at, bool play)
    {
        bake?.Dispose();
        bake = null;
        baking = document; playAt = play ? at : null;
        ended = false; shown = true; lines = 0;
        bake = ProjectCommand.Start(ProjectCommand.Fill(project.Bake ?? StockBake, document.Key, at), project.Root, read: true);
        say(document.Dirty ? $"baking {document.Key} as it is in its files: what is not saved is not in it" : "baking " + document.Key, document.Dirty);
    }

    /// <summary>Once a frame: a bake that has ended is taken up.</summary>
    public void Update()
    {
        if (bake == null || bake.Running || ended) return;
        ended = true;
        Done++;
        if (!bake.Succeeded) { say($"{baking.Key}: the bake ended with {bake.ExitCode}, its output is below the view", true); return; }
        int tiles = baking.Terrain?.ReadDerived() ?? 0;
        say($"baked {baking.Key}{(tiles > 0 ? $"; the layers it writes are another in {tiles} tiles" : "")}", false);
        if (playAt == null) return;
        string line = ProjectCommand.Fill(project.Play, baking.Key, playAt);
        if (Starter != null) Starter(line);
        else using (ProjectCommand.Start(line, project.Root, read: false)) say("started " + line, false);
    }

    /// <summary>The part of the view it covers; empty when it is closed.</summary>
    public Rectangle Area(Rectangle view)
    {
        if (!shown || bake == null) return Rectangle.Empty;
        int height = Math.Min(view.Height / 2, ui.Row * (Rows + 2));
        return new(view.X, view.Bottom - height, view.Width, height);
    }

    public void Draw(Rectangle view)
    {
        if (Area(view) is not { Height: > 0 } at) return;
        var text = bake.Lines;
        int head = ui.Row + 14;
        ui.BeginPanel("bake head", new Rectangle(at.X, at.Y, at.Width, head));
        bool bad = ended && !bake.Succeeded;
        ui.Section($"BAKE OF {baking.Key}: {(bake.Running ? "at work" : bad ? $"ended with {bake.ExitCode}" : "done")}", bad ? EditorUi.Red : bake.Running ? EditorUi.Amber : null, bake.Line, bake.Running ? [('x', "Stops the bake")] : [('x', "Closes this")], out char sign);
        ui.EndPanel();
        ui.BeginPanel("bake output", new Rectangle(at.X, at.Y + head, at.Width, at.Height - head));
        foreach (string line in text) if (!ui.SkipRow()) ui.Label(line.Replace('\t', ' '), bad ? EditorUi.Ink : null);
        // (it goes along with what is new)
        if (text.Length != lines) ui.ScrollHere();
        lines = text.Length;
        ui.EndPanel();
        if (sign != 'x') return;
        if (bake.Running) bake.Stop(); else shown = false;
    }
}
