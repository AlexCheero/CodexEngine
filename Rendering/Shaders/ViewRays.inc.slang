#ifndef CODEX_VIEW_RAYS
#define CODEX_VIEW_RAYS
// From a pixel and the eye depth it shows (ScreenSpaceAmbientOcclusion.Surfaces, alpha) back to the place, reckoned from the
// eye so that far from the world's origin no digits are lost. CodexEngine.Rendering.ViewRays sets the four, for a view with
// perspective.
float3 RayX, RayY, RayZ;   // the way through a place of the picture at 1 m of depth: RayZ + x*RayX + y*RayY, x and y -1..1, y up
float4 RayScreen;          // 1/width, 1/height, width, height
static const float NoSurfaceDepth = 30000;   // beyond it a pixel shows the sky

float3 RayThrough(float2 uv) { return RayZ+(uv.x*2-1)*RayX+(1-uv.y*2)*RayY; }
float3 FromEye(float2 uv, float depth) { return RayThrough(uv)*depth; }

// The unit normal of what a pixel shows, toward the eye, from its neighbours' depths: on each axis from the one nearer in
// depth, so an edge does not bend it. `here`: the pixel's own place from the eye.
float3 FacingAt(Sampler2D depths, int2 pixel, float3 here, float depth)
{
    int2 most = (int2)RayScreen.zw-1;
    int2 l = int2(max(pixel.x-1,0),pixel.y), r = int2(min(pixel.x+1,most.x),pixel.y);
    int2 t = int2(pixel.x,max(pixel.y-1,0)), b = int2(pixel.x,min(pixel.y+1,most.y));
    float dl = depths.Load(int3(l,0)).a, dr = depths.Load(int3(r,0)).a, dt = depths.Load(int3(t,0)).a, db = depths.Load(int3(b,0)).a;
    bool left = abs(dl-depth) < abs(dr-depth), above = abs(dt-depth) < abs(db-depth);
    float3 x = left ? here-FromEye((l+.5)*RayScreen.xy,dl) : FromEye((r+.5)*RayScreen.xy,dr)-here;
    float3 y = above ? here-FromEye((t+.5)*RayScreen.xy,dt) : FromEye((b+.5)*RayScreen.xy,db)-here;
    float3 n = cross(x,y);
    n *= rsqrt(max(dot(n,n),1e-20));
    return dot(n,here) > 0 ? -n : n;
}
#endif
