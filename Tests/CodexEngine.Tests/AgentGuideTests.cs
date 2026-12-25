using System.Text.RegularExpressions;
using CodexECS;

namespace CodexEngine.Tests;

/// <summary>Docs/AgentGuide.md stays true: the paths it names exist, and its example is the code below, which runs.</summary>
static class AgentGuideTests
{
    // The example of section 4: change it here and in the guide.
    public struct Heat : IComponent { public float Value; }
    public struct Cooling : IComponent { public float Rate; }
    public sealed class Climate { public float Outside; }              // shared, read-only during the tick: a service

    /// <summary>Brings what cools down towards the temperature outside.</summary>
    [System(ESystemCategory.FixedUpdate)]
    public sealed class CoolingSystem : EcsSystem
    {
        readonly EcsFilter cooling;
        readonly ComponentsPool<Heat> heats;
        readonly ComponentsPool<Cooling> rates;
        readonly Climate climate;

        public CoolingSystem(EcsWorld world)                           // everything is fetched once, here
        {
            cooling = world.Filter().With<Heat>().With<Cooling>().Build();
            heats = world.GetComponentsPool<Heat>();
            rates = world.GetComponentsPool<Cooling>();
            climate = world.Service<Climate>();
        }

        public override void Tick(EcsWorld world)                      // allocates nothing
        {
            foreach (int id in cooling)
            {
                ref var heat = ref heats[id];
                ref readonly var rate = ref rates[id];
                heat.Value += (climate.Outside - heat.Value) * rate.Rate;
            }
        }
    }

    [Test]
    public static void TheExampleWorks()
    {
        var world = new EcsWorld();
        world.SetService(new Climate { Outside = 10 });                    // services before systems
        var host = new PipelineHost(world, new PipelineAsset().Add<CoolingSystem>(ESystemCategory.FixedUpdate));
        host.Start();
        int id = world.Create();
        world.Add(id, new Heat { Value = 90 });
        world.Add(id, new Cooling { Rate = .5f });
        host.Tick(ESystemCategory.FixedUpdate);
        Check.Near(world.Get<Heat>(id).Value, 50, 1e-4f, "half of the way");
    }

    [Test]
    public static void TheExampleIsTheGuides()
    {
        string root = Root(), guide = File.ReadAllText(Path.Combine(root, "Docs", "AgentGuide.md")).ReplaceLineEndings("\n");
        string section = guide[guide.IndexOf("## 4. ", StringComparison.Ordinal)..guide.IndexOf("## 5. ", StringComparison.Ordinal)];
        string example = Regex.Match(section, "```csharp\n(.*?)```", RegexOptions.Singleline).Groups[1].Value;
        var here = File.ReadLines(Path.Combine(root, "Tests", "CodexEngine.Tests", "AgentGuideTests.cs")).Select(l => l.Trim()).ToHashSet();
        Check.That(example.Length > 0, "the guide has an example");
        foreach (string line in example.Split('\n')) Check.That(here.Contains(line.Trim()), $"the guide's example differs from this file: {line}");
    }

    [Test]
    public static void ThePathsExist()
    {
        string root = Root(); int paths = 0;
        foreach (string doc in new[] { "Docs/AgentGuide.md", "Docs/CodeGeneration.md", "AGENTS.md" })
            foreach (Match quoted in Regex.Matches(File.ReadAllText(Path.Combine(root, doc)), "`((?:Docs|Tools|Tests|Runtime|Rendering|CodexECS|CodexNetworking|Framework|Samples|Templates|ThirdParty)/[A-Za-z0-9_./-]+)"))
            {
                string path = quoted.Groups[1].Value.TrimEnd('.');
                paths++;
                Check.That(Path.Exists(Path.Combine(root, path)), $"{doc} names {path}, which is not there");
            }
        Check.That(paths > 40, $"{paths} paths were read out of the documents");
    }

    static string Root()
    {
        string root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "CodexEngine.sln"))) root = Path.GetDirectoryName(root);
        Check.That(root != null, "the tests run inside the repository");
        return root;
    }
}
