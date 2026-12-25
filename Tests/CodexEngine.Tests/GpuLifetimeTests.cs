using System.Diagnostics;
using CodexEngine.Rendering;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Tests;

/// <summary>
/// What needs a device of its own, from its making to its end. The engine has one device a process, so each of these runs in a child:
/// the same test again with CODEX_GPU_CHILD set, which then does the work itself.
/// </summary>
static class GpuLifetimeTests
{
    const string Child = "CODEX_GPU_CHILD";
    internal static bool IsChild => Environment.GetEnvironmentVariable(Child) != null;

    static string Run(string test, string cache, string role = "1", bool validation = false) =>
        Run(typeof(GpuLifetimeTests), test, (Child, role), ("CODEX_PIPELINE_CACHE", cache), ("CODEX_VULKAN_VALIDATION", validation ? "1" : "0"));

    /// <summary>Runs one test in a child with these variables set; what it said.</summary>
    internal static string Run(Type tests, string test, params (string Name, string Value)[] variables)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { RedirectStandardOutput = true, RedirectStandardError = true };
        if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet") start.ArgumentList.Add(typeof(GpuLifetimeTests).Assembly.Location);
        start.ArgumentList.Add(tests.Name + "." + test);
        start.ArgumentList.Add("--gpu");
        start.Environment[Child] = "1";
        start.Environment["CODEX_PIPELINE_CACHE"] = start.Environment["CODEX_VULKAN_VALIDATION"] = "0";
        foreach (var (name, value) in variables) start.Environment[name] = value;
        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        string said = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        said += errors.Result;
        Check.That(process.ExitCode == 0 && said.Contains("1 passed, 0 failed"), $"the child ended with {process.ExitCode}: {said[..Math.Min(said.Length, 3000)]}");
        return said;
    }

    /// <summary>A bit of everything the device keeps: buffers, textures, targets, queries, effects with compute, a frame on its way.</summary>
    static void UseTheDevice(GraphicsDevice gpu, bool dispose)
    {
        var kept = new List<IDisposable>();
        T Keep<T>(T thing) where T : IDisposable { kept.Add(thing); return thing; }
        var target = Keep(new RenderTarget2D(gpu, 32, 32, true, SurfaceFormat.HalfVector4, DepthFormat.Depth24Stencil8, 4, RenderTargetUsage.PreserveContents));
        var cube = Keep(new RenderTargetCube(gpu, 16, true, SurfaceFormat.Color, DepthFormat.Depth24));
        var picture = Keep(new Texture2D(gpu, 8, 8, true, SurfaceFormat.Color));
        picture.SetData(new Color[64]);
        Keep(new Texture3D(gpu, 4, 4, 4, false, SurfaceFormat.Color)).SetData(new Color[64]);
        var query = Keep(new OcclusionQuery(gpu));
        var timer = Keep(new GpuTimer(gpu));
        var batch = Keep(new SpriteBatch(gpu));
        var font = Keep(new GridFont(gpu));
        var vertices = Keep(new DynamicVertexBuffer(gpu, VertexPositionColor.VertexDeclaration, 6, BufferUsage.WriteOnly));
        var lights = Keep(new ClusteredLights(gpu));
        var effect = Keep(new BasicEffect(gpu) { VertexColorEnabled = true });
        lights.Begin();
        lights.Add(Lighting.LocalLight.Point(new(0, 0, -5), new(1, 1, 1), 3));
        for (int frame = 0; frame < 5; frame++)
        {
            timer.Begin();
            lights.Build(Matrix.Identity, Matrix.CreatePerspectiveFieldOfView(1, 16 / 9f, .1f, 100));
            gpu.SetRenderTarget(target);
            gpu.Clear(Color.Black);
            vertices.SetData(GpuLab.Quad(-1, -1, 1, 1, .5f, Color.Red), 0, 6, SetDataOptions.Discard);
            gpu.SetVertexBuffer(vertices);
            effect.CurrentTechnique.Passes[0].Apply();
            query.Begin();
            gpu.DrawPrimitives(PrimitiveType.TriangleList, 0, 2);
            query.End();
            for (int face = 0; face < 6; face++) { gpu.SetRenderTarget(cube, (CubeMapFace) face); gpu.Clear(Color.Blue); }
            gpu.SetRenderTarget(null);
            gpu.Clear(Color.Gray);
            batch.Begin();
            batch.Draw(target, new Rectangle(0, 0, 32, 32), Color.White);
            batch.Draw(picture, Vector2.Zero, Color.White);
            font.Draw(batch, "ok", 2, 2, 12, Color.White);
            batch.End();
            timer.End();
            gpu.Present();
            _ = query.IsComplete;
        }
        if (dispose) foreach (var thing in kept) thing.Dispose();
    }

    [Test(Gpu = true)]
    public static void ADeviceEndsCleanWithEverythingItMade()
    {
        if (IsChild)
        {
            bool dispose = Environment.GetEnvironmentVariable(Child) == "dispose";
            var gpu = GpuLab.Open();
            int events = 0;
            gpu.Disposing += (_, _) => events++;
            UseTheDevice(gpu, dispose);
            var left = new Texture2D(gpu, 4, 4);
            gpu.Dispose();
            gpu.Dispose();
            Check.That(gpu.IsDisposed && left.IsDisposed && events == 1, "the device takes what is left with it, once");
            GpuDeviceTests.Throws<ObjectDisposedException>(() => gpu.Clear(Color.Black), "a clear after the end");
            // Another one after it.
            var next = GpuLab.Open(16, 16);
            next.Clear(Color.Orange);
            var p = new Color[256];
            next.GetBackBufferData(p);
            Check.That(p[7] == Color.Orange, "a second device works");
            next.Dispose();
            return;
        }
        foreach (string way in new[] { "dispose", "leave" })
        {
            string said = Run(nameof(ADeviceEndsCleanWithEverythingItMade), "0", way, validation: true);
            // (without the validation layer installed this proves only that nothing crashes)
            Check.That(!said.Contains("VUID") && !said.Contains("Validation Error"), way + ": the validation layer objects: " + said[..Math.Min(said.Length, 4000)]);
        }
    }

    [Test(Gpu = true)]
    public static void TheDeviceHasWhatStockShadersDeclare()
    {
        if (IsChild)
        {
            var gpu = GpuLab.Open();
            // (each of them cuts by alpha somewhere)
            foreach (string name in new[] { "Surface", "CharacterLit", "Decals" })
            {
                using var effect = new Effect(gpu, File.ReadAllBytes(Path.Combine(GpuScene.Content, name + ".cfx")));
                foreach (var technique in effect.Techniques)
                {
                    effect.CurrentTechnique = technique;
                    foreach (var pass in technique.Passes)
                    {
                        pass.Apply();
                        try { gpu.DrawUserPrimitives(PrimitiveType.TriangleList, GpuLab.Quad(-1, -1, 1, 1, .5f, Color.Red), 0, 2); }
                        catch (InvalidOperationException) { }   // a technique of another vertex format
                    }
                }
            }
            gpu.Present();
            gpu.Dispose();
            return;
        }
        string said = Run(nameof(TheDeviceHasWhatStockShadersDeclare), "0", validation: true);
        Check.That(!said.Contains("pCode-08740"), "a shader needs a feature the device was made without: " + said[..Math.Min(said.Length, 1500)]);
    }

    [Test(Gpu = true)]
    public static void PipelinesOfOneRunAreWarmInTheNext()
    {
        if (IsChild)
        {
            var gpu = GpuLab.Open();
            UseTheDevice(gpu, true);
            gpu.Dispose();
            return;
        }
        string folder = Path.Combine(Path.GetTempPath(), "codex-pipelines-" + Environment.ProcessId);
        try
        {
            Run(nameof(PipelinesOfOneRunAreWarmInTheNext), folder);
            string recipes = Directory.GetFiles(folder, "recipes-*.txt").Single();
            var first = File.ReadAllLines(recipes);
            Check.That(first.Length >= 3 && first.Skip(1).All(l => l.StartsWith("0 ") && l.Split('|').Length == 13), "a line for each pipeline drawn with: " + first.Length);
            Check.That(new FileInfo(Directory.GetFiles(folder, "pipelines-*.bin").Single()).Length >= 32, "and the driver's own cache (Mesa on the CPU keeps no more than its header)");

            // A second run reads them, keeps them, ages one of an effect it loads but does not draw that way, and drops lines that are no recipe.
            string stale = first[1][..^1] + "1";
            Check.That(stale != first[1], "a recipe nobody draws with (wire frame)");
            File.WriteAllLines(recipes, [.. first, stale, "nonsense", "3 a|b"]);
            Run(nameof(PipelinesOfOneRunAreWarmInTheNext), folder);
            var second = File.ReadAllLines(recipes);
            Check.That(first.Skip(1).All(second.Contains), "all still there");
            Check.That(second.Contains("1 " + stale[2..]), "the unused one is a run older");
            Check.That(!second.Contains("nonsense"), "what is no recipe is gone");

            // Spoilt files do not stop a start.
            File.WriteAllBytes(Directory.GetFiles(folder, "pipelines-*.bin").Single(), new byte[100]);
            File.WriteAllText(recipes, "from another version\n");
            Run(nameof(PipelinesOfOneRunAreWarmInTheNext), folder);
            Check.That(File.ReadAllLines(recipes).Length == first.Length, "written anew");
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
