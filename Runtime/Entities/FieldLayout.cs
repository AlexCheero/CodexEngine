using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using CodexECS;

namespace CodexEngine.Runtime.Entities;

/// <summary>One value inside an unmanaged struct that has no fields of its own (a number, an enum, a handle), and where its bytes are.</summary>
/// <param name="Path">The fields down to it: "Position.X", "Wheels[2].Grip".</param>
public readonly record struct FieldPlace(string Path, Type Type, int Offset, int Size);

/// <summary>
/// Where the fields of an unmanaged struct lie in memory, found out once a type by reflection: for bytes that have to be understood by
/// another build of the program, in which a struct may have other fields. Private fields are among them.
/// </summary>
public static class FieldLayout
{
    static readonly Dictionary<Type, FieldPlace[]> known = new();

    public static FieldPlace[] Of(Type type)
    {
        lock (known)
        {
            if (known.TryGetValue(type, out var places)) return places;
            var found = new List<FieldPlace>();
            Walk(type, "", 0, found);
            return known[type] = found.ToArray();
        }
    }

    /// <summary>A struct's size in memory (not as it is marshalled).</summary>
    public static int SizeOf(Type type) => (int)typeof(Unsafe).GetMethod(nameof(Unsafe.SizeOf)).MakeGenericMethod(type).Invoke(null, null);

    static void Walk(Type type, string path, int at, List<FieldPlace> into)
    {
        // (a fixed buffer is taken as it is: its one field is only its first element)
        bool whole = type.IsPrimitive || type.IsEnum || type.IsPointer || type == typeof(Entity) || type == typeof(Symbol) || type.IsDefined(typeof(UnsafeValueTypeAttribute));
        if (!whole && ComponentJson.InlineArray(type) is { } buffer)
        {
            int size = SizeOf(buffer.Element);
            for (int i = 0; i < buffer.Length; i++) Walk(buffer.Element, $"{path}[{i}]", at + i * size, into);
            return;
        }
        var fields = whole ? [] : type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (fields.Length == 0)
        {
            if (whole) into.Add(new(path, type, at, type.IsPointer ? IntPtr.Size : SizeOf(type)));
            return;
        }
        foreach (var field in fields) Walk(field.FieldType, path.Length == 0 ? field.Name : path + "." + field.Name, at + OffsetOf(type, field), into);
    }

    /// <summary>The distance from a value to its field, by the addresses of the two.</summary>
    static int OffsetOf(Type type, FieldInfo field)
    {
        var method = new DynamicMethod("offset", typeof(int), null, typeof(FieldLayout).Module, skipVisibility: true);
        var il = method.GetILGenerator();
        var value = il.DeclareLocal(type);
        il.Emit(OpCodes.Ldloca, value); il.Emit(OpCodes.Ldflda, field); il.Emit(OpCodes.Conv_U);
        il.Emit(OpCodes.Ldloca, value); il.Emit(OpCodes.Conv_U);
        il.Emit(OpCodes.Sub); il.Emit(OpCodes.Conv_I4); il.Emit(OpCodes.Ret);
        return (int)method.Invoke(null, null);
    }
}
