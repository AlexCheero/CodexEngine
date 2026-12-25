using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;

namespace CodexEngine.Tests;

/// <summary>Tools/Native builds jolt with only the functions the engine reaches (Docs/Export.md): a call to another one would fail on a phone alone.</summary>
static class NativeFunctionTests
{
    [Test]
    public static void ThePhonesJoltHasWhatTheEngineCalls()
    {
        if (Engine() is not { } root) return;
        var listed = File.ReadAllLines(Path.Combine(root, "Tools/Native/jolt.functions.txt")).Where(l => l.Length > 0).ToHashSet();
        var code = Directory.GetFiles(Path.Combine(root, "Tools/Native"), "jolt.*").Where(f => f.EndsWith(".cpp") || f.EndsWith(".inc")).Select(File.ReadAllText).Aggregate((a, b) => a + b);
        var unwritten = listed.Where(f => !code.Contains(f + "(") && !code.Contains("(" + f + ",") && !IsProxy(code, f)).Order().ToList();
        Check.That(unwritten.Count == 0, "neither jolt.cpp nor jolt.plain.inc has " + string.Join(", ", unwritten));
        var reached = Reached("jolt", typeof(CodexEngine.Runtime.CollisionWorld).Assembly, typeof(Brutal.JoltApi.Jolt).Assembly);
        Check.That(reached.Count > 300, "the engine's calls are found");
        var missing = reached.Except(listed).Order().ToList();
        Check.That(missing.Count == 0, "the engine calls what jolt.functions.txt has not; write it in Tools/Native too: " + string.Join(", ", missing));
    }

    static bool IsProxy(string code, string function) => new[] { "_CreateProxy", "_DestroyProxy", "_ProxyGetBase" }.Any(e => function.EndsWith(e) && code.Contains($"PROXY({function[..^e.Length]},"));

    static string Engine()
    {
        for (string at = AppContext.BaseDirectory; at != null; at = Path.GetDirectoryName(at)) if (File.Exists(Path.Combine(at, "Tools/Native/jolt.functions.txt"))) return at;
        return null;
    }

    static readonly OpCode[] Short = new OpCode[256], Long = new OpCode[256];
    static NativeFunctionTests()
    {
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            if (field.GetValue(null) is OpCode code) (code.Size == 1 ? Short : Long)[code.Value & 255] = code;
    }

    /// <summary>The native functions of a library that the code of one assembly leads to, through a second.</summary>
    static HashSet<string> Reached(string library, Assembly from, Assembly through)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        var found = new HashSet<string>();
        var seen = new HashSet<MethodBase>();
        var open = new Stack<MethodBase>();
        foreach (var type in from.GetTypes()) foreach (var method in type.GetMethods(all).Concat<MethodBase>(type.GetConstructors(all))) open.Push(method);
        void Take(MethodBase method)
        {
            if (method.IsGenericMethod && method is MethodInfo { IsGenericMethodDefinition: false } made) method = made.GetGenericMethodDefinition();
            if (method.DeclaringType?.Assembly == through && seen.Add(method)) open.Push(method);
        }
        while (open.TryPop(out var at))
        {
            if (at.GetCustomAttribute<DllImportAttribute>() is { } import) { if (import.Value == library) found.Add(import.EntryPoint); continue; }
            if (at.GetMethodBody()?.GetILAsByteArray() is not { } il) continue;
            Type[] typeArguments = at.DeclaringType is { IsGenericType: true } t ? t.GetGenericArguments() : null, methodArguments = at.IsGenericMethod ? at.GetGenericArguments() : null;
            Type constrained = null;
            for (int i = 0; i < il.Length;)
            {
                var code = il[i] == 0xFE ? Long[il[i + 1]] : Short[il[i]];
                i += code.Size;
                switch (code.OperandType)
                {
                    case OperandType.InlineMethod or OperandType.InlineTok or OperandType.InlineType:
                        MemberInfo member = null;
                        try { member = at.Module.ResolveMember(BitConverter.ToInt32(il, i), typeArguments, methodArguments); } catch (Exception e) when (e is ArgumentException or TypeLoadException or FileNotFoundException) { }
                        if (code == OpCodes.Constrained) constrained = member as Type;
                        else
                        {
                            if (member is MethodBase called)
                            {
                                Take(called);
                                // (a using of a handle calls Dispose through its interface)
                                if (constrained?.Assembly == through) foreach (var method in constrained.GetMethods(all)) if (method.Name == called.Name || method.Name.EndsWith("." + called.Name)) Take(method);
                            }
                            constrained = null;
                        }
                        i += 4; break;
                    case OperandType.InlineSwitch: i += 4 + 4 * BitConverter.ToInt32(il, i); break;
                    case OperandType.InlineNone: break;
                    case OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar: i += 1; break;
                    case OperandType.InlineVar: i += 2; break;
                    case OperandType.InlineI8 or OperandType.InlineR: i += 8; break;
                    default: i += 4; break;
                }
            }
        }
        return found;
    }
}
