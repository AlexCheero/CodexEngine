#ifndef CODEX_PERSON
#define CODEX_PERSON
// Skin and hair under a directional light, for any forward shader. No texture reads and no extra pass.

// How far light creeps under the skin past where it falls: red the farthest. The softness SoftDiffuse takes.
static const float3 SkinSoftness = float3(.3, .12, .06);

// Lambert's cosine softened a channel at a time: the edge of the light on a cheek turns red before it turns dark.
// `cosine` is dot(normal, toLight), unclamped; a softness of 0 gives the plain cosine back.
float3 SoftDiffuse(float cosine, float3 softness)
{
    return pow(saturate((cosine + softness) / (1 + softness)), 1 + softness * 1.2);
}

// How much a colour looks like bare skin (0..1), for a texture that holds skin, painted hair and cloth together: warm
// whatever its brightness, neither grey nor a pure dye.
float SkinLikeness(float3 colour)
{
    float warm = (colour.r - colour.b) / max(colour.r, 1e-3), order = (colour.r - colour.g) / max(colour.r, 1e-3);
    return saturate((warm - .12) * 8) * saturate((.94 - warm) * 14) * saturate(order * 12) * saturate((.8 - order) * 8);
}

// The two bands of light across hair (Kajiya and Kay's, shifted as Marschner measured): a white one off the strands'
// surface nearer the root, a wider one in the hair's own colour nearer the tip. The strands are taken to fall the way
// they would hang, so no tangents are needed. `strand` (about -.1 to .1) moves the bands from lock to lock. Multiply by
// the light and its shadow.
float3 HairHighlight(float3 normal, float3 toEye, float3 toLight, float3 colour, float strand)
{
    float3 hang = float3(normal.x * .5 + .02, -1, normal.z * .5);
    float3 along = normalize(hang - normal * dot(hang, normal));
    float3 h = normalize(toEye + toLight);
    float first = dot(normalize(along - normal * (.08 + strand)), h), second = dot(normalize(along + normal * (.12 + strand)), h);
    float2 across = sqrt(saturate(1 - float2(first * first, second * second)));
    float facing = saturate(dot(normal, toLight) * 1.4 + .15);
    return (pow(across.x, 90) * .1 + colour * pow(across.y, 18) * .45) * facing;
}
#endif
