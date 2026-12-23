using System.Reflection;
using System.Runtime.CompilerServices;
using CodexECS;

namespace CodexEngine.Runtime.Entities;

// (the engine has its own by these names)
using Quaternion = System.Numerics.Quaternion;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;

/// <summary>What a <see cref="ComponentField"/> holds. The first group changes gradually, the second jumps.</summary>
public enum FieldKind : byte { Number, Vector2, Vector3, Vector4, Rotation, Double, Bool, Whole, Symbol }

/// <summary>A field's value of any <see cref="FieldKind"/>: numbers and vectors in <see cref="Vector"/>, the rest in <see cref="Whole"/>.</summary>
public struct FieldValue
{
    public Vector4 Vector;
    /// <summary>A bool (0 or 1), a whole number, an enum's number or a <see cref="Symbol"/>'s.</summary>
    public long Whole;
}

/// <summary>
/// One field of an authored component, found by name (<c>LocalLight.Range</c>, <c>Look.Inner.Weight</c>) and then read and
/// written in the component's pool without reflection or boxing: for what is driven by data, as a timeline's tracks are.
/// </summary>
public sealed class ComponentField
{
    public readonly ComponentType Component;
    /// <summary>The name it was found by.</summary>
    public readonly string Path;
    public readonly Type Type;
    public readonly FieldKind Kind;
    readonly int offset, size;

    ComponentField(ComponentType component, string path, Type type, FieldKind kind, int offset, int size)
    { Component = component; Path = path; Type = type; Kind = kind; this.offset = offset; this.size = size; }

    /// <summary>Values between two keys are blended; else the earlier key's holds.</summary>
    public bool Blends => Kind <= FieldKind.Double;

    /// <summary>The field of that name, or null with the reason.</summary>
    public static ComponentField Find(ComponentCatalog catalog, string path, out string problem)
    {
        problem = null;
        var parts = (path ?? "").Split('.');
        if (parts.Length < 2) { problem = $"'{path}' names no field: write Component.Field"; return null; }
        if (catalog.Find(parts[0]) is not { } component) { problem = $"no component {parts[0]}"; return null; }
        var type = component.Type;
        int offset = 0;
        for (int i = 1; i < parts.Length; i++)
        {
            var field = Array.Find(ComponentJson.FieldsOf(type), f => f.Name == parts[i]);
            if (field == null) { problem = $"{type.Name} has no field {parts[i]}"; return null; }
            offset += OffsetOf(type, field);
            type = field.FieldType;
        }
        if (KindOf(type) is not { } kind) { problem = $"{path} is a {type.Name}, which cannot be driven"; return null; }
        return new ComponentField(component, path, type, kind, offset, SizeOf(type));
    }

    static FieldKind? KindOf(Type type) =>
        type == typeof(float) ? FieldKind.Number : type == typeof(double) ? FieldKind.Double : type == typeof(bool) ? FieldKind.Bool
        : type == typeof(Vector2) ? FieldKind.Vector2 : type == typeof(Vector3) ? FieldKind.Vector3 : type == typeof(Vector4) ? FieldKind.Vector4
        : type == typeof(Quaternion) ? FieldKind.Rotation : type == typeof(Symbol) ? FieldKind.Symbol
        : type.IsEnum || type.IsPrimitive && type != typeof(char) && type != typeof(nint) && type != typeof(nuint) ? FieldKind.Whole : null;

    static int SizeOf(Type type) => (int)typeof(Unsafe).GetMethod(nameof(Unsafe.SizeOf)).MakeGenericMethod(type).Invoke(null, null);

    /// <summary>Where a field lies in its struct in memory (<c>Marshal.OffsetOf</c> tells it for the native layout, which differs).</summary>
    static int OffsetOf(Type owner, FieldInfo field) =>
        (int)typeof(ComponentField).GetMethod(nameof(Offset), BindingFlags.NonPublic | BindingFlags.Static).MakeGenericMethod(owner, field.FieldType).Invoke(null, [field]);

    static unsafe int Offset<TOwner, TField>(FieldInfo field) where TOwner : unmanaged where TField : unmanaged
    {
        // The one place where a mark written through the field turns up. The struct is otherwise clear.
        TField mark = default;
        new Span<byte>(&mark, sizeof(TField)).Fill(1);
        object boxed = default(TOwner);
        field.SetValue(boxed, mark);
        var owner = (TOwner)boxed;
        return new Span<byte>(&owner, sizeof(TOwner)).IndexOf((byte)1);
    }

    public bool Have(EcsWorld world, int id) => Component.Have(world, id);

    /// <summary>Reads the field of an entity that has the component.</summary>
    public void Read(EcsWorld world, int id, out FieldValue value)
    {
        value = default;
        ref byte at = ref Unsafe.Add(ref Component.Bytes(world, id), offset);
        switch (Kind)
        {
            case FieldKind.Number: value.Vector.X = Unsafe.ReadUnaligned<float>(ref at); break;
            case FieldKind.Double: value.Vector.X = (float)Unsafe.ReadUnaligned<double>(ref at); break;
            case FieldKind.Vector2: { var v = Unsafe.ReadUnaligned<Vector2>(ref at); value.Vector = new(v, 0, 0); break; }
            case FieldKind.Vector3: { var v = Unsafe.ReadUnaligned<Vector3>(ref at); value.Vector = new(v, 0); break; }
            case FieldKind.Vector4: case FieldKind.Rotation: value.Vector = Unsafe.ReadUnaligned<Vector4>(ref at); break;
            // (the low bytes come first; the high ones of a negative number do not come back, nor are they needed to write it)
            default: Unsafe.CopyBlockUnaligned(ref Unsafe.As<long, byte>(ref value.Whole), ref at, (uint)size); break;
        }
    }

    /// <summary>Writes the field of an entity that has the component.</summary>
    public void Write(EcsWorld world, int id, in FieldValue value)
    {
        ref byte at = ref Unsafe.Add(ref Component.Bytes(world, id), offset);
        switch (Kind)
        {
            case FieldKind.Number: Unsafe.WriteUnaligned(ref at, value.Vector.X); break;
            case FieldKind.Double: Unsafe.WriteUnaligned(ref at, (double)value.Vector.X); break;
            case FieldKind.Vector2: Unsafe.WriteUnaligned(ref at, new Vector2(value.Vector.X, value.Vector.Y)); break;
            case FieldKind.Vector3: Unsafe.WriteUnaligned(ref at, new Vector3(value.Vector.X, value.Vector.Y, value.Vector.Z)); break;
            case FieldKind.Vector4: case FieldKind.Rotation: Unsafe.WriteUnaligned(ref at, value.Vector); break;
            default: Unsafe.CopyBlockUnaligned(ref at, ref Unsafe.As<long, byte>(ref Unsafe.AsRef(in value.Whole)), (uint)size); break;
        }
        // (what is below a moved entity follows)
        if (Component.Type == typeof(LocalTransform)) Transforms.Touch(world, id);
    }

    /// <summary>An enum's value by its name, or a whole number as text; false when it is neither.</summary>
    public bool TryWhole(string text, out long whole)
    {
        whole = 0;
        if (Kind == FieldKind.Symbol) { whole = Symbol.Of(text).Id; return true; }
        if (!Type.IsEnum) return long.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out whole);
        if (!Enum.TryParse(Type, text, out var value)) return false;
        whole = Convert.GetTypeCode(value) == TypeCode.UInt64 ? unchecked((long)Convert.ToUInt64(value)) : Convert.ToInt64(value);
        return true;
    }
}
