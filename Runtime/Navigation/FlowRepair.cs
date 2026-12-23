using System;

namespace CodexEngine.Navigation;

/// <summary>
/// Makes a whole map's flow field again after its costs changed in a few places, by working on those places and as far round them as
/// the change reaches, and gives what <see cref="FlowIntegrator"/> gives over the whole map, to the last bit. The map is cut into square
/// chunks; of the field as it was, only its directions are needed and the distances within two cells of the chunks' borders
/// (<see cref="Borders"/>: a tenth of them for chunks of 80).
/// <para>
/// Why it is the same. Call a set of distances settled when the seed has 0, a closed cell none, and every other cell the least of
/// "neighbour's distance + the step into this cell" over the neighbours one may come from (none when they have none). Every step costs at
/// least 10, so in a settled set each distance is that of the neighbour it comes from plus something, and following them back goes down
/// and has to end at the seed: each is the length of a way that is there, and no way is shorter since each cell takes the least. So
/// there is one settled set for given costs, and it is Dijkstra's. The repair makes the chunks with a change again with the distances
/// just outside them held fixed; then those chunks are settled. A cell further out than one from them has the neighbours, the
/// costs and the distances it had: settled still. So only the cells right outside need looking at: where one is not settled any more, its chunk is
/// taken in as well, and it goes round again. When all are, the whole map is settled, and that is the proof.
/// </para>
/// <para>
/// How far that goes has no fixed width: closing the one bridge to an island changes every distance on it. When what was worked on
/// comes to more than the map, the map is integrated whole instead.
/// </para>
/// Not for several threads at once; one for each field.
/// </summary>
public sealed class FlowRepair
{
    /// <summary>What a repair did.</summary>
    /// <param name="Solved">The chunks (row by row) that were made again.</param>
    /// <param name="Touched">Those in which a direction is another one than before: some of the solved, and of their neighbours.</param>
    /// <param name="Rounds">How often it widened.</param>
    /// <param name="Whole">The map was integrated whole in the end.</param>
    public readonly record struct Result(bool[] Solved, bool[] Touched, int Rounds, bool Whole);

    /// <summary>How deep under a chunk's border distances are kept: the outermost cells are looked at again, and those look at the next.</summary>
    const int Depth = 2;

    readonly int w, h, side;
    readonly FlowQueue queue = new();
    public readonly int Columns, Rows;

    public FlowRepair(int width, int height, int chunk)
    {
        if (width < 1 || height < 1 || chunk < 2 * Depth) throw new ArgumentException($"a map of {width} x {height} in chunks of {chunk}: chunks are at least {2 * Depth} wide");
        w = width; h = height; side = chunk;
        Columns = (w + side - 1) / side; Rows = (h + side - 1) / side;
    }

    bool Near(int v) => v % side < Depth || v % side >= side - Depth;
    int ChunkOf(int x, int z) => z / side * Columns + x / side;

    /// <summary>The distances near the chunks' borders, row by row: what the next repair starts from.</summary>
    public int[] Borders(ReadOnlySpan<int> distance)
    {
        int count = 0, at = 0;
        for (int z = 0; z < h; z++) for (int x = 0; x < w; x++) if (Near(x) || Near(z)) count++;
        var kept = new int[count];
        for (int z = 0; z < h; z++) for (int x = 0; x < w; x++) if (Near(x) || Near(z)) kept[at++] = distance[z * w + x];
        return kept;
    }

    void Put(ReadOnlySpan<int> borders, Span<int> distance)
    {
        int at = 0;
        for (int z = 0; z < h; z++)
            for (int x = 0; x < w; x++) distance[z * w + x] = Near(x) || Near(z) ? at < borders.Length ? borders[at++] : throw Wrong() : FlowIntegrator.Unreached;
        if (at != borders.Length) throw Wrong();
        static ArgumentException Wrong() => new("the border distances are of a map of another size, or of other chunks");
    }

    /// <summary>
    /// Makes the field again. <paramref name="borders"/> and <paramref name="directions"/> are those of the costs as they were, and what they
    /// are now on return.
    /// </summary>
    /// <param name="was">The costs before, and <paramref name="wasSeed"/> the cell (z * width + x) all went to then.</param>
    /// <param name="distance">As big as the map, to work in. On return it holds the distances of what was solved and of the borders only, unless the whole map was.</param>
    public Result Repair(ReadOnlySpan<byte> was, int wasSeed, ReadOnlySpan<byte> cost, int seed, ref int[] borders, byte[] directions, int[] distance)
    {
        if (was.Length != w * h || cost.Length != w * h || directions.Length != w * h || distance.Length != w * h) throw new ArgumentException($"grids of {w} x {h} cells are needed");
        int chunks = Columns * Rows, rounds = 0;
        long work = 0;
        bool[] solved = new bool[chunks], touched = new bool[chunks], more = new bool[chunks];
        for (int i = 0; i < cost.Length; i++) if (was[i] != cost[i]) solved[ChunkOf(i % w, i / w)] = true;
        if (wasSeed != seed) solved[ChunkOf(wasSeed % w, wasSeed / w)] = solved[ChunkOf(seed % w, seed / w)] = true;
        if (Array.IndexOf(solved, true) < 0) return new(solved, touched, 0, false);

        Put(borders, distance);
        while (true)
        {
            rounds++;
            foreach (bool one in solved) if (one) work++;
            if (work > chunks)
            {
                Array.Fill(solved, true);
                Array.Fill(distance, FlowIntegrator.Unreached);
                distance[seed] = 0;
                FlowIntegrator.Integrate(w, h, cost, distance, default, queue);
                break;
            }
            Solve(cost, seed, distance, solved);
            if (!Widen(cost, seed, distance, solved, more)) break;
        }
        for (int cz = 0; cz < Rows; cz++)
            for (int cx = 0; cx < Columns; cx++)
            {
                bool mine = solved[cz * Columns + cx];
                if (!mine && !Beside(solved, cx, cz)) continue;
                int x1 = Math.Min(w, (cx + 1) * side), z1 = Math.Min(h, (cz + 1) * side);
                for (int z = cz * side; z < z1; z++)
                    for (int x = cx * side; x < x1; x++)
                    {
                        // (a step also hangs on the neighbours' distances: so the cells right outside)
                        if (!mine && !Beside(solved, x, z, cx, cz)) continue;
                        byte now = FlowIntegrator.DirectionAt(w, h, cost, distance, x, z);
                        if (directions[z * w + x] == now) continue;
                        directions[z * w + x] = now;
                        touched[cz * Columns + cx] = true;
                    }
            }
        borders = Borders(distance);
        return new(solved, touched, rounds, work > chunks);
    }

    /// <summary>One of the eight chunks round this one is among them.</summary>
    bool Beside(bool[] those, int cx, int cz)
    {
        for (int z = Math.Max(0, cz - 1); z <= Math.Min(Rows - 1, cz + 1); z++)
            for (int x = Math.Max(0, cx - 1); x <= Math.Min(Columns - 1, cx + 1); x++) if (those[z * Columns + x] && (x != cx || z != cz)) return true;
        return false;
    }

    /// <summary>One of the eight cells round this one, which is in chunk <paramref name="cx"/>, <paramref name="cz"/>, is in one of them.</summary>
    bool Beside(bool[] those, int x, int z, int cx, int cz)
    {
        if (x > cx * side && x < (cx + 1) * side - 1 && z > cz * side && z < (cz + 1) * side - 1) return false;
        for (int k = 0; k < 8; k++)
        {
            int nx = x + FlowDirections.Dx[k], nz = z + FlowDirections.Dz[k];
            if ((uint)nx < (uint)w && (uint)nz < (uint)h && those[ChunkOf(nx, nz)]) return true;
        }
        return false;
    }

    /// <summary>The least a cell can be reached for from its neighbours; with <paramref name="outside"/> only from those not in these chunks.</summary>
    int Least(ReadOnlySpan<byte> cost, int[] distance, int x, int z, bool[] outside)
    {
        int least = FlowIntegrator.Unreached;
        for (int k = 0; k < 8; k++)
        {
            int nx = x + FlowDirections.Dx[k], nz = z + FlowDirections.Dz[k];
            if ((uint)nx >= (uint)w || (uint)nz >= (uint)h) continue;
            int j = nz * w + nx;
            if (cost[j] == 0 || distance[j] == FlowIntegrator.Unreached || outside != null && outside[ChunkOf(nx, nz)]) continue;
            // (a corner is cut in neither direction, so asking from this side is the same)
            if ((k & 1) == 1 && (cost[z * w + nx] == 0 || cost[nz * w + x] == 0)) continue;
            least = Math.Min(least, distance[j] + FlowIntegrator.StepCost[k] * cost[z * w + x]);
        }
        return least;
    }

    /// <summary>The distances in some chunks from the seed and from what is right outside them, which stays as it is.</summary>
    void Solve(ReadOnlySpan<byte> cost, int seed, int[] distance, bool[] solved)
    {
        for (int cz = 0; cz < Rows; cz++)
            for (int cx = 0; cx < Columns; cx++)
                if (solved[cz * Columns + cx])
                    for (int z = cz * side; z < Math.Min(h, (cz + 1) * side); z++)
                        Array.Fill(distance, FlowIntegrator.Unreached, z * w + cx * side, Math.Min(side, w - cx * side));
        queue.Clear();
        if (solved[ChunkOf(seed % w, seed / w)])
        {
            distance[seed] = 0;
            if (cost[seed] != 0) queue.Enqueue(seed, 0);
        }
        for (int cz = 0; cz < Rows; cz++)
            for (int cx = 0; cx < Columns; cx++)
            {
                if (!solved[cz * Columns + cx]) continue;
                int x1 = Math.Min(w, (cx + 1) * side), z1 = Math.Min(h, (cz + 1) * side);
                for (int z = cz * side; z < z1; z++)
                    // (the inside of a row has no neighbour out there)
                    for (int x = cx * side; x < x1; x += z == cz * side || z == z1 - 1 || x == x1 - 1 ? 1 : x1 - 1 - x)
                    {
                        int i = z * w + x;
                        if (cost[i] == 0 || i == seed) continue;
                        int from = Least(cost, distance, x, z, solved);
                        if (from >= distance[i]) continue;
                        distance[i] = from;
                        queue.Enqueue(i, from);
                    }
            }
        while (queue.TryDequeue(out int i, out int d))
        {
            if (d != distance[i]) continue;
            int x = i % w, z = i / w;
            for (int k = 0; k < 8; k++)
            {
                int nx = x + FlowDirections.Dx[k], nz = z + FlowDirections.Dz[k];
                if ((uint)nx >= (uint)w || (uint)nz >= (uint)h) continue;
                int j = nz * w + nx;
                byte c = cost[j];
                if (c == 0 || !solved[ChunkOf(nx, nz)]) continue;
                if ((k & 1) == 1 && (cost[z * w + nx] == 0 || cost[nz * w + x] == 0)) continue;
                int nd = d + FlowIntegrator.StepCost[k] * c;
                if (nd < distance[j]) { distance[j] = nd; queue.Enqueue(j, nd); }
            }
        }
    }

    /// <summary>Takes in the chunks right outside that are not settled any more. False: there are none.</summary>
    bool Widen(ReadOnlySpan<byte> cost, int seed, int[] distance, bool[] solved, bool[] more)
    {
        Array.Clear(more);
        bool any = false;
        for (int cz = 0; cz < Rows; cz++)
            for (int cx = 0; cx < Columns; cx++)
            {
                if (solved[cz * Columns + cx] || !Beside(solved, cx, cz)) continue;
                int x1 = Math.Min(w, (cx + 1) * side), z1 = Math.Min(h, (cz + 1) * side);
                for (int z = cz * side; z < z1 && !more[cz * Columns + cx]; z++)
                    for (int x = cx * side; x < x1; x += z == cz * side || z == z1 - 1 || x == x1 - 1 ? 1 : x1 - 1 - x)
                    {
                        int i = z * w + x;
                        if (!Beside(solved, x, z, cx, cz)) continue;
                        int should = i == seed ? 0 : cost[i] == 0 ? FlowIntegrator.Unreached : Least(cost, distance, x, z, null);
                        if (should == distance[i]) continue;
                        more[cz * Columns + cx] = any = true;
                        break;
                    }
            }
        for (int i = 0; i < more.Length; i++) solved[i] |= more[i];
        return any;
    }
}
