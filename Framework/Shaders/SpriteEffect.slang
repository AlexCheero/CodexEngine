// SpriteBatch's effect: positions through MatrixTransform, texture times vertex color.

//! technique SpriteBatch
//!   pass Main vertex=SpriteVS fragment=SpritePS

[[vk::binding(0, 0)]] cbuffer Parameters
{
    float4x4 MatrixTransform;
};

[[vk::binding(16, 0)]] Sampler2D Texture;

struct VSInput
{
    float4 position : POSITION0;
    float4 color : COLOR0;
    float2 uv : TEXCOORD0;
};

struct VSOutput
{
    float4 position : SV_Position;
    float4 color : COLOR0;
    float2 uv : TEXCOORD0;
};

[shader("vertex")]
VSOutput SpriteVS(VSInput input)
{
    VSOutput o;
    o.position = mul(input.position, MatrixTransform);
    o.color = input.color;
    o.uv = input.uv;
    return o;
}

[shader("fragment")]
float4 SpritePS(VSOutput input) : SV_Target0
{
    return Texture.Sample(input.uv) * input.color;
}
