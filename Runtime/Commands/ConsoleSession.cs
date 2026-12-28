namespace CodexEngine.Commands;

/// <summary>
/// What a console holds between frames: the lines said, the one being typed, the history, the completions, the scroll. A view
/// (<c>CodexEngine.Rendering.ConsoleView</c>) feeds it keys and draws it; the words "clear" and "cls" empty it. The game calls
/// <see cref="AfterTick"/> after every tick for the answers that waited for one.
/// </summary>
public sealed class ConsoleSession
{
    public readonly ConsoleCommands Commands;
    readonly List<string> output = new(), history = new(), replies = new();
    int historyAt, completionAt;
    List<string> completions;
    string completedFrom;
    bool scripted;

    /// <summary>The most lines kept.</summary>
    public int Most = 2000;
    /// <summary>The line being typed.</summary>
    public string Line = "";
    /// <summary>How many lines back from the newest the view stands.</summary>
    public int Scroll { get; private set; }
    /// <summary>No tick runs now: a command that waits for one says <see cref="PausedNote"/>.</summary>
    public bool Paused;
    public string PausedNote = "(paused: it applies when the game resumes)";
    /// <summary>Counts every change of <see cref="Output"/>: a view wraps the lines again only then.</summary>
    public int Changes { get; private set; }
    public IReadOnlyList<string> Output => output;

    public ConsoleSession(ConsoleCommands commands, string greeting = "console: help lists the commands")
    {
        Commands = commands;
        if (greeting != null) output.Add(greeting);
    }

    void Said() { Changes++; if (output.Count > Most) output.RemoveRange(0, output.Count - Most); }

    /// <summary>Told every line said, as it is said: the editor's link shows them (Docs/PlayInEditor.md).</summary>
    public Action<string> Listener;

    void Put(string line) { output.Add(line); Listener?.Invoke(line); }

    /// <summary>A line of the game's own.</summary>
    public void Say(string line) { Put(line); Said(); }

    /// <summary>Lines run as if typed, for a run nobody types in: each and its answers also go to <paramref name="echo"/>, a waiting
    /// answer when its tick has run. Once a session.</summary>
    public void RunScripted(IEnumerable<string> lines, Action<string> echo)
    {
        if (scripted) return;
        scripted = true;
        this.echo = echo;
        foreach (var l in lines)
        {
            var text = l.Trim();
            if (text.Length == 0) continue;
            Put("> " + text);
            echo($"console> {text}");
            foreach (var o in Commands.Run(text)) { Put(o); echo("  " + o); }
        }
        Said();
    }
    Action<string> echo;

    /// <summary>After every tick: the answers it finished. Allocates nothing when none waits.</summary>
    public void AfterTick()
    {
        if (Commands.Pending == 0) return;
        replies.Clear();
        Commands.Collect(replies);
        if (replies.Count == 0) return;
        foreach (var r in replies) { Put(r); echo?.Invoke("  " + r); }
        Said();
    }

    public void Type(char c) { Line += c; completions = null; }
    public void Backspace() { if (Line.Length > 0) Line = Line[..^1]; completions = null; }

    /// <summary>Enter: runs the line.</summary>
    public void Submit()
    {
        var text = Line.Trim();
        Line = ""; completions = null; Scroll = 0;
        if (text.Length > 0) Enter(text);
    }

    void Enter(string text)
    {
        Scroll = 0;
        if (history.Count == 0 || history[^1] != text) history.Add(text);
        historyAt = history.Count;
        Run(text);
    }

    /// <summary>A said line picked (a double click): what it offers is run, or begun in the line being typed. False: it offers nothing.</summary>
    public bool Pick(string said)
    {
        if (Commands.Offered(said) is not { } offer) return false;
        if (offer.Whole) Enter(offer.Line);
        else { Line = offer.Line + " "; completions = null; }
        return true;
    }

    /// <summary>Runs a line that was not typed here (the editor's): said and answered as the others; the one being typed and the history stay.</summary>
    public void Run(string text)
    {
        Put("> " + text);
        if (text is "clear" or "cls") output.Clear();
        else
        {
            int before = Commands.Pending;
            foreach (string line in Commands.Run(text)) Put(line);
            if (Paused && Commands.Pending > before) Put(PausedNote);
        }
        Said();
    }

    /// <summary>The line before (-1) or after (+1) in the history; past the newest an empty one.</summary>
    public void Recall(int step)
    {
        if (history.Count == 0) return;
        historyAt = Math.Clamp(historyAt + step, 0, history.Count);
        Line = historyAt < history.Count ? history[historyAt] : "";
        completions = null;
    }

    /// <summary>Back (+) or on (-) by lines.</summary>
    /// <param name="most">The farthest back a view that wraps the lines can stand, in its rows; without one, the oldest line.</param>
    public void ScrollBy(int lines, int most = -1) => Scroll = Math.Clamp(Scroll + lines, 0, most >= 0 ? most : Math.Max(0, output.Count - 1));

    /// <summary>Tab: the only way the line can go on, or the next of several (listed the first time, a line each).</summary>
    public void Complete()
    {
        if (completions == null) { completedFrom = Line; completions = Commands.Complete(Line); completionAt = -1; }
        if (completions.Count == 1) { Line = completions[0] + " "; completions = null; }
        else if (completions.Count > 1)
        {
            if (completionAt < 0)
            {
                foreach (string whole in completions.Take(40)) Put(Commands.Offer("  " + whole, Commands.Find(whole)?.Forms().FirstOrDefault() ?? whole));
                if (completions.Count > 40) Put($"  ... ({completions.Count})");
                Said();
            }
            completionAt = (completionAt + 1) % completions.Count;
            Line = completions[completionAt];
        }
        else Line = completedFrom;
    }
}
