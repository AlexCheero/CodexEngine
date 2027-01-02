using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using CodexEngine.DevLink;

namespace CodexEngine.Editor;

/// <summary>What the game the editor started is doing.</summary>
public enum PlayPhase { Stopped, Starting, Linked, KeepingState, Closing, Building }

/// <summary>
/// The game as a process of its own, started by the editor, and the link to it (Docs/PlayInEditor.md). It is asked once a frame
/// (<see cref="Update"/>) and never waits: the pipe is read and written by tasks, so a game that hangs or dies leaves the editor as it is.
/// </summary>
public sealed class PlaySession : IDisposable
{
    readonly string root, statePath;
    readonly Action<string, bool> say;
    ProjectCommand game, build;
    CancellationTokenSource connecting;
    DevLinkChannel channel;
    /// <summary>Put by the task that connects, taken up by <see cref="Update"/>.</summary>
    volatile DevLinkChannel made;
    volatile string refused;
    readonly Dictionary<long, (Action<JsonObject> Then, long At)> asked = new();
    long lastId, lastHeard, lastPing, killAt, startedAt, stateBy;
    (string Line, bool Restore, bool Build)? next;
    string lastLine, rebuild;
    /// <summary>The run's pipe and token: a game that <c>dotnet watch</c> starts again listens on the same.</summary>
    (string Pipe, string Token) secret;
    bool stateKept, warned, watching;
    /// <summary>This editor has built the game; until then nobody knows whether its program is as the code is.</summary>
    bool built;
    /// <summary>The build under way starts nothing when it is done.</summary>
    bool only;

    /// <summary>The command the game was started with last, or null.</summary>
    public string Started => lastLine;
    public PlayPhase Phase { get; private set; }
    /// <summary>The game's process is there.</summary>
    public bool Running => game?.Running == true;
    public bool Linked => channel != null;
    /// <summary>The game has not answered for this many seconds; 0 while it does.</summary>
    public double Silent { get; private set; }
    public bool Paused { get; private set; }
    public float Scale { get; private set; } = 1;
    public long Ticks { get; private set; }
    /// <summary>The worlds it shows, and what else it can do.</summary>
    public IReadOnlyList<string> Worlds { get; private set; } = [];
    public bool HasConsole { get; private set; }
    public bool KeepsState { get; private set; }
    /// <summary>Counts the links made: what was read over an earlier one is worth nothing.</summary>
    public int Generation { get; private set; }
    /// <summary>The program whose output is shown: the build while there is one, else the game, also after its end.</summary>
    public ProjectCommand Shown => Phase == PlayPhase.Building || build is { Running: false, Succeeded: false } ? build : game ?? build;
    /// <summary>What the game sent besides answers: an entity watched, a report of the profiler, a line, an entity picked there.</summary>
    public event Action<string, JsonObject> Told;

    public PlaySession(string root, string statePath, Action<string, bool> say) { this.root = root; this.statePath = statePath; this.say = say; }

    // ---------------------------------------------------------------- starting and stopping
    /// <summary>Starts the game's command; one that runs is ended first.</summary>
    /// <param name="restore">It takes over the state kept last.</param>
    /// <param name="watch">The line is a <c>dotnet watch</c>, which stays when the game ends and may start it again.</param>
    public void Start(string line, bool restore = false, bool watch = false)
    {
        if (Running || Phase == PlayPhase.Building) { next = (line, restore, false); nextWatches = watch; Stop(); return; }
        Drop();
        game?.Dispose(); game = null;
        build?.Dispose(); build = null;
        // (128 bits for the name nobody can guess, 256 for the token: handed over in the environment, which only this user's programs can read)
        string pipe = "codex-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)), token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        game = DotNetCommand.Start(line, root, read: true, new Dictionary<string, string>
        {
            [DevLinkWire.PipeVariable] = pipe, [DevLinkWire.TokenVariable] = token, [DevLinkWire.StateVariable] = statePath, [DevLinkWire.RestoreVariable] = restore ? "1" : "0",
        });
        secret = (pipe, token);
        lastLine = line;
        watching = watch; nextWatches = false;
        stateKept = warned = false;
        killAt = 0;
        startedAt = Environment.TickCount64;
        Phase = PlayPhase.Starting;
        Link();
        say("started " + line, false);
    }
    bool nextWatches;

    /// <summary>Tries to reach the game until it listens.</summary>
    void Link()
    {
        connecting = new CancellationTokenSource();
        var (stop, its, (pipe, token)) = (connecting.Token, game, secret);
        Task.Run(() => Connect(pipe, token, its, stop));
    }

    async Task Connect(string name, string token, ProjectCommand its, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested && its.Running)
        {
            var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await pipe.ConnectAsync(500, stop).ConfigureAwait(false);
                await pipe.WriteAsync(DevLinkWire.Pack(new JsonObject { ["type"] = "hello", ["version"] = DevLinkWire.Version, ["token"] = token }), stop).ConfigureAwait(false);
                var (first, _) = await DevLinkWire.Read(pipe, DevLinkWire.MostHello, stop).ConfigureAwait(false);
                if (first?["type"]?.GetValue<string>() == "welcome")
                {
                    var fresh = new DevLinkChannel(pipe, DevLinkWire.MostToEditor);
                    made = fresh;
                    // (stopped meanwhile: nobody takes it up)
                    if (stop.IsCancellationRequested) fresh.Dispose();
                    return;
                }
                if (first?["why"]?.GetValue<string>() is { } why) { refused = why; pipe.Dispose(); return; }
            }
            catch (TimeoutException) { }
            catch (OperationCanceledException) { pipe.Dispose(); return; }
            catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or ObjectDisposedException) { try { await Task.Delay(200, stop).ConfigureAwait(false); } catch (OperationCanceledException) { } }
            catch (UnauthorizedAccessException) { refused = "the pipe belongs to another user"; pipe.Dispose(); return; }
            pipe.Dispose();
        }
    }

    /// <summary>Asks the game to end, and ends it when it does not within a few seconds or is told a second time.</summary>
    public void Stop()
    {
        if (Phase == PlayPhase.Building) { build.Stop(); return; }
        if (!Running) return;
        if (killAt != 0 || channel == null) { game.Stop(); killAt = long.MaxValue; }
        else { Ask("quit"); killAt = Environment.TickCount64 + (watching ? 1500 : 5000); }
        Phase = PlayPhase.Closing;
    }

    /// <summary>Starts the game, the first time since the editor was opened after building it: the code may be another since (git pull), and on a new PC there is no game yet.</summary>
    /// <param name="build">The command that builds it, or null: it is only started.</param>
    public void Play(string line, string build)
    {
        // (asked for while it is built: it starts there when that is done)
        if (Phase == PlayPhase.Building) { next = (line, false, false); nextWatches = only = false; return; }
        if (build == null || built || Running) { Start(line); return; }
        (rebuild, lastLine) = (build, line);
        (next, watching, nextWatches) = (null, false, false);
        After(line, false, true);
    }

    /// <summary>Builds the game and starts nothing.</summary>
    public void Build(string build)
    {
        if (Phase == PlayPhase.Building) return;
        if (Running) { say("the game runs: STOP it first, or RELOAD in LIVE, which goes on where it was", true); return; }
        rebuild = build;
        next = null;
        After(lastLine, stateKept, true);
        only = true;
    }

    /// <summary>
    /// The dependable way to new code: the game's state is kept, the game ended, <paramref name="rebuild"/> run, and the game started
    /// again with the state. Without the command it is only started again. After a build that failed, this goes on from there.
    /// </summary>
    public void Restart(string rebuild, string line = null)
    {
        if (Phase is PlayPhase.Building or PlayPhase.KeepingState) return;
        line ??= lastLine;
        if (line == null) return;
        lastLine = line;
        this.rebuild = rebuild;
        if (!Running) { After(line, stateKept, rebuild != null); return; }
        if (!Linked || !KeepsState) { say(Linked ? "the game does not carry its state over: it starts from the beginning" : "no link to the game: it starts from the beginning", true); next = (line, false, rebuild != null); Stop(); return; }
        Phase = PlayPhase.KeepingState;
        stateBy = Environment.TickCount64 + 30000;
        Ask("state", null, reply =>
        {
            if (Phase != PlayPhase.KeepingState) return;
            stateKept = reply["error"] == null;
            say(stateKept ? $"the game's state is kept ({reply["said"]})" : $"the game's state could not be kept: {reply["error"]}", !stateKept);
            next = (line, stateKept, rebuild != null);
            Stop();
        });
    }

    void After(string line, bool restore, bool building)
    {
        if (!building) { Start(line, restore, nextWatches || watching && line == lastLine); return; }
        build?.Dispose();
        stateKept = restore;
        only = false;
        build = DotNetCommand.Start(rebuild, root, read: true);
        Phase = PlayPhase.Building;
        say(build.Preparing ? "there is no .NET SDK on this PC yet: getting it, then building. Once, some minutes; LIVE shows it" : "building: " + rebuild, false);
    }

    // ---------------------------------------------------------------- once a frame
    public void Update()
    {
        long now = Environment.TickCount64;
        if (made is { } fresh) { made = null; TakeUp(fresh); }
        if (refused is { } why) { refused = null; say("no link to the game: " + why, true); warned = true; }
        if (channel != null) Hear(now);
        if (Phase == PlayPhase.Starting && game.Preparing) startedAt = now;
        if (Phase == PlayPhase.Starting && !warned && now - startedAt > 20000)
        {
            warned = true;
            say("the game runs, but opens no link: it needs DevLinkServer.FromEditor and a build with -p:CodexDevLink=true (Docs/PlayInEditor.md)", true);
        }
        if (Phase == PlayPhase.KeepingState && now > stateBy && Running) { say("the game does not answer: it is started again without its state", true); next = (lastLine, false, rebuild != null); killAt = 1; Stop(); }
        if (Phase == PlayPhase.Closing && killAt != 0 && now > killAt && Running) { killAt = long.MaxValue; if (!watching) say("the game did not end by itself: it was ended", true); game.Stop(); }
        if (Phase == PlayPhase.Building)
        {
            if (build.Running) return;
            Phase = PlayPhase.Stopped;
            if (!build.Succeeded) { next = null; say($"the build ended with {build.ExitCode}: its output is in LIVE. Mend it and try again{(stateKept ? ", the state is kept" : "")}", true); return; }
            built = true;
            if (only) { only = false; say("the game is built", false); return; }
            if (next is { } instead) { next = null; Start(instead.Line, instead.Restore, nextWatches); } else Start(lastLine, stateKept, watching);
            return;
        }
        if (game == null || game.Running || Phase == PlayPhase.Stopped) return;
        // (it has ended)
        bool meant = Phase == PlayPhase.Closing;
        if (channel != null) Hear(now);
        Drop();
        Phase = PlayPhase.Stopped;
        killAt = 0;
        if (next is { } then) { next = null; After(then.Line, then.Restore, then.Build); return; }
        say(meant || game.Succeeded ? "the game has ended" : $"the game ended with {game.ExitCode}: its last words are in LIVE", !meant && !game.Succeeded);
    }

    void TakeUp(DevLinkChannel fresh)
    {
        if (!Running || channel != null) { fresh.Dispose(); return; }
        channel = fresh;
        Generation++;
        asked.Clear();
        (lastHeard, lastPing) = (Environment.TickCount64, 0);
        if (Phase == PlayPhase.Starting) Phase = PlayPhase.Linked;
        Worlds = [];
        About();
        say("linked to the game", false);
    }

    void About() => Ask("about", null, reply =>
    {
        Worlds = (reply["worlds"] as JsonArray)?.Select(w => w["name"].GetValue<string>()).ToArray() ?? [];
        HasConsole = reply["console"]?.GetValue<bool>() == true;
        KeepsState = reply["state"]?.GetValue<bool>() == true;
    });

    void Hear(long now)
    {
        long began = Stopwatch.GetTimestamp();
        while (channel.TryTake(out var message))
        {
            lastHeard = now;
            // (what is wrong in a message is said, and no reason to stop)
            try { Take(message); }
            catch (Exception e) when (e is InvalidOperationException or FormatException or InvalidDataException or NullReferenceException or ArgumentException or KeyNotFoundException or System.Text.Json.JsonException) { say("from the game: " + e.Message, true); }
            if (channel == null) return;
            if (Stopwatch.GetElapsedTime(began).TotalMilliseconds > 6) break;
        }
        if (!channel.Open)
        {
            if (channel.Trouble is { } trouble) say("the link to the game is closed: " + trouble, true);
            Drop();
            if (Phase is PlayPhase.Linked or PlayPhase.KeepingState && Running)
            {
                // (it is ending, or dotnet watch starts it anew)
                Phase = PlayPhase.Starting;
                warned = true;
                Link();
            }
            return;
        }
        if (now - lastPing > 1000)
        {
            lastPing = now;
            // (a world made after the link: a level that was loaded)
            if (Worlds.Count == 0) About(); else Ask("ping");
        }
        Silent = now - lastHeard > 3000 ? (now - lastHeard) / 1000.0 : 0;
    }

    void Take(JsonObject message)
    {
        string type = message["type"].GetValue<string>();
        switch (type)
        {
            case "reply":
                if (message["re"]?.GetValue<long>() is not { } id || !asked.Remove(id, out var one)) return;
                if (one.Then != null) one.Then(message);
                else if (message["error"]?.GetValue<string>() is { } wrong) say("the game: " + wrong, true);
                return;
            case "play":
                Paused = message["paused"].GetValue<bool>(); Scale = message["scale"].GetValue<float>(); Ticks = message["ticks"].GetValue<long>();
                return;
            case "code":
                if (message["error"]?.GetValue<string>() is { } trouble) say("changed code is in the game, which could not take it up: " + trouble.Split('\n')[0], true);
                else say($"changed code is in the running game ({(message["types"] as JsonArray)?.Count ?? 0} types)", false);
                return;
        }
        Told?.Invoke(type, message);
    }

    // ---------------------------------------------------------------- asking
    /// <summary>Asks the game for something. The answer comes in a later <see cref="Update"/>, with "error" when it could not be done; without <paramref name="then"/> an error is said.</summary>
    public long Ask(string what, JsonObject with = null, Action<JsonObject> then = null)
    {
        if (channel == null) return 0;
        var message = with ?? new JsonObject();
        message["do"] = what;
        message["id"] = ++lastId;
        if (channel.Send(message)) asked[lastId] = (then, Environment.TickCount64);
        return lastId;
    }

    /// <summary>How much was asked and not answered yet: a view that asks again and again waits while the game lags.</summary>
    public int Waiting => asked.Count;

    public void Play() { Paused = false; Ask("play"); }
    public void Pause() { Paused = true; Ask("pause"); }
    public void Step(int ticks = 1) { Paused = true; Ask("step", new JsonObject { ["ticks"] = ticks }); }
    public void SetScale(float scale) { Scale = scale; Ask("scale", new JsonObject { ["scale"] = scale }); }

    /// <summary>Lets go of the link, not of the game.</summary>
    void Drop()
    {
        connecting?.Cancel(); connecting?.Dispose(); connecting = null;
        channel?.Dispose(); channel = null;
        made?.Dispose(); made = null;
        asked.Clear();
        Silent = 0; Paused = false; Scale = 1; Worlds = [];
        HasConsole = KeepsState = false;
    }

    /// <summary>The editor closes: the game runs on, as it does without it.</summary>
    public void Dispose() { Drop(); if (build?.Running == true) build.Stop(); build?.Dispose(); game?.Dispose(); }
}
