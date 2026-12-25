using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using CodexNetworking.Serialization.Generation;

namespace CodexEngine.Tools;

/// <summary>
/// The command round <see cref="NetSerializerGenerator"/>: reads a built game assembly and writes the serializers of its
/// [Replicated] components to one C# file of the game. 0: done, or current; 1: --check found the file out of date; 2: a mistake.
/// </summary>
static class NetSerializerCommand
{
    public const string Help = """
        codex-netgen <game.dll> <file.cs> [options]
        Writes the network serializers of the assembly's [Replicated] components. The game calls
        GeneratedNetSerializers.RegisterAll() once at the start.

          --check             compare only: 1 when the file is not what the assembly gives
          --empty             write a file with no serializers, so that a game builds again after a
                              component has changed; then build it and run this without --empty
          --namespace <name>  of the generated classes (CodexNetworking.Generated)
          --suffix <name>     of each serializer's class (NetSerializer)
          --class <name>      the class with RegisterAll (GeneratedNetSerializers)
          --tick-seconds <s>  a tick's length: times that are whole ticks go as their number
          --var-ints          integers in as few bits as their size needs
        Both sides of a connection need the same file and options.
        """;

    public static int Run(string[] args, TextWriter to)
    {
        try { return Do(args, to); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            to.WriteLine(e.Message);
            return 2;
        }
    }

    static int Do(string[] args, TextWriter to)
    {
        var options = new GeneratorOptions();
        var files = new List<string>();
        bool check = false, empty = false;
        for (int i = 0; i < args.Length; i++)
        {
            string Next() => ++i < args.Length ? args[i] : throw new ArgumentException($"{args[^1]} wants a value");
            switch (args[i])
            {
                case "--help" or "-h": to.WriteLine(Help); return 0;
                case "--check": check = true; break;
                case "--empty": empty = true; break;
                case "--namespace": options.Namespace = Next(); break;
                case "--suffix": options.ClassSuffix = Next(); break;
                case "--class": options.RegistryClass = Next(); break;
                case "--var-ints": options.VarInts = true; break;
                case "--tick-seconds":
                    string text = Next();
                    if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out options.TickSeconds) || !(options.TickSeconds > 0) || double.IsInfinity(options.TickSeconds)) throw new ArgumentException($"--tick-seconds: {text} is no length of time");
                    break;
                case var other when other.StartsWith("--"): throw new ArgumentException($"{other} is not known; --help lists the options");
                case var file: files.Add(file); break;
            }
        }
        if (files.Count != 2) { to.WriteLine(Help); return 2; }
        string dll = Path.GetFullPath(files[0]), path = Path.GetFullPath(files[1]);
        if (path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("the assembly comes first, then the file to write");
        List<Type> types = empty ? [] : NetSerializerGenerator.FindReplicated(new Game(dll).LoadFromAssemblyPath(dll));
        string source = NetSerializerGenerator.Generate(types, options).ReplaceLineEndings("\n");
        // (the generator's own text either way: a checkout may turn the line ends)
        if (File.Exists(path) && File.ReadAllText(path).ReplaceLineEndings("\n") == source) { to.WriteLine($"{files[1]} is current: {types.Count} components"); return 0; }
        if (check) { to.WriteLine($"{files[1]} is not what {Path.GetFileName(dll)} gives: run codex-netgen without --check"); return 1; }
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, source);
        to.WriteLine($"wrote {files[1]}: {types.Count} components");
        return 0;
    }

    /// <summary>The game's assembly with what lies beside it. The generator knows attributes by name, so the game may have a copy of the engine of its own.</summary>
    sealed class Game(string dll) : AssemblyLoadContext("game")
    {
        readonly AssemblyDependencyResolver resolver = new(dll);
        protected override Assembly Load(AssemblyName name)
        {
            string beside = Path.Combine(Path.GetDirectoryName(dll), name.Name + ".dll");
            string at = resolver.ResolveAssemblyToPath(name) ?? (File.Exists(beside) ? beside : null);
            return at == null ? null : LoadFromAssemblyPath(at);
        }
    }
}
