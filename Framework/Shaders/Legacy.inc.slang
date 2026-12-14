// Shader Model 3 texture functions on Slang's combined samplers, so effects ported from FX keep their sampling
// code. The bias, gradient and projection forms are left out: nothing uses them.
#ifndef CODEX_LEGACY
#define CODEX_LEGACY

typealias sampler2D = Sampler2D;
typealias sampler3D = Sampler3D;
typealias samplerCUBE = SamplerCube;

float4 tex2D(Sampler2D s, float2 uv) { return s.Sample(uv); }
float4 tex2Dlod(Sampler2D s, float4 uv) { return s.SampleLevel(uv.xy, uv.w); }
float4 tex2Dgrad(Sampler2D s, float2 uv, float2 dx, float2 dy) { return s.SampleGrad(uv, dx, dy); }
float4 tex3D(Sampler3D s, float3 uvw) { return s.Sample(uvw); }
float4 tex3Dlod(Sampler3D s, float4 uvw) { return s.SampleLevel(uvw.xyz, uvw.w); }
float4 texCUBE(SamplerCube s, float3 r) { return s.Sample(r); }
float4 texCUBElod(SamplerCube s, float4 r) { return s.SampleLevel(r.xyz, r.w); }

#endif
