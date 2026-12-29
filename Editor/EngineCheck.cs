using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;

namespace CodexEngine.Editor;

/// <summary>The game's build uses parts of the engine that this program's own copy of it does not have: one of the two was built from another version.</summary>
public sealed class EngineMismatchException(string message, Exception inner = null) : InvalidOperationException(message, inner);

/// <summary>
/// Whether the editor and the game's build fit together. The editor brings its own engine and the game's assembly runs on that one, so an editor
/// built before (or long after) the game lacks types the game names. Compared are those types, not versions or hashes: the game's copy of the
/// engine is built with other options than the editor's, and most changes of the engine do no harm.
/// </summary>
public static class EngineCheck
{
    /// <summary>The types an assembly names that are not in the assemblies it would get them from.</summary>
    /// <param name="provided">The assembly used for a reference by that name, or null: not looked at.</param>
    public static List<(string Type, string Assembly)> Missing(Stream dll, Func<string, Assembly> provided)
    {
        using var file = new PEReader(dll);
        var reader = file.GetMetadataReader();
        var missing = new List<(string, string)>();
        foreach (var handle in reader.TypeReferences)
        {
            var type = reader.GetTypeReference(handle);
            string name = reader.GetString(type.Name);
            // (a nested type names the one around it, and only the outermost its assembly)
            while (type.ResolutionScope.Kind == HandleKind.TypeReference)
            {
                type = reader.GetTypeReference((TypeReferenceHandle)type.ResolutionScope);
                name = reader.GetString(type.Name) + "+" + name;
            }
            if (type.ResolutionScope.Kind != HandleKind.AssemblyReference) continue;
            if (!type.Namespace.IsNil) name = reader.GetString(type.Namespace) + "." + name;
            string from = reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name);
            if (provided(from) is { } assembly && assembly.GetType(name) == null) missing.Add((name, from));
        }
        return missing;
    }

    /// <summary>The engine's assembly of that name that came with this program, or null: the game brings it, or it is not the engine's.</summary>
    public static Assembly Own(string name) =>
        name.StartsWith("Codex", StringComparison.Ordinal) && File.Exists(Path.Combine(AppContext.BaseDirectory, name + ".dll")) ? Assembly.Load(name) : null;

    /// <exception cref="EngineMismatchException">The game's assembly names types this program's engine does not have.</exception>
    public static void Require(string dll, string root)
    {
        List<(string Type, string Assembly)> missing;
        using (var file = File.OpenRead(dll)) missing = Missing(file, Own);
        if (missing.Count == 0) return;
        string more = missing.Count > 1 ? $" and {missing.Count - 1} more" : "";
        throw Mismatch(root, $"{Path.GetFileName(dll)} uses {missing[0].Type}{more}, which the {missing[0].Assembly}.dll of this program does not have.");
    }

    public static EngineMismatchException Mismatch(string root, string what, Exception inner = null)
    {
        string here = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), inside = Path.GetRelativePath(root, here);
        // (a published editor is not made anew by a plain build: Tools/EditProject.ps1, -Publish)
        bool published = !Path.IsPathRooted(inside) && !inside.StartsWith('.') && File.Exists(Path.Combine(here, "CodexEditor.exe"));
        string script = Path.Combine(root, "Engine", "Tools", "EditProject.ps1");
        if (!File.Exists(script)) script = "<engine>\\Tools\\EditProject.ps1";
        return new EngineMismatchException($"""
            This program and the game's build are of different versions of the engine.
            {what}

            Close the editor and build both again:
            powershell -ExecutionPolicy Bypass -File "{script}" -Project "{root}"{(published ? $" -Publish \"{inside}\"" : "")}
            """, inner);
    }

    /// <summary>Shows an error in a window when it would be lost with the console: that one was opened for this program alone (a double click), or there is none.</summary>
    public static void ShowIfUnseen(string message)
    {
        if (!OperatingSystem.IsWindows() || Console.IsErrorRedirected) return;
        var processes = new uint[2];
        if (GetConsoleProcessList(processes, 2) <= 1) MessageBoxW(0, message, "CodexEditor", 0x10);
    }

    [DllImport("kernel32", ExactSpelling = true)]
    static extern uint GetConsoleProcessList([Out] uint[] processes, uint count);
    [DllImport("user32", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern int MessageBoxW(nint window, string text, string title, uint kind);
}
