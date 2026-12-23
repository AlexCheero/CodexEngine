using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexECS;

namespace CodexEngine.Runtime.Entities;

// (the engine has its own by these names)
using Quaternion = System.Numerics.Quaternion;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;

/// <summary>One component type, handled without knowing it at compile time: for prefab files and tools, not for systems.</summary>
public abstract class ComponentType
{
    public string Name { get; internal set; }
    public abstract Type Type { get; }
    public abstract int Id { get; }
    public abstract bool IsTag { get; }
    /// <summary>The value a new one has (boxed).</summary>
    public abstract object Default();
    public abstract bool Have(EcsWorld world, int id);
    public abstract object Get(EcsWorld world, int id);
    /// <summary>Adds the component, or writes over the one there.</summary>
    public abstract void Set(EcsWorld world, int id, object value);
    public abstract void Remove(EcsWorld world, int id);
    /// <summary>The value as a prefab's default, written without boxing at each spawn.</summary>
    public abstract IComponentDefault Prototype(object value);

    /// <summary>The same for a type no catalog has (<see cref="NotAuthoredAttribute"/>, private): null when it holds references or is no plain component.</summary>
    public static ComponentType Of(Type type)
    {
        if (!type.IsValueType || type.ContainsGenericParameters || !typeof(IComponent).IsAssignableFrom(type) || ComponentCatalog.HoldsReferences(type)) return null;
        var made = (ComponentType)Activator.CreateInstance(typeof(ComponentType<>).MakeGenericType(type));
        made.Name = type.Name;
        return made;
    }

    /// <summary>Adds the component with its default where it is missing, without boxing.</summary>
    internal abstract void Ensure(EcsWorld world, int id);
    /// <summary>The first byte of the component in its pool, for <see cref="ComponentField"/>. Not for a tag.</summary>
    internal abstract ref byte Bytes(EcsWorld world, int id);
}

sealed class ComponentType<T> : ComponentType where T : struct, IComponent
{
    public override Type Type => typeof(T);
    public override int Id => ComponentMeta<T>.Id;
    public override bool IsTag => ComponentMeta<T>.IsTag;
    public override object Default() => IsTag ? default(T) : ComponentMeta<T>.GetDefault();
    public override bool Have(EcsWorld world, int id) => world.Have<T>(id);
    public override object Get(EcsWorld world, int id) => IsTag ? default(T) : world.Get<T>(id);
    public override void Set(EcsWorld world, int id, object value)
    {
        if (!world.Have<T>(id)) world.Add(id, (T)value);
        else if (!IsTag) world.Get<T>(id) = (T)value;
    }
    public override void Remove(EcsWorld world, int id) { if (world.Have<T>(id)) world.Remove<T>(id); }
    public override IComponentDefault Prototype(object value) => new ComponentDefault<T>((T)value);
    internal override void Ensure(EcsWorld world, int id) => world.TryAdd<T>(id);
    internal override ref byte Bytes(EcsWorld world, int id) => ref Unsafe.As<T, byte>(ref world.Get<T>(id));
}

/// <summary>
/// The component types a prefab can hold: every public unmanaged component struct of the registered assemblies, by its
/// type's name, unless it is marked <see cref="NotAuthoredAttribute"/>. Nothing is listed by hand.
/// </summary>
public sealed class ComponentCatalog
{
    readonly SortedDictionary<string, ComponentType> types = new(StringComparer.Ordinal);
    public IReadOnlyCollection<ComponentType> Types => types.Values;

    public ComponentCatalog(params Assembly[] assemblies)
    {
        Register(typeof(ComponentCatalog).Assembly);
        foreach (var a in assemblies) Register(a);
    }

    public ComponentType Find(string name) => types.GetValueOrDefault(name);

    public void Register(Assembly assembly)
    {
        Type[] all;
        // (a game's assembly may name types of libraries the tool has no use for and no copy of)
        try { all = assembly.GetTypes(); }
        catch (ReflectionTypeLoadException e) { all = e.Types.Where(t => t != null).ToArray(); }
        foreach (var type in all)
        {
            if (!type.IsValueType || type.IsEnum || !type.IsVisible || type.IsGenericTypeDefinition || !typeof(IComponent).IsAssignableFrom(type)
                || type == typeof(Hierarchy) || type.IsDefined(typeof(NotAuthoredAttribute)) || HoldsReferences(type)) continue;
            if (types.TryGetValue(type.Name, out var other))
            {
                if (other.Type == type) continue;
                throw new InvalidOperationException($"Two components are called {type.Name}: {other.Type.FullName} and {type.FullName}");
            }
            var entry = (ComponentType)Activator.CreateInstance(typeof(ComponentType<>).MakeGenericType(type));
            entry.Name = type.Name;
            types.Add(type.Name, entry);
        }
    }

    internal static bool HoldsReferences(Type type) => (bool)typeof(RuntimeHelpers).GetMethod(nameof(RuntimeHelpers.IsReferenceOrContainsReferences)).MakeGenericMethod(type).Invoke(null, null);
}

/// <summary>Component values as JSON and back, field by field, for any unmanaged struct.</summary>
public static class ComponentJson
{
    /// <summary>The fields a person can set, in the order they are declared.</summary>
    public static FieldInfo[] FieldsOf(Type type)
    {
        lock (fieldsOf)
        {
            if (fieldsOf.TryGetValue(type, out var known)) return known;
            return fieldsOf[type] = type.GetFields(BindingFlags.Instance | BindingFlags.Public).Where(f => !f.IsInitOnly && !f.Name.StartsWith("Pad", StringComparison.Ordinal)).ToArray();
        }
    }
    static readonly Dictionary<Type, FieldInfo[]> fieldsOf = new();
    /// <summary>Types were changed while the program runs (<see cref="DevLink.HotReload"/>).</summary>
    internal static void Forget() { lock (fieldsOf) fieldsOf.Clear(); }

    /// <summary>The length and element type of an inline buffer (<see cref="InlineArrayAttribute"/>), or null.</summary>
    public static (int Length, Type Element)? InlineArray(Type type) =>
        type.GetCustomAttribute<InlineArrayAttribute>() is { } a ? (a.Length, type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)[0].FieldType) : null;

    public static object GetElement(object buffer, int i) => Element(nameof(Read), buffer.GetType()).Invoke(null, [buffer, i]);
    public static void SetElement(object buffer, int i, object value) => Element(nameof(Write), buffer.GetType()).Invoke(null, [buffer, i, value]);
    static MethodInfo Element(string name, Type buffer) => typeof(Elements).GetMethod(name).MakeGenericMethod(buffer, InlineArray(buffer).Value.Element);
    static class Elements
    {
        public static object Read<TBuffer, T>(object buffer, int i) where TBuffer : struct where T : struct => Unsafe.Add(ref Unsafe.As<TBuffer, T>(ref Unsafe.Unbox<TBuffer>(buffer)), i);
        public static void Write<TBuffer, T>(object buffer, int i, T value) where TBuffer : struct where T : struct => Unsafe.Add(ref Unsafe.As<TBuffer, T>(ref Unsafe.Unbox<TBuffer>(buffer)), i) = value;
    }

    /// <summary>Whether a value of this type is kept: links between entities are not (the tree itself is the file's), nor pointers and fixed buffers.</summary>
    public static bool Kept(Type type) => type != typeof(Entity) && !type.IsPointer && !type.IsDefined(typeof(UnsafeValueTypeAttribute)) && (InlineArray(type) is not { } a || Kept(a.Element));

    public static JsonNode Write(object value)
    {
        switch (value)
        {
            case bool b: return JsonValue.Create(b);
            case float f: return Number(f);
            case double d: return JsonValue.Create(double.IsFinite(d) ? d : 0);
            case Vector2 v: return new JsonArray(Number(v.X), Number(v.Y));
            case Vector3 v: return new JsonArray(Number(v.X), Number(v.Y), Number(v.Z));
            case Vector4 v: return new JsonArray(Number(v.X), Number(v.Y), Number(v.Z), Number(v.W));
            case Quaternion q: return new JsonArray(Number(q.X), Number(q.Y), Number(q.Z), Number(q.W));
            case Symbol s: return JsonValue.Create(s.ToString());
            case Enum e: return JsonValue.Create(e.ToString());
            case ulong u: return JsonValue.Create(u);
            case IConvertible c: return JsonValue.Create(c.ToInt64(null));
        }
        var type = value.GetType();
        if (InlineArray(type) is { } buffer)
        {
            var list = new JsonArray();
            for (int i = 0; i < buffer.Length; i++) list.Add(Write(GetElement(value, i)));
            return list;
        }
        var fields = new JsonObject();
        foreach (var f in FieldsOf(type)) if (Kept(f.FieldType)) fields[f.Name] = Write(f.GetValue(value));
        return fields;
    }

    static JsonNode Number(float f) => JsonValue.Create(float.IsFinite(f) ? f == 0 ? 0 : f : 0);

    /// <summary>The value the JSON gives; fields it leaves out keep <paramref name="current"/>'s. A field the type has not is an error.</summary>
    public static object Read(JsonNode json, object current)
    {
        var type = current.GetType();
        float At(int i) => json.AsArray()[i].GetValue<float>();
        if (type == typeof(bool)) return json.GetValue<bool>();
        if (type == typeof(float)) return json.GetValue<float>();
        if (type == typeof(double)) return json.GetValue<double>();
        if (type == typeof(Vector2)) return new Vector2(At(0), At(1));
        if (type == typeof(Vector3)) return new Vector3(At(0), At(1), At(2));
        if (type == typeof(Vector4)) return new Vector4(At(0), At(1), At(2), At(3));
        if (type == typeof(Quaternion)) return new Quaternion(At(0), At(1), At(2), At(3));
        if (type == typeof(Symbol)) return Symbol.Of(json.GetValue<string>());
        if (type.IsEnum) return Enum.TryParse(type, json.GetValue<string>(), out var e) ? e : throw new InvalidDataException($"{type.Name} has no {json}");
        if (type == typeof(ulong)) return json.GetValue<ulong>();
        if (current is IConvertible) return Convert.ChangeType(json.GetValue<long>(), type);
        if (InlineArray(type) is { } buffer)
        {
            var list = json.AsArray();
            if (list.Count > buffer.Length) throw new InvalidDataException($"{type.Name} holds {buffer.Length}, not {list.Count}");
            for (int i = 0; i < list.Count; i++) SetElement(current, i, Read(list[i], GetElement(current, i)));
            return current;
        }
        foreach (var (name, node) in json.AsObject())
        {
            var field = Array.Find(FieldsOf(type), f => f.Name == name) ?? throw new InvalidDataException($"{type.Name} has no field {name}");
            if (Kept(field.FieldType)) field.SetValue(current, Read(node, field.GetValue(current)));
        }
        return current;
    }

    /// <summary>JSON as a person reads it: what fits stays on one line.</summary>
    public static string Text(JsonNode node)
    {
        var to = new System.Text.StringBuilder();
        Text(to, node, 0);
        return to.Append('\n').ToString();
    }

    const int LineLength = 150;

    static void Text(System.Text.StringBuilder to, JsonNode node, int depth)
    {
        if (node is not (JsonObject or JsonArray)) { to.Append(node?.ToJsonString(Plain) ?? "null"); return; }
        int start = to.Length;
        Line(to, node);
        // (a node of a tree, an object with objects in it, is always opened out)
        bool deep = node is JsonObject o && o.Any(p => p.Value is JsonObject) || node is JsonArray l && l.Any(v => v is JsonObject);
        if (!deep && to.Length - start + depth * 2 <= LineLength) return;
        to.Length = start;
        bool isObject = node is JsonObject;
        to.Append(isObject ? '{' : '[');
        bool first = true;
        void Next()
        {
            if (!first) to.Append(',');
            first = false;
            to.Append('\n').Append(' ', depth * 2 + 2);
        }
        if (node is JsonObject fields) foreach (var (name, value) in fields) { Next(); to.Append(JsonSerializer.Serialize(name, Plain)).Append(": "); Text(to, value, depth + 1); }
        else foreach (var value in node.AsArray()) { Next(); Text(to, value, depth + 1); }
        to.Append('\n').Append(' ', depth * 2).Append(isObject ? '}' : ']');
    }

    static void Line(System.Text.StringBuilder to, JsonNode node)
    {
        bool first = true;
        if (node is JsonObject fields)
        {
            to.Append('{');
            foreach (var (name, value) in fields) { if (!first) to.Append(", "); first = false; to.Append(JsonSerializer.Serialize(name, Plain)).Append(": "); Line(to, value); }
            to.Append('}');
        }
        else if (node is JsonArray list)
        {
            to.Append('[');
            foreach (var value in list) { if (!first) to.Append(", "); first = false; Line(to, value); }
            to.Append(']');
        }
        else to.Append(node?.ToJsonString(Plain) ?? "null");
    }

    static readonly JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
}
