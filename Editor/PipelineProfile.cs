using System.Text.Json;
using CodexECS;

namespace CodexEngine.Editor;

/// <summary>What the systems of a running pipeline took (EcsPipeline.ExportProfile), to show on the rows of the same pipeline.</summary>
public sealed class PipelineProfile
{
    /// <summary>Microseconds a tick.</summary>
    public readonly record struct Cost(double Took, double Sync, int Runs);

    sealed class Group
    {
        public int Ticks { get; set; }
        public double Microseconds { get; set; }
        public List<Line> Systems { get; set; } = [];
    }
    sealed class Line
    {
        public string Name { get; set; }
        public int Runs { get; set; }
        public double Microseconds { get; set; }
        public double Sync { get; set; }
    }

    readonly Dictionary<string, Group> groups;
    PipelineProfile(Dictionary<string, Group> groups) => this.groups = groups;

    public static PipelineProfile Parse(string json) => new(JsonSerializer.Deserialize<Dictionary<string, Group>>(json) ?? throw new InvalidDataException("the profile is empty"));
    public static PipelineProfile Load(string path) => Parse(File.ReadAllText(path));

    /// <summary>What a system took, or null when the profile does not have it. Of a type that stands there more often, the one at that place among them.</summary>
    public Cost? Of(ESystemCategory category, string system, int which = 0)
    {
        if (!groups.TryGetValue(category.ToString(), out var group)) return null;
        foreach (var line in group.Systems) if (line.Name == system && which-- == 0) return new(line.Microseconds, line.Sync, line.Runs);
        return null;
    }

    /// <summary>How many ticks of a category were measured, and what one took from end to end; 0 where only the systems were timed.</summary>
    public (int Ticks, double Took) Of(ESystemCategory category) => groups.TryGetValue(category.ToString(), out var group) ? (group.Ticks, group.Microseconds) : default;
}
