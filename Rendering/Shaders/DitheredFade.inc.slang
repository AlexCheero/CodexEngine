#ifndef CODEX_DITHERED_FADE
#define CODEX_DITHERED_FADE
// A fade that stays solid: of a surface that is partly there only some pixels are drawn, by a pattern of 4x4. It writes depth, needs no
// sorting and draws nothing twice, as blending would. The pattern moves every frame (CodexEngine.Rendering.DitherPattern) where frames are smoothed over
// time, which averages the dots into a smooth fade.
//
//     float DitherFade;     // DrawItem.Fade
//     DitheredFade(DitherFade, v.clip.xy);       // in the fragment stage, after what takes derivatives
//
// fade: 0 draws all of it. Up to 1: this share of the pixels. Below 0: -fade of them, chosen from the other end, so that two things drawn with
// k and k - 1 share the pixels between them, with no hole and none drawn twice.
float2 DitherShift;       // DitherPattern.Shift; 0: the pattern stands still

// 1/32, 3/32 .. 31/32, each once in every 4x4 pixels.
float DitherThreshold(float2 pixel)
{
    int2 p = (int2)(pixel + DitherShift) & 3;
    int2 low = p & 1, high = p >> 1;
    int place = ((low.x ^ low.y) << 3) | (low.y << 2) | ((high.x ^ high.y) << 1) | high.y;
    return (place + .5) / 16;
}

void DitheredFade(float fade, float2 pixel)
{
    float d = DitherThreshold(pixel);
    clip(fade == 0 ? 1 : fade > 0 ? fade - d : d - 1 - fade);
}
#endif
