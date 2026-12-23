using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace CodexEngine.ApiDocs;

/// <summary>Types and members as C# writes them, and as the compiler names them in its XML files.</summary>
static class Signatures
{
    static readonly Dictionary<Type, string> Words = new()
    {
        [typeof(void)] = "void", [typeof(bool)] = "bool", [typeof(byte)] = "byte", [typeof(sbyte)] = "sbyte", [typeof(short)] = "short", [typeof(ushort)] = "ushort", [typeof(int)] = "int",
        [typeof(uint)] = "uint", [typeof(long)] = "long", [typeof(ulong)] = "ulong", [typeof(float)] = "float", [typeof(double)] = "double", [typeof(decimal)] = "decimal",
        [typeof(char)] = "char", [typeof(string)] = "string", [typeof(object)] = "object", [typeof(nint)] = "nint", [typeof(nuint)] = "nuint",
    };

    public static string Of(Type type)
    {
        if (type.IsByRef) return Of(type.GetElementType());
        if (type.IsPointer) return Of(type.GetElementType()) + "*";
        if (type.IsFunctionPointer) return "delegate*";
        if (type.IsArray) return $"{Of(type.GetElementType())}[{new string(',', type.GetArrayRank() - 1)}]";
        if (Nullable.GetUnderlyingType(type) is { } inner) return Of(inner) + "?";
        if (type.IsGenericParameter) return type.Name;
        if (Words.TryGetValue(type, out string word)) return word;
        if (type.IsGenericType && type.FullName?.StartsWith("System.ValueTuple`") == true && !type.IsGenericTypeDefinition) return $"({string.Join(", ", type.GetGenericArguments().Select(Of))})";
        // A nested type has its outer one's arguments before its own.
        var arguments = type.GetGenericArguments();
        var chain = new List<Type>();
        for (var t = type; t != null; t = t.DeclaringType) chain.Insert(0, t);
        var made = new StringBuilder();
        int used = 0;
        foreach (var part in chain)
        {
            if (made.Length > 0) made.Append('.');
            int tick = part.Name.IndexOf('`');
            made.Append(tick < 0 ? part.Name : part.Name[..tick]);
            int all = part.GetGenericArguments().Length;
            if (all > used) made.Append('<').AppendJoin(", ", arguments[used..all].Select(Of)).Append('>');
            used = all;
        }
        return made.ToString();
    }

    public static string Declaration(Type type)
    {
        if (type.BaseType == typeof(MulticastDelegate))
        {
            var invoke = type.GetMethod("Invoke");
            return $"public delegate {Returns(invoke)} {Of(type)}({Parameters(invoke)}){Where(type.GetGenericArguments())}";
        }
        string kind = type.IsEnum ? "enum" : type.IsInterface ? "interface"
            : type.IsValueType ? (type.IsDefined(typeof(IsReadOnlyAttribute), false) ? "readonly " : "") + (type.IsByRefLike ? "ref struct" : "struct")
            : type.IsAbstract && type.IsSealed ? "static class" : type.IsAbstract ? "abstract class" : type.IsSealed ? "sealed class" : "class";
        var bases = new List<string>();
        if (type.IsEnum) { if (Enum.GetUnderlyingType(type) != typeof(int)) bases.Add(Of(Enum.GetUnderlyingType(type))); }
        else
        {
            if (type.BaseType is { } b && b != typeof(object) && b != typeof(ValueType)) bases.Add(Of(b));
            // (without those that come with its base or with another of them)
            var all = type.GetInterfaces().Where(i => i.IsVisible).ToArray();
            bases.AddRange(all.Where(i => type.BaseType?.GetInterfaces().Contains(i) != true && !all.Any(o => o != i && o.GetInterfaces().Contains(i))).Select(Of).Order(StringComparer.Ordinal));
        }
        return $"public {kind} {Of(type)}{(bases.Count > 0 ? " : " + string.Join(", ", bases) : "")}{Where(type.GetGenericArguments())}";
    }

    static string Where(Type[] arguments)
    {
        var made = new StringBuilder();
        foreach (var argument in arguments.Where(a => a.IsGenericParameter))
        {
            var rules = new List<string>();
            var marks = argument.GenericParameterAttributes;
            bool value = marks.HasFlag(GenericParameterAttributes.NotNullableValueTypeConstraint);
            if (argument.IsDefined(typeof(IsUnmanagedAttribute), false)) rules.Add("unmanaged"); else if (value) rules.Add("struct");
            if (marks.HasFlag(GenericParameterAttributes.ReferenceTypeConstraint)) rules.Add("class");
            rules.AddRange(argument.GetGenericParameterConstraints().Where(c => c != typeof(ValueType)).Select(Of));
            if (!value && marks.HasFlag(GenericParameterAttributes.DefaultConstructorConstraint)) rules.Add("new()");
            if (rules.Count > 0) made.Append($" where {argument.Name} : {string.Join(", ", rules)}");
        }
        return made.ToString();
    }

    static string Reach(MethodBase m) => m.DeclaringType.IsInterface ? "" : (m.IsPublic ? "public " : "protected ") + (m.IsStatic ? "static " : "") +
        (m.IsAbstract ? "abstract " : m is MethodInfo i && m.IsVirtual && i.GetBaseDefinition().DeclaringType != i.DeclaringType ? "override " : m.IsVirtual && !m.IsFinal ? "virtual " : "");

    static string Returns(MethodInfo m) => (m.ReturnType.IsByRef ? m.ReturnParameter.IsDefined(typeof(IsReadOnlyAttribute), false) || m.ReturnParameter.GetRequiredCustomModifiers().Length > 0 ? "ref readonly " : "ref " : "") + Of(m.ReturnType);

    static string Parameters(MethodBase m) => string.Join(", ", m.GetParameters().Select((p, i) => (i == 0 && m.IsDefined(typeof(ExtensionAttribute), false) ? "this " : "") + Parameter(p)));

    static string Parameter(ParameterInfo p)
    {
        string way = !p.ParameterType.IsByRef ? p.IsDefined(typeof(ParamArrayAttribute), false) || p.IsDefined(typeof(ParamCollectionAttribute), false) ? "params " : ""
            : p.IsOut ? "out " : p.IsDefined(typeof(RequiresLocationAttribute), false) ? "ref readonly " : p.IsIn ? "in " : "ref ";
        return $"{way}{Of(p.ParameterType)} {p.Name}{(p.HasDefaultValue ? " = " + Value(p.RawDefaultValue, p.ParameterType) : "")}";
    }

    static string Value(object value, Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (value == null) return type.IsValueType ? "default" : "null";
        if (type.IsEnum) { string name = Enum.ToObject(type, value).ToString(); return char.IsAsciiLetter(name[0]) || name[0] == '_' ? string.Join(" | ", name.Split(", ").Select(n => $"{Of(type)}.{n}")) : name; }
        return value switch
        {
            string s => $"\"{s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n")}\"", bool b => b ? "true" : "false", char c => c < ' ' ? $"(char){(int)c}" : $"'{c}'",
            float f => f.ToString("R", CultureInfo.InvariantCulture) + "f", IFormattable f => f.ToString(null, CultureInfo.InvariantCulture), _ => value.ToString(),
        };
    }

    public static string Of(MemberInfo member)
    {
        switch (member)
        {
            case FieldInfo { DeclaringType.IsEnum: true } f: return $"{f.Name} = {Convert.ToString(f.GetRawConstantValue(), CultureInfo.InvariantCulture)}";
            case FieldInfo f:
                return $"{(f.IsPublic ? "public" : "protected")} {(f.IsLiteral ? "const " : (f.IsStatic ? "static " : "") + (f.IsInitOnly ? "readonly " : ""))}{Of(f.FieldType)} {f.Name}{(f.IsLiteral ? " = " + Value(f.GetRawConstantValue(), f.FieldType) : "")}";
            case ConstructorInfo c: return $"{Reach(c)}{Plain(c.DeclaringType.Name)}({Parameters(c)})";
            case EventInfo e: return $"{Reach(e.AddMethod)}event {Of(e.EventHandlerType)} {e.Name}";
            case PropertyInfo p:
            {
                var get = Seen(p.GetMethod); var set = Seen(p.SetMethod);
                var main = get ?? set;
                bool init = set?.ReturnParameter.GetRequiredCustomModifiers().Any(t => t.Name == "IsExternalInit") == true;
                string To(MethodInfo m, string word) => m == null ? "" : (main.IsPublic && !m.IsPublic ? "protected " : "") + word + "; ";
                var index = p.GetIndexParameters();
                return $"{Reach(main)}{(get != null ? Returns(get) : Of(p.PropertyType))} {(index.Length > 0 ? $"this[{string.Join(", ", index.Select(Parameter))}]" : p.Name)} {{ {To(get, "get")}{To(set, init ? "init" : "set")}}}";
            }
            case MethodInfo m:
            {
                string arguments = m.IsGenericMethodDefinition ? $"<{string.Join(", ", m.GetGenericArguments().Select(Of))}>" : "";
                string name = m.Name switch
                {
                    "op_Implicit" => $"implicit operator {Returns(m)}", "op_Explicit" => $"explicit operator {Returns(m)}",
                    _ when m.IsSpecialName && m.Name.StartsWith("op_") => $"{Returns(m)} operator {m.Name[3..]}", _ => $"{Returns(m)} {m.Name}{arguments}",
                };
                return $"{Reach(m)}{name}({Parameters(m)}){(m.IsGenericMethodDefinition ? Where(m.GetGenericArguments()) : "")}";
            }
            default: return member.Name;
        }
    }

    /// <summary>What a game can call or override.</summary>
    public static MethodInfo Seen(MethodInfo m) => m is { IsPublic: true } or { IsFamily: true } or { IsFamilyOrAssembly: true } ? m : null;
    public static string Plain(string name) => name.IndexOf('`') is >= 0 and var tick ? name[..tick] : name;

    // ---------------------------------------------------------------- the names in the XML files
    public static string Id(MemberInfo member) => member switch
    {
        Type t => "T:" + Path(t),
        FieldInfo f => $"F:{Path(f.DeclaringType)}.{f.Name}",
        EventInfo e => $"E:{Path(e.DeclaringType)}.{e.Name}",
        PropertyInfo p => $"P:{Path(p.DeclaringType)}.{p.Name.Replace('.', '#')}{Taken(p.GetIndexParameters())}",
        MethodBase m => $"M:{Path(m.DeclaringType)}.{m.Name.Replace('.', '#')}{(m.IsGenericMethodDefinition ? "``" + m.GetGenericArguments().Length : "")}{Taken(m.GetParameters())}{(m is MethodInfo { Name: "op_Implicit" or "op_Explicit" } i ? "~" + Path(i.ReturnType) : "")}",
        _ => "",
    };

    static string Taken(ParameterInfo[] parameters) => parameters.Length == 0 ? "" : $"({string.Join(",", parameters.Select(p => Path(p.ParameterType)))})";

    static string Path(Type type)
    {
        if (type.IsByRef) return Path(type.GetElementType()) + "@";
        if (type.IsPointer) return Path(type.GetElementType()) + "*";
        if (type.IsArray) return Path(type.GetElementType()) + (type.GetArrayRank() == 1 ? "[]" : $"[{string.Join(",", Enumerable.Repeat("0:", type.GetArrayRank()))}]");
        if (type.IsGenericParameter) return (type.DeclaringMethod != null ? "``" : "`") + type.GenericParameterPosition;
        if (!type.IsGenericType || type.IsGenericTypeDefinition) return (type.FullName ?? type.Name).Replace('+', '.');
        var arguments = type.GetGenericArguments();
        var chain = new List<Type>();
        for (var t = type; t != null; t = t.DeclaringType) chain.Insert(0, t);
        var made = new StringBuilder(type.Namespace);
        int used = 0;
        foreach (var part in chain)
        {
            made.Append('.').Append(Plain(part.Name));
            int all = part.GetGenericArguments().Length;
            if (all > used) made.Append('{').AppendJoin(',', arguments[used..all].Select(Path)).Append('}');
            used = all;
        }
        return made.ToString();
    }
}
