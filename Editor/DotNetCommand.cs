using CodexEngine.Export;

namespace CodexEngine.Editor;

/// <summary>A project's command with .NET there for it: one that begins with "dotnet" gets the SDK this PC has, or one is downloaded first.</summary>
public static class DotNetCommand
{
    /// <summary>As <see cref="ProjectCommand.Start"/>. While the SDK is on its way <see cref="ProjectCommand.Preparing"/> is true.</summary>
    public static ProjectCommand Start(string line, string root, bool read, IReadOnlyDictionary<string, string> environment = null)
    {
        if (DotNetSdk.Find() is { } there) DotNetSdk.Use(there);
        else if (Path.GetFileNameWithoutExtension(ProjectCommand.Split(line).Program).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            return DotNetSdk.FetchLine is { } fetch
                ? ProjectCommand.Start(line, root, read, environment, (fetch, () => DotNetSdk.Use(DotNetSdk.Find() ?? throw new InvalidOperationException(DotNetSdk.None))))
                : throw new InvalidOperationException(DotNetSdk.None);
        return ProjectCommand.Start(line, root, read, environment);
    }
}
