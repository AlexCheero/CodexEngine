using CodexEngine.Runtime.Content;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CodexEngine.Rendering;

/// <summary>A value an effect of a material's own takes (<see cref="MaterialFile.Parameters"/>): its name, how many numbers it is (0: a texture) and what it is when a material leaves it out.</summary>
public readonly record struct MaterialParameter(string Name, int Numbers, Vector4 Default);

/// <summary>One of those values, found and ready to be set.</summary>
internal struct MaterialOwnValue
{
    public EffectParameter Parameter;
    public int Numbers;
    public Vector4 Value;
    public MaterialLibrary.Map Map;
}

/// <summary>An effect with the techniques of MaterialPasses.inc.slang, and what the engine sets on it.</summary>
internal sealed class MaterialEffect
{
    static int made;
    public readonly Effect Effect;
    /// <summary>A small number of its own, to sort by; 0 for a stock one.</summary>
    public readonly int Number;
    public readonly EffectTechnique Opaque, Moving, Glass, Shadow;
    public readonly EffectParameter ViewProjection, Eye, Seconds, DitherShift, InstanceBase, SkinTint, SkinGlow, SkinCustom, SkinMaterial, World, Palette, BoneNumbers, Tint;
    /// <summary>The solid surfaces' depth, for an effect that fades out before them (MaterialGraph.inc.slang); null: it does not ask.</summary>
    readonly EffectParameter sceneDepth, sceneDepthShare;
    /// <summary>The parameters that are neither the stock effect's nor of a kind a material cannot give.</summary>
    public readonly MaterialParameter[] Own = [];
    readonly EffectParameter[] own = [];
    /// <summary>The values of the materials drawn with it, for an effect for meshes with bones.</summary>
    public readonly Dictionary<Material, MaterialOwnValue[]> Held = new();
    /// <summary>The pass it was last given the light for.</summary>
    public int Turn = -1;

    /// <param name="stock">The engine's, whose parameters are not the material's to set; null for that one itself.</param>
    public MaterialEffect(Effect effect, MaterialEffect stock)
    {
        Effect = effect;
        Opaque = effect.Techniques["Material"]; Moving = effect.Techniques["MaterialMoving"];
        Glass = effect.Techniques["MaterialGlass"]; Shadow = effect.Techniques["MaterialShadow"];
        var p = effect.Parameters;
        ViewProjection = p["ViewProjection"]; Eye = p["EyePosition"]; Seconds = p["Seconds"]; DitherShift = p["DitherShift"]; InstanceBase = p["InstanceBase"];
        SkinTint = p["SkinTint"]; SkinGlow = p["SkinGlow"]; SkinCustom = p["SkinCustom"]; SkinMaterial = p["SkinMaterial"];
        World = p["World"]; Palette = p["Palette"]; BoneNumbers = p["BoneNumbers"]; Tint = p["Tint"];
        sceneDepth = p["MaterialSceneDepth"]; sceneDepthShare = p["MaterialSceneDepthShare"];
        if (stock == null) return;
        if (Opaque == null || Moving == null || Glass == null || Shadow == null)
        {
            effect.Dispose();
            throw new InvalidDataException("it has not the techniques of MaterialPasses.inc.slang");
        }
        Number = ++made;
        var names = new List<MaterialParameter>(); var found = new List<EffectParameter>();
        foreach (var one in p)
        {
            if (stock.Effect.Parameters[one.Name] != null || one.Elements.Count > 0 || one == sceneDepth || one == sceneDepthShare) continue;
            if (one.ParameterClass is EffectParameterClass.Scalar or EffectParameterClass.Vector && one.ParameterType == EffectParameterType.Single)
                names.Add(new(one.Name, one.ColumnCount, one.ColumnCount switch
                {
                    1 => new(one.GetValueSingle(), 0, 0, 0), 2 => new(one.GetValueVector2(), 0, 0), 3 => new(one.GetValueVector3(), 0), _ => one.GetValueVector4()
                }));
            else if (one.ParameterType is EffectParameterType.Texture or EffectParameterType.Texture2D) names.Add(new(one.Name, 0, default));
            else continue;
            found.Add(one);
        }
        Own = names.ToArray(); own = found.ToArray();
    }

    /// <summary>Gives it the depth of what is drawn already, or with null takes it back: it may not be bound while it is written.</summary>
    public void SeeDepth(Texture2D surfaces)
    {
        if (sceneDepth == null) return;
        sceneDepth.SetValue(surfaces); sceneDepthShare.SetValue(surfaces != null ? 1f : 0);
    }

    /// <summary>All its values as a material has them, those it leaves out too: another material's must not stay.</summary>
    public MaterialOwnValue[] ValuesOf(IReadOnlyDictionary<string, MaterialValue> given, Func<string, MaterialLibrary.Map> map, Action<string> unknown)
    {
        var values = new MaterialOwnValue[own.Length];
        for (int i = 0; i < own.Length; i++)
        {
            ref var to = ref values[i];
            to.Parameter = own[i]; to.Numbers = Own[i].Numbers; to.Value = Own[i].Default;
            if (given == null || !given.TryGetValue(Own[i].Name, out var value)) continue;
            if (to.Numbers == 0) { to.Map = map(value.Texture); continue; }
            var v = value.Numbers;
            // (one number for several is that for each)
            if (!value.IsTexture) to.Value = value.Count == 1 ? new(v.X) : new(v.X, v.Y, v.Z, v.W);
        }
        if (given != null && unknown != null)
            foreach (var (name, _) in given) if (!Array.Exists(Own, o => o.Name == name)) unknown(name);
        return values;
    }

    public static void Set(MaterialOwnValue[] values, MaterialLibrary library)
    {
        for (int i = 0; i < values.Length; i++)
        {
            ref readonly var one = ref values[i];
            var v = one.Value;
            switch (one.Numbers)
            {
                case 0: one.Parameter.SetValue(library.Shown(one.Map)); break;
                case 1: one.Parameter.SetValue(v.X); break;
                case 2: one.Parameter.SetValue(new Vector2(v.X, v.Y)); break;
                case 3: one.Parameter.SetValue(new Vector3(v.X, v.Y, v.Z)); break;
                default: one.Parameter.SetValue(v); break;
            }
        }
    }
}
