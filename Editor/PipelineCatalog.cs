using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text.RegularExpressions;
using CodexECS;
using E = System.Reflection.Emit;

namespace CodexEngine.Editor;

/// <summary>A pipeline the project has: made by its code, or read from a file (then <paramref name="File"/>, else null).</summary>
public sealed record PipelineSource(string Name, string Help, Func<PipelineAsset> Open, string File = null);

/// <summary>
/// The project's pipelines, found by themselves: every public static method of the game's assemblies, and of the engine's rendering, that returns a
/// <see cref="PipelineAsset"/> and needs nothing given, or only the pipeline it takes its part from (it is given the first
/// one its class makes), and every *.pipeline.json of the content. Making the list of a pipeline runs none of its systems.
/// </summary>
public sealed class PipelineCatalog
{
    readonly EditorProject project;
    readonly Dictionary<Type, SystemFacts> facts = new();
    public readonly List<PipelineSource> Sources = new();

    public PipelineCatalog(EditorProject project)
    {
        this.project = project;
        // (the game's assemblies came after the catalog may first have looked)
        SystemCatalog.Refresh();
        // (the engine's own stock frame after the game's)
        foreach (var assembly in project.Assemblies.Append(typeof(Rendering.Frame.StockFrame).Assembly))
            foreach (var type in TypesOf(assembly))
            {
                if (type.ContainsGenericParameters) continue;
                var makers = type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
                    .Where(m => m.ReturnType == typeof(PipelineAsset) && !m.IsGenericMethodDefinition).OrderBy(m => m.MetadataToken).ToList();
                var first = makers.Find(m => Needs(m).Length == 0);
                foreach (var maker in makers)
                {
                    var needs = Needs(maker);
                    var name = $"{type.Name}.{maker.Name}";
                    if (needs.Length == 0) Sources.Add(new(name, $"Made by {type.FullName}.{maker.Name}", () => Make(maker, null)));
                    else if (first != null && needs.Length == 1 && needs[0].ParameterType == typeof(PipelineAsset))
                        Sources.Add(new(name, $"Made by {type.FullName}.{maker.Name} from {first.Name}", () => Make(maker, Make(first, null))));
                }
            }
        foreach (var file in project.Assets(PipelineDocument.Ending)) AddFile(file[..^PipelineDocument.Ending.Length]);
    }

    /// <summary>The pipeline of a file of the content, by its key; made known when it was not.</summary>
    public PipelineSource AddFile(string key)
    {
        if (Sources.Find(s => s.File != null && s.Name.Equals(key, StringComparison.OrdinalIgnoreCase)) is { } known) return known;
        var path = PipelineDocument.PathOf(project.Content, key);
        var source = new PipelineSource(key, key + PipelineDocument.Ending, () => PipelineAsset.Load(path), path);
        Sources.Add(source);
        return source;
    }

    static ParameterInfo[] Needs(MethodInfo maker) => maker.GetParameters().Where(p => !p.IsOptional).ToArray();

    static PipelineAsset Make(MethodInfo maker, PipelineAsset from)
    {
        var given = maker.GetParameters().Select(p => p.IsOptional ? Type.Missing : from).ToArray();
        try
        {
            return (PipelineAsset)maker.Invoke(null, BindingFlags.OptionalParamBinding, null, given, null)
                ?? throw new InvalidOperationException($"{maker.DeclaringType.Name}.{maker.Name} made no pipeline");
        }
        catch (TargetInvocationException e)
        {
            throw new InvalidOperationException($"{maker.DeclaringType.Name}.{maker.Name}: {e.InnerException?.Message}", e.InnerException);
        }
    }

    static Type[] TypesOf(Assembly assembly)
    {
        // (a game's assembly may name types of libraries the editor has no copy of)
        try { return assembly.GetTypes(); }
        catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t != null).ToArray(); }
    }

    /// <summary>What a system's code says of it; null for a name no loaded assembly has.</summary>
    public SystemFacts FactsOf(string system)
    {
        if (!SystemCatalog.Types.TryGetValue(system ?? "", out var type)) return null;
        if (!facts.TryGetValue(type, out var known)) facts[type] = known = new SystemFacts(type);
        return known;
    }

    /// <summary>Where a system is written and what its summary says, found once.</summary>
    public SystemSource SourceOf(SystemFacts system) => system.Source ??= SystemSource.Find(system.Type, project.SymbolsOf(system.Type.Assembly));
}

[Flags]
public enum ComponentUse { Uses = 1, Sets = 2, Adds = 4, Removes = 8, With = 16, Without = 32, Reads = 64, Writes = 128 }

/// <summary>A filter a system builds: what an entity must have and must not. Gates: null when only known as the system is made. Through: the helpers it was passed through, which may ask for more.</summary>
public sealed record FilterFacts(List<Type> With, List<Type> Without, bool? Gates, List<string> Through);

/// <summary>
/// What can be told of a system without running it, from its compiled code: how it runs and what access it declares, its filters, and the components and services it names. Only its own methods are read: what the functions it
/// calls do with components is not in here.
/// </summary>
public sealed class SystemFacts
{
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    public readonly Type Type;
    public readonly bool Batch, Job, JoinsGroup = true;
    /// <summary>It says what it reads and writes, so it may tick beside running jobs.</summary>
    public bool Declares { get; private set; }
    /// <summary>It says Detached: its batches run beside the systems after it.</summary>
    public bool Detached { get; private set; }
    /// <summary>What it declares by component and by service, mark or other resource. A type only known as it runs, such as a helper's type parameter, is not in here.</summary>
    public readonly HashSet<Type> DeclaredReads = new(), DeclaredWrites = new(), ResourceReads = new(), ResourceWrites = new();
    /// <summary>The components it records in a command buffer, and those it adds or removes in the world itself.</summary>
    public readonly HashSet<Type> Recorded = new(), Restructured = new();
    public readonly List<FilterFacts> Filters = new();
    public readonly Dictionary<Type, ComponentUse> Components = new();
    public readonly SortedSet<string> Services = new(StringComparer.Ordinal);
    /// <summary>What it states about its order (SystemOrder), in the order its code says it.</summary>
    public readonly List<(Type Mark, bool Optional)> Needs = new();
    public readonly List<Type> Makes = new(), Ends = new(), After = new(), Before = new();
    internal SystemSource Source;
    static readonly Dictionary<Type, bool> events = new();

    public OrderFacts OrderOf(string path, ESystemCategory category, bool active) => new()
    {
        System = Type, Path = path, Category = category, Active = active, OffThread = Job || Detached, Needs = Needs, Makes = Makes, Ends = Ends, After = After, Before = Before,
    };

    public SystemKind Kind => Job ? SystemKind.Job : Batch ? Detached ? SystemKind.DetachedBatch : SystemKind.Batch : Declares ? SystemKind.InTurn : SystemKind.Exclusive;

    /// <summary>What the pipeline takes its access to be: its declaration with what follows from its order. Null when it declares nothing.</summary>
    public ComponentAccess Access()
    {
        if (!Declares && !Job) return null;
        // (components as resources too: giving them their ids would run the game's code, and the two kinds never share a type)
        var access = new ComponentAccess();
        foreach (var type in DeclaredReads.Concat(ResourceReads)) access.ReadResource(type);
        foreach (var type in DeclaredWrites.Concat(ResourceWrites)) access.WriteResource(type);
        access.IncludeOrder(OrderOf(null, 0, true));
        return access;
    }

    /// <summary>What a declaring system seems to do beyond its declaration. Told from its code alone, so it can be wrong either way: a checked build knows.</summary>
    public IEnumerable<(string Text, Type Component)> Undeclared()
    {
        const string how = "(found in compiled code; helper methods are not followed)";
        if (Job && !Declares) yield return ($"is a job system and declares nothing that was found: it is refused if it does not {how}", null);
        if (!Declares) yield break;
        foreach (var (component, use) in Components)
        {
            // (a value made to be recorded is set as well)
            if ((use & ComponentUse.Sets) != 0 && !DeclaredWrites.Contains(component) && !Recorded.Contains(component))
                yield return ($"sets {NameOf(component)}, declares no Write<{NameOf(component)}> {how}", component);
            if (Restructured.Contains(component))
                yield return ($"adds or removes {NameOf(component)} in the world itself and declares its access: that belongs in a command buffer {how}", component);
        }
    }

    /// <summary>
    /// A component that lives one tick: it carries a ReplicatedAttribute whose flags have Event. Told by names, as the
    /// editor does not know the networking library.
    /// </summary>
    public static bool IsEvent(Type component)
    {
        if (events.TryGetValue(component, out bool known)) return known;
        bool found = false;
        try
        {
            foreach (var data in component.GetCustomAttributesData())
                if (data.AttributeType.Name == "ReplicatedAttribute")
                    foreach (var flags in data.ConstructorArguments)
                        if (flags.ArgumentType.IsEnum && flags.ArgumentType.GetField("Event")?.GetRawConstantValue() is { } one)
                            found |= (Convert.ToInt64(flags.Value) & Convert.ToInt64(one)) != 0;
        }
        catch (Exception e) when (Unresolved(e)) { }
        return events[component] = found;
    }

    public SystemFacts(Type type)
    {
        Type = type;
        Batch = typeof(EcsBatchSystem).IsAssignableFrom(type);
        Job = typeof(EcsJobSystem).IsAssignableFrom(type);
        if (Batch && type.GetProperty(nameof(EcsBatchSystem.JoinsGroup)).DeclaringType != typeof(EcsBatchSystem)) JoinsGroup = AskJoins(type);
        for (var at = type; at != null && at != typeof(EcsSystem) && at != typeof(EcsBatchSystem) && at != typeof(EcsJobSystem); at = at.BaseType) Read(at);
    }

    /// <summary>The property of a system that was never constructed: it is a constant as a rule, and true is the default.</summary>
    static bool AskJoins(Type type)
    {
        try
        {
            var blank = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
            GC.SuppressFinalize(blank);
            return ((EcsBatchSystem)blank).JoinsGroup;
        }
        catch (Exception) { return true; }
    }

    internal static IEnumerable<MethodBase> MethodsOf(Type type) => type.GetConstructors(All).Cast<MethodBase>().Concat(type.GetMethods(All));

    void Read(Type type)
    {
        foreach (var method in MethodsOf(type))
            // (one method that names a library the editor lacks does not hide the others)
            try { Read(method); }
            catch (Exception e) when (Unresolved(e)) { }
        // Its lambdas and iterators.
        foreach (var inner in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
            if (!typeof(EcsSystem).IsAssignableFrom(inner)) Read(inner);
    }

    static bool Unresolved(Exception e) => e is IOException or TypeLoadException or BadImageFormatException or ArgumentException or MemberAccessException or NotSupportedException;

    void Read(MethodBase method)
    {
        if (method.GetMethodBody()?.GetILAsByteArray() is not { } code) return;
        var typeArguments = method.DeclaringType.IsGenericType ? method.DeclaringType.GetGenericArguments() : null;
        var methodArguments = method.IsGenericMethodDefinition ? method.GetGenericArguments() : null;
        FilterFacts filter = null;
        // What the instruction before put on the stack, when it is a plain 0 or 1; and the component whose field's address it took.
        bool? last = null;
        Type address = null;
        bool twice = false;
        foreach (var (op, operand) in Il.Read(code))
            try
            {
                var (given, addressed, wasTwice) = (last, address, twice);
                last = op == E.OpCodes.Ldc_I4_0 ? false : op == E.OpCodes.Ldc_I4_1 ? true : null;
                (address, twice) = (null, false);
                if (op.OperandType == E.OperandType.InlineMethod) Call(method.Module.ResolveMethod(operand, typeArguments, methodArguments), ref filter, given);
                else if (op == E.OpCodes.Stfld) Note(method.Module.ResolveField(operand, typeArguments, methodArguments).DeclaringType, ComponentUse.Sets);
                else if (op == E.OpCodes.Stobj) Note(method.Module.ResolveType(operand, typeArguments, methodArguments), ComponentUse.Sets);
                // (x.Field += y: the field's address, kept twice, read through and written through)
                else if (op == E.OpCodes.Ldflda)
                {
                    var owner = method.Module.ResolveField(operand, typeArguments, methodArguments).DeclaringType;
                    address = typeof(IComponent).IsAssignableFrom(owner) ? owner : addressed;
                }
                // (x.Field = default)
                else if (op == E.OpCodes.Initobj) Note(addressed, ComponentUse.Sets);
                else if (op == E.OpCodes.Dup) (address, twice) = (addressed, true);
                else if (addressed != null && wasTwice && (op == E.OpCodes.Ldobj || op.Name.StartsWith("ldind"))) Note(addressed, ComponentUse.Sets);
            }
            catch (Exception e) when (Unresolved(e)) { }
    }

    void Call(MethodBase called, ref FilterFacts filter, bool? last)
    {
        var owner = called.DeclaringType;
        if (filter != null && owner != typeof(EcsWorld.FilterBuilder) && called is MethodInfo helper && helper.ReturnType == typeof(EcsWorld.FilterBuilder)) filter.Through.Add(called.Name);
        if (owner == null || owner.Assembly != typeof(EcsWorld).Assembly) return;
        var given = called.IsGenericMethod ? called.GetGenericArguments()[0] : null;
        if (owner == typeof(EcsWorld.FilterBuilder))
        {
            filter ??= new([], [], true, []);
            if (called.Name == "With") { filter.With.Add(given); Note(given, ComponentUse.With); }
            else if (called.Name == "Without") { filter.Without.Add(given); Note(given, ComponentUse.Without); }
            else if (called.Name == "Build") { Filters.Add(filter with { Gates = last }); filter = null; }
        }
        else if (owner == typeof(ComponentAccess) && called.Name == "Detached") Detached = true;
        else if (owner == typeof(ComponentAccess)) Declare(called.Name, given);
        else if (owner == typeof(EcsSystem))
        {
            Declares |= called.Name is "Declare" or "Read" or "Write" or "ReadService" or "WriteService";
            if (called.Name != "Declare") Declare(called.Name, given);
        }
        else if (owner == typeof(SystemOrder))
        {
            // (what a generic helper states is not known here)
            if (given is not { IsGenericParameter: false }) return;
            if (called.Name == "Needs") Needs.Add((given, last == true));
            else (called.Name switch { "Makes" => Makes, "Ends" => Ends, "After" => After, "Before" => Before, _ => null })?.Add(given);
        }
        else if (owner == typeof(EcsWorld) && called.Name is "Service" or "TryService" or "SetService")
        {
            if (given is { IsGenericParameter: false }) Services.Add(NameOf(given));
        }
        else if (owner == typeof(EcsWorld) || owner == typeof(EntityCommandBuffer))
        {
            if (given is { IsGenericParameter: false } && called.Name != "Reserve" && called.Name != "ReserveCommands")
                if (owner == typeof(EntityCommandBuffer)) Recorded.Add(given);
                else if (called.Name is "Add" or "TryAdd" or "AddMultiple" or "GetOrAddComponent" or "Remove" or "TryRemove" or "RemoveAll" or "RemoveMultiple" or "RemoveAllMultiple") Restructured.Add(given);
            Note(given, called.Name switch
            {
                "Add" or "TryAdd" or "AddMultiple" or "GetOrAddComponent" => ComponentUse.Adds,
                "Remove" or "TryRemove" or "RemoveAll" or "RemoveMultiple" or "RemoveAllMultiple" => ComponentUse.Removes,
                "Set" or "Replace" or "CopyComponent" => ComponentUse.Sets,
                _ => ComponentUse.Uses,
            });
        }
    }

    /// <summary>A call that declares: of the access itself, or of the system's helpers that declare and give at once.</summary>
    void Declare(string call, Type given)
    {
        if (given is not { IsGenericParameter: false }) return;
        switch (call)
        {
            case "Read": DeclaredReads.Add(given); Note(given, ComponentUse.Reads); break;
            case "Write": DeclaredWrites.Add(given); Note(given, ComponentUse.Writes); break;
            case "ReadService": case "ReadResource": ResourceReads.Add(given); break;
            case "WriteService": case "WriteResource": ResourceWrites.Add(given); break;
        }
        if (call is "ReadService" or "WriteService") Services.Add(NameOf(given));
    }

    void Note(Type component, ComponentUse use)
    {
        if (component == null || component.IsGenericParameter || !typeof(IComponent).IsAssignableFrom(component)) return;
        Components[component] = Components.GetValueOrDefault(component) | use;
    }

    /// <summary>A type's name as code writes it.</summary>
    public static string NameOf(Type type) => !type.IsGenericType ? type.Name
        : $"{type.Name.Split('`')[0]}<{string.Join(", ", type.GetGenericArguments().Select(NameOf))}>";
}

/// <summary>Compiled code, an instruction at a time, with the operand of those that have one of four bytes.</summary>
static class Il
{
    static readonly E.OpCode[] one = new E.OpCode[256], two = new E.OpCode[256];

    static Il()
    {
        foreach (var field in typeof(E.OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            if (field.GetValue(null) is E.OpCode op) (op.Size == 1 ? one : two)[op.Value & 0xff] = op;
    }

    public static IEnumerable<(E.OpCode Op, int Operand)> Read(byte[] code)
    {
        for (int at = 0; at < code.Length;)
        {
            bool isLong = code[at] == 0xfe;
            var op = isLong ? two[code[at + 1]] : one[code[at]];
            at += isLong ? 2 : 1;
            int size = op.OperandType switch
            {
                E.OperandType.InlineNone => 0,
                E.OperandType.ShortInlineBrTarget or E.OperandType.ShortInlineI or E.OperandType.ShortInlineVar => 1,
                E.OperandType.InlineVar => 2,
                E.OperandType.InlineI8 or E.OperandType.InlineR => 8,
                E.OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(code, at),
                _ => 4,
            };
            yield return (op, size >= 4 ? BitConverter.ToInt32(code, at) : 0);
            at += size;
        }
    }
}

/// <summary>Where a type is written, and its summary there. The file is known from the symbols built with the assembly.</summary>
public sealed record SystemSource(string Path, int Line, string Summary)
{
    static readonly SystemSource none = new(null, 0, "");

    public static SystemSource Find(Type type, string symbols)
    {
        try
        {
            var best = none;
            foreach (var file in FilesOf(type, symbols))
            {
                if (!File.Exists(file)) continue;
                var found = In(file, type.Name);
                // (a partial class: the file with its summary)
                if (best.Path == null || best.Summary.Length == 0 && found.Summary.Length > 0) best = found;
            }
            return best;
        }
        // (symbols of another build, or a file being written: the view does without)
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or BadImageFormatException or ArgumentException) { return none; }
    }

    static SortedSet<string> FilesOf(Type type, string symbols)
    {
        var files = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        if (symbols == null) return files;
        using var provider = MetadataReaderProvider.FromPortablePdbStream(new MemoryStream(File.ReadAllBytes(symbols)));
        var reader = provider.GetMetadataReader();
        foreach (var method in SystemFacts.MethodsOf(type))
        {
            var debug = reader.GetMethodDebugInformation(MetadataTokens.MethodDebugInformationHandle(method.MetadataToken & 0xffffff));
            if (debug.SequencePointsBlob.IsNil) continue;
            foreach (var point in debug.GetSequencePoints())
                if (!point.IsHidden) files.Add(reader.GetString(reader.GetDocument(point.Document).Name));
        }
        return files;
    }

    static SystemSource In(string file, string name)
    {
        var lines = File.ReadAllLines(file);
        var declared = new Regex($@"^[^/""]*\bclass\s+{Regex.Escape(name.Split('`')[0])}\b");
        int at = Array.FindIndex(lines, declared.IsMatch);
        if (at < 0) return new(file, 1, "");
        int from = at;
        while (from > 0 && lines[from - 1].TrimStart() is var above && (above.StartsWith("///") || above.StartsWith('['))) from--;
        var text = string.Join(' ', lines[from..at].Select(l => l.Trim()).Where(l => l.StartsWith("///")).Select(l => l[3..].Trim()));
        text = Regex.Replace(text, @"<\w+\s+(?:cref|name|langword)=""(?:\w:)?([^""]*)""\s*/>", "$1");
        text = Regex.Replace(text, @"</?\w+[^>]*>", "");
        return new(file, at + 1, System.Net.WebUtility.HtmlDecode(Regex.Replace(text, @"\s+", " ")).Trim());
    }
}
