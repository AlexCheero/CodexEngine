// Forward+ light culling: one thread per cluster of the view (ClusteredLights.Columns x Rows x Slices) lists the
// lights that reach it, the way ClusteredLights sorted them on the CPU before: the lights outside the baked lighting
// first, the baked ones after them as negative numbers, at most sixteen, keeping the ones it sits deepest inside when
// more reach it, and a zero after the last. LocalLights.inc.slang reads the lists.
//! technique Cull
//!   pass P0 compute=CullClusters

#define COLUMNS 16
#define ROWS 9
#define SLICES 24
#define PER_CLUSTER 16

// Per light, four float4s that ClusteredLights.Build fills: the bounding sphere in view space (x, y, depth along
// the view axis) and its radius; the light itself in view space and 1/range²; the columns and rows the sphere can
// touch (first, last); its first and last slice and 1 for a baked light.
[[vk::binding(4, 0)]] StructuredBuffer<float4> ClusterLightBounds;
// Sixteen floats a cluster, as four float4s: the list.
[[vk::binding(3, 0)]] RWStructuredBuffer<float4> ClusterLists;

float4 CullView;    // 1/projection.M11, 1/projection.M22, nearest slice depth, far/near
float4 CullCounts;  // lights, lights a cluster lists (up to 16)

float ColumnSlope(int i) { return (2.0 * i / COLUMNS - 1) * CullView.x; }
float RowSlope(int i) { return (2.0 * i / ROWS - 1) * CullView.y; }
float SliceDepth(int i) { return CullView.z * pow(CullView.w, (float)i / SLICES); }

[shader("compute")]
[numthreads(64, 1, 1)]
void CullClusters(uint3 id : SV_DispatchThreadID)
{
    int cluster = (int)id.x;
    if (cluster >= COLUMNS * ROWS * SLICES) return;
    int x = cluster % COLUMNS, y = (cluster / COLUMNS) % ROWS, z = cluster / (COLUMNS * ROWS);

    float list[PER_CLUSTER], scores[PER_CLUSTER];
    for (int k = 0; k < PER_CLUSTER; k++) { list[k] = 0; scores[k] = 0; }
    int count = 0, unbaked = 0, limit = (int)CullCounts.y, lights = (int)CullCounts.x;

    // The first slice reaches back to the eye and the last one has no far end.
    float front = z == 0 ? 0 : SliceDepth(z), back = z == SLICES - 1 ? 3.0e38 : SliceDepth(z + 1);
    float middle = .5 * (SliceDepth(z) + SliceDepth(z + 1));
    float x0 = ColumnSlope(x), x1 = ColumnSlope(x + 1), y0 = RowSlope(y), y1 = RowSlope(y + 1);

    for (int baked = 0; baked < 2; baked++)
    for (int i = 0; i < lights; i++)
    {
        float4 bound = ClusterLightBounds[i * 4], at = ClusterLightBounds[i * 4 + 1];
        float4 xy = ClusterLightBounds[i * 4 + 2], zb = ClusterLightBounds[i * 4 + 3];
        if ((zb.z > .5) != (baked == 1)) continue;
        if (z < zb.x || z > zb.y || x < xy.x || x > xy.y || y < xy.z || y > xy.w) continue;
        float radius = bound.w, reach2 = radius * radius;
        float dz = max(0, max(front - bound.z, bound.z - back));
        if (dz > radius) continue;
        float dy = max(0, max(min(y0 * front, y0 * back) - bound.y, bound.y - max(y1 * front, y1 * back)));
        float dyz = dy * dy + dz * dz;
        if (dyz > reach2) continue;
        float span = sqrt(reach2 - dyz);
        if (max(x1 * front, x1 * back) < bound.x - span || min(x0 * front, x0 * back) > bound.x + span) continue;
        // Where the cluster has more lights than it lists, it keeps those it sits deepest inside.
        float cx = .5 * (x0 + x1) * middle - at.x, cy = .5 * (y0 + y1) * middle - at.y, cz = middle - at.z;
        float score = (cx * cx + cy * cy + cz * cz) * at.w;
        float number = baked == 1 ? -(i + 1) : i + 1;
        if (count < limit)
        {
            list[count] = number;
            scores[count] = score;
            count++;
            if (baked == 0) unbaked++;
            continue;
        }
        // A full list gives up its worst light for a better one, but never an unbaked light for a baked one.
        int worst = -1;
        float worstScore = score;
        for (int k = baked == 1 ? unbaked : 0; k < count; k++)
            if (scores[k] > worstScore) { worstScore = scores[k]; worst = k; }
        if (worst >= 0) { list[worst] = number; scores[worst] = score; }
    }
    for (int page = 0; page < PER_CLUSTER / 4; page++)
        ClusterLists[cluster * 4 + page] = float4(list[page * 4], list[page * 4 + 1], list[page * 4 + 2], list[page * 4 + 3]);
}
