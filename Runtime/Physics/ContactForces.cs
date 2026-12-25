using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Brutal.JoltApi;
using N = System.Numerics;

namespace CodexEngine.Runtime;

/// <summary>
/// Two bodies that touched during the last solver step, and what the solver pushed them apart and held them with. The normal goes from
/// the first toward the second; <see cref="Push"/> and <see cref="Drag"/> are impulses (N·s) on the second body, the first got the
/// opposite. Divided by the step's seconds they are forces.
/// </summary>
public readonly record struct ContactForce(Collider First, Collider Second, N.Vector3 Normal, N.Vector3 Point, float Push, N.Vector3 Drag, float Depth, int Points)
{
    /// <summary>All of it on the second body: along the normal and across it.</summary>
    public N.Vector3 Impulse => Normal * Push + Drag;
}

public partial class CollisionWorld
{
    private StateRecorderImpl contactState;
    private byte[] contactBytes = [];

    /// <summary>
    /// Every contact of the last solver step (of the last subdivision, if the step had several) with the impulses the solver gave it, into
    /// <paramref name="into"/>, which is emptied first. Contacts that last are there too, unlike with <see cref="ListenForContacts"/>. A contact
    /// in which nothing was pushed (bodies near each other, not yet touching) has a <see cref="ContactForce.Push"/> of 0. The point is the
    /// middle of the contact's points, weighed by their impulses; the depth is that of the deepest one after the step, below 0 for a gap.
    /// Bodies asleep are not solved and tell nothing (<see cref="SolverTuning.Sleep"/>).
    /// The solver does not hand its impulses out; they are read from the record it can write of its state, so this costs a copy of all contacts:
    /// for measuring, tools and tests, not for thousands of bodies every tick. Contacts of swept bodies (SetContinuous) that were met in flight are not in it.
    /// </summary>
    public void ReadContactForces(List<ContactForce> into)
    {
        into.Clear();
        if (Steps == 0) return;
        if (contactState.IsNull()) contactState = StateRecorderImpl.Create();
        contactState.Clear();
        system.SaveState((StateRecorder)contactState, StateRecorderState.Contacts, default);
        int size = (int)contactState.GetDataSize();
        if (contactBytes.Length < size) contactBytes = new byte[Math.Max(size, 2 * contactBytes.Length)];
        contactState.GetData(contactBytes.AsSpan(0, size));
        var data = new ContactRecord(contactBytes.AsSpan(0, size));
        data.Take<byte>();
        uint pairsLeft = data.Take<uint>();
        while (pairsLeft-- > 0)
        {
            data.Take<uint>(); data.Take<uint>();                   // the pair
            data.Take<N.Vector3>(); data.Take<N.Vector3>();         // how the bodies stood to each other
            uint manifolds = data.Take<uint>();
            while (manifolds-- > 0)
            {
                uint a = data.Take<uint>(); data.Take<uint>();
                uint b = data.Take<uint>(); data.Take<uint>();
                int points = data.Take<ushort>();
                var normal = data.Take<N.Vector3>();                // in the second body's space
                var (drag1, drag2, _) = (data.Take<float>(), data.Take<float>(), data.Take<float>());
                bool known = nodes.TryGetValue(a, out var first) & nodes.TryGetValue(b, out var second);
                N.Matrix4x4 placeA = default, placeB = default;
                if (known)
                {
                    placeA = CentreOf(a); placeB = CentreOf(b);
                    normal = N.Vector3.TransformNormal(normal, placeB);
                }
                float push = 0, depth = float.NegativeInfinity;
                N.Vector3 weighed = default, middle = default;
                for (int i = 0; i < points; i++)
                {
                    var onA = N.Vector3.Transform(data.Take<N.Vector3>(), placeA);
                    var onB = N.Vector3.Transform(data.Take<N.Vector3>(), placeB);
                    float share = data.Take<float>();
                    var between = (onA + onB) * .5f;
                    push += share; weighed += between * share; middle += between;
                    depth = MathF.Max(depth, N.Vector3.Dot(onA - onB, normal));
                }
                if (!known || points == 0) continue;
                // (the two ways across the normal in which the solver holds a contact)
                var across = MathF.Abs(normal.X) > MathF.Abs(normal.Y) ? N.Vector3.Normalize(new(normal.Z, 0, -normal.X)) : N.Vector3.Normalize(new(0, normal.Z, -normal.Y));
                into.Add(new(first, second, normal, push > 0 ? weighed / push : middle / points, push,
                    across * drag1 + N.Vector3.Cross(normal, across) * drag2, depth, points));
            }
        }
    }

    /// <summary>A body's turn and its centre of mass, where the solver measures from.</summary>
    private N.Matrix4x4 CentreOf(uint id)
    {
        var turn = Bodies.GetRotation(id);
        var at = Bodies.GetCenterOfMassPosition(id);
        return N.Matrix4x4.CreateFromQuaternion(new(turn.X, turn.Y, turn.Z, turn.W)) * N.Matrix4x4.CreateTranslation(at.X, at.Y, at.Z);
    }

    private void ReleaseContactState()
    {
        if (!contactState.IsNull()) contactState.Dispose();
        contactState = default;
    }

    /// <summary>Reads the solver's record of its contacts. A record of another shape (a later Jolt) is an error, not wrong numbers.</summary>
    private ref struct ContactRecord(ReadOnlySpan<byte> data)
    {
        private ReadOnlySpan<byte> left = data;
        public T Take<T>() where T : unmanaged
        {
            int size = Marshal.SizeOf<T>();
            if (left.Length < size) throw new InvalidOperationException("The solver's record of its contacts is not laid out as this engine expects.");
            var value = MemoryMarshal.Read<T>(left);
            left = left[size..];
            return value;
        }
    }
}
