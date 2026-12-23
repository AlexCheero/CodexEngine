using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using CodexECS;
using CodexEngine.Commands;
using CodexEngine.DevLink;
using CodexEngine.Diagnostics;
using CodexEngine.Runtime.Entities;

namespace CodexEngine.Tests;

public struct LinkedHealth : IComponent { public float Now; public int Most; public Symbol Kind; public Entity Healer; }
[NotAuthored] public struct LinkedSpeed : IComponent { public float Metres; }

/// <summary>The link between a game and the editor: who is let in, what is taken, that a world changes only at the pump, stepping, the state carried over and the profiler's data.</summary>
static class DevLinkTests
{
    const string Token = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    static JsonObject Hello(string token, int version = DevLinkWire.Version) => new() { ["type"] = "hello", ["version"] = version, ["token"] = token };

    /// <summary>A game's end and an editor's over a pipe of this process.</summary>
    sealed class Pair : IDisposable
    {
        public readonly EcsWorld World = new();
        public readonly DevLinkServer Game;
        public readonly DevLinkChannel Editor;
        readonly NamedPipeServerStream server;
        public readonly Task<bool> Served;
        long id;

        public Pair(PlayControl play = null, Action<DevLinkServer> setUp = null)
        {
            Game = new DevLinkServer("test", Token, play);
            Game.Add("game", World, new ComponentCatalog(typeof(DevLinkTests).Assembly));
            setUp?.Invoke(Game);
            var (at, client) = Connected();
            server = at;
            Served = Game.Serve(server);
            client.Write(DevLinkWire.Pack(Hello(Token)));
            Editor = new DevLinkChannel(client, DevLinkWire.MostToEditor);
            Check.That(Next("welcome")["game"].GetValue<string>() == "test", "the welcome names the game");
            Until(() => Game.Connected, "the game has the link");
            Game.Pump();
        }

        /// <summary>The next message of a type, others left out; the game is not pumped.</summary>
        public JsonObject Next(string type)
        {
            JsonObject found = null;
            Until(() => { while (Editor.TryTake(out var m)) if (m["type"].GetValue<string>() == type) { found = m; return true; } return false; }, "a message " + type);
            return found;
        }

        public void Send(string what, JsonObject with = null)
        {
            with ??= new JsonObject();
            with["do"] = what; with["id"] = ++id;
            Editor.Send(with);
        }

        /// <summary>Asks, pumps the game until it has answered, and gives the answer.</summary>
        public JsonObject Ask(string what, JsonObject with = null)
        {
            Send(what, with);
            JsonObject reply = null;
            Until(() => { Game.Pump(); while (Editor.TryTake(out var m)) if (m["re"]?.GetValue<long>() == id) { reply = m; return true; } return false; }, "an answer to " + what);
            return reply;
        }

        public void Dispose() { Editor.Dispose(); Game.Dispose(); server.Dispose(); }
    }

    static (NamedPipeServerStream, NamedPipeClientStream) Connected()
    {
        string name = "codex-test-" + Guid.NewGuid().ToString("N");
        var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var waits = server.WaitForConnectionAsync();
        client.Connect(5000);
        Check.That(waits.Wait(5000), "the pipe connects");
        return (server, client);
    }

    static void Until(Func<bool> done, string what)
    {
        long end = Environment.TickCount64 + 5000;
        while (!done())
        {
            if (Environment.TickCount64 > end) throw new TestFailure(what + " did not come");
            Thread.Sleep(1);
        }
    }

    // ---------------------------------------------------------------- who is let in
    [Test]
    public static void WrongTokensAreRefused()
    {
        var game = new DevLinkServer("test", Token);
        Check.That(game.Refusal(Hello(Token)) == null, "the right one is let in");
        Check.That(game.Refusal(Hello(Token[..^1] + "0")) != null && game.Refusal(Hello("")) != null && game.Refusal(Hello(Token + "0")) != null, "wrong ones are not");
        Check.That(game.Refusal(new JsonObject { ["type"] = "hello", ["version"] = DevLinkWire.Version }) != null, "nor none");
        Check.That(game.Refusal(new JsonObject { ["type"] = "hello", ["token"] = 5 }) != null && game.Refusal(null) != null, "nor what is no token");
        Check.That(game.Refusal(Hello(Token, DevLinkWire.Version + 1))?.Contains("version") == true, "another version says so");
    }

    [Test]
    public static void ARefusedEditorGetsNothingElse()
    {
        var game = new DevLinkServer("test", Token);
        var (server, client) = Connected();
        var served = game.Serve(server);
        // (the game may close the pipe as soon as it has read the first, in the middle of this)
        try { client.Write([.. DevLinkWire.Pack(Hello("wrong")), .. DevLinkWire.Pack(new JsonObject { ["do"] = "quit", ["id"] = 1 })]); }
        catch (IOException) { }
        Check.That(served.Wait(5000) && !served.Result, "it was not served");
        game.Pump();
        Check.That(!game.Connected && !game.Play.Quit, "what it asked for was not read");
        client.Dispose(); game.Dispose();
    }

    [Test]
    public static void NoLinkWithoutTheEditor() =>
        Check.That(Environment.GetEnvironmentVariable(DevLinkWire.PipeVariable) != null || DevLinkServer.FromEditor("test") == null, "a game started by itself has no link");

    // ---------------------------------------------------------------- what is taken
    static Exception Reading(byte[] bytes, int most)
    {
        try { DevLinkWire.Read(new MemoryStream(bytes), most, default).GetAwaiter().GetResult(); return null; }
        catch (Exception e) { return e; }
    }

    [Test]
    public static void MessagesAreBounded()
    {
        var message = new JsonObject { ["type"] = "x", ["text"] = "ä€" };
        var bytes = DevLinkWire.Pack(message);
        var (back, length) = DevLinkWire.Read(new MemoryStream(bytes), 100, default).GetAwaiter().GetResult();
        Check.That(JsonNode.DeepEquals(message, back) && length == bytes.Length - 4, "there and back");
        Check.That(Reading(bytes, 10) is InvalidDataException, "too long for its reader");
        // (a length that is a lie must not be allocated first)
        var lie = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(lie, uint.MaxValue);
        Check.That(Reading(lie, DevLinkWire.MostToGame) is InvalidDataException, "four gigabytes announced");
        Check.That(Reading(new byte[4], 100) is InvalidDataException, "nothing announced");
        byte[] Text(string s) { var b = new byte[4 + Encoding.UTF8.GetByteCount(s)]; BinaryPrimitives.WriteUInt32LittleEndian(b, (uint)(b.Length - 4)); Encoding.UTF8.GetBytes(s, b.AsSpan(4)); return b; }
        Check.That(Reading(Text("[1]"), 100) is InvalidDataException && Reading(Text("{\"a\":"), 100) is InvalidDataException, "no object");
        Check.That(Reading(Text(new string('[', 90)), 100) is InvalidDataException, "too deep");
        Check.That(DevLinkWire.Read(new MemoryStream(bytes, 0, 7), 100, default).GetAwaiter().GetResult().Message == null, "cut short: the other end has gone");
    }

    [Test]
    public static void NonsenseIsAnsweredNotThrown()
    {
        using var pair = new Pair();
        Check.That(pair.Ask("nothing like this")["error"] != null, "an unknown command");
        Check.That(pair.Ask("scale")["error"] != null, "a value left out");
        Check.That(pair.Ask("entities", new() { ["world"] = "another" })["error"] != null, "no such world");
        Check.That(pair.Ask("entity", new() { ["world"] = "game", ["e"] = 123456789012345 })["error"] != null, "no such entity");
        Check.That(pair.Ask("asset", new() { ["path"] = "../secret" })["error"] != null && pair.Ask("asset", new() { ["path"] = "/etc/x" })["error"] != null, "a path outside the content");
        Check.That(pair.Ask("state")["error"] != null, "no state is written where the game gives none");
        Check.That(pair.Ask("ping")["error"] == null, "and the link is still there");
    }

    // ---------------------------------------------------------------- the world
    [Test]
    public static void EntitiesAreReadAndChangedAtThePump()
    {
        using var pair = new Pair();
        var world = pair.World;
        int id = world.Create(), child = world.Create();
        world.Add(id, new Name { Value = "boss" });
        world.Add(id, new LinkedHealth { Now = 50, Most = 100, Kind = "iron", Healer = world.GetById(child) });
        world.Add(child, new LinkedSpeed { Metres = 3 });
        world.SetParent(child, id);
        JsonObject At(string component = null, JsonObject value = null)
        {
            var o = new JsonObject { ["world"] = "game", ["e"] = world.GetById(id).Val };
            if (component != null) o["component"] = component;
            if (value != null) o["value"] = value;
            return o;
        }

        var list = pair.Ask("entities", new() { ["world"] = "game", ["text"] = "BOS" });
        Check.That(list["total"].GetValue<int>() == 1 && list["rows"][0]["e"].GetValue<long>() == world.GetById(id).Val && list["rows"][0]["children"].GetValue<int>() == 1, "found by its name");
        Check.That(pair.Ask("entities", new() { ["world"] = "game", ["component"] = "LinkedSpeed" })["total"].GetValue<int>() == 1, "found by a component no prefab can hold");

        string name = typeof(LinkedHealth).FullName;
        var health = pair.Ask("entity", At())["components"][name];
        Check.That(health["value"]["Now"].GetValue<float>() == 50 && health["value"]["Kind"].GetValue<string>() == "iron", "its values");
        Check.That(health["links"]["Healer"]["e"].GetValue<long>() == world.GetById(child).Val, "a link to another entity");

        pair.Send("set", At(name, new() { ["Now"] = 75 }));
        Thread.Sleep(50);
        Check.That(world.Get<LinkedHealth>(id).Now == 50, "nothing changes before the pump");
        Until(() => { pair.Game.Pump(); return world.Get<LinkedHealth>(id).Now == 75; }, "the change");
        ref var now = ref world.Get<LinkedHealth>(id);
        Check.That(now.Most == 100 && now.Kind.ToString() == "iron" && now.Healer.Val == world.GetById(child).Val, "the fields not sent stay");

        Check.That(pair.Ask("set", At(name, (JsonObject)JsonNode.Parse("{\"Now\":1e60}")))["error"] != null && world.Get<LinkedHealth>(id).Now == 75, "a number no float holds");
        Check.That(pair.Ask("set", At(typeof(Hierarchy).FullName, new()))["error"] != null && pair.Ask("set", At("System.String", new()))["error"] != null, "what is no component to write");
        Check.That(pair.Ask("remove", At(name))["error"] == null && !world.Have<LinkedHealth>(id), "a component taken off");
        var gone = At();
        Check.That(pair.Ask("delete", At())["error"] == null && !world.IsIdValid(child), "deleted with what is below it");
        world.Create();
        Check.That(pair.Ask("entity", gone)["error"] != null, "a handle of one that is gone is not the one in its place");
    }

    [Test]
    public static void LettingGoLeavesTheGameRunning()
    {
        var pair = new Pair();
        pair.Ask("pause"); pair.Ask("scale", new() { ["scale"] = 4 }); pair.Ask("profile", new() { ["on"] = true });
        Check.That(pair.Game.Play.Paused && pair.Game.Play.Scale == 4 && pair.Game.Profiler.On, "paused by the editor");
        pair.Editor.Dispose();
        Until(() => { pair.Game.Pump(); return !pair.Game.Connected; }, "the end of the link");
        pair.Game.Pump();
        Check.That(!pair.Game.Play.Paused && pair.Game.Play.Scale == 1 && !pair.Game.Profiler.On, "it goes on as without an editor");
        pair.Dispose();
    }

    [Test]
    public static void WithoutAnEditorNothingIsAllocated()
    {
        var game = new DevLinkServer("test", Token);
        game.Pump(); game.Profiler.Frame();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) { game.Pump(); game.Profiler.Frame(); game.Play.Due(.016, .02); }
        Check.That(GC.GetAllocatedBytesForCurrentThread() == before, "a pump with no editor allocates nothing");
        game.Dispose();
    }

    [Test]
    public static void TheConsoleAnswersOverTheLink()
    {
        var console = new ConsoleSession(new ConsoleCommands());
        using var pair = new Pair(setUp: g => g.Console = console);
        pair.Send("console", new() { ["line"] = "help" });
        pair.Game.Pump();
        Until(() => { pair.Game.Pump(); return console.Output.Count > 2; }, "the command");
        Check.That(pair.Next("log")["from"].GetValue<string>() == "console", "its lines are sent");
    }

    // ---------------------------------------------------------------- playing
    [Test]
    public static void SteppingGivesWholeTicks()
    {
        var play = new PlayControl();
        int Frames(int n, double seconds) { int ticks = 0; for (int i = 0; i < n; i++) ticks += play.Due(seconds, .25); return ticks; }
        Check.That(Frames(8, .125) == 4 && play.Ticks == 4, "real time");
        play.Pause();
        Check.That(Frames(10, 1) == 0, "paused: none");
        play.Step(3);
        Check.That(play.Steps == 3 && Frames(1, .001) == 3 && Frames(5, 1) == 0, "three asked for, three run, whatever the frame's length");
        play.Step(20);
        Check.That(Frames(1, 1) == 8 && Frames(2, 1) == 12, "many are spread over frames");
        play.Step(5);
        play.Play();
        Check.That(play.Steps == 0 && Frames(4, .125) == 2, "going on drops the rest");
        play.Scale = .5f;
        Check.That(Frames(16, .125) == 4, "slower: fewer ticks, not shorter ones");
        play.Scale = float.NaN;
        Check.That(play.Scale == 1, "a scale that is no number");
        play.Scale = 1000;
        Check.That(play.Scale == PlayControl.MostScale, "nor too large");
        play.Scale = 1;
        Check.That(Frames(1, 60) == 8 && Frames(1, 0) == 0, "a stall is not caught up with");
        play.Pause(); play.Step();
        Check.That(play.Time(1) == 0 && play.TakeStep() && !play.TakeStep(), "for a loop of the game's own");
    }

    // ---------------------------------------------------------------- the state carried over
    [StructLayout(LayoutKind.Sequential)]
    struct Outer { public byte A; public LinkedHealth B; public System.Numerics.Vector3 C; }

    [Test]
    public static void FieldPlacesAreTheirAddresses()
    {
        var places = FieldLayout.Of(typeof(Outer)).ToDictionary(p => p.Path);
        var value = new Outer { A = 7, C = new(1, 2, 3) };
        value.B.Most = 99;
        var bytes = MemoryMarshal.AsBytes(new ReadOnlySpan<Outer>(in value));
        Check.That(bytes[places["A"].Offset] == 7 && BitConverter.ToInt32(bytes[places["B.Most"].Offset..]) == 99 && BitConverter.ToSingle(bytes[places["C.Z"].Offset..]) == 3, "each where it is said to be");
        Check.That(places["B.Kind"].Type == typeof(Symbol) && places["B.Healer"].Type == typeof(Entity), "handles are taken whole");
    }

    [Test]
    public static void AWorldIsCarriedOver()
    {
        var catalog = new ComponentCatalog(typeof(DevLinkTests).Assembly);
        var old = new EcsWorld();
        // (so the ids differ in the new one)
        for (int i = 0; i < 5; i++) old.Create();
        int top = old.Create(), child = old.Create();
        old.SetParent(child, top);
        old.Add(top, new LinkedHealth { Now = 12.5f, Most = 30, Kind = "iron", Healer = old.GetById(child) });
        old.Add(child, new Name { Value = "hand" });
        old.Add(child, new LinkedSpeed { Metres = 3 });
        var file = new MemoryStream();
        Check.That(new WorldCarry(old, catalog).Save(file) == 2, "the two with components, not the empty ones");

        var fresh = new EcsWorld();
        int start = fresh.Create(), other = fresh.Create();
        fresh.Add(start, new LinkedHealth { Now = 1 });
        fresh.Add(other, new LinkedSpeed { Metres = 1 });
        file.Position = 0;
        new WorldCarry(fresh, catalog).Load(file);
        int found = 0, count = 0;
        for (int id = 1; id < 64; id++) if (fresh.IsIdValid(id) && fresh.Have<LinkedHealth>(id)) { found = id; count++; }
        Check.That(count == 1 && fresh.IsIdValid(other), "what the new run began with is replaced, what is not carried stays");
        ref var health = ref fresh.Get<LinkedHealth>(found);
        Check.That(health.Now == 12.5f && health.Most == 30 && health.Kind.ToString() == "iron", "the values");
        Check.That(fresh.IsEntityValid(health.Healer) && fresh.ParentOf(health.Healer.GetId()) == found, "a link leads to the same entity");
        Check.That(fresh.Get<Name>(health.Healer.GetId()).Value.ToString() == "hand" && !fresh.Have<LinkedSpeed>(health.Healer.GetId()), "one not authored is not carried");

        // An entity of a scene is not made twice: its values go onto the new run's.
        var played = new EcsWorld();
        int door = played.Create(), elsewhere = played.Create();
        played.Add(door, new Runtime.Scenes.FromScene { Scene = 3, StableId = 8 });
        played.Add(door, new LinkedHealth { Now = 4 });
        played.Add(elsewhere, new Runtime.Scenes.FromScene { Scene = 3, StableId = 9 });
        played.Add(elsewhere, new LinkedHealth { Now = 5 });
        var second = new MemoryStream();
        new WorldCarry(played, catalog).Save(second);
        var again = new EcsWorld();
        again.Create();
        int same = again.Create();
        again.Add(same, new Runtime.Scenes.FromScene { Scene = 3, StableId = 8 });
        again.Add(same, new LinkedHealth { Now = 100 });
        again.Add(same, new Name { Value = "door" });
        second.Position = 0;
        string said = new WorldCarry(again, catalog).Load(second);
        int held = 0;
        for (int id = 1; id < 64; id++) if (again.IsIdValid(id) && again.Have<LinkedHealth>(id)) held++;
        Check.That(held == 1 && again.Get<LinkedHealth>(same).Now == 4, "the door has the values it had");
        Check.That(said.Contains("1 entities of scenes"), "the one whose part of the scene is not loaded is named");

        var damaged = file.ToArray();
        damaged[damaged.Length / 2] ^= 1;
        bool refused = false;
        try { new WorldCarry(fresh, catalog).Load(new MemoryStream(damaged)); } catch (InvalidDataException) { refused = true; }
        Check.That(refused && fresh.Get<LinkedHealth>(found).Now == 12.5f, "a damaged one is refused and changes nothing");
    }

    // ---------------------------------------------------------------- the profiler
    sealed class Counted : ProfileSource
    {
        public bool On;
        public int Seen;
        public override void Switch(bool on) => On = on;
        public override void Frame() => Seen++;
        public override void Report(ProfileReport to, int frames) => to.Spans.Add(new ProfiledSpan { Of = "test", Name = "seen", Ms = (double)Seen / frames });
    }

    [Test]
    public static void ReportsHaveWhatFramesTook()
    {
        var profiler = new FrameProfiler();
        var source = new Counted();
        profiler.Add(source);
        profiler.Frame();
        Check.That(!source.On && source.Seen == 0 && profiler.Take() == null, "off: nothing");
        profiler.Switch(true);
        profiler.Begin();
        byte[] kept = null;
        for (int i = 0; i < 4; i++)
        {
            kept = new byte[1000];
            profiler.End();
            // (between the two: the link's own)
            kept = new byte[100_000];
            profiler.Begin();
        }
        GC.KeepAlive(kept);
        var report = profiler.Take();
        Check.That(source.On && report.Frame == 4 && report.FrameMs.Length == 4 && report.FrameBytes.Length == 4, "four frames");
        Check.That(report.FrameBytes.All(b => b is >= 1000 and < 5000), "with what they allocated, and not what was allocated between them");
        Check.That(report.Spans.Count == 1 && report.Spans[0].Ms == 1, "and the source's part");
        Check.That(profiler.Take() == null, "each frame is in one report");
        profiler.Switch(false);
        Check.That(!source.On, "switched off");
    }

    [Test]
    public static void ARecordingIsReadBack()
    {
        string path = Path.Combine(Path.GetTempPath(), "codex-profile-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var recording = new ProfileRecording { Game = "test" };
            recording.Reports.Add(new ProfileReport
            {
                Frame = 9, FrameMs = [1, 2.5f], FrameBytes = [0, 24], Collections = [1, 0, 0], Heap = 5_000_000_000,
                Pipelines = { new ProfiledPipeline { Name = "game", Groups = { new GroupMeasure { Name = "Update", Ticks = 2, Systems = { new SystemMeasure { Name = "A.B", Took = 3.5, Bytes = -1, Critical = true } } } } } },
                Spans = { new ProfiledSpan { Of = "GPU", Name = "Sky", Ms = .25 } },
            });
            recording.Save(path);
            var back = ProfileRecording.Load(path);
            var report = back.Reports[0];
            var system = report.Pipelines[0].Groups[0].Systems[0];
            Check.That(back.Game == "test" && report.Frame == 9 && report.FrameMs[1] == 2.5f && report.Heap == 5_000_000_000 && report.Collections[0] == 1, "the frames");
            Check.That(system.Name == "A.B" && system.Took == 3.5 && system.Bytes == -1 && system.Critical && report.Spans[0].Ms == .25, "the systems and the passes");
            File.WriteAllText(path, "{\"Version\":1,\"Reports\":[null,{\"Spans\":null,\"Collections\":[1]}]}");
            Check.That(ProfileRecording.Load(path).Reports is [{ Spans.Count: 0, Collections.Length: 3 }], "what is left out is empty");
            File.WriteAllText(path, "{\"Version\":99}");
            bool refused = false;
            try { ProfileRecording.Load(path); } catch (InvalidDataException) { refused = true; }
            Check.That(refused, "another version is refused");
        }
        finally { File.Delete(path); }
    }
}
