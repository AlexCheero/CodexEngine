// Compiles .slang effects to .cfx: SPIR-V for every entry point the effect's directives name, plus the reflection the
// runtime Effect needs (uniform layout, resource bindings, vertex input semantics, techniques and passes).
//
//   CodexEngine.ShaderCompiler -o <outDir> [-I <includeDir>]... <file.slang>...
//
// Directives, one per line anywhere in the file:
//   //! technique <Name>
//   //!   pass <Name> vertex=<Entry> fragment=<Entry>
//   //!   pass <Name> compute=<Entry>
//   //! sampler <Name> filter=<TextureFilter> address=<Wrap|Clamp|Mirror> [anisotropy=<n>] [lodbias=<f>]
// A technique's passes follow it. An effect without techniques gets one technique, "Default", with a single pass
// made of the first vertex and fragment entry points it declares through [shader("...")].
//
// The uniforms live in one `cbuffer Parameters` at [[vk::binding(0,0)]], or are declared at global scope as in FX files
// (Slang gathers those into one buffer, bound at 0); a top-level `float Name = value;` keeps its value as the
// parameter's default. Combined samplers, storage buffers and storage images sit at other bindings of set 0.
// See Engine/Docs/Vulkan-port.md.

using System.Text;
using System.Text.RegularExpressions;
using Brutal.SlangApi;

var output = "";
var includes = new List<string>();
var inputs = new List<string>();
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "-o") output = args[++i];
    else if (args[i] == "-I") includes.AddRange(args[++i].Split(';', StringSplitOptions.RemoveEmptyEntries));
    else inputs.Add(args[i]);
}
if (output == "" || inputs.Count == 0)
{
    Console.Error.WriteLine("usage: CodexEngine.ShaderCompiler -o <outDir> [-I <dir>]... <file.slang>...");
    return 2;
}
Directory.CreateDirectory(output);
var global = Slang.CreateGlobalSession();
int failures = 0;
foreach (var file in inputs)
{
    try
    {
        var effect = EffectCompiler.Compile(global, Path.GetFullPath(file), includes);
        var target = Path.Combine(output, Path.GetFileNameWithoutExtension(file) + ".cfx");
        File.WriteAllBytes(target, effect);
        Console.WriteLine($"{Path.GetFileName(file)} -> {target} ({effect.Length} bytes)");
    }
    catch (Exception e)
    {
        failures++;
        Console.Error.WriteLine($"{file}: error: {e.Message}");
    }
}
return failures == 0 ? 0 : 1;

static class EffectCompiler
{
    sealed record Pass(string Name, string Vertex, string Fragment, string Compute);
    sealed record Technique(string Name, List<Pass> Passes);
    sealed record SamplerOverride(string Name, int Filter, int Address, int Anisotropy, float LodBias);

    // Kept in step with Microsoft.Xna.Framework.Graphics.EffectParameterClass / EffectParameterType / TextureFilter.
    const byte ClassScalar = 0, ClassVector = 1, ClassMatrix = 2, ClassObject = 3;
    const byte TypeVoid = 0, TypeBool = 1, TypeInt32 = 2, TypeSingle = 3, TypeTexture2D = 7, TypeTexture3D = 8, TypeTextureCube = 9;
    // Resource kinds the runtime binds.
    const byte KindCombinedSampler = 1, KindStorageBuffer = 2, KindStorageImage = 3, KindUniformBuffer = 4, KindSampledImage = 5, KindTextureTable = 6;
    static readonly string[] Filters =
    [
        "Linear", "Point", "Anisotropic", "LinearMipPoint", "PointMipLinear", "MinLinearMagPointMipLinear",
        "MinLinearMagPointMipPoint", "MinPointMagLinearMipLinear", "MinPointMagLinearMipPoint",
    ];
    /// <summary>Text as Slang takes it: a C string. Without the zero at its end it reads on into whatever memory follows.</summary>
    static byte[] Terminated(string text) => Encoding.UTF8.GetBytes(text + "\0");

    static readonly string[] Addresses = ["Wrap", "Clamp", "Mirror"];

    public static unsafe byte[] Compile(IGlobalSession global, string path, List<string> includes)
    {
        var source = File.ReadAllText(path);
        var (techniques, samplers) = ParseDirectives(source, path);
        // Technique and sampler directives also come from the files the effect includes (where the entry points or the
        // samplers are declared), after the effect's own.
        foreach (var included in IncludedFiles(path, includes).Skip(1))
        {
            var directives = File.ReadAllLines(included).Select(l => l.TrimStart().StartsWith("//!") ? l : "");
            var (moreTechniques, moreSamplers) = ParseDirectives(string.Join('\n', directives), included);
            foreach (var t in moreTechniques)
            {
                if (techniques.Any(e => e.Name == t.Name)) throw new InvalidOperationException($"{included}: technique {t.Name} is declared twice");
                techniques.Add(t);
            }
            samplers.AddRange(moreSamplers);
        }
        if (techniques.Count == 0) techniques.Add(DefaultTechnique(source, path));

        // Every entry point once, in the order the passes name them.
        var entries = new List<(string Name, Stage Stage)>();
        int EntryIndex(string name, Stage stage)
        {
            if (name == null) return -1;
            int found = entries.FindIndex(e => e.Name == name);
            if (found >= 0) return found;
            entries.Add((name, stage));
            return entries.Count - 1;
        }
        var passIndices = new List<List<(string Name, int A, int B)>>();
        foreach (var t in techniques)
        {
            var list = new List<(string, int, int)>();
            foreach (var p in t.Passes)
            {
                if (p.Compute != null) list.Add((p.Name, EntryIndex(p.Compute, Stage.Compute), -1));
                else list.Add((p.Name, EntryIndex(p.Vertex, Stage.Vertex), EntryIndex(p.Fragment, Stage.Fragment)));
            }
            passIndices.Add(list);
        }

        using var request = global.CreateCompileRequest();
        request.SetMatrixLayoutMode(MatrixLayoutMode.ColumnMajor);
        foreach (var dir in includes.Append(Path.GetDirectoryName(path)!))
            request.AddSearchPath(Terminated(Path.GetFullPath(dir)));
        var options = new[] { "-target", "spirv", "-profile", "spirv_1_6", "-fvk-use-entrypoint-name", "-fvk-bind-globals", "0", "0", "-O2", "-g0" };
        var argv = options.Select(o => Encoding.UTF8.GetBytes(o + "\0")).ToArray();
        var pinned = argv.Select(a => System.Runtime.InteropServices.GCHandle.Alloc(a, System.Runtime.InteropServices.GCHandleType.Pinned)).ToArray();
        try
        {
            var pointers = stackalloc byte*[argv.Length];
            for (int i = 0; i < argv.Length; i++) pointers[i] = (byte*)pinned[i].AddrOfPinnedObject();
            var processed = request.ProcessCommandLineArguments(pointers, argv.Length);
            if (processed.IsFailure) throw new InvalidOperationException("Slang rejected options: " + request.GetDiagnosticOutput());
        }
        finally { foreach (var p in pinned) p.Free(); }

        var unit = request.AddTranslationUnit(SourceLanguage.Slang, Terminated(Path.GetFileNameWithoutExtension(path)));
        request.AddTranslationUnitSourceString(unit, Terminated(path), Terminated(source));
        var entryHandles = new int[entries.Count];
        for (int i = 0; i < entries.Count; i++)
            entryHandles[i] = request.AddEntryPoint(unit, Terminated(entries[i].Name), entries[i].Stage);
        var result = request.Compile();
        var diagnostics = request.GetDiagnosticOutput();
        if (result.IsFailure) throw new InvalidOperationException("compile failed:\n" + diagnostics);
        if (!string.IsNullOrWhiteSpace(diagnostics)) Console.WriteLine(diagnostics);

        var reflection = request.GetReflection();
        var parameters = new List<(string Name, byte Class, byte Type, int Rows, int Cols, int Elements, int Offset, int Slot, int Size)>();
        var resources = new List<(string Name, byte Kind, int Binding, byte Shape)>();
        int cbufferSize = 0;
        bool globals = false;
        uint globalCount = Slang.PInvoke.spReflection_GetParameterCount(reflection);
        for (uint i = 0; i < globalCount; i++)
        {
            var variable = Slang.PInvoke.spReflection_GetParameterByIndex(reflection, i);
            var layout = variable.GetTypeLayout();
            var name = variable.GetVariable().GetName();
            var kind = layout.GetKind();
            int binding = (int)(long)variable.GetOffset(ParameterCategory.DescriptorTableSlot);
            if (kind == TypeKind.ConstantBuffer)
            {
                if (binding != 0) throw new InvalidOperationException($"cbuffer {name} must be at [[vk::binding(0,0)]]");
                var element = layout.GetElementTypeLayout();
                cbufferSize = (int)(long)element.GetSize(ParameterCategory.Uniform);
                for (uint f = 0; f < element.GetFieldCount(); f++)
                {
                    var field = element.GetFieldByIndex(f);
                    AddUniform(parameters, field.GetVariable().GetName(), field.GetTypeLayout(), (int)(long)field.GetOffset(ParameterCategory.Uniform), (int)(long)field.GetTypeLayout().GetSize(ParameterCategory.Uniform));
                }
                resources.Add((name, KindUniformBuffer, 0, 0));
            }
            else if (kind == TypeKind.Resource)
            {
                var type = layout.GetType();
                var shape = type.GetResourceShape();
                var baseShape = (ResourceShape)((uint)shape & (uint)ResourceShape.BaseShapeMask);
                bool combined = ((uint)shape & (uint)ResourceShape.TextureCombinedFlag) != 0;
                byte rk;
                if (baseShape is ResourceShape.StructuredBuffer or ResourceShape.ByteAddressBuffer) rk = KindStorageBuffer;
                else if (type.GetResourceAccess() == ResourceAccess.ReadWrite) rk = KindStorageImage;
                else rk = combined ? KindCombinedSampler : KindSampledImage;
                resources.Add((name, rk, binding, (byte)baseShape));
                if (rk is KindCombinedSampler or KindSampledImage)
                {
                    if (binding < 16) throw new InvalidOperationException($"texture {name} must sit at binding 16+slot");
                    byte pt = baseShape switch { ResourceShape.Texture3D => TypeTexture3D, ResourceShape.TextureCube => TypeTextureCube, _ => TypeTexture2D };
                    parameters.Add((name, ClassObject, pt, 0, 0, 0, -1, binding - 16, 0));
                }
            }
            else if (kind == TypeKind.Array && layout.GetElementTypeLayout().GetKind() == TypeKind.Resource)
            {
                // The device's texture table (VulkanDevice.TextureTable): an unsized array of 2D textures in set 1.
                if (binding != 0) throw new InvalidOperationException($"texture array {name} must be the texture table, at [[vk::binding(0, 1)]]");
                resources.Add((name, KindTextureTable, 0, (byte)ResourceShape.Texture2D));
            }
            else if (kind is TypeKind.Scalar or TypeKind.Vector or TypeKind.Matrix or TypeKind.Array)
            {
                // A global uniform, in the buffer Slang gathers them into.
                AddUniform(parameters, name, layout, (int)(long)variable.GetOffset(ParameterCategory.Uniform), (int)(long)layout.GetSize(ParameterCategory.Uniform));
                globals = true;
            }
            else if (kind == TypeKind.ShaderStorageBuffer)
                resources.Add((name, KindStorageBuffer, binding, 0));
            else if (kind == TypeKind.SamplerState)
                throw new InvalidOperationException($"{name}: use combined Sampler2D/SamplerCube/Sampler3D, not separate SamplerState");
            else
                throw new InvalidOperationException($"global {name} ({kind}) is not in cbuffer Parameters");
        }

        if (globals)
        {
            if (cbufferSize != 0) throw new InvalidOperationException("declare uniforms either in cbuffer Parameters or at global scope, not both");
            cbufferSize = (int)(long)Slang.PInvoke.spReflection_getGlobalConstantBufferSize(reflection);
            resources.Add(("$Globals", KindUniformBuffer, 0, 0));
        }
        var defaults = ParseDefaults(path, includes);

        request.GetProgramWithEntryPoints(out var program).ThrowIfFailure();
        var shaders = new List<(byte Stage, string Entry, byte[] Spirv, List<(string Semantic, int Index, int Location)> Inputs)>();
        for (int i = 0; i < entries.Count; i++)
        {
            var spirv = EntryCode(global, path, source, includes, options, entries[i].Name, entries[i].Stage);
            if (spirv.Length == 0) throw new InvalidOperationException($"{entries[i].Name}: no SPIR-V produced");
            var inputsOf = new List<(string, int, int)>();
            if (entries[i].Stage == Stage.Vertex)
            {
                var ep = Slang.PInvoke.spReflection_getEntryPointByIndex(reflection, (ulong)i);
                uint count = Slang.PInvoke.spReflectionEntryPoint_getParameterCount(ep);
                for (uint p = 0; p < count; p++)
                    CollectInputs(Slang.PInvoke.spReflectionEntryPoint_getParameterByIndex(ep, p), 0, inputsOf);
            }
            shaders.Add(((byte)entries[i].Stage, entries[i].Name, spirv, inputsOf));
        }

        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("CFX1"u8);
        w.Write(cbufferSize);
        w.Write(parameters.Count);
        foreach (var p in parameters)
        {
            w.Write(p.Name); w.Write(p.Class); w.Write(p.Type); w.Write(p.Rows); w.Write(p.Cols); w.Write(p.Elements);
            w.Write(p.Offset); w.Write(p.Slot); w.Write(p.Size);
        }
        w.Write(resources.Count);
        foreach (var r in resources) { w.Write(r.Name); w.Write(r.Kind); w.Write(r.Binding); w.Write(r.Shape); }
        w.Write(shaders.Count);
        foreach (var s in shaders)
        {
            w.Write(s.Stage); w.Write(s.Entry); w.Write(s.Spirv.Length); w.Write(s.Spirv);
            w.Write(s.Inputs.Count);
            foreach (var input in s.Inputs) { w.Write(input.Semantic); w.Write(input.Index); w.Write(input.Location); }
        }
        w.Write(techniques.Count);
        for (int t = 0; t < techniques.Count; t++)
        {
            w.Write(techniques[t].Name);
            w.Write(passIndices[t].Count);
            foreach (var p in passIndices[t]) { w.Write(p.Name); w.Write(p.A); w.Write(p.B); }
        }
        // Samplers an include declares but this effect never samples are not part of it.
        samplers = samplers.Where(x => parameters.Any(p => p.Name == x.Name && p.Slot >= 0)).GroupBy(x => x.Name).Select(g => g.First()).ToList();
        w.Write(samplers.Count);
        foreach (var s in samplers)
        {
            var param = parameters.FindIndex(p => p.Name == s.Name && p.Slot >= 0);
            if (param < 0) throw new InvalidOperationException($"sampler directive names {s.Name}, which is not a texture of the effect");
            w.Write(parameters[param].Slot); w.Write(s.Filter); w.Write(s.Address); w.Write(s.Anisotropy); w.Write(s.LodBias);
        }
        var known = defaults.Where(d => parameters.Any(p => p.Name == d.Key && p.Slot < 0)).ToList();
        w.Write(known.Count);
        foreach (var d in known)
        {
            w.Write(d.Key);
            w.Write(d.Value.Length);
            foreach (var v in d.Value) w.Write(v);
        }
        w.Flush();
        return ms.ToArray();
    }

    /// <summary>
    /// SPIR-V for one entry point from a request of its own. Asking one linked program for the code of several entry
    /// points crashes Slang on some effects (Surface, Character), so every entry is compiled alone.
    /// </summary>
    static unsafe byte[] EntryCode(IGlobalSession global, string path, string source, List<string> includes, string[] options, string entry, Stage stage)
    {
        using var request = global.CreateCompileRequest();
        request.SetMatrixLayoutMode(MatrixLayoutMode.ColumnMajor);
        foreach (var dir in includes.Append(Path.GetDirectoryName(path)!))
            request.AddSearchPath(Terminated(Path.GetFullPath(dir)));
        var argv = options.Select(o => Encoding.UTF8.GetBytes(o + "\0")).ToArray();
        var pinned = argv.Select(a => System.Runtime.InteropServices.GCHandle.Alloc(a, System.Runtime.InteropServices.GCHandleType.Pinned)).ToArray();
        try
        {
            var pointers = stackalloc byte*[argv.Length];
            for (int i = 0; i < argv.Length; i++) pointers[i] = (byte*)pinned[i].AddrOfPinnedObject();
            request.ProcessCommandLineArguments(pointers, argv.Length).ThrowIfFailure();
        }
        finally { foreach (var p in pinned) p.Free(); }
        var unit = request.AddTranslationUnit(SourceLanguage.Slang, Terminated(Path.GetFileNameWithoutExtension(path)));
        request.AddTranslationUnitSourceString(unit, Terminated(path), Terminated(source));
        int handle = request.AddEntryPoint(unit, Terminated(entry), stage);
        if (request.Compile().IsFailure) throw new InvalidOperationException($"{entry}: compile failed:\n" + request.GetDiagnosticOutput());
        request.GetProgramWithEntryPoints(out var program).ThrowIfFailure();
        var code = program.GetEntryPointCode(handle, 0, out _);
        var spirv = code.AsSpan().ToArray();
        if (spirv.Length == 0) throw new InvalidOperationException($"{entry}: no SPIR-V produced");
        return MarkNonUniform(spirv);
    }

    /// <summary>
    /// Slang marks a NonUniformResourceIndex and the pointer it makes NonUniform, but not the texture loaded through it, nor
    /// does it declare the capability. Vulkan wants both (VUID-RuntimeSpirv-NonUniform-06274): without them a GPU may read one
    /// texture for pixels of several draws. Code without such a load is returned as it is.
    /// </summary>
    static byte[] MarkNonUniform(byte[] spirv)
    {
        const int OpCapability = 17, OpLoad = 61, OpAccessChain = 65, OpInBoundsAccessChain = 66, OpDecorate = 71;
        const uint NonUniform = 5300, SampledImageArrayNonUniformIndexing = 5307;
        var words = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(spirv.AsSpan()).ToArray();
        var marked = new HashSet<uint>();
        var chains = new HashSet<uint>();
        var loads = new List<uint>();
        int afterDecorations = 0;
        bool declared = false;
        for (int at = 5; at < words.Length; at += (int)(words[at] >> 16))
        {
            switch (words[at] & 0xFFFF)
            {
                case OpCapability: declared |= words[at + 1] == SampledImageArrayNonUniformIndexing; break;
                case OpDecorate:
                    if (words[at + 2] == NonUniform) marked.Add(words[at + 1]);
                    afterDecorations = at + (int)(words[at] >> 16);
                    break;
                case OpAccessChain or OpInBoundsAccessChain: if (marked.Contains(words[at + 2])) chains.Add(words[at + 2]); break;
                case OpLoad: if (chains.Contains(words[at + 3]) && !marked.Contains(words[at + 2])) loads.Add(words[at + 2]); break;
            }
        }
        if (chains.Count == 0) return spirv;
        var result = new List<uint>(words.Length + 2 + loads.Count * 3);
        result.AddRange(words.AsSpan(0, 5));
        if (!declared) result.AddRange([2u << 16 | OpCapability, SampledImageArrayNonUniformIndexing]);
        result.AddRange(words.AsSpan(5, afterDecorations - 5));
        foreach (uint load in loads) result.AddRange([3u << 16 | OpDecorate, load, NonUniform]);
        result.AddRange(words.AsSpan(afterDecorations));
        return System.Runtime.InteropServices.MemoryMarshal.AsBytes(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(result)).ToArray();
    }

    static void CollectInputs(VariableLayoutReflection variable, int baseLocation,
        List<(string Semantic, int Index, int Location)> into)
    {
        var layout = variable.GetTypeLayout();
        int location = baseLocation + (int)(long)variable.GetOffset(ParameterCategory.VaryingInput);
        if (layout.GetKind() == TypeKind.Struct)
        {
            for (uint f = 0; f < layout.GetFieldCount(); f++)
                CollectInputs(layout.GetFieldByIndex(f), location, into);
            return;
        }
        var semantic = variable.GetSemanticName();
        if (string.IsNullOrEmpty(semantic)) return; // a uniform entry-point parameter or a system value
        semantic = semantic.ToUpperInvariant();
        if (semantic.StartsWith("SV_")) return;
        // Slang folds a trailing digit into the index; keep both forms consistent: POSITION0 == POSITION.
        var match = Regex.Match(semantic, @"^(.*?)(\d+)$");
        int index = (int)(long)variable.GetSemanticIndex();
        if (match.Success) { semantic = match.Groups[1].Value; index = int.Parse(match.Groups[2].Value); }
        int rows = layout.GetKind() == TypeKind.Matrix ? (int)layout.GetType().GetRowCount() : 1;
        for (int r = 0; r < rows; r++) into.Add((semantic, index + r, location + r));
    }

    static void AddUniform(List<(string, byte, byte, int, int, int, int, int, int)> into, string name, TypeLayoutReflection layout, int offset, int size)
    {
        int elements = 0;
        var kind = layout.GetKind();
        var element = layout;
        if (kind == TypeKind.Array)
        {
            elements = (int)(long)layout.GetType().GetElementCount();
            element = layout.GetElementTypeLayout();
            kind = element.GetKind();
        }
        var type = element.GetType();
        byte scalar = type.GetScalarType() switch
        {
            ScalarType.Bool => TypeBool,
            ScalarType.Int32 or ScalarType.UInt32 => TypeInt32,
            ScalarType.Float32 => TypeSingle,
            _ => TypeVoid,
        };
        switch (kind)
        {
            case TypeKind.Scalar: into.Add((name, ClassScalar, scalar, 1, 1, elements, offset, -1, size)); break;
            case TypeKind.Vector: into.Add((name, ClassVector, scalar, 1, (int)type.GetColumnCount(), elements, offset, -1, size)); break;
            case TypeKind.Matrix: if (type.GetRowCount() != type.GetColumnCount()) throw new InvalidOperationException($"uniform {name}: use square matrices (float4x4, float3x3)");
                into.Add((name, ClassMatrix, scalar, (int)type.GetRowCount(), (int)type.GetColumnCount(), elements, offset, -1, size)); break;
            default: throw new InvalidOperationException($"uniform {name}: {kind} is not supported in cbuffer Parameters (use scalars, vectors, matrices and arrays of them)");
        }
    }

    /// <summary>
    /// Default values of top-level uniforms (<c>float3 Name = float3(1, 2, 3);</c>) in the effect and the files it
    /// includes, as FX effects gave them.
    /// </summary>
    /// <summary>The effect's file and every file it includes, first the effect.</summary>
    static List<string> IncludedFiles(string path, List<string> includes)
    {
        var result = new List<string>();
        void Scan(string file)
        {
            if (result.Contains(file, StringComparer.OrdinalIgnoreCase) || !File.Exists(file)) return;
            result.Add(file);
            foreach (var raw in File.ReadAllLines(file))
            {
                var include = Regex.Match(raw, @"^\s*#include\s+""([^""]+)""");
                if (!include.Success) continue;
                var name = include.Groups[1].Value;
                var found = new[] { Path.GetDirectoryName(file)! }.Concat(includes).Select(d => Path.GetFullPath(Path.Combine(d, name))).FirstOrDefault(File.Exists);
                if (found != null) Scan(found);
            }
        }
        Scan(path);
        return result;
    }

    static Dictionary<string, float[]> ParseDefaults(string path, List<string> includes)
    {
        var result = new Dictionary<string, float[]>();
        foreach (var file in IncludedFiles(path, includes))
        {
            foreach (var raw in File.ReadAllLines(file))
            {
                var m = Regex.Match(raw, @"^(?:uniform\s+)?(?:float|int|bool|half)\d?\s+(\w+)\s*=\s*([^;]+);");
                if (!m.Success) continue;
                var numbers = Regex.Matches(m.Groups[2].Value.Replace("true", "1").Replace("false", "0"), @"[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?")
                    .Select(x => float.Parse(x.Value, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                var value = m.Groups[2].Value;
                // floatN(...) lists its components after the type's digit.
                if (Regex.IsMatch(value, @"^\s*(float|int|half)\d\s*\(")) numbers = numbers.Skip(1).ToArray();
                if (numbers.Length > 0) result.TryAdd(m.Groups[1].Value, numbers);
            }
        }
        return result;
    }

    static (List<Technique>, List<SamplerOverride>) ParseDirectives(string source, string path)
    {
        var techniques = new List<Technique>();
        var samplers = new List<SamplerOverride>();
        int lineNumber = 0;
        foreach (var raw in source.Split('\n'))
        {
            lineNumber++;
            var line = raw.Trim();
            if (!line.StartsWith("//!")) continue;
            var words = line[3..].Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) continue;
            var keys = words.Skip(2).Select(x => x.Split('=', 2)).Where(x => x.Length == 2).ToDictionary(x => x[0], x => x[1]);
            switch (words[0])
            {
                case "technique": techniques.Add(new(words[1], [])); break;
                case "pass":
                    if (techniques.Count == 0) throw new InvalidOperationException($"{path}({lineNumber}): pass before any technique");
                    techniques[^1].Passes.Add(new(words[1], keys.GetValueOrDefault("vertex"), keys.GetValueOrDefault("fragment"), keys.GetValueOrDefault("compute")));
                    break;
                case "sampler":
                    // Unnamed fields keep the device's sampler state for the slot, as an FNA sampler_state did.
                    int filter = keys.TryGetValue("filter", out var fv) ? Array.IndexOf(Filters, fv) : -2;
                    int address = keys.TryGetValue("address", out var av) ? Array.IndexOf(Addresses, av) : -2;
                    if (filter == -1 || address == -1) throw new InvalidOperationException($"{path}({lineNumber}): bad sampler filter or address");
                    samplers.Add(new(words[1], Math.Max(filter, -1), Math.Max(address, -1), int.Parse(keys.GetValueOrDefault("anisotropy", "0")),
                        float.Parse(keys.GetValueOrDefault("lodbias", "0"), System.Globalization.CultureInfo.InvariantCulture)));
                    break;
                default: throw new InvalidOperationException($"{path}({lineNumber}): unknown directive {words[0]}");
            }
        }
        return (techniques, samplers);
    }

    static Technique DefaultTechnique(string source, string path)
    {
        string vertex = null, fragment = null, compute = null;
        foreach (Match m in Regex.Matches(source, @"\[shader\(""(\w+)""\)\]\s*(?:\[[^\]]*\]\s*)*[\w<>]+\s+(\w+)\s*\("))
        {
            var stage = m.Groups[1].Value; var name = m.Groups[2].Value;
            if (stage == "vertex") vertex ??= name;
            else if (stage is "fragment" or "pixel") fragment ??= name;
            else if (stage == "compute") compute ??= name;
        }
        if (compute != null && vertex == null) return new("Default", [new("Default", null, null, compute)]);
        if (vertex == null || fragment == null) throw new InvalidOperationException($"{path}: no technique directives and no vertex+fragment entry points");
        return new("Default", [new("Default", vertex, fragment, null)]);
    }
}
