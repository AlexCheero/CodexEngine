using System.Text.Json;
using System.Text.Json.Nodes;
using CodexECS;
using CodexEngine.Diagnostics;
using Microsoft.Xna.Framework;

namespace CodexEngine.Editor;

/// <summary>
/// What the running game's frames take: a history of frame times and allocations, the systems of its pipelines with their waits, stages,
/// critical path and bytes, clocks' sections and the GPU's passes, collections and memory. The game measures only while this is shown
/// or recording. A recording is a file of its reports (<see cref="ProfileRecording"/>), saved and opened here.
/// </summary>
public sealed class ProfilerView
{
    /// <summary>Reports kept: at two a second, ten minutes.</summary>
    const int Most = 1200;
    /// <summary>Frames in the graph.</summary>
    const int Wide = 400;

    readonly EditorProject project;
    readonly EditorUi ui;
    readonly PlaySession session;
    readonly Action<string, bool> say;
    ProfileRecording recording = new();
    string file;
    /// <summary>The report looked at; -1: the newest, as they come.</summary>
    int chosen = -1;
    bool held, bytes;
    char order = 't';
    int measuring = -1;
    string search = "", system;
    readonly float[] graph = new float[Wide];
    readonly int[] reportOf = new int[Wide];

    public ProfilerView(EditorProject project, EditorUi ui, PlaySession session, Action<string, bool> say)
    {
        this.project = project; this.ui = ui; this.session = session; this.say = say;
        session.Told += Told;
    }

    public string Title => "profiler" + (file != null ? " " + Path.GetFileName(file) : "");

    void Told(string type, JsonObject message)
    {
        if (type != "profile" || held || file != null) return;
        var report = ProfileRecording.Check(message["report"].Deserialize<ProfileReport>(ProfileRecording.Format) ?? throw new InvalidDataException("an empty report"));
        recording.Reports.Add(report);
        if (recording.Reports.Count > Most) { recording.Reports.RemoveAt(0); if (chosen > 0) chosen--; }
    }

    /// <summary>Once a frame, shown or not: the game is asked to measure while it is.</summary>
    public void Update(bool shown)
    {
        if (!session.Linked) { measuring = -1; return; }
        bool want = shown && file == null && !held;
        if (want == (measuring == session.Generation)) return;
        measuring = want ? session.Generation : -1;
        if (want) recording.Game = project.Name;
        session.Ask("profile", new JsonObject { ["on"] = want, ["every"] = .5 });
    }

    public void TopBar(Rectangle at)
    {
        ui.BeginPanel("top", at, EditorUi.Edge);
        ui.Columns(8);
        if (ui.Button(held ? "GO ON" : "HOLD", held, "Stops measuring and keeps what is there to look at", enabled: file == null)) held = !held;
        if (ui.Button("NEWEST", chosen < 0, "Follows the newest report; a click on the graph looks at an older one")) chosen = -1;
        if (ui.Button("BYTES", bytes, "The graph shows what a frame allocates in place of its time")) bytes = !bytes;
        if (ui.Button("CLEAR", help: file != null ? "Closes the file and measures anew" : "Forgets what was measured")) { recording = new() { Game = project.Name }; file = null; chosen = -1; }
        if (ui.Button("SAVE", help: $"Writes the reports into {project.Profiles}", enabled: recording.Reports.Count > 0 && file == null)) Save();
        ui.EndPanel();
    }

    void Save()
    {
        string path = Path.Combine(project.Profiles, $"{DateTime.Now:yyyy-MM-dd HH-mm-ss}.json");
        try { recording.Save(path); say("written " + path, false); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { say(e.Message, true); }
        files = null;
    }

    void Open(string path)
    {
        try { recording = ProfileRecording.Load(path); file = path; chosen = -1; say($"{Path.GetFileName(path)}: {recording.Reports.Count} reports of {recording.Game}", false); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { say(e.Message, true); }
    }

    ProfileReport Shown => recording.Reports.Count == 0 ? null : recording.Reports[chosen < 0 ? ^1 : Math.Min(chosen, recording.Reports.Count - 1)];

    public void Draw(Rectangle left, Rectangle middle, Rectangle right)
    {
        var report = Shown;
        ui.BeginPanel("profile sums", left);
        Sums(report);
        ui.EndPanel();
        int head = ui.Row * 11 + 12;
        ui.BeginPanel("profile graph", new Rectangle(middle.X, middle.Y, middle.Width, head));
        DrawGraph(report);
        ui.EndPanel();
        ui.BeginPanel("profile systems", new Rectangle(middle.X, middle.Y + head, middle.Width, middle.Height - head));
        Systems(report);
        ui.EndPanel();
        ui.BeginPanel("profile one", right);
        One(report);
        ui.EndPanel();
    }

    void Sums(ProfileReport r)
    {
        if (r == null) { ui.Label(session.Linked ? "measuring" : "no game runs: PLAY (F5), or open a recording"); Files(); return; }
        ui.Label($"FRAMES {r.Frame - r.FrameMs.Length + 1} TO {r.Frame}", EditorUi.Ink);
        if (r.FrameMs.Length > 0)
        {
            float worst = r.FrameMs.Max(), mean = r.FrameMs.Average();
            ui.Entry("a frame", false, EditorUi.Ink, $"{mean:0.00} ms, {(mean > 0 ? 1000 / mean : 0):0} a second", help: "On average, from one frame's start to the next");
            ui.Entry("the worst", false, EditorUi.Ink, $"{worst:0.00} ms");
            ui.Entry("allocated", false, EditorUi.Ink, $"{Size(r.FrameBytes.DefaultIfEmpty().Average())} a frame", help: "By the thread that ticks and draws; the link's own work is left out");
        }
        ui.Entry("by all threads", false, EditorUi.Dim, Size(r.AllBytes) + " a frame", help: "The link's threads are among them while the editor looks: a few KB");
        ui.Entry("collections 0, 1, 2", false, r.Collections[2] > 0 ? EditorUi.Amber : EditorUi.Ink, string.Join(", ", r.Collections), help: "Garbage collections in these frames, by generation");
        ui.Entry("held up by them", false, EditorUi.Ink, $"{r.PauseMs:0.00} ms");
        ui.Entry("managed heap", false, EditorUi.Ink, Size(r.Heap));
        ui.Entry("whole program", false, EditorUi.Ink, Size(r.Memory));
        foreach (var of in r.Spans.GroupBy(s => s.Of))
        {
            if (!ui.Section($"{of.Key}: {of.Sum(s => s.Ms):0.00} ms", null, of.Key == "GPU" ? "The GPU's time of each pass of the frame" : "The parts of this clock")) continue;
            foreach (var span in order == 't' ? of.OrderByDescending(s => s.Ms) : of.AsEnumerable()) ui.Entry(span.Name, false, EditorUi.Ink, $"{span.Ms:0.000} ms");
        }
        Files();
    }

    string[] files;
    long filesAt;

    void Files()
    {
        if (!ui.Section("RECORDINGS", null, project.Profiles)) return;
        if (files == null || Environment.TickCount64 - filesAt > 3000)
        {
            files = Directory.Exists(project.Profiles) ? Directory.GetFiles(project.Profiles, "*.json").OrderDescending(StringComparer.Ordinal).ToArray() : [];
            filesAt = Environment.TickCount64;
        }
        foreach (string path in files) if (ui.Item(Path.GetFileNameWithoutExtension(path), path == file)) { Open(path); return; }
        if (files.Length == 0) ui.Label("none yet: SAVE writes one");
    }

    void DrawGraph(ProfileReport shown)
    {
        // The newest frames at the right, or those round the report looked at.
        Array.Clear(graph); Array.Fill(reportOf, -1);
        int last = recording.Reports.Count - 1;
        if (chosen >= 0) for (int ahead = 0; last > chosen && ahead < Wide / 2; ) { ahead = 0; for (int i = chosen + 1; i < last; i++) ahead += recording.Reports[i].FrameMs.Length; if (ahead >= Wide / 2) last--; else break; }
        int at = Wide;
        for (int i = last; i >= 0 && at > 0; i--)
        {
            var values = bytes ? recording.Reports[i].FrameBytes : recording.Reports[i].FrameMs;
            for (int k = values.Length - 1; k >= 0 && at > 0; k--) (graph[--at], reportOf[at]) = (values[k], i);
        }
        var drawn = graph.AsSpan(at);
        float most = 0;
        foreach (float v in drawn) most = Math.Max(most, v);
        ui.Label($"{(bytes ? "BYTES A FRAME" : "MILLISECONDS A FRAME")}, the highest {(bytes ? Size(most) : $"{most:0.00} ms")}{(shown != null && chosen >= 0 ? $"; looking at report {chosen + 1} of {recording.Reports.Count}" : "")}", EditorUi.Ink);
        float clicked = ui.Graph(drawn, 8, EditorUi.On, "A click looks at the report of that frame");
        if (clicked >= 0 && drawn.Length > 0) chosen = reportOf[at + Math.Min(drawn.Length - 1, (int)(clicked * drawn.Length))];
        ui.Text("profile search", ref search, "search systems");
    }

    void Systems(ProfileReport r)
    {
        ui.Columns(5);
        void Order(string label, char its, string help) { if (ui.Button(label, order == its, help)) order = its; }
        Order("BY TIME", 't', "The slowest first"); Order("BY WAIT", 'w', "The longest sync before them first"); Order("BY BYTES", 'b', "What allocates most first"); Order("BY NAME", 'n', null); Order("AS THEY RUN", 'r', "In the pipeline's order");
        if (r == null) return;
        string wanted = search.Trim();
        foreach (var pipeline in r.Pipelines)
            foreach (var group in pipeline.Groups)
            {
                if (!ui.Section($"{pipeline.Name} {group.Name}: {group.Now / 1000:0.000} ms a tick, {(double)group.Ticks / Math.Max(1, r.FrameMs.Length):0.##} ticks a frame", null,
                    $"One after another {group.Serial / 1000:0.000} ms, along the critical path {group.Least / 1000:0.000} ms, in {group.Stages} stages")) continue;
                var systems = group.Systems.Where(s => wanted.Length == 0 || (s.Name ?? "").Contains(wanted, StringComparison.OrdinalIgnoreCase));
                systems = order switch
                {
                    't' => systems.OrderByDescending(s => s.Took), 'w' => systems.OrderByDescending(s => s.Sync), 'b' => systems.OrderByDescending(s => s.Bytes),
                    'n' => systems.OrderBy(s => Short(s.Name), StringComparer.Ordinal), _ => systems,
                };
                foreach (var s in systems)
                {
                    if (ui.SkipRow()) continue;
                    string wait = s.Sync >= .05 ? $"wait {s.Sync,8:0.0}  " : "", made = s.Bytes >= .5 ? $"{Size(s.Bytes),9}  " : "";
                    if (ui.Entry(Short(s.Name), s.Name == system, s.Off ? EditorUi.Dim : EditorUi.Ink, $"{made}{wait}{s.Took,9:0.0} us", s.Bytes >= .5 ? EditorUi.Amber : null, s.Critical ? EditorUi.Amber : null,
                        s.Critical ? "On the critical path: the group gets faster only with it" : s.Name)) system = s.Name;
                }
            }
    }

    /// <summary>The system clicked: its numbers and how they went.</summary>
    void One(ProfileReport r)
    {
        if (system == null) { ui.Paragraph("Click a system: its place in the stages and how its time went. An amber bar: on the critical path. Bytes and waits are shown where there are any."); return; }
        ui.Label(Short(system), EditorUi.Ink);
        ui.Paragraph(system);
        if (r != null)
            foreach (var pipeline in r.Pipelines)
                foreach (var group in pipeline.Groups)
                    foreach (var s in group.Systems)
                    {
                        if (s.Name != system) continue;
                        ui.Space();
                        ui.Label($"{pipeline.Name} {group.Name}{(string.IsNullOrEmpty(s.Group) ? "" : ", " + s.Group)}", EditorUi.Ink);
                        ui.Entry("kind", false, EditorUi.Dim, s.Kind.ToString());
                        ui.Entry("stage", false, EditorUi.Dim, $"{s.Stage + 1} of {group.Stages}");
                        ui.Entry("a tick", false, EditorUi.Dim, $"{s.Took:0.0} us");
                        ui.Entry("share of the group", false, EditorUi.Dim, group.Serial > 0 ? $"{s.Took / group.Serial * 100:0.0} %" : "");
                        ui.Entry("waited before it", false, EditorUi.Dim, $"{s.Sync:0.0} us");
                        ui.Entry("allocated a tick", false, EditorUi.Dim, s.Bytes < 0 ? "not counted" : Size(s.Bytes), help: s.Bytes < 0 ? "It runs on several threads" : null);
                        ui.Entry("ran", false, EditorUi.Dim, $"{s.Runs} times in {group.Ticks} ticks");
                    }
        int many = Math.Min(120, recording.Reports.Count);
        var took = new float[many];
        for (int i = 0; i < many; i++)
            foreach (var pipeline in recording.Reports[recording.Reports.Count - many + i].Pipelines)
                foreach (var group in pipeline.Groups)
                    foreach (var s in group.Systems) if (s.Name == system) took[i] += (float)s.Took;
        ui.Space();
        ui.Label($"us a tick, the last {many} reports, the highest {took.DefaultIfEmpty().Max():0.0}");
        float clicked = ui.Graph(took, 6, EditorUi.On, "A click looks at that report");
        if (clicked >= 0 && many > 0) chosen = recording.Reports.Count - many + Math.Min(many - 1, (int)(clicked * many));
    }

    static string Short(string name) => string.IsNullOrEmpty(name) ? "?" : name[(name.LastIndexOf('.') + 1)..];
    static string Size(double bytes) => bytes < 1000 ? $"{bytes:0} B" : bytes < 1e6 ? $"{bytes / 1024:0.0} KB" : bytes < 1e9 ? $"{bytes / 1048576:0.0} MB" : $"{bytes / 1073741824:0.00} GB";
}
