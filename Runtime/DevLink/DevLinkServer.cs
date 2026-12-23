using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexECS;
using CodexEngine.Commands;
using CodexEngine.Diagnostics;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.DevLink;

/// <summary>
/// The game's end of the link to the editor that started it (Docs/PlayInEditor.md): the editor pauses and steps it, reads and changes its
/// entities, runs console commands and sees what its frames take. <see cref="FromEditor"/> gives one only in a build made with the link in
/// it (MSBuild property CodexDevLink) that the editor started with a token; else null, and the game's calls on it are one test each.
/// Everything asked for is done inside <see cref="Pump"/>, which the game calls between ticks on the thread that owns its worlds: a
/// change never falls into the middle of a tick. With no editor on the line Pump costs one test and allocates nothing; with one, it does.
/// </summary>
public sealed partial class DevLinkServer : IDisposable
{
    /// <summary>Whether this build has the link in it at all. An exported game's does not: it opens nothing, whoever starts it.</summary>
#if CODEX_DEVLINK
    public const bool Compiled = true;
#else
    public const bool Compiled = false;
#endif

    /// <summary>The time one Pump may spend on what the editor asks for (ms); the rest waits for the next.</summary>
    const double Budget = 8;
    const int MostRefusals = 5;

    readonly string game;
    readonly byte[] token;
    readonly string statePath;
    readonly CancellationTokenSource stop = new();
    /// <summary>The one editor on the line, set by the task that let it in; and the one Pump has taken notice of.</summary>
    DevLinkChannel line, served;
    int codeSeen = HotReload.Count;
    bool restoreAsked;

    /// <summary>What the game's loop asks. The editor's buttons set it; a pause menu may too.</summary>
    public readonly PlayControl Play;
    /// <summary>Add the pipelines, clocks and the GPU's passes to it. The editor switches it on while its profiler is open.</summary>
    public readonly FrameProfiler Profiler = new();

    /// <summary>The console the editor's command line runs in. Null: it has none.</summary>
    public ConsoleSession Console { get => console; set { if (console != null) console.Listener = null; console = value; if (console != null) console.Listener = served != null ? Said : null; } }
    ConsoleSession console;

    /// <summary>The editor picked an entity, or asks for it to be brought into view (focus): the world, the entity, whether to go there.</summary>
    public Action<EcsWorld, Entity, bool> Picked;
    /// <summary>The editor wrote a file of the content: its path from the content folder, with slashes. For a game without an <c>AssetWatch</c> of its own.</summary>
    public Action<string> AssetChanged;
    /// <summary>.NET changed the running code (<see cref="HotReload"/>): the types, none when it is not known which. Here a game makes its pipelines anew when their constructors matter.</summary>
    public Action<IReadOnlyList<Type>> CodeChanged;
    /// <summary>
    /// How the state goes over into the next build of the game: written into a stream here, read from one there. <see cref="WorldCarry"/>
    /// does it for one world; a game with a save game may give that. Null: the editor restarts it from the beginning.
    /// </summary>
    public Action<Stream> SaveState;
    public Func<Stream, string> LoadState;

    /// <summary>The editor wants a picture of the window: draw, then give it to <see cref="SendPicture"/>.</summary>
    public bool PictureWanted => pictureFor != 0;
    long pictureFor;

    public bool Connected => Volatile.Read(ref line) != null;

    internal DevLinkServer(string game, string token, PlayControl play = null, string statePath = null, bool restore = false)
    {
        this.game = game; this.token = Encoding.UTF8.GetBytes(token); this.statePath = statePath; restoreAsked = restore;
        Play = play ?? new PlayControl();
    }

    /// <summary>
    /// The link to the editor that started this program, listening from now on; null when there is none, which is always so in a build
    /// without it. Called once, as the game starts.
    /// </summary>
    /// <param name="game">A name for the editor's window.</param>
    /// <param name="play">The game's own, when it has one already.</param>
    public static DevLinkServer FromEditor(string game, PlayControl play = null)
    {
#if CODEX_DEVLINK
        string pipe = Taken(DevLinkWire.PipeVariable), token = Taken(DevLinkWire.TokenVariable), state = Taken(DevLinkWire.StateVariable), restore = Taken(DevLinkWire.RestoreVariable);
        if (string.IsNullOrEmpty(pipe) || token is not { Length: >= 32 }) return null;
        var link = new DevLinkServer(game, token, play, state, restore == "1");
        _ = Task.Run(() => link.Listen(pipe));
        return link;

        // (what this program starts itself is not to have them)
        static string Taken(string name)
        {
            string value = Environment.GetEnvironmentVariable(name);
            if (value != null) Environment.SetEnvironmentVariable(name, null);
            return value;
        }
#else
        return null;
#endif
    }

#if CODEX_DEVLINK
    /// <summary>One editor after another on a pipe that only this user can open, on this machine; after a few with a wrong token, none any more.</summary>
    async Task Listen(string name)
    {
        int refused = 0;
        try
        {
            while (!stop.IsCancellationRequested && refused < MostRefusals)
            {
                var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, maxNumberOfServerInstances: 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try { await pipe.WaitForConnectionAsync(stop.Token).ConfigureAwait(false); }
                catch { pipe.Dispose(); throw; }
                if (!await Serve(pipe).ConfigureAwait(false)) { refused++; await Task.Delay(200, stop.Token).ConfigureAwait(false); }
            }
            if (refused >= MostRefusals) System.Console.WriteLine("devlink: refused too often, closed");
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { System.Console.WriteLine("devlink: " + e.Message); }
    }
#endif

    /// <summary>Lets an editor in over an open stream when its first message has the token, and stays until it has gone. False: it was refused.</summary>
    internal async Task<bool> Serve(Stream stream)
    {
        string why = null;
        try
        {
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            patience.CancelAfter(5000);
            try
            {
                var (hello, _) = await DevLinkWire.Read(stream, DevLinkWire.MostHello, patience.Token).ConfigureAwait(false);
                why = Refusal(hello);
            }
            catch (Exception e) when (e is InvalidDataException or OperationCanceledException) { why = "no hello"; }
            if (why != null)
            {
                await stream.WriteAsync(DevLinkWire.Pack(new JsonObject { ["type"] = "refused", ["why"] = why }), patience.IsCancellationRequested ? stop.Token : patience.Token).ConfigureAwait(false);
                stream.Dispose();
                return false;
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { stream.Dispose(); return why == null; }
        using var channel = new DevLinkChannel(stream, DevLinkWire.MostToGame);
        channel.Send(new JsonObject { ["type"] = "welcome", ["version"] = DevLinkWire.Version, ["game"] = game, ["process"] = Environment.ProcessId });
        Volatile.Write(ref line, channel);
        await channel.Closed.ConfigureAwait(false);
        Interlocked.CompareExchange(ref line, null, channel);
        return true;
    }

    /// <summary>Why a first message does not open the link, or null. What is said does not tell a wrong token from a missing one.</summary>
    internal string Refusal(JsonObject hello)
    {
        try
        {
            if (hello?["type"]?.GetValue<string>() != "hello") return "no hello";
            var given = Encoding.UTF8.GetBytes(hello["token"]?.GetValue<string>() ?? "");
            if (!CryptographicOperations.FixedTimeEquals(given, token)) return "the token is not this run's";
            int version = hello["version"]?.GetValue<int>() ?? 0;
            return version == DevLinkWire.Version ? null : $"the editor speaks version {version} of the link, the game {DevLinkWire.Version}: build both from the same engine";
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException or ArgumentException) { return "no hello"; }
    }

    // ---------------------------------------------------------------- between ticks
    /// <summary>
    /// Does what the editor asked for since the last time. Once a frame, before its ticks, on the thread that owns the worlds and draws;
    /// also while the game is paused. Not from inside a system.
    /// </summary>
    public void Pump()
    {
        if (Volatile.Read(ref line) == null && served == null) return;
        Serving();
    }

    void Serving()
    {
        Profiler.End();
        var now = Volatile.Read(ref line);
        if (now != served)
        {
            // (one that has gone leaves the game as it would be without it)
            if (served != null) LetGo();
            served = now;
            if (now != null) TakeUp();
        }
        if (served != null)
        {
            long began = Stopwatch.GetTimestamp();
            while (served.TryTake(out var message))
            {
                Answer(message);
                if (Stopwatch.GetElapsedTime(began).TotalMilliseconds > Budget) break;
            }
            Tell();
        }
        Profiler.Begin();
    }

    void TakeUp()
    {
        if (console != null) console.Listener = Said;
        tellPlay = true;
        codeSeen = HotReload.Count;
    }

    void LetGo()
    {
        if (console != null) console.Listener = null;
        Profiler.Switch(false);
        watched = default; watchedWorld = null; watchedText = null;
        pictureFor = 0;
        Play.Scale = 1;
        Play.Play();
    }

    // What was said last of how it plays.
    (bool Paused, float Scale, int Steps) told;
    bool tellPlay;
    long toldTicks, toldAt, reportAt;
    double reportEvery = .5;

    /// <summary>What the editor is told without asking each time.</summary>
    void Tell()
    {
        long now = Environment.TickCount64;
        var plays = (Play.Paused, Play.Scale, Play.Steps);
        // (at once when it changes, and the ticks twice a second)
        if (tellPlay || plays != told || now - toldAt > 500 && Play.Ticks != toldTicks)
        {
            (told, toldTicks, toldAt, tellPlay) = (plays, Play.Ticks, now, false);
            served.Send(new JsonObject { ["type"] = "play", ["paused"] = Play.Paused, ["scale"] = Play.Scale, ["steps"] = Play.Steps, ["ticks"] = Play.Ticks }, spare: true);
        }
        if (HotReload.Count != codeSeen)
        {
            codeSeen = HotReload.Count;
            string trouble = null;
            try { CodeChanged?.Invoke(HotReload.Changed); } catch (Exception e) { trouble = e.ToString(); }
            served.Send(new JsonObject { ["type"] = "code", ["types"] = new JsonArray(HotReload.Changed.Take(50).Select(t => (JsonNode)t.FullName).ToArray()), ["error"] = trouble });
        }
        Watch(now);
        if (Profiler.On && now >= reportAt)
        {
            reportAt = now + (long)(reportEvery * 1000);
            if (Profiler.Take() is { } report) served.Send(new JsonObject { ["type"] = "profile", ["report"] = JsonSerializer.SerializeToNode(report, ProfileRecording.Format) }, spare: true);
        }
    }

    void Said(string text) => Log("console", text);

    /// <summary>A line for the editor's log besides what the game prints, from any thread. Nothing when no editor is on the line.</summary>
    /// <param name="from">What says it: "ai", "net".</param>
    public void Log(string from, string text) => Volatile.Read(ref line)?.Send(new JsonObject { ["type"] = "log", ["from"] = from, ["text"] = text }, spare: true);

    /// <summary>The picture <see cref="PictureWanted"/> asked for, as a PNG file's bytes.</summary>
    public void SendPicture(byte[] png)
    {
        long id = pictureFor;
        pictureFor = 0;
        if (id == 0 || served == null) return;
        if (png == null || png.LongLength * 4 / 3 + 1024 > DevLinkWire.MostToEditor) { served.Send(new JsonObject { ["type"] = "reply", ["re"] = id, ["error"] = "no picture, or too large a one" }); return; }
        served.Send(new JsonObject { ["type"] = "reply", ["re"] = id, ["png"] = Convert.ToBase64String(png) });
    }

    /// <summary>Shows an entity in the editor, as if it was clicked there: one clicked in the game's window.</summary>
    public void Show(EcsWorld world, Entity entity)
    {
        if (served == null || worlds.Find(w => w.World == world) is not { } view || !world.IsEntityValid(entity)) return;
        served.Send(new JsonObject { ["type"] = "selected", ["world"] = view.Name, ["e"] = entity.Val });
    }

    /// <summary>
    /// Takes over the state of the run before, when the editor started this one with it. Called once everything a new game has is set up,
    /// before the first tick. Returns what to say of it, or null when there was nothing to take over.
    /// </summary>
    public string TakeUpState()
    {
        if (!restoreAsked) return null;
        restoreAsked = false;
        string said;
        if (LoadState == null || statePath == null || !File.Exists(statePath)) said = "no state to take over";
        else
            try
            {
                using (var file = File.OpenRead(statePath)) said = LoadState(file) ?? "the state was taken over";
                // (once: a run started again by dotnet watch is not to go back to it)
                File.Move(statePath, statePath + ".last", overwrite: true);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { said = "the state was not taken over: " + e.Message; }
        System.Console.WriteLine("devlink: " + said);
        return said;
    }

    // ---------------------------------------------------------------- what is asked for
    /// <summary>One message: what it asks for is done and answered. Whatever is wrong with it is an answer too, never an exception in the game.</summary>
    internal void Answer(JsonObject message)
    {
        var reply = new JsonObject { ["type"] = "reply" };
        try
        {
            if (message["id"] is { } id) reply["re"] = id.GetValue<long>();
            if (!Do(message["do"]?.GetValue<string>() ?? "", message, reply)) return;
        }
        // (the game's own code may run here, in a console command or a reaction to a component: that it throws is news for the editor)
        catch (Exception e) when (e is not (OutOfMemoryException or AccessViolationException))
        {
            reply["error"] = e is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner.Message : e.Message;
        }
        served?.Send(reply);
    }

    /// <summary>False: the answer comes later.</summary>
    bool Do(string what, JsonObject ask, JsonObject reply)
    {
        switch (what)
        {
            case "ping": return true;
            case "play": Play.Play(); return true;
            case "pause": Play.Pause(); return true;
            case "step": Play.Step(Math.Clamp(ask["ticks"]?.GetValue<int>() ?? 1, 1, 100_000)); return true;
            case "scale": Play.Scale = ask["scale"].GetValue<float>(); return true;
            case "quit": Play.Quit = true; return true;
            case "about":
                reply["worlds"] = new JsonArray(worlds.Select(w => (JsonNode)new JsonObject { ["name"] = w.Name, ["prefabs"] = w.Prefabs != null }).ToArray());
                reply["console"] = console != null;
                reply["state"] = SaveState != null && LoadState != null && statePath != null;
                reply["pick"] = Picked != null;
                return true;
            case "console":
                if (console == null) throw new InvalidOperationException("the game gave the link no console");
                console.Run(Text(ask, "line", 2000));
                return true;
            case "complete":
                reply["lines"] = new JsonArray((console?.Commands.Complete(Text(ask, "line", 2000)) ?? []).Take(100).Select(l => (JsonNode)l).ToArray());
                return true;
            case "profile":
                reportEvery = Math.Clamp(ask["every"]?.GetValue<double>() ?? .5, .1, 10);
                reportAt = Environment.TickCount64 + (long)(reportEvery * 1000);
                Profiler.Switch(ask["on"].GetValue<bool>());
                return true;
            case "picture":
                if (pictureFor != 0) throw new InvalidOperationException("one was asked for already");
                pictureFor = Math.Max(1, ask["id"]?.GetValue<long>() ?? 1);
                return false;
            case "asset":
                string path = Text(ask, "path", 1000).Replace('\\', '/');
                // (a name inside the content folder, and nothing else)
                if (path.Contains("..") || Path.IsPathRooted(path) || path.Contains(':')) throw new InvalidDataException("not a path in the content folder");
                AssetChanged?.Invoke(path);
                return true;
            case "state":
                reply["said"] = KeepState();
                return true;
            default: return DoInWorld(what, ask, reply) ? true : throw new InvalidDataException($"unknown: {(what.Length > 40 ? what[..40] : what)}");
        }
    }

    /// <summary>Writes the state where the editor said when it started the game: a message cannot name a file.</summary>
    string KeepState()
    {
        if (SaveState == null || LoadState == null || statePath == null) throw new InvalidOperationException("the game does not carry its state over (DevLinkServer.SaveState)");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(statePath)));
        string fresh = statePath + ".new";
        using (var file = File.Create(fresh)) SaveState(file);
        File.Move(fresh, statePath, overwrite: true);
        return $"{new FileInfo(statePath).Length} bytes";
    }

    static string Text(JsonObject ask, string name, int most)
    {
        string text = ask[name]?.GetValue<string>() ?? "";
        return text.Length <= most ? text : throw new InvalidDataException($"{name} is too long");
    }

    /// <summary>Says goodbye and closes. As the game ends.</summary>
    public void Dispose()
    {
        try { stop.Cancel(); } catch (ObjectDisposedException) { return; }
        if (console != null) console.Listener = null;
        Profiler.Switch(false);
        var channel = Volatile.Read(ref line);
        if (channel == null) return;
        channel.Send(new JsonObject { ["type"] = "bye" });
        channel.Finish(300);
    }
}
