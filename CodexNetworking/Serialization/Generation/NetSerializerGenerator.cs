using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace CodexNetworking.Serialization.Generation
{
    public sealed class GeneratorOptions
    {
        /// <summary>Namespace of the generated classes.</summary>
        public string Namespace = "CodexNetworking.Generated";

        /// <summary>Appended to the component's name for its serializer class.</summary>
        public string ClassSuffix = "NetSerializer";

        /// <summary>Static class holding RegisterAll().</summary>
        public string RegistryClass = "GeneratedNetSerializers";

        /// <summary>
        /// A tick's length in seconds as the game makes its times (<c>tick * TickSeconds</c>), or 0. When set, a double
        /// without <c>[Quantize]</c> goes as its whole number of ticks when it is one (<see cref="BitWriter.WriteTickTime"/>:
        /// about 20 bits instead of 64, back bit for bit) and in full otherwise.
        /// </summary>
        public double TickSeconds;

        /// <summary>16- and 32-bit integers without <c>[NetBits]</c> or <c>[NetRange]</c> go in as few bits as their size
        /// needs (<see cref="BitWriter.WriteVar"/>; signed ones zigzag): a count, a revision or a tick stamp in 5 to 18
        /// bits instead of 32.</summary>
        public bool VarInts;
    }

    /// <summary>
    /// Emits C# source for an <see cref="INetSerializer{T}"/> per replicated struct, from reflection
    /// over the compiled types, applying the field attributes: one change bit per top-level field
    /// in the delta form (an inline array in a changed field with a change bit per element), <c>[Quantize]</c> floats and Fix64 values as bounded integers,
    /// <c>[NetBits]</c> and <c>[NetRange]</c> integers at their width, bools as one bit, enums as
    /// their underlying integer, <c>Entity</c> fields through the entity map, nested structs field
    /// by field (an attribute on the outer field applies to inner fields without their own),
    /// <c>[InlineArray]</c> structs element by element (the field's attribute applies to every
    /// element; a <c>[NetCount]</c> array only its used elements, its count sent just before it), <c>[NetSkip]</c>
    /// fields and <c>Pad</c> fields not at all, a quantized value in a delta as its change from the baseline's when that
    /// is shorter, an owner's and an others' form where a field is <c>[NetOwner]</c> or <c>[QuantizeForOthers]</c>
    /// (<see cref="INetSerializerForms{T}"/>), with <see cref="GeneratorOptions.VarInts"/> and
    /// <see cref="GeneratorOptions.TickSeconds"/> integers and tick times in as few bits as they need, nested structs with a non-public field (an RNG's state) and anything else as raw
    /// bytes. Generic nested structs (a game's <c>Buffer16&lt;Entity&gt;</c>) are named in full. A
    /// quantized double stays a double on the way (<see cref="Quantize.DoubleToBits"/>), so a time in
    /// seconds keeps its precision over a long session. Types and attributes are matched by name so the generator can
    /// run against a game assembly loaded in another context (the standalone tool) as well as
    /// inside the editor. Runs at build time only; the output is plain allocation-free code.
    /// </summary>
    public static class NetSerializerGenerator
    {
        private const string ReplicatedAttributeName = "CodexNetworking.Serialization.ReplicatedAttribute";
        private const string QuantizeAttributeName = "CodexNetworking.Serialization.QuantizeAttribute";
        private const string NetBitsAttributeName = "CodexNetworking.Serialization.NetBitsAttribute";
        private const string NetRangeAttributeName = "CodexNetworking.Serialization.NetRangeAttribute";
        private const string NetEntityAttributeName = "CodexNetworking.Serialization.NetEntityAttribute";
        private const string NetSkipAttributeName = "CodexNetworking.Serialization.NetSkipAttribute";
        private const string NetCountAttributeName = "CodexNetworking.Serialization.NetCountAttribute";
        private const string NetOwnerAttributeName = "CodexNetworking.Serialization.NetOwnerAttribute";
        private const string QuantizeForOthersAttributeName = "CodexNetworking.Serialization.QuantizeForOthersAttribute";

        // The form being emitted (the others' leaves out [NetOwner] fields and quantizes [QuantizeForOthers] ones) and the
        // options' encodings. Build-time and single-threaded.
        private static bool _others;
        private static double _tickSeconds;
        private static bool _varInts;
        private const string Fix64Name = "CodexNetworking.FixedPoint.Fix64";
        private const string EntityName = "CodexECS.Entity";
        private const int Fix64FractionBits = 16;

        /// <summary>Per-field encoding settings gathered from attributes, inherited by nested fields.</summary>
        private struct Encoding
        {
            public bool HasQuantize;
            public float Min, Max, Precision;
            public int Bits;      // [NetBits], 0 when absent
            public bool HasRange;
            public int RangeMin, RangeMax;
            public bool OthersQuantize;   // [QuantizeForOthers]
            public float OthersMin, OthersMax, OthersPrecision;

            /// <summary>The range a float or double goes in, in the form being emitted; false: unquantized.</summary>
            public bool Quantized(out float min, out float max, out float precision)
            {
                if (_others && OthersQuantize)
                {
                    min = OthersMin;
                    max = OthersMax;
                    precision = OthersPrecision;
                    return true;
                }
                min = Min;
                max = Max;
                precision = Precision;
                return HasQuantize;
            }

            public Encoding Inherit(FieldInfo field)
            {
                Encoding result = this;
                foreach (CustomAttributeData attribute in field.CustomAttributes)
                {
                    string name = attribute.AttributeType.FullName;
                    if (name == QuantizeAttributeName)
                    {
                        result.HasQuantize = true;
                        result.Min = Convert.ToSingle(attribute.ConstructorArguments[0].Value, CultureInfo.InvariantCulture);
                        result.Max = Convert.ToSingle(attribute.ConstructorArguments[1].Value, CultureInfo.InvariantCulture);
                        result.Precision = Convert.ToSingle(attribute.ConstructorArguments[2].Value, CultureInfo.InvariantCulture);
                    }
                    else if (name == QuantizeForOthersAttributeName)
                    {
                        result.OthersQuantize = true;
                        result.OthersMin = Convert.ToSingle(attribute.ConstructorArguments[0].Value, CultureInfo.InvariantCulture);
                        result.OthersMax = Convert.ToSingle(attribute.ConstructorArguments[1].Value, CultureInfo.InvariantCulture);
                        result.OthersPrecision = Convert.ToSingle(attribute.ConstructorArguments[2].Value, CultureInfo.InvariantCulture);
                    }
                    else if (name == NetBitsAttributeName)
                    {
                        result.Bits = Convert.ToInt32(attribute.ConstructorArguments[0].Value, CultureInfo.InvariantCulture);
                        result.HasRange = false;
                    }
                    else if (name == NetRangeAttributeName)
                    {
                        result.HasRange = true;
                        result.RangeMin = Convert.ToInt32(attribute.ConstructorArguments[0].Value, CultureInfo.InvariantCulture);
                        result.RangeMax = Convert.ToInt32(attribute.ConstructorArguments[1].Value, CultureInfo.InvariantCulture);
                        result.Bits = 0;
                    }
                }
                return result;
            }
        }

        /// <summary>Structs carrying [Replicated] in the assembly, in a stable order.</summary>
        public static List<Type> FindReplicated(Assembly assembly)
        {
            var result = new List<Type>();
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                types = e.Types;
            }
            foreach (Type type in types)
            {
                if (type != null && type.IsValueType && !type.IsEnum && !type.IsGenericType && HasAttribute(type, ReplicatedAttributeName))
                    result.Add(type);
            }
            result.Sort((a, b) => string.CompareOrdinal(a.FullName, b.FullName));
            return result;
        }

        /// <summary>Generates one source file with a serializer per type and the registry class.</summary>
        public static string Generate(IReadOnlyList<Type> types, GeneratorOptions options = null)
        {
            options = options ?? new GeneratorOptions();
            _others = false;
            _tickSeconds = options.TickSeconds;
            _varInts = options.VarInts;
            var source = new StringBuilder();
            source.AppendLine("// <auto-generated>");
            source.AppendLine("//     Generated by CodexNetworking NetSerializerGenerator. Do not edit; regenerate instead.");
            source.AppendLine("// </auto-generated>");
            source.AppendLine("using System;");
            source.AppendLine("using System.Runtime.InteropServices;");
            source.AppendLine("using CodexNetworking.Serialization;");
            source.AppendLine();
            source.Append("namespace ").AppendLine(options.Namespace);
            source.AppendLine("{");
            foreach (Type type in types)
                EmitSerializer(source, type, options);
            source.Append("    public static class ").AppendLine(options.RegistryClass);
            source.AppendLine("    {");
            source.AppendLine("        /// <summary>Assigns every generated serializer to its component type. Call once at startup.</summary>");
            source.AppendLine("        public static void RegisterAll()");
            source.AppendLine("        {");
            foreach (Type type in types)
                source.Append("            NetSerializer<").Append(CSharpName(type)).Append(">.Instance = ").Append(ClassName(type, options)).AppendLine(".Instance;");
            source.AppendLine("        }");
            source.AppendLine("    }");
            source.AppendLine("}");
            return source.ToString();
        }

        private static void EmitSerializer(StringBuilder s, Type type, GeneratorOptions options)
        {
            if (!type.IsValueType || type.IsEnum)
                throw new InvalidOperationException(type.FullName + " is not a struct");
            string t = CSharpName(type);
            string cls = ClassName(type, options);
            List<FieldInfo> fields = WireFields(type);
            s.Append("    public sealed class ").Append(cls).Append(" : INetSerializer<").Append(t).Append('>');
            if (HasForms(type))
                s.Append(", INetSerializerForms<").Append(t).Append('>');
            s.AppendLine();
            s.AppendLine("    {");
            s.Append("        public static readonly ").Append(cls).Append(" Instance = new ").Append(cls).AppendLine("();");
            s.AppendLine();

            // Full form.
            s.Append("        public void Write(ref BitWriter writer, in ").Append(t).AppendLine(" value, INetEntityMap entities)");
            s.AppendLine("        {");
            foreach (FieldInfo field in fields)
                EmitWrite(s, field, "value." + field.Name, default(Encoding).Inherit(field), 12);
            s.AppendLine("        }");
            s.AppendLine();
            s.Append("        public bool Read(ref BitReader reader, out ").Append(t).AppendLine(" value, INetEntityMap entities)");
            s.AppendLine("        {");
            EmitReadStruct(s, type, "value", default(Encoding), 12, true);
            s.AppendLine("            return true;");
            s.AppendLine("        }");
            s.AppendLine();

            // Delta form (a ghost's full value is a delta against zero): the owner's, and where the component has fields
            // only its owner gets, the others'.
            EmitDeltaMethods(s, type, t, "");
            if (HasForms(type))
            {
                _others = true;
                EmitDeltaMethods(s, type, t, "Others");
                _others = false;
            }
            s.AppendLine("        private static bool RawEquals<TRaw>(TRaw a, TRaw b) where TRaw : unmanaged");
            s.AppendLine("        {");
            s.AppendLine("            return MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref a, 1)).SequenceEqual(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref b, 1)));");
            s.AppendLine("        }");
            s.AppendLine("    }");
            s.AppendLine();
        }

        // Delta form: one change bit per top-level field, changed fields in full (a quantized value as its change from
        // the baseline's when that is shorter), except that an inline array (or a struct holding one, such as a buffer with
        // its count) goes part by part: a change bit per element or field, the changed ones only.
        private static void EmitDeltaMethods(StringBuilder s, Type type, string t, string suffix)
        {
            List<FieldInfo> fields = WireFields(type);
            s.Append("        public void WriteDelta").Append(suffix).Append("(ref BitWriter writer, in ").Append(t).Append(" baseline, in ").Append(t).AppendLine(" value, INetEntityMap entities)");
            s.AppendLine("        {");
            for (int i = 0; i < fields.Count; i++)
            {
                s.Append("            bool changed").Append(i).Append(" = ");
                EmitChanged(s, fields[i], "baseline." + fields[i].Name, "value." + fields[i].Name);
                s.AppendLine(";");
            }
            // The change bits go as one number, the first field's lowest: the same bits as one after the other.
            for (int from = 0; from < fields.Count; from += 32)
            {
                int count = Math.Min(32, fields.Count - from);
                s.Append("            writer.WriteBits(");
                for (int i = 0; i < count; i++)
                    s.Append(i == 0 ? "" : " | ").Append("(changed").Append(from + i).Append(" ? 0x").Append((1u << i).ToString("X")).Append("u : 0u)");
                s.Append(", ").Append(count).AppendLine(");");
            }
            for (int i = 0; i < fields.Count; i++)
            {
                s.Append("            if (changed").Append(i).AppendLine(")");
                s.AppendLine("            {");
                EmitWriteDelta(s, fields[i].FieldType, fields[i], "baseline." + fields[i].Name, "value." + fields[i].Name, default(Encoding).Inherit(fields[i]), 16);
                s.AppendLine("            }");
            }
            s.AppendLine("        }");
            s.AppendLine();
            s.Append("        public bool ReadDelta").Append(suffix).Append("(ref BitReader reader, in ").Append(t).Append(" baseline, out ").Append(t).AppendLine(" value, INetEntityMap entities)");
            s.AppendLine("        {");
            s.AppendLine("            value = baseline;");
            for (int from = 0; from < fields.Count; from += 32)
                s.Append("            if (!reader.ReadBits(").Append(Math.Min(32, fields.Count - from)).Append(", out uint changes").Append(from / 32).AppendLine(")) return false;");
            for (int i = 0; i < fields.Count; i++)
            {
                s.Append("            if ((changes").Append(i / 32).Append(" & 0x").Append((1u << (i % 32)).ToString("X")).AppendLine("u) != 0)");
                s.AppendLine("            {");
                EmitReadDelta(s, fields[i].FieldType, fields[i], "value." + fields[i].Name, default(Encoding).Inherit(fields[i]), 16, "f" + i);
                s.AppendLine("            }");
            }
            s.AppendLine("            return true;");
            s.AppendLine("        }");
            s.AppendLine();
        }

        /// <summary>The type has a field, at any depth, that only the ghost's owner gets as it is.</summary>
        private static bool HasForms(Type type)
        {
            LeafKind kind = Kind(null, type);
            if (kind == LeafKind.InlineArray)
            {
                InlineArrayShape(type, out _, out Type element);
                return HasForms(element);
            }
            if (kind != LeafKind.Struct)
                return false;
            foreach (FieldInfo field in Fields(type))
            {
                if (HasAttribute(field, NetOwnerAttributeName) || HasAttribute(field, QuantizeForOthersAttributeName) || HasForms(field.FieldType))
                    return true;
            }
            return false;
        }

        // ---- writing -------------------------------------------------------------------------------

        private static void EmitWrite(StringBuilder s, FieldInfo field, string expr, Encoding encoding, int indent)
            => EmitWriteValue(s, field.FieldType, field, expr, encoding, indent);

        // `field` is null for an inline array's element.
        private static void EmitWriteValue(StringBuilder s, Type type, FieldInfo field, string expr, Encoding encoding, int indent)
        {
            string pad = new string(' ', indent);
            switch (Kind(field, type))
            {
                case LeafKind.Bool:
                    s.Append(pad).Append("writer.WriteBool(").Append(expr).AppendLine(");");
                    return;
                case LeafKind.Integer:
                    EmitWriteInteger(s, type, expr, encoding, pad);
                    return;
                case LeafKind.Float:
                    if (encoding.Quantized(out float qMin, out float qMax, out float qStep))
                    {
                        int bits = Quantize.BitsForPrecision(qMin, qMax, qStep);
                        s.Append(pad).Append("writer.WriteBits(Quantize.").Append(type == typeof(double) ? "DoubleToBits(" : "FloatToBits(").Append(expr)
                            .Append(", ").Append(F(qMin)).Append(", ").Append(F(qMax)).Append(", ").Append(bits).Append("), ").Append(bits).AppendLine(");");
                    }
                    else if (type == typeof(float))
                        s.Append(pad).Append("writer.WriteInt32(BitConverter.SingleToInt32Bits(").Append(expr).AppendLine("));");
                    else if (_tickSeconds > 0)
                        s.Append(pad).Append("writer.WriteTickTime(").Append(expr).Append(", ").Append(D(_tickSeconds)).AppendLine(");");
                    else
                        s.Append(pad).Append("writer.WriteInt64(BitConverter.DoubleToInt64Bits(").Append(expr).AppendLine("));");
                    return;
                case LeafKind.Fix64:
                    if (encoding.HasQuantize)
                    {
                        FixedRange(encoding, out long minRaw, out long maxRaw, out int fraction, out int bits);
                        s.Append(pad).Append("writer.WriteBits(Quantize.FixedToBits(").Append(expr).Append(", global::CodexNetworking.FixedPoint.Fix64.FromRaw(").Append(minRaw)
                            .Append("L), global::CodexNetworking.FixedPoint.Fix64.FromRaw(").Append(maxRaw).Append("L), ").Append(fraction).Append("), ").Append(bits).AppendLine(");");
                    }
                    else
                        s.Append(pad).Append("writer.WriteInt64(").Append(expr).AppendLine(".Raw);");
                    return;
                case LeafKind.Entity:
                    s.Append(pad).Append("EntitySerialization.WriteEntity(ref writer, ").Append(expr).AppendLine(", entities);");
                    return;
                case LeafKind.Struct:
                    foreach (FieldInfo inner in WireFields(type))
                        EmitWrite(s, inner, expr + "." + inner.Name, encoding.Inherit(inner), indent);
                    return;
                case LeafKind.InlineArray:
                {
                    InlineArrayShape(type, out int length, out Type element);
                    string i = "i" + indent.ToString(CultureInfo.InvariantCulture);
                    s.Append(pad).Append("for (int ").Append(i).Append(" = 0; ").Append(i).Append(" < ").Append(Bound(field, expr, length)).Append("; ").Append(i).AppendLine("++)");
                    s.Append(pad).AppendLine("{");
                    EmitWriteValue(s, element, null, expr + "[" + i + "]", encoding, indent + 4);
                    s.Append(pad).AppendLine("}");
                    return;
                }
                default:
                    s.Append(pad).Append("{ var raw = ").Append(expr).AppendLine("; writer.WriteBytes(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref raw, 1))); }");
                    return;
            }
        }

        private static void EmitWriteInteger(StringBuilder s, Type type, string expr, Encoding encoding, string pad)
        {
            Type underlying = type.IsEnum ? Enum.GetUnderlyingType(type) : type;
            bool signed = underlying == typeof(sbyte) || underlying == typeof(short) || underlying == typeof(int) || underlying == typeof(long);
            int natural = NaturalBits(underlying);
            if (encoding.HasRange)
            {
                s.Append(pad).Append("writer.WriteRange((int)").Append(expr).Append(", ").Append(encoding.RangeMin).Append(", ").Append(encoding.RangeMax).AppendLine(");");
                return;
            }
            int bits = encoding.Bits > 0 ? Math.Min(encoding.Bits, natural) : natural;
            if (_varInts && encoding.Bits == 0 && natural >= 16 && natural <= 32)
            {
                if (signed)
                    s.Append(pad).Append("writer.WriteVar(BitWriter.ZigZag((int)").Append(expr).Append("), ").Append(natural).AppendLine(");");
                else
                    s.Append(pad).Append("writer.WriteVar((uint)").Append(expr).Append(", ").Append(natural).AppendLine(");");
                return;
            }
            if (bits > 32)
            {
                s.Append(pad).Append("writer.WriteUInt64((ulong)").Append(expr).AppendLine(");");
                return;
            }
            if (signed && bits == 1)
                throw new InvalidOperationException(expr + ": one bit of a signed integer says 0 or -1; give it [NetBits(2)], [NetRange(0, 1)], or make it unsigned or a bool");
            if (signed)
                s.Append(pad).Append("writer.WriteSignedBits((int)").Append(expr).Append(", ").Append(bits).AppendLine(");");
            else
                s.Append(pad).Append("writer.WriteBits((uint)").Append(expr).Append(", ").Append(bits).AppendLine(");");
        }

        // A changed field of a delta: an inline array element by element, a struct holding one field by field (each with
        // its change bit), anything else in full.
        private static void EmitWriteDelta(StringBuilder s, Type type, FieldInfo field, string baseline, string expr, Encoding encoding, int indent)
        {
            string pad = new string(' ', indent);
            LeafKind kind = Kind(field, type);
            if (kind == LeafKind.InlineArray)
            {
                InlineArrayShape(type, out int length, out Type element);
                string i = "i" + indent.ToString(CultureInfo.InvariantCulture);
                string c = "c" + indent.ToString(CultureInfo.InvariantCulture);
                s.Append(pad).Append("for (int ").Append(i).Append(" = 0; ").Append(i).Append(" < ").Append(Bound(field, expr, length)).Append("; ").Append(i).AppendLine("++)");
                s.Append(pad).AppendLine("{");
                s.Append(pad).Append("    bool ").Append(c).Append(" = ");
                // (an element the baseline did not use is always sent: the receiver's copy of it may differ from ours)
                if (Counted(field) != null)
                    s.Append(i).Append(" >= ").Append(Bound(field, baseline, length)).Append(" || ");
                EmitDiffers(s, element, baseline + "[" + i + "]", expr + "[" + i + "]");
                s.AppendLine(";");
                s.Append(pad).Append("    writer.WriteBool(").Append(c).AppendLine(");");
                s.Append(pad).Append("    if (").Append(c).AppendLine(")");
                s.Append(pad).AppendLine("    {");
                // (a counted array's elements go whole: the receiver's copy of a slot the baseline did not use may differ)
                if (Counted(field) != null)
                    EmitWriteValue(s, element, null, expr + "[" + i + "]", encoding, indent + 8);
                else
                    EmitWriteRelative(s, element, null, baseline + "[" + i + "]", expr + "[" + i + "]", encoding, indent + 8);
                s.Append(pad).AppendLine("    }");
                s.Append(pad).AppendLine("}");
                return;
            }
            if (kind == LeafKind.Struct && DeltaByParts(type))
            {
                int n = 0;
                foreach (FieldInfo inner in WireFields(type))
                {
                    string c = "c" + indent.ToString(CultureInfo.InvariantCulture) + "_" + (n++).ToString(CultureInfo.InvariantCulture);
                    s.Append(pad).Append("bool ").Append(c).Append(" = ");
                    EmitChanged(s, inner, baseline + "." + inner.Name, expr + "." + inner.Name);
                    s.AppendLine(";");
                    s.Append(pad).Append("writer.WriteBool(").Append(c).AppendLine(");");
                    s.Append(pad).Append("if (").Append(c).AppendLine(")");
                    s.Append(pad).AppendLine("{");
                    EmitWriteDelta(s, inner.FieldType, inner, baseline + "." + inner.Name, expr + "." + inner.Name, encoding.Inherit(inner), indent + 4);
                    s.Append(pad).AppendLine("}");
                }
                return;
            }
            EmitWriteRelative(s, type, field, baseline, expr, encoding, indent);
        }

        // A changed value of a delta: a quantized float or double as its change from what the receiver holds for the
        // baseline (BitWriter.WriteRelative), a struct and a plain inline array part by part, anything else whole. The
        // receiver's copy of the baseline is the baseline quantized and back, so that is what the change is taken from.
        private static void EmitWriteRelative(StringBuilder s, Type type, FieldInfo field, string baseline, string expr, Encoding encoding, int indent)
        {
            string pad = new string(' ', indent);
            LeafKind kind = Kind(field, type);
            if (kind == LeafKind.Float && encoding.Quantized(out float qMin, out float qMax, out float qStep))
            {
                int bits = Quantize.BitsForPrecision(qMin, qMax, qStep);
                string to = type == typeof(double) ? "Quantize.DoubleToBits(" : "Quantize.FloatToBits(";
                string back = type == typeof(double) ? "Quantize.BitsToDouble(" : "Quantize.BitsToFloat(";
                string range = ", " + F(qMin) + ", " + F(qMax) + ", " + bits + ")";
                s.Append(pad).Append("writer.WriteRelative(").Append(to).Append(expr).Append(range).Append(", ")
                    .Append(to).Append(back).Append(to).Append(baseline).Append(range).Append(range).Append(range).Append(", ").Append(bits).AppendLine(");");
                return;
            }
            if (kind == LeafKind.Struct && AllAssignable(Fields(type)))
            {
                foreach (FieldInfo inner in WireFields(type))
                    EmitWriteRelative(s, inner.FieldType, inner, baseline + "." + inner.Name, expr + "." + inner.Name, encoding.Inherit(inner), indent);
                return;
            }
            if (kind == LeafKind.InlineArray && Counted(field) == null)
            {
                InlineArrayShape(type, out int length, out Type element);
                string i = "i" + indent.ToString(CultureInfo.InvariantCulture);
                s.Append(pad).Append("for (int ").Append(i).Append(" = 0; ").Append(i).Append(" < ").Append(length).Append("; ").Append(i).AppendLine("++)");
                s.Append(pad).AppendLine("{");
                EmitWriteRelative(s, element, null, baseline + "[" + i + "]", expr + "[" + i + "]", encoding, indent + 4);
                s.Append(pad).AppendLine("}");
                return;
            }
            EmitWriteValue(s, type, field, expr, encoding, indent);
        }

        // The reading side of EmitWriteDelta, into a target that holds the baseline.
        private static void EmitReadDelta(StringBuilder s, Type type, FieldInfo field, string target, Encoding encoding, int indent, string local)
        {
            string pad = new string(' ', indent);
            LeafKind kind = Kind(field, type);
            if (kind == LeafKind.InlineArray)
            {
                InlineArrayShape(type, out int length, out Type element);
                string i = "i" + indent.ToString(CultureInfo.InvariantCulture);
                string c = local + "_c";
                s.Append(pad).Append("for (int ").Append(i).Append(" = 0; ").Append(i).Append(" < ").Append(Bound(field, target, length)).Append("; ").Append(i).AppendLine("++)");
                s.Append(pad).AppendLine("{");
                s.Append(pad).Append("    if (!reader.ReadBool(out bool ").Append(c).AppendLine(")) return false;");
                s.Append(pad).Append("    if (").Append(c).AppendLine(")");
                s.Append(pad).AppendLine("    {");
                if (Counted(field) != null)
                    EmitReadValue(s, element, null, target + "[" + i + "]", encoding, indent + 8, local + "_e");
                else
                    EmitReadRelative(s, element, null, target + "[" + i + "]", encoding, indent + 8, local + "_e");
                s.Append(pad).AppendLine("    }");
                s.Append(pad).AppendLine("}");
                return;
            }
            if (kind == LeafKind.Struct && DeltaByParts(type))
            {
                int n = 0;
                foreach (FieldInfo inner in WireFields(type))
                {
                    string part = local + "_" + (n++).ToString(CultureInfo.InvariantCulture);
                    s.Append(pad).Append("if (!reader.ReadBool(out bool ").Append(part).AppendLine("c)) return false;");
                    s.Append(pad).Append("if (").Append(part).AppendLine("c)");
                    s.Append(pad).AppendLine("{");
                    EmitReadDelta(s, inner.FieldType, inner, target + "." + inner.Name, encoding.Inherit(inner), indent + 4, part);
                    s.Append(pad).AppendLine("}");
                }
                return;
            }
            EmitReadRelative(s, type, field, target, encoding, indent, local);
        }

        // The reading side of EmitWriteRelative, into a target that holds the baseline.
        private static void EmitReadRelative(StringBuilder s, Type type, FieldInfo field, string target, Encoding encoding, int indent, string local)
        {
            string pad = new string(' ', indent);
            LeafKind kind = Kind(field, type);
            if (kind == LeafKind.Float && encoding.Quantized(out float qMin, out float qMax, out float qStep))
            {
                int bits = Quantize.BitsForPrecision(qMin, qMax, qStep);
                string to = type == typeof(double) ? "Quantize.DoubleToBits(" : "Quantize.FloatToBits(";
                string back = type == typeof(double) ? "Quantize.BitsToDouble(" : "Quantize.BitsToFloat(";
                string range = ", " + F(qMin) + ", " + F(qMax) + ", " + bits + ")";
                s.Append(pad).Append("if (!reader.ReadRelative(").Append(to).Append(target).Append(range).Append(", ").Append(bits).Append(", out uint ").Append(local)
                    .Append(")) return false; ").Append(target).Append(" = ").Append(back).Append(local).Append(range).AppendLine(";");
                return;
            }
            if (kind == LeafKind.Struct && AllAssignable(Fields(type)))
            {
                int n = 0;
                foreach (FieldInfo inner in WireFields(type))
                    EmitReadRelative(s, inner.FieldType, inner, target + "." + inner.Name, encoding.Inherit(inner), indent, local + "_" + (n++).ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (kind == LeafKind.InlineArray && Counted(field) == null)
            {
                InlineArrayShape(type, out int length, out Type element);
                string i = "i" + indent.ToString(CultureInfo.InvariantCulture);
                s.Append(pad).Append("for (int ").Append(i).Append(" = 0; ").Append(i).Append(" < ").Append(length).Append("; ").Append(i).AppendLine("++)");
                s.Append(pad).AppendLine("{");
                EmitReadRelative(s, element, null, target + "[" + i + "]", encoding, indent + 4, local + "_e");
                s.Append(pad).AppendLine("}");
                return;
            }
            EmitReadValue(s, type, field, target, encoding, indent, local);
        }

        // A struct whose delta goes field by field: its fields can be assigned one by one and one of them, at any depth,
        // is an inline array.
        private static bool DeltaByParts(Type type)
        {
            List<FieldInfo> fields = WireFields(type);
            if (fields.Count == 0 || !AllAssignable(Fields(type)))
                return false;
            foreach (FieldInfo inner in fields)
            {
                LeafKind kind = Kind(inner, inner.FieldType);
                if (kind == LeafKind.InlineArray || kind == LeafKind.Struct && DeltaByParts(inner.FieldType))
                    return true;
            }
            return false;
        }

        // ---- reading -------------------------------------------------------------------------------

        // Reads every field of a struct into `target` (a variable or field path). Structs whose
        // fields are all assignable are filled in place; others are built through a constructor
        // whose parameters mirror the fields.
        private static void EmitReadStruct(StringBuilder s, Type type, string target, Encoding encoding, int indent, bool initialize)
        {
            string pad = new string(' ', indent);
            List<FieldInfo> fields = Fields(type);
            List<FieldInfo> wire = WireFields(type);
            if (initialize)
                s.Append(pad).Append(target).AppendLine(" = default;");
            if (AllAssignable(fields))
            {
                for (int i = 0; i < wire.Count; i++)
                    EmitReadField(s, wire[i], target + "." + wire[i].Name, encoding.Inherit(wire[i]), indent, Local(target) + "_" + i);
                return;
            }
            ConstructorInfo constructor = MatchingConstructor(type, fields);
            if (constructor == null)
                throw new InvalidOperationException(type.FullName + " has read-only fields and no constructor taking them in order; make the fields assignable or add such a constructor");
            var names = new string[fields.Count];
            for (int i = 0; i < fields.Count; i++)
            {
                if (Counted(fields[i]) != null)
                    throw new InvalidOperationException(type.FullName + "." + fields[i].Name + ": a counted array needs assignable fields");
                names[i] = Local(target) + "_" + i;
                s.Append(pad).Append(CSharpName(fields[i].FieldType)).Append(' ').Append(names[i]).AppendLine(" = default;");
            }
            // (read in the order sent; a skipped field is left at its default)
            foreach (FieldInfo field in wire)
            {
                string name = names[fields.IndexOf(field)];
                EmitReadField(s, field, name, encoding.Inherit(field), indent, name + "_");
            }
            s.Append(pad).Append(target).Append(" = new ").Append(CSharpName(type)).Append('(').Append(string.Join(", ", names)).AppendLine(");");
        }

        private static void EmitReadField(StringBuilder s, FieldInfo field, string target, Encoding encoding, int indent, string local)
            => EmitReadValue(s, field.FieldType, field, target, encoding, indent, local);

        // `field` is null for an inline array's element.
        private static void EmitReadValue(StringBuilder s, Type type, FieldInfo field, string target, Encoding encoding, int indent, string local)
        {
            string pad = new string(' ', indent);
            switch (Kind(field, type))
            {
                case LeafKind.Bool:
                    s.Append(pad).Append("if (!reader.ReadBool(out bool ").Append(local).Append(")) return false; ").Append(target).Append(" = ").Append(local).AppendLine(";");
                    return;
                case LeafKind.Integer:
                    EmitReadInteger(s, type, target, encoding, pad, local);
                    return;
                case LeafKind.Float:
                    if (encoding.Quantized(out float qMin, out float qMax, out float qStep))
                    {
                        int bits = Quantize.BitsForPrecision(qMin, qMax, qStep);
                        s.Append(pad).Append("if (!reader.ReadBits(").Append(bits).Append(", out uint ").Append(local).Append(")) return false; ").Append(target)
                            .Append(" = Quantize.").Append(type == typeof(double) ? "BitsToDouble(" : "BitsToFloat(").Append(local).Append(", ").Append(F(qMin)).Append(", ").Append(F(qMax)).Append(", ").Append(bits).AppendLine(");");
                    }
                    else if (type == typeof(float))
                        s.Append(pad).Append("if (!reader.ReadInt32(out int ").Append(local).Append(")) return false; ").Append(target).Append(" = BitConverter.Int32BitsToSingle(").Append(local).AppendLine(");");
                    else if (_tickSeconds > 0)
                        s.Append(pad).Append("if (!reader.ReadTickTime(").Append(D(_tickSeconds)).Append(", out double ").Append(local).Append(")) return false; ").Append(target).Append(" = ").Append(local).AppendLine(";");
                    else
                        s.Append(pad).Append("if (!reader.ReadInt64(out long ").Append(local).Append(")) return false; ").Append(target).Append(" = BitConverter.Int64BitsToDouble(").Append(local).AppendLine(");");
                    return;
                case LeafKind.Fix64:
                    if (encoding.HasQuantize)
                    {
                        FixedRange(encoding, out long minRaw, out _, out int fraction, out int bits);
                        s.Append(pad).Append("if (!reader.ReadBits(").Append(bits).Append(", out uint ").Append(local).Append(")) return false; ").Append(target)
                            .Append(" = Quantize.BitsToFixed(").Append(local).Append(", global::CodexNetworking.FixedPoint.Fix64.FromRaw(").Append(minRaw).Append("L), ").Append(fraction).AppendLine(");");
                    }
                    else
                        s.Append(pad).Append("if (!reader.ReadInt64(out long ").Append(local).Append(")) return false; ").Append(target).Append(" = global::CodexNetworking.FixedPoint.Fix64.FromRaw(").Append(local).AppendLine(");");
                    return;
                case LeafKind.Entity:
                    s.Append(pad).Append("if (!EntitySerialization.ReadEntity(ref reader, entities, out global::CodexECS.Entity ").Append(local).Append(")) return false; ").Append(target).Append(" = ").Append(local).AppendLine(";");
                    return;
                case LeafKind.Struct:
                    EmitReadStruct(s, type, target, encoding, indent, false);
                    return;
                case LeafKind.InlineArray:
                {
                    InlineArrayShape(type, out int length, out Type element);
                    string i = "i" + indent.ToString(CultureInfo.InvariantCulture);
                    s.Append(pad).Append("for (int ").Append(i).Append(" = 0; ").Append(i).Append(" < ").Append(Bound(field, target, length)).Append("; ").Append(i).AppendLine("++)");
                    s.Append(pad).AppendLine("{");
                    EmitReadValue(s, element, null, target + "[" + i + "]", encoding, indent + 4, local + "_e");
                    s.Append(pad).AppendLine("}");
                    return;
                }
                default:
                    s.Append(pad).Append("{ ").Append(CSharpName(type)).Append(" raw = default; if (!reader.ReadBytes(MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref raw, 1)))) return false; ").Append(target).AppendLine(" = raw; }");
                    return;
            }
        }

        private static void EmitReadInteger(StringBuilder s, Type type, string target, Encoding encoding, string pad, string local)
        {
            Type underlying = type.IsEnum ? Enum.GetUnderlyingType(type) : type;
            bool signed = underlying == typeof(sbyte) || underlying == typeof(short) || underlying == typeof(int) || underlying == typeof(long);
            int natural = NaturalBits(underlying);
            string cast = "(" + CSharpName(type) + ")";
            if (encoding.HasRange)
            {
                s.Append(pad).Append("if (!reader.ReadRange(").Append(encoding.RangeMin).Append(", ").Append(encoding.RangeMax).Append(", out int ").Append(local).Append(")) return false; ")
                    .Append(target).Append(" = ").Append(cast).Append(local).AppendLine(";");
                return;
            }
            int bits = encoding.Bits > 0 ? Math.Min(encoding.Bits, natural) : natural;
            if (_varInts && encoding.Bits == 0 && natural >= 16 && natural <= 32)
            {
                s.Append(pad).Append("if (!reader.ReadVar(").Append(natural).Append(", out uint ").Append(local).Append(")) return false; ").Append(target).Append(" = ").Append(cast)
                    .Append(signed ? "BitReader.UnZigZag(" + local + ")" : local).AppendLine(";");
                return;
            }
            if (bits > 32)
                s.Append(pad).Append("if (!reader.ReadUInt64(out ulong ").Append(local).Append(")) return false; ").Append(target).Append(" = ").Append(cast).Append(local).AppendLine(";");
            else if (signed)
                s.Append(pad).Append("if (!reader.ReadSignedBits(").Append(bits).Append(", out int ").Append(local).Append(")) return false; ").Append(target).Append(" = ").Append(cast).Append(local).AppendLine(";");
            else
                s.Append(pad).Append("if (!reader.ReadBits(").Append(bits).Append(", out uint ").Append(local).Append(")) return false; ").Append(target).Append(" = ").Append(cast).Append(local).AppendLine(";");
        }

        // ---- change detection ----------------------------------------------------------------------

        // A field's change bit in a delta: it differs, or it is a counted array that uses more elements than the baseline
        // did (those go whatever the baseline's unused slots hold, so the array goes even when its bytes are the same).
        private static void EmitChanged(StringBuilder s, FieldInfo field, string baseline, string value)
        {
            if (Counted(field) != null)
            {
                InlineArrayShape(field.FieldType, out int length, out _);
                s.Append(Bound(field, value, length)).Append(" > ").Append(Bound(field, baseline, length)).Append(" || ");
            }
            EmitDiffers(s, field.FieldType, baseline, value);
        }

        private static void EmitDiffers(StringBuilder s, Type type, string a, string b)
        {
            switch (Kind(null, type))
            {
                case LeafKind.Bool:
                case LeafKind.Integer:
                    s.Append(a).Append(" != ").Append(b);
                    return;
                case LeafKind.Float:
                    if (type == typeof(float))
                        s.Append("BitConverter.SingleToInt32Bits(").Append(a).Append(") != BitConverter.SingleToInt32Bits(").Append(b).Append(')');
                    else
                        s.Append("BitConverter.DoubleToInt64Bits(").Append(a).Append(") != BitConverter.DoubleToInt64Bits(").Append(b).Append(')');
                    return;
                case LeafKind.Fix64:
                    s.Append(a).Append(".Raw != ").Append(b).Append(".Raw");
                    return;
                case LeafKind.Entity:
                    s.Append(a).Append(".Val != ").Append(b).Append(".Val");
                    return;
                case LeafKind.Struct:
                    List<FieldInfo> fields = WireFields(type);
                    if (fields.Count == 0)
                    {
                        s.Append("false");
                        return;
                    }
                    s.Append('(');
                    for (int i = 0; i < fields.Count; i++)
                    {
                        if (i > 0)
                            s.Append(" || ");
                        EmitDiffers(s, fields[i].FieldType, a + "." + fields[i].Name, b + "." + fields[i].Name);
                    }
                    s.Append(')');
                    return;
                default: // raw bytes and inline arrays
                    s.Append("!RawEquals(").Append(a).Append(", ").Append(b).Append(')');
                    return;
            }
        }

        // ---- classification ------------------------------------------------------------------------

        private enum LeafKind
        {
            Bool,
            Integer,
            Float,
            Fix64,
            Entity,
            Struct,
            InlineArray,
            Raw,
        }

        private const string InlineArrayAttributeName = "System.Runtime.CompilerServices.InlineArrayAttribute";

        /// <summary>Length and element type of an <c>[InlineArray]</c> struct.</summary>
        private static void InlineArrayShape(Type type, out int length, out Type element)
        {
            length = 0;
            foreach (CustomAttributeData attribute in type.CustomAttributes)
            {
                if (attribute.AttributeType.FullName == InlineArrayAttributeName)
                    length = Convert.ToInt32(attribute.ConstructorArguments[0].Value, CultureInfo.InvariantCulture);
            }
            FieldInfo[] fields = type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (length <= 0 || fields.Length != 1)
                throw new InvalidOperationException(type.FullName + " is not an inline array of one element field");
            element = fields[0].FieldType;
        }

        private static bool AllFieldsPublic(Type type)
        {
            foreach (FieldInfo field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                if (!field.IsPublic)
                    return false;
            }
            return true;
        }

        private static LeafKind Kind(FieldInfo field, Type type)
        {
            if (type == typeof(bool))
                return LeafKind.Bool;
            if (type.IsEnum || type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort) ||
                type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong))
                return LeafKind.Integer;
            if (type == typeof(float) || type == typeof(double))
                return LeafKind.Float;
            if (type.FullName == Fix64Name)
                return LeafKind.Fix64;
            if (type.FullName == EntityName)
                return LeafKind.Entity;
            if (type.IsPointer || type.IsPrimitive || !type.IsValueType)
                return LeafKind.Raw;
            if (field != null && HasAttribute(field, "System.Runtime.CompilerServices.FixedBufferAttribute"))
                return LeafKind.Raw;
            if (type.IsNestedPrivate || type.IsNestedAssembly || type.IsNotPublic)
                return LeafKind.Raw;
            if (HasAttribute(type, InlineArrayAttributeName))
                return LeafKind.InlineArray;
            if (!AllFieldsPublic(type))
                return LeafKind.Raw;
            return LeafKind.Struct;
        }

        private static List<FieldInfo> Fields(Type type)
        {
            FieldInfo[] all = type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            var result = new List<FieldInfo>(all.Length);
            foreach (FieldInfo field in all)
            {
                if (!field.IsPublic)
                    throw new InvalidOperationException(type.FullName + "." + field.Name + " is not public; generated serializers read and write public fields only");
                result.Add(field);
            }
            result.Sort((a, b) => a.MetadataToken.CompareTo(b.MetadataToken));
            return result;
        }

        /// <summary>The fields that are sent, in the order sent: declaration order without the skipped ones
        /// (<c>[NetSkip]</c>, <c>Pad</c> and <c>Pad</c> with digits), a counted array's count moved just before it.</summary>
        private static List<FieldInfo> WireFields(Type type)
        {
            List<FieldInfo> all = Fields(type);
            var result = new List<FieldInfo>(all.Count);
            foreach (FieldInfo field in all)
            {
                if (!Skipped(field))
                    result.Add(field);
            }
            foreach (FieldInfo field in all)
            {
                string countName = Counted(field);
                if (countName == null)
                    continue;
                FieldInfo count = result.Find(f => f.Name == countName);
                if (count == null || Kind(count, count.FieldType) != LeafKind.Integer || Kind(field, field.FieldType) != LeafKind.InlineArray || !result.Contains(field))
                    throw new InvalidOperationException(type.FullName + "." + field.Name + ": [NetCount] is not on a sent inline array, or names no sent integer field of its struct");
                result.Remove(count);
                result.Insert(result.IndexOf(field), count);
            }
            return result;
        }

        private static bool Skipped(FieldInfo field)
        {
            if (HasAttribute(field, NetSkipAttributeName) || _others && HasAttribute(field, NetOwnerAttributeName))
                return true;
            string name = field.Name;
            if (!name.StartsWith("Pad", StringComparison.Ordinal))
                return false;
            for (int i = 3; i < name.Length; i++)
            {
                if (name[i] < '0' || name[i] > '9')
                    return false;
            }
            return true;
        }

        /// <summary>The count field a counted inline array names, or null.</summary>
        private static string Counted(FieldInfo field)
        {
            if (field == null)
                return null;
            foreach (CustomAttributeData attribute in field.CustomAttributes)
            {
                if (attribute.AttributeType.FullName == NetCountAttributeName)
                    return (string)attribute.ConstructorArguments[0].Value;
            }
            return null;
        }

        /// <summary>How many elements of the array at <paramref name="expr"/> go: its length, or for a counted one its
        /// struct's count (the expression's parent) clamped to the length.</summary>
        private static string Bound(FieldInfo field, string expr, int length)
        {
            string countName = Counted(field);
            if (countName == null)
                return length.ToString(CultureInfo.InvariantCulture);
            string suffix = "." + field.Name;
            if (!expr.EndsWith(suffix, StringComparison.Ordinal))
                throw new InvalidOperationException(field.DeclaringType.FullName + "." + field.Name + ": a counted array must be a field of an assignable struct");
            string parent = expr.Substring(0, expr.Length - suffix.Length);
            return "Math.Min(Math.Max((int)" + parent + "." + countName + ", 0), " + length.ToString(CultureInfo.InvariantCulture) + ")";
        }

        private static bool AllAssignable(List<FieldInfo> fields)
        {
            foreach (FieldInfo field in fields)
            {
                if (field.IsInitOnly)
                    return false;
            }
            return true;
        }

        private static ConstructorInfo MatchingConstructor(Type type, List<FieldInfo> fields)
        {
            foreach (ConstructorInfo constructor in type.GetConstructors(BindingFlags.Public | BindingFlags.Instance))
            {
                ParameterInfo[] parameters = constructor.GetParameters();
                if (parameters.Length != fields.Count)
                    continue;
                bool match = true;
                for (int i = 0; i < parameters.Length && match; i++)
                    match = parameters[i].ParameterType == fields[i].FieldType;
                if (match)
                    return constructor;
            }
            return null;
        }

        private static bool HasAttribute(MemberInfo member, string fullName)
        {
            foreach (CustomAttributeData attribute in member.CustomAttributes)
            {
                if (attribute.AttributeType.FullName == fullName)
                    return true;
            }
            return false;
        }

        private static int NaturalBits(Type type)
        {
            if (type == typeof(byte) || type == typeof(sbyte))
                return 8;
            if (type == typeof(short) || type == typeof(ushort))
                return 16;
            if (type == typeof(long) || type == typeof(ulong))
                return 64;
            return 32;
        }

        private static void FixedRange(Encoding encoding, out long minRaw, out long maxRaw, out int fraction, out int bits)
        {
            minRaw = (long)Math.Round(encoding.Min * (1 << Fix64FractionBits));
            maxRaw = (long)Math.Round(encoding.Max * (1 << Fix64FractionBits));
            if (maxRaw <= minRaw)
                throw new InvalidOperationException("[Quantize] max must exceed min");
            // Fraction bits kept: enough that the step is at most the requested precision.
            fraction = 0;
            while (fraction < Fix64FractionBits && 1.0 / (1 << fraction) > encoding.Precision)
                fraction++;
            long span = (maxRaw - minRaw) >> (Fix64FractionBits - fraction);
            if (span > uint.MaxValue)
                throw new InvalidOperationException("[Quantize] range too wide for 32 bits at this precision");
            bits = Math.Max(1, BitWriter.BitsRequired((uint)span));
        }

        // ---- naming ----------------------------------------------------------------------------------

        private static string ClassName(Type type, GeneratorOptions options)
        {
            string name = type.FullName ?? type.Name;
            if (type.Namespace != null)
                name = name.Substring(type.Namespace.Length + 1);
            return name.Replace('+', '_').Replace('.', '_') + options.ClassSuffix;
        }

        /// <summary>Fully qualified, global::-rooted C# name of a non-generic type.</summary>
        public static string CSharpName(Type type)
        {
            if (type == typeof(bool)) return "bool";
            if (type == typeof(byte)) return "byte";
            if (type == typeof(sbyte)) return "sbyte";
            if (type == typeof(short)) return "short";
            if (type == typeof(ushort)) return "ushort";
            if (type == typeof(int)) return "int";
            if (type == typeof(uint)) return "uint";
            if (type == typeof(long)) return "long";
            if (type == typeof(ulong)) return "ulong";
            if (type == typeof(float)) return "float";
            if (type == typeof(double)) return "double";
            if (type.IsPointer)
                return CSharpName(type.GetElementType()) + "*";
            if (type.IsGenericType)
            {
                Type definition = type.GetGenericTypeDefinition();
                string name = definition.FullName ?? definition.Name;
                int tick = name.IndexOf('`');
                if (tick >= 0)
                    name = name.Substring(0, tick);
                var arguments = new StringBuilder();
                foreach (Type argument in type.GetGenericArguments())
                {
                    if (arguments.Length > 0)
                        arguments.Append(", ");
                    arguments.Append(CSharpName(argument));
                }
                return "global::" + name.Replace('+', '.') + "<" + arguments + ">";
            }
            return "global::" + (type.FullName ?? type.Name).Replace('+', '.');
        }

        // A path as an identifier of its own: `A_B` and `A.B` differ, and a field's number is set off by an underscore
        // (field 11 of `A` is not field 1 of `A1`).
        private static string Local(string target)
        {
            var name = new StringBuilder("v");
            foreach (char c in target)
            {
                if (char.IsLetterOrDigit(c))
                    name.Append(c);
                else
                    name.Append(c == '_' ? "_u" : "_d");
            }
            return name.ToString();
        }

        private static string F(float value) => value.ToString("R", CultureInfo.InvariantCulture) + "f";

        private static string D(double value) => value.ToString("R", CultureInfo.InvariantCulture) + "d";
    }
}
