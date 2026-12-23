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
