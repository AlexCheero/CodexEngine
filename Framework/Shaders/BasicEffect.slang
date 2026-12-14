// XNA's BasicEffect as one shader: ShaderIndex (set by BasicEffect.cs) picks the features at run time.
//   +1 fog off, +2 vertex color, +4 texture, +8/16/24 lighting (three lights, one light, per pixel).
// Lighting is always per pixel here; the vertex-lit variants look the same at the game's tessellation.

//! technique BasicEffect
//!   pass Main vertex=BasicVS fragment=BasicPS

[[vk::binding(0, 0)]] cbuffer Parameters
{
    float4 DiffuseColor;
    float3 EmissiveColor;
    float3 SpecularColor;
    float SpecularPower;
    float3 DirLight0Direction;
    float3 DirLight0DiffuseColor;
    float3 DirLight0SpecularColor;
    float3 DirLight1Direction;
    float3 DirLight1DiffuseColor;
    float3 DirLight1SpecularColor;
    float3 DirLight2Direction;
    float3 DirLight2DiffuseColor;
    float3 DirLight2SpecularColor;
    float3 EyePosition;
    float3 FogColor;
    float4 FogVector;
    float4x4 World;
    float3x3 WorldInverseTranspose;
    float4x4 WorldViewProj;
    int ShaderIndex;
};

[[vk::binding(16, 0)]] Sampler2D Texture;

struct VSInput
{
    float4 position : POSITION0;
    float3 normal : NORMAL0;
    float4 color : COLOR0;
    float2 uv : TEXCOORD0;
};

struct VSOutput
{
    float4 position : SV_Position;
    float4 color : COLOR0;
    float2 uv : TEXCOORD0;
    float3 worldPosition : TEXCOORD1;
    float3 normal : TEXCOORD2;
    float fog : TEXCOORD3;
};

[shader("vertex")]
VSOutput BasicVS(VSInput input)
{
    VSOutput o;
    o.position = mul(input.position, WorldViewProj);
    o.worldPosition = mul(input.position, World).xyz;
    o.normal = normalize(mul(input.normal, WorldInverseTranspose));
    o.color = (ShaderIndex & 2) != 0 ? input.color : float4(1, 1, 1, 1);
    o.uv = input.uv;
    o.fog = (ShaderIndex & 1) != 0 ? 0 : saturate(dot(input.position, FogVector));
    return o;
}

float3 Light(float3 direction, float3 diffuse, float3 specular, float3 normal, float3 toEye, inout float3 specularSum)
{
    float3 l = -direction;
    float nl = dot(normal, l);
    float3 h = normalize(toEye + l);
    float nh = dot(normal, h);
    float lit = step(0, nl);
    specularSum += specular * pow(max(nh, 0), SpecularPower) * lit * step(0, nh);
    return diffuse * max(nl, 0);
}

[shader("fragment")]
float4 BasicPS(VSOutput input) : SV_Target0
{
    float4 color = DiffuseColor * input.color;
    if ((ShaderIndex & 4) != 0)
        color *= Texture.Sample(input.uv);

    int lighting = ShaderIndex & 24;
    if (lighting != 0)
    {
        float3 normal = normalize(input.normal);
        float3 toEye = normalize(EyePosition - input.worldPosition);
        float3 specular = 0;
        float3 diffuse = Light(DirLight0Direction, DirLight0DiffuseColor, DirLight0SpecularColor, normal, toEye, specular);
        if (lighting != 16)
        {
            diffuse += Light(DirLight1Direction, DirLight1DiffuseColor, DirLight1SpecularColor, normal, toEye, specular);
            diffuse += Light(DirLight2Direction, DirLight2DiffuseColor, DirLight2SpecularColor, normal, toEye, specular);
        }
        color.rgb = color.rgb * (diffuse + EmissiveColor) + specular * SpecularColor * color.a;
    }
    else
    {
        color.rgb += EmissiveColor * color.a;
    }

    color.rgb = lerp(color.rgb, FogColor * color.a, input.fog);
    return color;
}
