#ifndef CODEX_MATERIAL_PASSES
#define CODEX_MATERIAL_PASSES
// The techniques MaterialLibrary draws a material with in the stock frame: Material, MaterialMoving where the frame follows moving
// objects, MaterialGlass and MaterialShadow. Material.slang is this file alone. An effect of a material's own (MaterialFile.Shader) names
// its functions first and then takes the same techniques:
//
//     #define MATERIAL_SURFACE LavaSurface
//     #include "MaterialSurface.inc.slang"
//     float Speed;                                              // a value of MaterialFile.Parameters
//     [[vk::binding(24, 0)]] Sampler2D Flow;                    // a texture of them: bindings 24 to 31 are the effect's own
//     MaterialSurface LavaSurface(MaterialPoint p) { MaterialSurface s = StockMaterial(p); ...; return s; }
//     #include "MaterialPasses.inc.slang"
//
// Besides MATERIAL_SURFACE it may define
//     MATERIAL_CUT      float f(MaterialPoint p): below 0 where there is nothing, for the shadow (else the stock colour's cutout)
//     MATERIAL_OFFSET   float3 f(float3 position, float3 normal, float2 uv, float4 color, float4 custom): moves a vertex in the world
//     MATERIAL_MOVE     float3 f(MaterialCorner c): the same, told the place in the mesh and the entity's as well
//     MATERIAL_SKINNED  for meshes with bones: a second effect, lava.skinned.cfx beside lava.cfx
// A function of these that wants the time declares `float Seconds` itself, before this file, with MATERIAL_SECONDS defined.
#include "MaterialSurface.inc.slang"
#include "StockLight.inc.slang"
#include "Person.inc.slang"
#define REFLECTION_CUBE_SAMPLER 20
#include "LocalReflections.inc.slang"
#define SCATTERED_SKY_SAMPLER 19
#include "ScatteredSky.inc.slang"

#ifndef MATERIAL_SURFACE
#define MATERIAL_SURFACE StockMaterial
#endif
#ifndef MATERIAL_CUT
#define MATERIAL_CUT StockCut
#endif

float4x4 ViewProjection;
float3 EyePosition;
#ifndef MATERIAL_SECONDS
#define MATERIAL_SECONDS
float Seconds;            // the frame's clock
#endif
#include "AmbientSurface.inc.slang"
#include "MovingSurface.inc.slang"
#include "DitheredFade.inc.slang"

//! sampler MaterialSkyCross filter=Linear address=Clamp
[[vk::binding(22, 0)]] Sampler2D MaterialSkyCross;
float4 MaterialSkyGain;   // what the sky's picture is multiplied by as it is stored; w: its light after that, 0: there is none
float2 MaterialSkyTurn;   // cosine and sine of its turn
//! sampler MaterialEnvironment filter=Linear address=Clamp
[[vk::binding(23, 0)]] SamplerCube MaterialEnvironment;   // convolved, as EnvironmentCube makes it
float MaterialEnvironmentGain;                             // 0: there is none

struct MaterialInstance
{
    float4 worldX, worldY, worldZ;   // what gives a place's x, y and z
    float4 tint;                     // w: opacity
    float4 glow;                     // w: what the roughness is multiplied by
    float4 custom;
    int4 row;                        // the material; the moving object's number; the bits of its dithered fade
};
#ifdef MATERIAL_SKINNED
// A mesh with bones is a draw of its own, and its values are the effect's.
float4x4 World;
float4 SkinTint = float4(1, 1, 1, 1), SkinGlow = float4(1, 1, 1, 1), SkinCustom;
float SkinMaterial;
MaterialInstance MaterialInstanceOf(int instance)
{
    MaterialInstance at;
    at.worldX = float4(World[0].x, World[1].x, World[2].x, World[3].x);
    at.worldY = float4(World[0].y, World[1].y, World[2].y, World[3].y);
    at.worldZ = float4(World[0].z, World[1].z, World[2].z, World[3].z);
    at.tint = SkinTint; at.glow = SkinGlow; at.custom = SkinCustom; at.row = int4((int)(SkinMaterial + .5), 0, 0, 0);
    return at;
}
#else
[[vk::binding(5, 0)]] StructuredBuffer<MaterialInstance> MaterialInstances;
float InstanceBase;                  // the first instance of the draw
MaterialInstance MaterialInstanceOf(int instance) { return MaterialInstances[instance]; }
#endif

struct MaterialVertex
{
    float4 clip : SV_Position;
    float3 position : TEXCOORD0;
    float3 normal : TEXCOORD1;
    float2 uv : TEXCOORD2;
    float depth : TEXCOORD3;
    float4 color : COLOR0;
    nointerpolation int instance : TEXCOORD4;
    nointerpolation float number : TEXCOORD5;
};

MaterialVertex MaterialPlaced(float4 position, float3 normal, float2 uv, float4 color, int instance, float number)
{
    MaterialVertex o;
    MaterialInstance at = MaterialInstanceOf(instance);
    o.position = float3(dot(at.worldX, position), dot(at.worldY, position), dot(at.worldZ, position));
    o.normal = normalize(float3(dot(at.worldX.xyz, normal), dot(at.worldY.xyz, normal), dot(at.worldZ.xyz, normal)));
#ifdef MATERIAL_OFFSET
    o.position += MATERIAL_OFFSET(o.position, o.normal, uv, color, at.custom);
#endif
#ifdef MATERIAL_MOVE
    MaterialCorner corner;
    corner.position = o.position; corner.normal = o.normal; corner.uv = uv; corner.color = color; corner.custom = at.custom;
    corner.local = position.xyz; corner.origin = float3(at.worldX.w, at.worldY.w, at.worldZ.w);
    o.position += MATERIAL_MOVE(corner);
#endif
    o.clip = mul(float4(o.position, 1), ViewProjection);
    o.depth = o.clip.z; o.uv = uv; o.color = color; o.instance = instance; o.number = number;
    return o;
}

#ifdef MATERIAL_SKINNED
#include "SkinnedMotion.inc.slang"
struct MaterialInput
{
    float4 position : POSITION0;
    float3 normal : NORMAL0;
    float2 uv : TEXCOORD0;
    float4 indices : BLENDINDICES0;
    float4 weights : BLENDWEIGHT0;
};
float4 Palette[192];
float4 Tint = float4(1, 1, 1, 1);   // the part's own, in the place of the mesh's colours

MaterialVertex MaterialStage(MaterialInput v)
{
    float4 row[3];
    int4 b = (int4)(v.indices + .5) * 3;
    [unroll] for (int i = 0; i < 3; i++)
        row[i] = Palette[b.x + i] * v.weights.x + Palette[b.y + i] * v.weights.y + Palette[b.z + i] * v.weights.z + Palette[b.w + i] * v.weights.w;
    float4 position = float4(dot(row[0], v.position), dot(row[1], v.position), dot(row[2], v.position), 1);
    float3 normal = float3(dot(row[0].xyz, v.normal), dot(row[1].xyz, v.normal), dot(row[2].xyz, v.normal));
    return MaterialPlaced(position, normal, v.uv, Tint, 0, BoneNumber(v.indices, v.weights));
}
#else
struct MaterialInput
{
    float4 position : POSITION0;
    float3 normal : NORMAL0;
    float4 tangent : TANGENT0;
    float2 uv : TEXCOORD0;
    float4 color : COLOR0;
    float4 indirect : COLOR1;
};
MaterialVertex MaterialStage(MaterialInput v, uint copy : SV_InstanceID)
{
    int instance = (int)(InstanceBase + .5) + (int)copy;
    return MaterialPlaced(v.position, v.normal, v.uv, v.color, instance, (float)MaterialInstances[instance].row.y);
}
#endif

// Takes derivatives: before any branch.
MaterialPoint MaterialPointOf(MaterialVertex v, out bool behind)
{
    MaterialPoint p;
    MaterialInstance at = MaterialInstanceOf(v.instance);
    float3 toEye = EyePosition - v.position;
    p.distance = length(toEye);
    p.position = v.position; p.toEye = toEye / max(p.distance, 1e-4); p.uv = v.uv; p.color = v.color;
    // Which side is seen, by the mesh's normals: mesh files do not agree on which way round their triangles go.
    float3 side = cross(ddx(v.position), ddy(v.position));
    float3 normal = normalize(v.normal);
    behind = dot(side, p.toEye) * dot(side, normal) < 0;
    p.normal = behind ? -normal : normal;
    p.frame = MaterialFrameOf(v.position, p.normal, v.uv);
    p.material = at.row.x; p.tint = at.tint.rgb; p.glow = at.glow.rgb; p.roughness = at.glow.w; p.custom = at.custom;
    // (an entity has one size, so the turned axes lead back)
    p.origin = float3(at.worldX.w, at.worldY.w, at.worldZ.w);
    float3 from = v.position - p.origin;
    p.local = (at.worldX.xyz * from.x + at.worldY.xyz * from.y + at.worldZ.xyz * from.z) / max(dot(at.worldX.xyz, at.worldX.xyz), 1e-12);
    p.pixel = v.clip.xy; p.depth = max(mul(float4(v.position, 1), ViewProjection).w, 0);
    return p;
}

float3 MaterialSky(float3 r, Brdf b)
{
    float3 plain = StockSky(r);
    if (MaterialEnvironmentGain > 0) return MaterialEnvironment.SampleLevel(r, ReflectionMip(b)).rgb * MaterialEnvironmentGain;
    float3 sky = plain;
    if (MaterialSkyGain.w > 0) sky = SrgbToLinear(MaterialSkyCross.SampleLevel(CrossCubeUV(r, MaterialSkyTurn), b.perceptualRoughness * 5).rgb * MaterialSkyGain.rgb) * MaterialSkyGain.w;
    else if (ScatteredSkySun.z > 0) sky = ScatteredSkyAt(r);
    // (a rough surface gathers from all round, and below the horizon there is ground, which nothing here knows)
    return lerp(plain, sky, saturate(r.y * 4 + .6) * (1 - b.perceptualRoughness * b.perceptualRoughness));
}

float3 MaterialAround(float3 position, float3 r, Brdf b)
{
    float3 sky = MaterialSky(r, b);
    float share = ReflectionShare(position);
    if (share <= 0) return sky;
    float4 seen = SurroundingsAt(position, r, b.perceptualRoughness);
    return lerp(sky, lerp(sky, seen.rgb, seen.a), share);
}

// How much of a light arrives by the angle it falls at, both ways round for what lets it through.
float3 MaterialFalls(MaterialSurface s, float3 n, float3 toLight)
{
    float cosine = dot(n, toLight);
    if (s.shading == ShadingSkin) return SoftDiffuse(cosine, SkinSoftness * (2 * s.scatter));
    if (s.shading == ShadingFoliage) return saturate(cosine) + saturate(-cosine) * s.scatter * float3(.9, 1, .4);
    return saturate(cosine);
}

struct MaterialLight { float3 body, shine, ambient; float mirrored; };

// `sun`: SunVisibility at the place, which takes derivatives and so is the caller's.
MaterialLight MaterialLit(MaterialPoint p, MaterialSurface s, float sun)
{
    MaterialLight l;
    Brdf b = BrdfMetallic(s.color, s.metalness, 1 - s.roughness);
    float3 diffuse = s.color * (1 - s.metalness), n = s.normal;
    bool through = s.shading == ShadingSkin || s.shading == ShadingFoliage;
    float3 spread = s.shading == ShadingFoliage ? normalize(n + float3(0, .4, 0)) : n;
    float gate = saturate(dot(p.normal, SunDirection) * 8);

    l.ambient = diffuse * StockSky(spread) * s.occlusion;
    l.body = l.ambient + diffuse * SunColor * MaterialFalls(s, spread, SunDirection) * (sun * (through ? 1 : gate));

    float nv = saturate(dot(n, p.toEye));
    float3 mirrors = EnvironmentSpecular(b, nv);
    l.shine = mirrors * MaterialAround(p.position, reflect(-p.toEye, n), b) * s.occlusion;
    l.mirrored = max(mirrors.r, max(mirrors.g, mirrors.b));
    LocalGloss gloss = LocalGlossOf(n, p.normal, p.toEye, s.roughness, b.specular);
    float key = saturate(dot(n, SunDirection)) * gate * sun;
    if (s.shading == ShadingHair) l.shine += HairHighlight(n, p.toEye, SunDirection, s.color, 0) * SunColor * sun;
    else if (gloss.share > 0 && key > 0) l.shine += b.specular * SunColor * (min(SpecularTerm(b, n, SunDirection, p.toEye), 64) * key * gloss.share);

    float3 spot = 0, glaze = 0;
    LocalGloss coat = LocalGlossOf(p.normal, p.normal, p.toEye, s.coatRoughness, float3(.04, .04, .04));
    LOCAL_LIGHTS_BEGIN(p.position, 0)
        float3 arrives = light.radiance * LocalShadow(light, p.normal);
        l.body += diffuse * arrives * MaterialFalls(s, spread, light.toward);
        if (s.shading == ShadingHair) spot += arrives * HairHighlight(n, p.toEye, light.toward, s.color, 0);
        else if (gloss.share > 0) spot += arrives * LocalHighlight(gloss, light);
        if (s.coat > 0) glaze += arrives * LocalHighlight(coat, light);
    LOCAL_LIGHTS_END
    l.shine += LocalShoulder(spot);

    if (s.coat > 0)
    {
        // The lacquer lies smooth over the bumps, and takes from what is under it what it mirrors itself.
        Brdf c = BrdfMetallic(0, 0, 1 - s.coatRoughness);
        float f = 1 - saturate(dot(p.normal, p.toEye)), f2 = f * f, takes = (.04 + .96 * f2 * f2 * f) * s.coat;
        l.body *= 1 - takes; l.shine *= 1 - takes; l.ambient *= 1 - takes;
        l.shine += MaterialAround(p.position, reflect(-p.toEye, p.normal), c) * (takes * s.occlusion);
        l.shine += SunColor * (.04 * s.coat * min(SpecularTerm(c, p.normal, SunDirection, p.toEye), 64) * saturate(dot(p.normal, SunDirection)) * gate * sun);
        l.shine += LocalShoulder(glaze) * s.coat;
        l.mirrored = max(l.mirrored, takes);
    }
    return l;
}

void MaterialSide(MaterialPoint p, bool behind) { if (behind && (Materials[p.material].packed.z & (MaterialDoubleSided | MaterialMissing)) == 0) discard; }

LitSurface MaterialFragment(MaterialVertex v)
{
    bool behind;
    MaterialPoint p = MaterialPointOf(v, behind);
    float sun = SunVisibility(p.position, p.normal);
    MaterialSurface s = MATERIAL_SURFACE(p);
    clip(s.cut);
    MaterialSide(p, behind);
    DitheredFade(asfloat(MaterialInstanceOf(v.instance).row.z), v.clip.xy);
    float3 radiance = s.color, ambient = 0;
    if (s.shading != ShadingUnlit)
    {
        MaterialLight l = MaterialLit(p, s, sun);
        radiance = l.body + l.shine; ambient = l.ambient;
    }
    float depth = max(mul(float4(p.position, 1), ViewProjection).w, 0);
    return WriteSurface(float4(radiance + s.glow, depth / (32 + depth)), ambient, p.position);
}

MovingSurface MaterialMovingFragment(MaterialVertex v) { return WithNumber(MaterialFragment(v), v.number); }

// Premultiplied, drawn over what is behind.
float4 MaterialGlassFragment(MaterialVertex v) : SV_Target0
{
    bool behind;
    MaterialPoint p = MaterialPointOf(v, behind);
    float sun = SunVisibility(p.position, p.normal), opacity = MaterialInstanceOf(v.instance).tint.w;
    MaterialSurface s = MATERIAL_SURFACE(p);
    clip(s.cut);
    MaterialSide(p, behind);
    DitheredFade(asfloat(MaterialInstanceOf(v.instance).row.z), v.clip.xy);
    if (s.shading == ShadingUnlit) return float4((s.color + s.glow) * s.alpha, s.alpha) * opacity;
    MaterialLight l = MaterialLit(p, s, sun);
    if (s.shading != ShadingGlass) return float4((l.body + l.shine + s.glow) * s.alpha, s.alpha) * opacity;
    return float4(l.body * s.alpha + l.shine + s.glow, s.alpha + (1 - s.alpha) * saturate(l.mirrored)) * opacity;
}

float4 MaterialShadowFragment(MaterialVertex v) : SV_Target0
{
    bool behind;
    MaterialPoint p = MaterialPointOf(v, behind);
    clip(MATERIAL_CUT(p));
    return v.depth;
}

//! technique Material
//!   pass P0 vertex=MaterialStage fragment=MaterialFragment
//! technique MaterialMoving
//!   pass P0 vertex=MaterialStage fragment=MaterialMovingFragment
//! technique MaterialGlass
//!   pass P0 vertex=MaterialStage fragment=MaterialGlassFragment
//! technique MaterialShadow
//!   pass P0 vertex=MaterialStage fragment=MaterialShadowFragment
#endif
