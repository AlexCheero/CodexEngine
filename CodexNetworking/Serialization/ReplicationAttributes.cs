using System;

namespace CodexNetworking.Serialization
{
    [Flags]
    public enum ReplicationFlags
    {
        None = 0,
        /// <summary>The owning client simulates this component ahead of the server and reconciles it.</summary>
        Predicted = 1 << 0,
        /// <summary>Clients interpolate this component between snapshots instead of simulating it.</summary>
        Interpolated = 1 << 1,
        /// <summary>Sent only to the owning client.</summary>
        OwnerOnly = 1 << 2,
        /// <summary>Never sent; exists on the server only (still simulation state).</summary>
        ServerOnly = 1 << 3,
        /// <summary>Lives one tick and is delivered reliably: a one-shot event rather than state.</summary>
        Event = 1 << 4,
    }

    /// <summary>
    /// Marks a simulation component for network replication. Replicated components are a subset of
    /// simulation state. Flags describe who receives it and how clients treat it.
    /// </summary>
    [AttributeUsage(AttributeTargets.Struct, Inherited = false, AllowMultiple = false)]
    public sealed class ReplicatedAttribute : Attribute
    {
        public ReplicationFlags Flags { get; }

        public ReplicatedAttribute(ReplicationFlags flags = ReplicationFlags.None) => Flags = flags;
    }

    /// <summary>A float or fixed-point field sent as a bounded integer at the given step.</summary>
    [AttributeUsage(AttributeTargets.Field, Inherited = false, AllowMultiple = false)]
    public sealed class QuantizeAttribute : Attribute
    {
        public float Min { get; }
        public float Max { get; }
        public float Precision { get; }

        public QuantizeAttribute(float min, float max, float precision)
        {
            Min = min;
            Max = max;
            Precision = precision;
        }
    }

    /// <summary>An integer field sent with exactly this many bits (at least 2 for a signed one).</summary>
    [AttributeUsage(AttributeTargets.Field, Inherited = false, AllowMultiple = false)]
    public sealed class NetBitsAttribute : Attribute
    {
        public int Bits { get; }

        public NetBitsAttribute(int bits) => Bits = bits;
    }

    /// <summary>An integer field known to lie in [Min, Max].</summary>
    [AttributeUsage(AttributeTargets.Field, Inherited = false, AllowMultiple = false)]
    public sealed class NetRangeAttribute : Attribute
    {
        public int Min { get; }
        public int Max { get; }

        public NetRangeAttribute(int min, int max)
        {
            Min = min;
            Max = max;
        }
    }

    /// <summary>An <see cref="CodexECS.Entity"/> field translated through the entity map.</summary>
    [AttributeUsage(AttributeTargets.Field, Inherited = false, AllowMultiple = false)]
    public sealed class NetEntityAttribute : Attribute
    {
    }

    /// <summary>
    /// A field never sent: a receiver derives it or does not need it (telemetry, a physics output its view works out
    /// again). It arrives as zero in a full value and keeps the baseline's in a delta. A field named <c>Pad</c> or
    /// <c>Pad</c> and digits (layout filler) is skipped the same way without the attribute.
    /// </summary>
    [AttributeUsage(AttributeTargets.Field, Inherited = false, AllowMultiple = false)]
    public sealed class NetSkipAttribute : Attribute
    {
    }

    /// <summary>
    /// A field sent only to the client that owns or controls the ghost (<see cref="Sync.StateSync.NetworkOwner"/>,
    /// <see cref="Sync.StateSync.NetworkController"/>): state only a predictor reads (a command's history, a drivetrain's
    /// internals). Every other client is sent the component without it (the serializer's others form,
    /// <see cref="INetSerializerForms{T}"/>): it arrives as zero, or keeps the baseline's in a delta.
    /// </summary>
    [AttributeUsage(AttributeTargets.Field, Inherited = false, AllowMultiple = false)]
    public sealed class NetOwnerAttribute : Attribute
    {
    }

    /// <summary>
    /// A float or double sent exact to the ghost's owner or controller (it predicts with it) and quantized like
    /// <see cref="QuantizeAttribute"/> to every other client (they only draw it). A <see cref="QuantizeAttribute"/> on the
    /// same field still applies to the owner.
    /// </summary>
    [AttributeUsage(AttributeTargets.Field, Inherited = false, AllowMultiple = false)]
    public sealed class QuantizeForOthersAttribute : Attribute
    {
        public float Min { get; }
        public float Max { get; }
        public float Precision { get; }

        public QuantizeForOthersAttribute(float min, float max, float precision)
        {
            Min = min;
            Max = max;
            Precision = precision;
        }
    }

    /// <summary>
    /// An inline array of which only the first <c>Count</c> elements are used, <c>Count</c> being the integer field of the
    /// same struct named here (give it a <see cref="NetRangeAttribute"/> of 0..length). The count is sent before the array
    /// and only that many elements after it; the rest arrive as they were (zero in a full value). In a delta an element
    /// the baseline did not use is always sent.
    /// </summary>
    [AttributeUsage(AttributeTargets.Field, Inherited = false, AllowMultiple = false)]
    public sealed class NetCountAttribute : Attribute
    {
        public string CountField { get; }

        public NetCountAttribute(string countField) => CountField = countField;
    }
}
