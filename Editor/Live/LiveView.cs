using System.Reflection;
using System.Text.Json.Nodes;
using CodexECS;
using CodexEngine.Runtime.Entities;
using CodexEngine.Runtime.Scenes;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace CodexEngine.Editor;

/// <summary>
/// The running game's worlds: their entities as a tree or a search on the left, what the game says and its console in the middle, the
/// selected entity's components on the right, changed there while the game runs. All of it comes over the link and is as old as the last
/// answer; nothing here waits for one. A value found good is kept in the open scene or prefab with one click, as a step to undo.
/// </summary>
public sealed class LiveView : IDisposable
{
    const int Page = 200;

    /// <summary>What a list has fetched, page by page: the top of the world, an entity's children, or a search.</summary>
    sealed class Rows
    {
        public readonly List<List<Row>> Pages = new();
        public int Total;
        /// <summary>The page asked for next.</summary>
        public int Next;
    }
    sealed record Row(long Entity, string Title, int Children, string Prefab);

    readonly GraphicsDevice gpu;
    readonly EditorProject project;
    readonly EditorUi ui;
    readonly Inspector inspector;
    readonly PlaySession session;
    readonly Action<string, bool> say;
    /// <summary>Puts a live value where it was spawned from (its origin, the component, its value, to where: 's', 'p' or 'c').</summary>
    readonly Action<JsonObject, ComponentType, object, char> keep;

    int generation = -1;
    string world;
    readonly Rows tops = new(), found = new();
    readonly Dictionary<long, Rows> below = new();
    /// <summary>Whose rows are asked for next, and when; and whether an answer is on its way.</summary>
    int turn;
    long askAt;
    bool asking;
    string search = "", component = "", spawn = "", command = "", adding = "";
    int alive;

    long selected;
    /// <summary>The selected entity as it came last, and one that came while a hand was on the values.</summary>
    JsonObject entity, late;
    bool gone;
    /// <summary>Changes sent and not answered: what comes meanwhile is older than they are.</summary>
    int edits;
    readonly Dictionary<string, object> values = new();
    readonly List<string> console = new();
    int linesSeen, consoleSeen, consoleSaid;
    (int Said, ProjectCommand Of, string[] Lines) output;
    string[] completions = [];
    Texture2D picture;
    readonly Dictionary<string, ComponentType> types = new(StringComparer.Ordinal);

    public string Title => session.Phase switch { PlayPhase.Stopped => "no game runs", PlayPhase.Linked => session.Paused ? "paused" : "running", PlayPhase.Building => "building", _ => "starting" };

    public LiveView(GraphicsDevice gpu, EditorProject project, EditorUi ui, Inspector inspector, PlaySession session, Action<string, bool> say, Action<JsonObject, ComponentType, object, char> keep)
    {
        this.gpu = gpu; this.project = project; this.ui = ui; this.inspector = inspector; this.session = session; this.say = say; this.keep = keep;
        session.Told += Told;
    }

    // ---------------------------------------------------------------- what comes in
    void Told(string type, JsonObject message)
    {
        switch (type)
        {
            case "entity" when message["world"].GetValue<string>() == world && message["e"].GetValue<long>() == selected && edits == 0: late = message; break;
            case "log":
                console.Add(message["from"].GetValue<string>() is "console" ? message["text"].GetValue<string>() : $"[{message["from"]}] {message["text"]}");
                consoleSaid++;
                if (console.Count > 1000) console.RemoveRange(0, console.Count - 1000);
                break;
            case "selected":
                if (message["world"].GetValue<string>() is var named && named != world) Look(named);
                Select(message["e"].GetValue<long>(), tell: false);
                break;
        }
    }

    void Look(string named)
    {
        world = named;
        Clear(tops); Clear(found); below.Clear();
        Select(0);
    }
    static void Clear(Rows rows) { rows.Pages.Clear(); rows.Total = rows.Next = 0; }

    void Select(long e, bool tell = true)
    {
        selected = e;
        entity = late = null; gone = false; values.Clear(); edits = 0;
        if (!session.Linked || world == null) return;
        session.Ask("watch", At(e, ("rate", 10)));
        if (tell && e != 0) session.Ask("select", At(e));
    }

    JsonObject At(long e, params (string Name, JsonNode Value)[] more)
    {
        var o = new JsonObject { ["world"] = world, ["e"] = e };
        foreach (var (name, value) in more) o[name] = value;
        return o;
    }

    /// <summary>Once a frame while it is shown: asks for one page of one list a few times a second, whatever their number.</summary>
    void Fetch()
    {
        if (generation != session.Generation || !session.Linked)
        {
            bool fresh = generation != session.Generation;
            generation = session.Generation;
            asking = false;
            if (fresh || world != null) { world = null; Clear(tops); Clear(found); below.Clear(); entity = late = null; values.Clear(); selected = 0; edits = 0; }
            if (!session.Linked) return;
        }
        if (world == null || !session.Worlds.Contains(world))
        {
            if (session.Worlds.Count == 0) return;
            Look(session.Worlds[0]);
        }
        long now = Environment.TickCount64;
        if (asking || now < askAt) return;
        bool searching = Searching;
        int lists = searching ? 1 : 1 + below.Count;
        turn = (turn + 1) % lists;
        long parent = searching || turn == 0 ? 0 : below.Keys.ElementAt(turn - 1);
        var rows = searching ? found : turn == 0 ? tops : below[parent];
        int page = Math.Clamp(rows.Next, 0, rows.Pages.Count);
        asking = true;
        // (quick while something is still to come, else now and then)
        askAt = now + (rows.Pages.Count == 0 ? 0 : Math.Max(60, 600 / lists));
        string text = search, having = component;
        int asked = session.Generation;
        session.Ask("entities", new JsonObject { ["world"] = world, ["parent"] = parent, ["text"] = searching ? text.Trim() : "", ["component"] = searching ? having.Trim() : "", ["skip"] = page * Page, ["take"] = Page }, reply =>
        {
            if (asked != session.Generation) return;
            asking = false;
            if (reply["error"] != null) { if (parent != 0) below.Remove(parent); else askAt = Environment.TickCount64 + 1000; return; }
            if (searching && (text != search || having != component)) return;
            var got = new List<Row>();
            foreach (var row in (JsonArray)reply["rows"]) got.Add(new(row["e"].GetValue<long>(), row["title"].GetValue<string>(), row["children"]?.GetValue<int>() ?? 0, row["prefab"]?.GetValue<string>()));
            rows.Total = reply["total"].GetValue<int>();
            if (reply["alive"]?.GetValue<int>() is { } count) alive = count;
            if (page < rows.Pages.Count) rows.Pages[page] = got; else if (page == rows.Pages.Count) rows.Pages.Add(got);
            while (rows.Pages.Count > 1 && (rows.Pages.Count - 1) * Page >= rows.Total) rows.Pages.RemoveAt(rows.Pages.Count - 1);
            rows.Next = (page + 1) % rows.Pages.Count;
        });
    }

    bool Searching => search.Trim().Length > 0 || component.Trim().Length > 0;

    // ---------------------------------------------------------------- the panels
    public void TopBar(Rectangle at, bool canPlay, Action watch, Action reload)
    {
        ui.BeginPanel("top", at, EditorUi.Edge);
        ui.Columns(9);
        bool linked = session.Linked;
        foreach (float scale in (ReadOnlySpan<float>)[.1f, .25f, 1, 4])
            if (ui.Button($"x{scale}", linked && session.Scale == scale, "How fast the game's time runs", enabled: linked)) session.SetScale(scale);
        if (ui.Button("STEP 10", help: "Ten ticks, then paused", enabled: linked)) session.Step(10);
        if (ui.Button("PICTURE", picture != null, picture != null ? "Closes the picture" : "A picture of the game's window, here", enabled: linked || picture != null)) TakePicture();
        if (ui.Button("RELOAD", help: project.Rebuild == null ? "Starts the game again with its state kept. codex.project.json has no Rebuild, the command that builds it first" : "Keeps the game's state, ends it, builds it and starts it again there (Ctrl+F5)", enabled: canPlay)) reload();
        if (ui.Button("WATCH", help: project.Watch == null ? "codex.project.json has no Watch, the command that puts changed code into the running game (dotnet watch)" : "Runs " + project.Watch, enabled: project.Watch != null)) watch();
        if (ui.Button("CLEAR", help: "Empties the console below")) { console.Clear(); consoleSaid++; }
        ui.EndPanel();
    }

    void TakePicture()
    {
        if (picture != null) { picture.Dispose(); picture = null; return; }
        session.Ask("picture", null, reply =>
        {
            if (reply["png"]?.GetValue<string>() is not { } png) { say("no picture: " + reply["error"], true); return; }
            using var bytes = new MemoryStream(Convert.FromBase64String(png));
            picture?.Dispose();
            picture = Texture2D.FromStream(gpu, bytes);
        });
    }

    public void Draw(Rectangle left, Rectangle middle, Rectangle right)
    {
        Fetch();
        DrawEntities(left);
        DrawSaid(middle);
        ui.BeginPanel("live entity", right);
        DrawEntity();
        ui.EndPanel();
    }

    void DrawEntities(Rectangle at)
    {
        int head = ui.Row * 6 + 10;
        ui.BeginPanel("live head", new Rectangle(at.X, at.Y, at.Width, head));
        string state = session.Phase switch
        {
            PlayPhase.Stopped => "NO GAME RUNS: PLAY (F5)", PlayPhase.Starting => "THE GAME STARTS", PlayPhase.Building => "BUILDING", PlayPhase.Closing => "THE GAME ENDS", PlayPhase.KeepingState => "KEEPING ITS STATE",
            _ => session.Silent > 0 ? $"NOT ANSWERING FOR {session.Silent:0} s" : $"{(session.Paused ? "PAUSED" : "RUNNING")} AT TICK {session.Ticks}, {alive} ENTITIES",
        };
        ui.Label(state, session.Silent > 0 ? EditorUi.Red : session.Paused || session.Phase is not (PlayPhase.Linked or PlayPhase.Stopped) ? EditorUi.Amber : EditorUi.Ink);
        if (session.Worlds.Count > 1)
        {
            ui.Columns(session.Worlds.Count);
            foreach (string name in session.Worlds) if (ui.Button(name, name == world, "This world's entities")) Look(name);
        }
        else ui.Label(world == null ? session.Linked ? "the game gave the link no world" : "" : "world: " + world);
        if (ui.Text("live search", ref search, "search names, or an id")) Clear(found);
        if (ui.Text("live component", ref component, "with a component")) Clear(found);
        ui.Text("live spawn", ref spawn, "Folder/prefab, for SPAWN");
        ui.Columns(4);
        bool linked = session.Linked && world != null, any = linked && selected != 0 && !gone;
        if (ui.Button("SPAWN", help: "Spawns the prefab named, in the running game", enabled: linked && spawn.Trim().Length > 0)) Made("spawn", new JsonObject { ["world"] = world, ["prefab"] = spawn.Trim() });
        if (ui.Button("NEW", help: "An empty entity, under the selected one if there is one", enabled: linked)) Made("create", new JsonObject { ["world"] = world, ["parent"] = any ? selected : 0 });
        if (ui.Button("DELETE", help: "Deletes the selected entity and all below it, in the running game only", enabled: any)) { session.Ask("delete", At(selected)); askAt = 0; }
        if (ui.Button("GO TO", help: "Asks the game to bring it into view", enabled: any)) session.Ask("select", At(selected, ("focus", true)));
        ui.EndPanel();

        ui.BeginPanel("live tree", new Rectangle(at.X, at.Y + head, at.Width, at.Height - head));
        if (Searching) List(found, 0); else List(tops, 0);
        ui.EndPanel();
    }

    void Made(string what, JsonObject with) => session.Ask(what, with, reply =>
    {
        if (reply["error"] is { } wrong) { say("the game: " + wrong, true); return; }
        askAt = 0;
        Select(reply["e"].GetValue<long>());
    });

    void List(Rows rows, int depth)
    {
        if (depth > 60) return;
        int shown = 0;
        // (an answer may come in no other place than Update, so the lists stand still while they are laid out; a click may open one)
        long toggle = 0, pick = 0;
        foreach (var page in rows.Pages)
            foreach (var row in page)
            {
                shown++;
                below.TryGetValue(row.Entity, out var inside);
                if (!ui.SkipRow())
                {
                    var (pressed, toggled) = ui.Branch(row.Title, depth, row.Children > 0, inside != null, row.Entity == selected, row.Prefab != null ? new Color(140, 190, 240) : EditorUi.Ink, false,
                        row.Children > 0 ? row.Children.ToString() : "", help: row.Prefab != null ? "from the prefab " + row.Prefab : null);
                    if (toggled) toggle = row.Entity;
                    if (pressed) pick = row.Entity;
                }
                if (inside != null) List(inside, depth + 1);
            }
        if (shown < rows.Total && !ui.SkipRow() && ui.Item($"{new string(' ', depth * 2)}{rows.Total - shown} more: click to fetch {Math.Min(Page, rows.Total - shown)}", false)) { rows.Next = rows.Pages.Count; askAt = 0; }
        if (toggle != 0 && !below.Remove(toggle)) { below[toggle] = new Rows(); askAt = 0; }
        if (pick != 0) Select(pick);
    }

    void DrawSaid(Rectangle at)
    {
        int top = at.Height * 3 / 5, foot = ui.Row * 2 + 10 + (completions.Length > 0 ? ui.Row * Math.Min(6, completions.Length) : 0);
        if (picture != null)
        {
            ui.BeginPanel("live picture", new Rectangle(at.X, at.Y, at.Width, top));
            ui.Picture(picture, top - 14);
            ui.EndPanel();
        }
        else
        {
            var of = session.Shown;
            if (of != output.Of || of != null && of.Said != output.Said) output = (of?.Said ?? 0, of, of?.Lines ?? []);
            ui.BeginPanel("live output", new Rectangle(at.X, at.Y, at.Width, top));
            if (of != null) ui.Label(of.Line, EditorUi.Ink);
            else ui.Paragraph(project.Play == null ? $"The project's {EditorProject.FileName} has no Play, the command that starts the game (Docs/PlayInEditor.md)." : "What the game prints is shown here.");
            foreach (string line in output.Lines) if (!ui.SkipRow()) ui.Label(line.Replace('\t', ' '));
            if (of is { Running: false }) ui.Label($"ended with {of.ExitCode}", of.Succeeded ? EditorUi.Ink : EditorUi.Red);
            if (output.Said != linesSeen) ui.ScrollHere();
            linesSeen = output.Said;
            ui.EndPanel();
        }
        ui.BeginPanel("live console", new Rectangle(at.X, at.Y + top + 2, at.Width, at.Height - top - foot - 2));
        foreach (string line in console) if (!ui.SkipRow()) ui.Label(line);
        if (consoleSaid != consoleSeen) ui.ScrollHere();
        consoleSeen = consoleSaid;
        ui.EndPanel();
        ui.BeginPanel("live command", new Rectangle(at.X, at.Bottom - foot, at.Width, foot));
        bool can = session.Linked && session.HasConsole;
        foreach (string line in completions.Take(6).ToArray()) if (ui.Item(line, false)) { command = line; completions = []; }
        if (ui.Text("live line", ref command, session.Linked && !session.HasConsole ? "the game gave the link no console" : "a console command, then RUN", clears: false)) completions = [];
        ui.Columns(6);
        if (ui.Button("RUN", help: "Runs it in the game's console (Enter)", enabled: can && command.Trim().Length > 0) || entered && can && command.Trim().Length > 0) { session.Ask("console", new JsonObject { ["line"] = command }); command = ""; completions = []; }
        entered = false;
        if (ui.Button("COMPLETE", help: "How it could go on (Tab)", enabled: can) || completing && can)
            session.Ask("complete", new JsonObject { ["line"] = command }, reply => { if (reply["lines"] is JsonArray lines) completions = lines.Select(l => l.GetValue<string>()).ToArray(); if (completions.Length == 1) { command = completions[0]; completions = []; } });
        completing = false;
        ui.EndPanel();
    }
    bool entered, completing;

    /// <summary>Enter and Tab in the command line, asked before the shell takes them.</summary>
    public void Keyed(Func<Keys, bool> pressed)
    {
        entered = ui.TypingIn("live line") && pressed(Keys.Enter);
        completing = ui.TypingIn("live line") && pressed(Keys.Tab);
    }

    // ---------------------------------------------------------------- the entity
    ComponentType TypeOf(string name)
    {
        if (types.TryGetValue(name, out var known)) return known;
        // (any of the engine's and the game's: a world shows more than a prefab can hold)
        var type = project.Assemblies.Append(typeof(LocalTransform).Assembly).Append(typeof(EcsWorld).Assembly).Select(a => a.GetType(name)).FirstOrDefault(t => t != null);
        return types[name] = type == null ? null : ComponentType.Of(type);
    }

    void DrawEntity()
    {
        if (selected == 0) { ui.Label("click an entity: its components, live"); return; }
        if (late != null && edits == 0 && !ui.Holding && !ui.Typing)
        {
            if (late["gone"] != null) gone = true; else { entity = late; gone = false; }
            late = null;
            values.Clear();
        }
        if (entity == null) { ui.Label(gone ? "it is gone" : "asked for"); return; }
        ui.Label((gone ? "GONE: " : "") + entity["title"], gone ? EditorUi.Red : EditorUi.Ink);
        string prefab = entity["prefab"]?.GetValue<string>(), path = entity["path"]?.GetValue<string>();
        if (prefab != null) ui.Label($"from the prefab {prefab}, entity {path}");
        if (entity["stable"] is { } stable) ui.Label($"from a scene, number {stable}");
        if (entity["parent"]?.GetValue<long>() is { } parent && ui.Item("under " + entity["parentTitle"], false, help: "Selects it")) { Select(parent); return; }
        var components = (JsonObject)entity["components"];
        foreach (var (name, entry) in components.OrderBy(c => c.Key.EndsWith(".Name") ? 0 : c.Key.EndsWith(".LocalTransform") ? 1 : 2).ToArray())
        {
            var type = TypeOf(name);
            string label = name[(name.LastIndexOf('.') + 1)..];
            bool ours = type != null && project.Components.Find(type.Name)?.Type == type.Type;
            var signs = new List<(char, string)> { ('x', "Remove it from the running entity") };
            if (ours && entity["stable"] != null) signs.Add(('s', "Keep these values in the scene it came from, when that is open (a step to undo)"));
            if (ours && prefab != null) signs.Add(('p', $"Keep these values in the prefab {prefab} (a step to undo there)"));
            if (ours) signs.Add(('c', "Keep these values on the entity selected in the scene or prefab edited last (a step to undo)"));
            bool open = ui.Section(label, null, name, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(signs), out char sign);
            if (sign == 'x') { Change("remove", At(selected, ("component", name))); return; }
            if (type == null) { if (open) Raw((JsonObject)entry["value"]); continue; }
            if (!values.TryGetValue(name, out var value))
            {
                try { value = ComponentJson.Read(entry["value"], type.Default()); }
                catch (Exception e) when (e is InvalidOperationException or FormatException or InvalidDataException or ArgumentException) { value = null; }
                values[name] = value;
            }
            if (sign is 's' or 'p' or 'c' && value != null) keep(entity, type, value, sign);
            if (!open) continue;
            if (value == null) { ui.Label("the game's build has it otherwise than the one the editor opened:", EditorUi.Amber); Raw((JsonObject)entry["value"]); continue; }
            if (type.IsTag) { ui.Label("a tag: no fields"); continue; }
            var before = ComponentJson.Write(value) as JsonObject;
            if (!gone && inspector.Edit($"live{selected}.{name}", ref value))
            {
                values[name] = value;
                var changed = new JsonObject();
                foreach (var (field, now) in (JsonObject)ComponentJson.Write(value)) if (!JsonNode.DeepEquals(now, before[field])) changed[field] = now?.DeepClone();
                Change("set", At(selected, ("component", name), ("value", changed)));
            }
            if (entry["links"] is JsonObject links)
                foreach (var (field, to) in links)
                {
                    long target = to["e"].GetValue<long>();
                    if (target == 0) ui.Label($"  {field}: {to["title"]}");
                    else if (ui.Item($"{field}: {to["title"]}", false, help: "Selects it")) { Select(target); return; }
                }
        }
        if (entity["hidden"] is JsonArray { Count: > 0 } hidden) { ui.Space(4); ui.Paragraph("not shown, they hold references: " + string.Join(", ", hidden.Select(h => h.GetValue<string>()))); }
        if (gone) return;
        ui.Space(8);
        if (!ui.Fold("live add", "ADD COMPONENT")) return;
        ui.Text("live adding", ref adding, "search components");
        foreach (var type in project.Components.Types)
        {
            if (components.ContainsKey(type.Type.FullName) || !type.Name.Contains(adding.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            if (ui.Item(type.Name, false, help: type.Type.GetCustomAttribute<TooltipAttribute>()?.Text ?? type.Type.FullName)) { Change("set", At(selected, ("component", type.Type.FullName), ("value", new JsonObject()))); return; }
        }
    }

    void Raw(JsonObject value) { foreach (var (field, v) in value) ui.Label($"{field}: {v?.ToJsonString()}"); }

    /// <summary>Changes the selected entity in the game and asks how it is after that.</summary>
    void Change(string what, JsonObject with)
    {
        long whose = selected;
        int asked = session.Generation;
        edits++;
        late = null;
        session.Ask(what, with, reply =>
        {
            if (whose != selected || asked != session.Generation) return;
            edits = Math.Max(0, edits - 1);
            if (reply["error"] is { } wrong) say("the game: " + wrong, true);
            if (edits == 0) session.Ask("entity", At(selected), now => { if (whose == selected && edits == 0 && now["error"] == null) late = now; });
        });
    }

    public void Dispose() { session.Told -= Told; picture?.Dispose(); }
}
