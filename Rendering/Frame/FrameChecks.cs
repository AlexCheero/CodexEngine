using System.Diagnostics;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering.Frame;

/// <summary>
/// Which of its steps a rendering part has taken, so that one called out of turn throws and names both calls. Built only
/// under CODEX_FRAME_CHECKS, which the Debug configuration defines: elsewhere it holds nothing and its calls are left out.
/// </summary>
internal struct CallOrder
{
#if CODEX_FRAME_CHECKS
    uint taken;
#endif

    /// <summary>Takes a step, after which those of <paramref name="forgets"/> must be taken again.</summary>
    [Conditional("CODEX_FRAME_CHECKS")]
    public void Took(uint step, uint forgets = 0)
    {
#if CODEX_FRAME_CHECKS
        taken = taken & ~forgets | step;
#endif
    }

    /// <summary>Throws when a step this call comes after was not taken.</summary>
    [Conditional("CODEX_FRAME_CHECKS")]
    public readonly void After(uint step, string call, string needed)
    {
#if CODEX_FRAME_CHECKS
        if ((taken & step) == 0) throw new InvalidOperationException($"{call} was called with no {needed} before it.");
#endif
    }

    /// <summary>Throws when something begun is not finished.</summary>
    [Conditional("CODEX_FRAME_CHECKS")]
    public readonly void Outside(uint begun, string call, string unfinished)
    {
#if CODEX_FRAME_CHECKS
        if ((taken & begun) != 0) throw new InvalidOperationException($"{call} was called before {unfinished}.");
#endif
    }
}

internal static class SamplerSlots
{
    /// <summary>
    /// Throws when an effect has a part's texture on another slot than the part reserves, or on one that another of the
    /// effect's textures has too. <paramref name="slot"/> -1: the effect chooses it.
    /// </summary>
    [Conditional("CODEX_FRAME_CHECKS")]
    public static void Check(Effect effect, string texture, int slot, string call)
    {
#if CODEX_FRAME_CHECKS
        var all = effect.Parameters;
        // (-1: the techniques that sample it were not compiled in)
        if (all[texture] is not { TextureSlot: >= 0 } mine) return;
        if (slot >= 0 && mine.TextureSlot != slot)
            throw new InvalidOperationException($"{call}: the effect has {texture} on sampler {mine.TextureSlot}, which must be {slot}.");
        for (int i = 0; i < all.Count; i++)
            if (all[i] != mine && all[i].TextureSlot == mine.TextureSlot)
                throw new InvalidOperationException($"{call}: the effect has both {texture} and {all[i].Name} on sampler {mine.TextureSlot}.");
#endif
    }
}
