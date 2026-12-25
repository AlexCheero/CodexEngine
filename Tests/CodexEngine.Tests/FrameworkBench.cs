using System.Diagnostics;
using Microsoft.Xna.Framework;

namespace CodexEngine.Tests;

/// <summary>What the framework's matrices cost; run by name only.</summary>
static class FrameworkBench
{
    [Test]
    public static void BenchMatrix()
    {
        const int count = 1000;
        var a = new Matrix[count]; var into = new Matrix[count];
        for (int i = 0; i < count; i++) a[i] = Matrix.CreateFromYawPitchRoll(i, i * .5f, i * .25f) * Matrix.CreateTranslation(i, 1, 2);
        var by = Matrix.CreatePerspectiveFieldOfView(1, 1.5f, .1f, 100);
        foreach (var (name, body) in new (string, Action)[] {
            ("Matrix.Multiply(ref, ref, out)", () => { for (int i = 0; i < count; i++) Matrix.Multiply(ref a[i], ref by, out into[i]); }),
            ("a * b", () => { for (int i = 0; i < count; i++) into[i] = a[i] * by; }),
            ("Matrix.Identity", () => { for (int i = 0; i < count; i++) into[i] = Matrix.Identity; }) })
        {
            for (int round = 0; round < 4; round++) { for (int i = 0; i < 40; i++) body(); Thread.Sleep(120); }
            double best = double.MaxValue;
            for (int i = 0; i < 2000; i++) { long at = Stopwatch.GetTimestamp(); body(); best = Math.Min(best, Stopwatch.GetElapsedTime(at).TotalNanoseconds); }
            Console.WriteLine($"     {name,-34} {best / count,8:F2} ns");
        }
    }

    [Test(Gpu = true)]
    public static void BenchEffectParameter()
    {
        var gpu = GpuLab.Device;
        using var effect = new Microsoft.Xna.Framework.Graphics.Effect(gpu, File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Content", "Material.cfx")));
        var names = effect.Parameters.Select(p => p.Name).ToArray();
        int found = 0;
        void All() { foreach (string name in names) if (effect.Parameters[name] != null) found++; }
        for (int round = 0; round < 4; round++) { for (int i = 0; i < 40; i++) All(); Thread.Sleep(120); }
        double best = double.MaxValue;
        for (int i = 0; i < 2000; i++) { long at = Stopwatch.GetTimestamp(); All(); best = Math.Min(best, Stopwatch.GetElapsedTime(at).TotalNanoseconds); }
        Console.WriteLine($"     Parameters[name], {names.Length} parameters {best / names.Length,8:F2} ns");
        Check.That(found % names.Length == 0, "each is found");
    }
}
