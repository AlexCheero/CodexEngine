#ifndef CODEX_RAIN_SURFACE
#define CODEX_RAIN_SURFACE
// What rain does to the surfaces it falls on, without textures or a pass of its own: rings on standing water
// (RainRipples), and beads and running drops on paint and glass (RainDrops). Both give how far the surface's normal leans along the
// two axes of the place they are asked for (what BendNormal of MaterialMaps.inc.slang takes), and fade out by themselves where
// they grow finer than a pixel. Take the pixel's size (metres) from derivatives before any branch; the rest may stand in one.

// Three numbers from 0 to 1 for a cell: whole numbers are hashed, so it holds however far from the origin.
float3 RainHash(int3 cell)
{
    uint3 v = uint3(cell) * 1664525u + 1013904223u;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    v ^= v >> 16;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    return float3(v >> 8) * (1.0 / 16777216);
}

// (`origin`: where the place counts from, so that the rings stay whole far out and where they were when it moves)
float2 RainRing(float2 place, float2 origin, float size, float seconds, float rain, float pixel, int layer)
{
    float2 from = origin / size, whole = floor(from), at = place / size + (from - whole), home = floor(at);
    int2 cell = int2(home) + int2(whole);
    float turn = seconds * 1.5 + RainHash(int3(cell, layer)).x, age = frac(turn);
    // Another drop, elsewhere in the cell, each time round.
    float3 drop = RainHash(int3(cell, layer + 8 * (1 + (int)floor(turn))));
    if (drop.z > .25 + rain) return 0;
    float2 d = at - home - .5 - (drop.xy - .5) * .3;
    float r = length(d);
    // Two crests running out to the cell's side, dying as they go.
    float x = (r - age * .34) * (size / .022);
    float wave = sin(x * 2.2) * exp(-x * x * .35);
    return d / max(r, 1e-3) * (wave * (1 - age) * (1 - age) * saturate(age * 12) * saturate(2 - pixel / .008) * saturate((.35 - r) * 20));
}
// Rings on water lying level: `place` metres over the ground (x, z), `rain` how hard it falls (0 to 1).
float2 RainRipples(float2 place, float seconds, float rain, float pixel, float2 origin)
{
    return (RainRing(place, origin, .31, seconds, rain, pixel, 1)
          + RainRing(float2(place.x * .8 - place.y * .6, place.x * .6 + place.y * .8) + .13, float2(origin.x * .8 - origin.y * .6, origin.x * .6 + origin.y * .8),
                .23, seconds * 1.13, rain, pixel, 2)) * .8;
}
float2 RainRipples(float2 place, float seconds, float rain, float pixel) { return RainRipples(place, seconds, rain, pixel, float2(0, 0)); }

// Beads that sit: a round drop in some of the cells, growing and gone again after a while.
// (`turned`: the cells' own angle, cosine and sine, or they would line up in rows with the window's frame)
float3 RainBead(float2 place, float2 turned, float size, float seconds, float wet, float pixel, int layer)
{
    float2 at = float2(place.x * turned.x - place.y * turned.y, place.x * turned.y + place.y * turned.x) / size, home = floor(at);
    int2 cell = int2(home);
    float3 one = RainHash(int3(cell, layer));
    float turn = seconds * (.05 + .06 * one.y) + one.x, age = frac(turn);
    float3 drop = RainHash(int3(cell, layer + 8 * (1 + (int)floor(turn))));
    if (drop.z > wet) return 0;
    // Mostly small ones, and each anywhere its cell has room for it.
    float full = .12 + .26 * one.z * one.z, radius = full * saturate(age * 8) * saturate((1 - age) * 8);
    float2 d = (at - home - .5 - (drop.xy * 2 - 1) * (.5 - full)) / max(radius, .01);
    float r = dot(d, d), seen = saturate(2 - pixel / (size * .3));
    d = float2(d.x * turned.x + d.y * turned.y, d.y * turned.x - d.x * turned.y);
    return r < 1 ? float3(d * .75, saturate((1 - r) * 3)) * seen : 0;
}
// Drops that run down: columns as wide as `size`, in each a drop on its way with the thin wet line it leaves above it.
float3 RainRun(float2 place, float size, float seconds, float rain, float pixel, int layer)
{
    float column = floor(place.x / size);
    float3 own = RainHash(int3((int)column, 77, layer));
    float length = .5 + own.x * .5, down = (place.y + seconds * (.05 + .13 * own.y)) / length + own.z, home = floor(down);
    float3 drop = RainHash(int3((int)column, (int)home, layer + 1));
    if (drop.z > rain * .55) return 0;
    float up = (down - home) * length;                                  // metres over the cell's foot
    float wander = sin(place.y * 21 + own.z * 40) * .1 + sin(place.y * 57 + own.x * 40) * .05;
    float x = (place.x / size - column - .5 - (drop.x - .5) * .3 - wander) * size;
    const float Head = .006;                                            // the head's radius
    float over = up - .03;
    float2 d = float2(x, over < 0 ? over : over * .6) / Head;
    float r = dot(d, d), seen = saturate(2 - pixel / .006);
    if (r < 1) return float3(d * .8, saturate((1 - r) * 3)) * seen;
    float tail = saturate(1 - over / (length * .6)) * step(0, over), across = x / (Head * .55);
    return abs(across) < 1 ? float3(across * .5, 0, .6 * (1 - abs(across))) * (tail * seen) : 0;
}
// Drops on a surface that sheds water. `place`: metres over it, y up it. `steep`: 0 lying, 1 upright (only there they run).
// `wet`: how much water is about (beads stay after the rain); `rain`: how hard it falls. xy the lean, z the share of the place under water.
float3 RainDrops(float2 place, float steep, float seconds, float rain, float wet, float pixel)
{
    float3 sum = RainBead(place, float2(.8, .6), .019, seconds, wet * .6, pixel, 3) + RainBead(place + .37, float2(.923, -.385), .037, seconds, wet * lerp(.5, .25, steep), pixel, 4);
    float running = saturate(steep * 2 - .4) * rain;
    [branch] if (running > .02)
    {
        float3 run = RainRun(place, .045, seconds, running, pixel, 5);
        sum = lerp(sum, run, saturate(run.z * 2));
    }
    return float3(sum.xy, saturate(sum.z));
}
// The same on something that drives: the wind of it pushes the running drops over the surface, up a windscreen and back along a window.
// `along`: the way it pushes them there, a unit vector in `place`'s axes, the same as long as the thing is; `share`: 0 standing, 1 when it is all the drops
// feel (about 15 m/s); `run`: metres they have been pushed, which the game adds up from the speed: a run worked out from
// speed times seconds would jump whenever the speed changes.
float3 RainDropsBlown(float2 place, float steep, float seconds, float rain, float wet, float pixel, float2 along, float share, float run)
{
    float3 sum = RainDrops(place, steep, seconds, rain * (1 - share), wet * (1 - .6 * share), pixel);
    [branch] if (share * rain > .02)
    {
        // (.115: the mean of the speeds RainRun gives its drops)
        float2 turned = float2(dot(place, float2(-along.y, along.x)), -dot(place, along));
        float3 back = RainRun(turned, .03, run / .115, rain * share, pixel, 6);
        back.xy = float2(-along.y, along.x) * back.x - along * back.y;
        sum = lerp(sum, back, saturate(back.z * 2));
    }
    return float3(sum.xy, saturate(sum.z));
}
// Seconds since a wiper last passed over `place`, a large number where it does not reach. It swings about `pivot` between two
// angles (radians, from +x toward +y), there and back once in `period` seconds, `inner` to `outer` metres long; `clock`: seconds it has been going.
float WiperSince(float2 place, float2 pivot, float2 angles, float inner, float outer, float period, float clock)
{
    float2 d = place - pivot;
    float r = length(d), middle = (angles.x + angles.y) * .5, swing = max(abs(angles.y - angles.x) * .5, 1e-3);
    float off = atan2(d.y, d.x) - middle;
    off -= 6.2831853 * round(off / 6.2831853);
    if (r < inner || r > outer || abs(off) > swing) return 1e3;
    float passes = acos(clamp(-off / swing, -1, 1)) / 6.2831853, turn = clock / period;
    return min(frac(turn - passes), frac(turn + passes)) * period;
}
// What RainDrops gave, with the drops that a wiper has taken coming again.
float3 RainWiped(float3 drops, float since, float rain) { return drops * saturate(since * (.25 + 1.5 * rain) - .08); }
#endif
