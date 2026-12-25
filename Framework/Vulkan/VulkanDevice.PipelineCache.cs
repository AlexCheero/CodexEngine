using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Brutal.VulkanApi;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Framework.Vulkan;

/// <summary>
/// A graphics pipeline as a later run can build it again: the effect (<see cref="EffectProgram.Fingerprint"/>), its vertex
/// and fragment entry points, the vertex layout, blend, target formats, samples, topology class and fill mode. One line of
/// the recipe file (<see cref="VulkanDevice"/>, PipelineCache).
/// </summary>
internal sealed class PipelineRecipe
{
    /// <summary>The recipe as text (the line after its idle count), which also keys it.</summary>
    public string Id;
    public string Program, Vertex, Fragment;
    public (int Stride, int Frequency, VertexElement[] Elements)[] Layout;
    public long Blend;
    public int Color0, Color1, Color2, Color3, Depth, Samples, Topology, Fill;
    /// <summary>The samples written, -1 for all.</summary>
    public int SampleMask;
    /// <summary>Runs, as loaded, that loaded its effect without drawing with it.</summary>
    public int Idle;
    /// <summary>Drawn with in this run; <see cref="Broken"/>: failed to build, dropped at the next save.</summary>
    public bool Used, Broken;
}

/// <summary>
/// Pipelines built before they are drawn with, and kept across runs. Vulkan builds a pipeline per effect pass, vertex layout,
/// blend and target formats; built on the first draw that needs it, each new one stalled the frame that drew it (tens of
/// milliseconds without a cache), which showed as stutter in a match's first seconds, as every pass, effect and interface
/// element was drawn for the first time. Now:
/// <list type="bullet">
/// <item>a <c>VkPipelineCache</c>, saved per GPU, makes a pipeline built in an earlier run cheap to build again;</item>
/// <item>every pipeline drawn with is recorded as a <see cref="PipelineRecipe"/>, and when an effect loads (<see cref="LoadProgram"/>,
/// during the loading screen) the recipes recorded for it are built at once, so the match's first frames find them built.
/// Recipes name effects by their techniques and entry points, so they outlive shader edits (the rebuilt code is compiled at
/// load instead);</item>
/// <item>compute pipelines depend on nothing but their shader and are built when their effect loads.</item>
/// </list>
/// Files: <c>%LOCALAPPDATA%\CodexEngine\&lt;game&gt;\PipelineCache</c>, or the folder <c>CODEX_PIPELINE_CACHE</c> names
/// (<c>0</c>: nothing kept on disk). Saved when the device is disposed, and in the background once no pipeline was built
/// for <see cref="QuietFramesBeforeSave"/> frames, so a run that does not end cleanly keeps them too.
/// </summary>
internal sealed unsafe partial class VulkanDevice
{
    const string RecipeHeader = "# CodexEngine pipeline recipes 1";
    /// <summary>A recipe is dropped after this many runs that loaded its effect but never drew with it.</summary>
    const int MaxIdleRuns = 30;
    const int QuietFramesBeforeSave = 600;

    VkPipelineCache pipelineCache;
    string cacheFile, recipeFile;
    int renderThread;
    readonly Dictionary<string, PipelineRecipe> recipes = new();
    readonly Dictionary<string, List<PipelineRecipe>> recipesByProgram = new();
    /// <summary>The fingerprints of the effects loaded in this run (their unused recipes age at the save).</summary>
    readonly HashSet<string> programsLoaded = new();
    /// <summary>Programs loaded off the render thread, warmed at the next frame.</summary>
    readonly List<EffectProgram> warmPending = [];
    bool cacheDirty;
    int quietFrames;
    Task pendingSave;

    void CreatePipelineCache(in VkPhysicalDeviceProperties properties)
    {
        renderThread = Environment.CurrentManagedThreadId;
        byte[] data = null;
        string folder = CacheFolder();
        if (folder != null)
        {
            string gpu = ((uint) properties.VendorID).ToString("x4", CultureInfo.InvariantCulture) + "-" + ((uint) properties.DeviceID).ToString("x4", CultureInfo.InvariantCulture);
            cacheFile = Path.Combine(folder, "pipelines-" + gpu + ".bin");
            recipeFile = Path.Combine(folder, "recipes-" + gpu + ".txt");
            try
            {
                if (File.Exists(cacheFile)) data = File.ReadAllBytes(cacheFile);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            // The driver checks the header too; data from another GPU or driver is not handed to it at all.
            if (data != null && !HeaderMatches(data, properties)) data = null;
            LoadRecipes();
        }
        try
        {
            fixed (byte* initial = data)
                pipelineCache = device.CreatePipelineCache(new VkPipelineCacheCreateInfo
                {
                    InitialDataSize = (nuint) (data?.Length ?? 0),
                    InitialData = initial,
                }, null);
        }
        catch (Exception) when (data != null)
        {
            pipelineCache = device.CreatePipelineCache(new VkPipelineCacheCreateInfo(), null);
        }
    }

    static string CacheFolder()
    {
        string chosen = Environment.GetEnvironmentVariable("CODEX_PIPELINE_CACHE");
        if (chosen == "0") return null;
        if (!string.IsNullOrEmpty(chosen)) return chosen;
        string game = Assembly.GetEntryAssembly()?.GetName().Name ?? "Game";
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexEngine", game, "PipelineCache");
    }

    /// <summary>Whether cache data was written for this GPU and driver (VkPipelineCacheHeaderVersionOne).</summary>
    static bool HeaderMatches(byte[] data, VkPhysicalDeviceProperties properties)
    {
        if (data.Length < 32) return false;
        if (BitConverter.ToUInt32(data, 4) != 1) return false;
        if (BitConverter.ToUInt32(data, 8) != (uint) properties.VendorID || BitConverter.ToUInt32(data, 12) != (uint) properties.DeviceID) return false;
        byte* uuid = properties.PipelineCacheUUID;
        for (int i = 0; i < 16; i++)
            if (data[16 + i] != uuid[i]) return false;
        return true;
    }

    #region Recipes

    void LoadRecipes()
    {
        string[] lines;
        try
        {
            if (!File.Exists(recipeFile)) return;
            lines = File.ReadAllLines(recipeFile, Encoding.UTF8);
        }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }
        if (lines.Length == 0 || lines[0] != RecipeHeader) return;
        for (int i = 1; i < lines.Length; i++)
        {
            if (!SplitLine(lines[i], out int idle, out string id) || recipes.ContainsKey(id)) continue;
            var r = ParseRecipe(id);
            if (r == null) continue;
            r.Idle = idle;
            AddRecipe(r);
        }
    }

    static bool SplitLine(string line, out int idle, out string id)
    {
        idle = 0; id = null;
        int space = line.IndexOf(' ');
        if (space <= 0 || !int.TryParse(line.AsSpan(0, space), NumberStyles.Integer, CultureInfo.InvariantCulture, out idle)) return false;
        id = line.Substring(space + 1);
        return true;
    }

    void AddRecipe(PipelineRecipe r)
    {
        recipes.Add(r.Id, r);
        if (!recipesByProgram.TryGetValue(r.Program, out var list)) recipesByProgram.Add(r.Program, list = []);
        list.Add(r);
    }

    static PipelineRecipe ParseRecipe(string id)
    {
        var f = id.Split('|');
        if (f.Length is not (13 or 14)) return null;
        try
        {
            static int I(string s) => int.Parse(s, NumberStyles.Integer, CultureInfo.InvariantCulture);
            return new PipelineRecipe
            {
                Id = id,
                Program = f[0], Vertex = f[1], Fragment = f[2],
                Layout = ParseLayout(f[3]),
                Blend = long.Parse(f[4], NumberStyles.Integer, CultureInfo.InvariantCulture),
                Color0 = I(f[5]), Color1 = I(f[6]), Color2 = I(f[7]), Color3 = I(f[8]),
                Depth = I(f[9]), Samples = I(f[10]), Topology = I(f[11]), Fill = I(f[12]), SampleMask = f.Length > 13 ? I(f[13]) : -1,
            };
        }
        catch (FormatException) { return null; }
        catch (OverflowException) { return null; }
        catch (IndexOutOfRangeException) { return null; }
    }

    /// <summary>A vertex layout as text: streams split by '/', each "stride:frequency:" and its elements "offset.format.usage.index" split by ','.</summary>
    static string LayoutText((int Stride, int Frequency, VertexElement[] Elements)[] layout)
    {
        var text = new StringBuilder();
        for (int s = 0; s < layout.Length; s++)
        {
            if (s > 0) text.Append('/');
            text.Append(layout[s].Stride).Append(':').Append(layout[s].Frequency).Append(':');
            var elements = layout[s].Elements;
            for (int e = 0; e < elements.Length; e++)
            {
                if (e > 0) text.Append(',');
                text.Append(elements[e].Offset).Append('.').Append((int) elements[e].VertexElementFormat).Append('.')
                    .Append((int) elements[e].VertexElementUsage).Append('.').Append(elements[e].UsageIndex);
            }
        }
        return text.ToString();
    }

    static (int Stride, int Frequency, VertexElement[] Elements)[] ParseLayout(string text)
    {
        if (text.Length == 0) return [];
        static int I(string s) => int.Parse(s, NumberStyles.Integer, CultureInfo.InvariantCulture);
        var streams = text.Split('/');
        var layout = new (int, int, VertexElement[])[streams.Length];
        for (int s = 0; s < streams.Length; s++)
        {
            var parts = streams[s].Split(':');
            if (parts.Length != 3) throw new FormatException("Bad vertex stream in a pipeline recipe.");
            var elementTexts = parts[2].Length == 0 ? [] : parts[2].Split(',');
            var elements = new VertexElement[elementTexts.Length];
            for (int e = 0; e < elements.Length; e++)
            {
                var v = elementTexts[e].Split('.');
                if (v.Length != 4) throw new FormatException("Bad vertex element in a pipeline recipe.");
                elements[e] = new VertexElement(I(v[0]), (VertexElementFormat) I(v[1]), (VertexElementUsage) I(v[2]), I(v[3]));
            }
            layout[s] = (I(parts[0]), I(parts[1]), elements);
        }
        return layout;
    }

    /// <summary>Records the pipeline a draw built (or finds its recipe), so later runs build it when its effect loads.</summary>
    PipelineRecipe Record(EffectProgram p, in PipelineKey key)
    {
        if (recipeFile == null) return null;
        var inv = CultureInfo.InvariantCulture;
        string id = string.Join('|',
            p.Fingerprint, p.Shaders[key.Vertex].Name, key.Fragment >= 0 ? p.Shaders[key.Fragment].Name : "", layoutTexts[key.Layout],
            key.Blend.ToString(inv), key.Color0.ToString(inv), key.Color1.ToString(inv), key.Color2.ToString(inv), key.Color3.ToString(inv),
            key.Depth.ToString(inv), key.Samples.ToString(inv), key.Topology.ToString(inv), key.Fill.ToString(inv));
        if (key.SampleMask != -1) id += "|" + key.SampleMask.ToString(inv);
        if (!recipes.TryGetValue(id, out var r))
        {
            r = ParseRecipe(id);
            if (r == null) return null;
            AddRecipe(r);
            CacheChanged();
        }
        r.Used = true;
        return r;
    }

    #endregion

    #region Warming

    /// <summary>
    /// Builds a newly loaded program's compute pipelines and the graphics pipelines its recipes describe. On the render
    /// thread at once (an effect loads during a loading screen); a program loaded on another thread waits for the next frame.
    /// </summary>
    void WarmPipelines(EffectProgram p)
    {
        if (Environment.CurrentManagedThreadId != renderThread)
        {
            lock (sync) warmPending.Add(p);
            return;
        }
        programsLoaded.Add(p.Fingerprint);
        for (int i = 0; i < p.Shaders.Length; i++)
            if (p.Shaders[i].Stage == VkShaderStageFlags.ComputeBit)
            {
                try { ComputePipeline(p, i); }
                catch (InvalidOperationException) { }
            }
        if (!recipesByProgram.TryGetValue(p.Fingerprint, out var list)) return;
        foreach (var r in list)
        {
            if (r.Broken) continue;
            int vertex = p.FindShader(r.Vertex, VkShaderStageFlags.VertexBit);
            if (vertex < 0) continue;
            int fragment = -1;
            if (r.Fragment.Length > 0 && (fragment = p.FindShader(r.Fragment, VkShaderStageFlags.FragmentBit)) < 0) continue;
            var key = new PipelineKey(p.Id, vertex, fragment, LayoutIndex(r.Layout), r.Blend, r.Color0, r.Color1, r.Color2, r.Color3,
                r.Depth, r.Samples, r.Topology, r.Fill, r.SampleMask);
            if (pipelines.ContainsKey(key)) continue;
            try { pipelines.Add(key, new PipelineEntry(CreatePipeline(p, key), r)); }
            catch (InvalidOperationException) { r.Broken = true; }
        }
    }

    /// <summary>
    /// A pipeline was built (its build began at <paramref name="started"/>, a Stopwatch timestamp). One that took over a
    /// millisecond was most likely compiled rather than found in the cache, so the cache has new data: it is saved once the run
    /// goes <see cref="QuietFramesBeforeSave"/> frames without another.
    /// </summary>
    void PipelineCreated(long started)
    {
        if (Stopwatch.GetElapsedTime(started).TotalMilliseconds > 1) CacheChanged();
    }

    void CacheChanged()
    {
        cacheDirty = true;
        quietFrames = 0;
    }

    /// <summary>At each frame's start: programs loaded off the render thread are warmed, and a quiet run saves the cache.</summary>
    void PipelineCacheFrame()
    {
        EffectProgram[] pending = null;
        lock (sync)
        {
            if (warmPending.Count > 0)
            {
                pending = warmPending.ToArray();
                warmPending.Clear();
            }
        }
        if (pending != null) foreach (var p in pending) WarmPipelines(p);
        if (cacheDirty && ++quietFrames >= QuietFramesBeforeSave) SavePipelineCache(wait: false);
    }

    #endregion

    #region Saving

    /// <summary>
    /// Writes the cache data and the recipes (merged with recipes another run saved meanwhile). The recipe lines are taken
    /// here; the cache data is read and the files are written by a background task (a pipeline cache may be read while other
    /// threads build with it), which <paramref name="wait"/> waits for (at dispose).
    /// </summary>
    void SavePipelineCache(bool wait)
    {
        cacheDirty = false;
        quietFrames = 0;
        if (recipeFile == null || pipelineCache.IsNull()) return;
        var lines = new List<string>(recipes.Count + 1) { RecipeHeader };
        var known = new HashSet<string>(recipes.Keys);
        foreach (var r in recipes.Values)
        {
            if (r.Broken) continue;
            int idle = r.Used ? 0 : r.Idle + (programsLoaded.Contains(r.Program) ? 1 : 0);
            if (idle <= MaxIdleRuns) lines.Add(idle.ToString(CultureInfo.InvariantCulture) + " " + r.Id);
        }
        string cachePath = cacheFile, recipePath = recipeFile;
        pendingSave?.Wait();
        var task = Task.Run(() => WriteCacheFiles(cachePath, recipePath, CacheData(), lines, known));
        if (wait) task.Wait();
        else pendingSave = task;
    }

    byte[] CacheData()
    {
        nuint size = 0;
        if (device.PInvoke.vkGetPipelineCacheData.Invoke(device.Handle, pipelineCache, &size, null) != VkResult.Success || size == 0) return null;
        var data = new byte[(int) size];
        fixed (byte* bytes = data)
        {
            var result = device.PInvoke.vkGetPipelineCacheData.Invoke(device.Handle, pipelineCache, &size, bytes);
            if (result != VkResult.Success) return null;
        }
        return (int) size == data.Length ? data : data.AsSpan(0, (int) size).ToArray();
    }

    static void WriteCacheFiles(string cachePath, string recipePath, byte[] data, List<string> lines, HashSet<string> known)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(recipePath));
            // Recipes another run saved since this one loaded the file stay.
            if (File.Exists(recipePath))
            {
                var disk = File.ReadAllLines(recipePath, Encoding.UTF8);
                if (disk.Length > 0 && disk[0] == RecipeHeader)
                    for (int i = 1; i < disk.Length; i++)
                        if (SplitLine(disk[i], out _, out string id) && known.Add(id)) lines.Add(disk[i]);
            }
            WriteReplacing(recipePath, Encoding.UTF8.GetBytes(string.Join('\n', lines) + "\n"));
            if (data != null) WriteReplacing(cachePath, data);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Writes a file whole through a temporary beside it, so a reader never sees half of it.</summary>
    static void WriteReplacing(string path, byte[] bytes)
    {
        string temporary = path + "." + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + ".tmp";
        File.WriteAllBytes(temporary, bytes);
        File.Move(temporary, path, true);
    }

    void DestroyPipelineCache()
    {
        SavePipelineCache(wait: true);
        if (!pipelineCache.IsNull()) device.DestroyPipelineCache(pipelineCache, null);
        pipelineCache = default;
    }

    #endregion
}
