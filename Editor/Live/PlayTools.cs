using System.Text.Json.Nodes;
using CodexEngine.Runtime.Entities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace CodexEngine.Editor;

/// <summary>The game started from the editor, as the window has it: the buttons at its foot, their keys, and the two views that look into the game.</summary>
public sealed class PlayTools : IDisposable
{
    readonly EditorProject project;
    readonly EditorUi ui;
    readonly Action<string, bool> say;
    public readonly PlaySession Session;
    public readonly LiveView Live;
    public readonly ProfilerView Profiler;
    /// <summary>The scene the view is at, for the game's command line.</summary>
    public Func<(string Scene, string At)?> Here;

    public PlayTools(GraphicsDevice gpu, EditorProject project, EditorUi ui, Inspector inspector, Action<string, bool> say, Action<JsonObject, ComponentType, object, char> keep)
    {
        this.project = project; this.ui = ui; this.say = say;
        Session = new PlaySession(project.Root, project.LiveState, say);
        Live = new LiveView(gpu, project, ui, inspector, Session, say, keep);
        Profiler = new ProfilerView(project, ui, Session, say);
    }

    /// <summary>A command of the project with the scene that is shown filled in; null, and said, when it wants one and none is.</summary>
    string Line(string command, string name)
    {
        if (command == null) { say($"the project's {EditorProject.FileName} has no {name} (Docs/PlayInEditor.md)", true); return null; }
        if (!command.Contains("{scene}") && !command.Contains("{at}")) return command;
        if (Here() is { } here) return ProjectCommand.Fill(command, here.Scene, here.At);
        say("the game is started in a scene: open one in SCENES first", true);
        return null;
    }

    bool Try(Action what)
    {
        try { what(); return true; }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException) { say(e.Message, true); return false; }
    }

    /// <summary>Starts a command line that is ready, as PLAY HERE has it after its bake. The first time the game is built before.</summary>
    public void Start(string line) => Try(() => Session.Play(line, project.Rebuild));
    public void Watch() { if (Line(project.Watch, "Watch") is { } line) Try(() => Session.Start(line, watch: true)); }

    void Play()
    {
        if (!Session.Running && Session.Phase != PlayPhase.Building) { if (Line(project.Play, "Play") is { } line) Start(line); }
        else if (Session.Paused) Session.Play();
        else if (Session.Linked) Session.Pause();
    }

    public void Reload()
    {
        // (as it was started; the first time, as PLAY does)
        string line = Session.Started ?? Line(project.Play, "Play");
        if (line != null) Try(() => Session.Restart(project.Rebuild, line));
    }

    public void Update(bool profiling) { Try(Session.Update); Profiler.Update(profiling); }

    /// <summary>The keys that work in every view; 'l' or 'p' when one of its own is to be shown.</summary>
    public char Shortcuts(EditorInput input)
    {
        if (input.Pressed(Keys.F5)) { if (input.Shift) Session.Stop(); else if (input.Ctrl) Reload(); else if (!Session.Running || Session.Paused) Play(); }
        if (input.Pressed(Keys.F6) && Session.Linked) { if (Session.Paused) Session.Play(); else Session.Pause(); }
        if (input.Pressed(Keys.F10) && Session.Linked) Session.Step(input.Shift ? 10 : 1);
        return input.Pressed(Keys.F7) ? 'l' : input.Pressed(Keys.F8) ? 'p' : '\0';
    }

    public int Width => ui.Letter * 63;

    /// <summary>The buttons at the right of the status bar. Returns as <see cref="Shortcuts"/> does.</summary>
    public char Buttons(Rectangle at, bool live, bool profiler)
    {
        char to = '\0';
        ui.BeginPanel("play", at, EditorUi.Edge);
        ui.Columns(7);
        bool on = Session.Running, building = Session.Phase == PlayPhase.Building;
        string word = building ? "BUILDS" : !on ? "PLAY" : Session.Phase == PlayPhase.Closing ? "ENDS" : !Session.Linked ? "STARTS" : Session.Silent > 0 ? "SILENT" : Session.Paused ? "GO ON" : "PLAYS";
        if (ui.Button(word, on, on ? Session.Paused ? "Goes on (F5, F6)" : "The game runs" : project.Play == null ? $"The project's {EditorProject.FileName} has no Play" : project.Rebuild != null ? "Starts the game, in the scene that is open (F5). The first time it is built before" : "Starts the game, in the scene that is open (F5)",
            Session.Silent > 0 ? EditorUi.Red : null, enabled: !on && !building || Session.Linked && Session.Paused)) Play();
        if (ui.Button("BUILD", building, project.IsBundle ? "This copy comes built: GET THE LATEST in CodexHub brings a newer game" : project.Rebuild == null ? $"The project's {EditorProject.FileName} has no Rebuild, the command that builds the game" : on ? "STOP the game first, or RELOAD in LIVE" : "Builds the game with the code as it is now",
            enabled: project.Rebuild != null && !on && !building)) Try(() => Session.Build(project.Rebuild));
        if (ui.Button("PAUSE", Session.Paused, "Holds the game's time (F6)", enabled: Session.Linked)) { if (Session.Paused) Session.Play(); else Session.Pause(); }
        if (ui.Button("STEP", help: "One tick, then paused (F10; Shift: ten)", enabled: Session.Linked)) Session.Step();
        if (ui.Button("STOP", help: "Ends the game (Shift+F5); again: at once", enabled: on || building)) Session.Stop();
        if (ui.Button("LIVE", live, live ? "Back to the prefabs (F7)" : "The running game's entities, output and console (F7)")) to = 'l';
        if (ui.Button("PROFILER", profiler, profiler ? "Back to the prefabs (F8)" : "What its frames, systems and passes take (F8)")) to = 'p';
        ui.EndPanel();
        return to;
    }

    /// <summary>Files of the content were written: a running game that has no watch of its own is told.</summary>
    public void Wrote(IEnumerable<string> paths)
    {
        if (!Session.Linked) return;
        foreach (string path in paths) if (!path.StartsWith("..") && !Path.IsPathRooted(path)) Session.Ask("asset", new JsonObject { ["path"] = path.Replace('\\', '/') });
    }

    public void Dispose() { Live.Dispose(); Session.Dispose(); }
}
