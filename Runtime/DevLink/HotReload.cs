using System.Reflection.Metadata;
using CodexECS;
using CodexEngine.Runtime.Entities;

[assembly: MetadataUpdateHandler(typeof(CodexEngine.DevLink.HotReload))]

namespace CodexEngine.DevLink;

/// <summary>
/// What the engine does when .NET puts changed code into the running program (<c>dotnet watch</c>, a debugger): it forgets what it had
/// read from the types, and counts the change. .NET calls it on a thread of its own at any time, so a game does its part at a moment of
/// its own: the editor's link raises <see cref="DevLinkServer.CodeChanged"/> between ticks, and any other loop can compare <see cref="Count"/>.
/// </summary>
public static class HotReload
{
    static int count;
    static Type[] last = [];

    /// <summary>How often code was changed since the program began.</summary>
    public static int Count => Volatile.Read(ref count);
    /// <summary>The types changed the last time; empty: it is not known which.</summary>
    public static IReadOnlyList<Type> Changed => Volatile.Read(ref last);

    /// <summary>.NET calls this first, by its name.</summary>
    internal static void ClearCache(Type[] types)
    {
        ComponentJson.Forget();
        SystemCatalog.Refresh();
    }

    /// <summary>And then this.</summary>
    internal static void UpdateApplication(Type[] types)
    {
        Volatile.Write(ref last, types ?? []);
        Interlocked.Increment(ref count);
    }
}
