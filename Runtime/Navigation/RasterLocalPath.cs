namespace CodexEngine.Navigation;

/// <summary>
/// A short local path on a <see cref="NavigationRaster"/> for a body of a radius, bounded to a square window of cells
/// around its start: the step a body takes round a nearby obstruction toward a place a few metres away (a member walking
/// back to its rest place, the last metres to a berth) without building a flow field. Octile costs (10 along an axis, 14
/// diagonally; no corner cutting) over the cells whose centre the body's disc can stand on, edges taken only where the
/// body sweeps clear from centre to centre; the answer is the farthest point of the path, the goal itself included, that
/// the body reaches from where it stands in one clear sweep. Integer and deterministic (ties by cell index); one instance
/// per thread (it owns its scratch, sized once for the largest window); 0 B per query.
/// </summary>
public sealed class RasterLocalPath
{
    private const int Axis=10,Diagonal=14;
    private static readonly int[] StepX={1,-1,0,0,1,-1,1,-1},StepZ={0,0,1,-1,1,1,-1,-1};
    private readonly int maxHalf,side;
    private readonly int[] cost,parent,stamp,heap;
    private readonly long[] heapKey;
    private int heapCount,generation;

    /// <param name="maxHalfCells">The largest window half-width a query may ask for (a window is 2·half + 1 cells wide), 1 to 511.</param>
    public RasterLocalPath(int maxHalfCells)
    {
        if(maxHalfCells<1 || maxHalfCells>511)throw new ArgumentOutOfRangeException(nameof(maxHalfCells));
        maxHalf=maxHalfCells;side=2*maxHalfCells+1;
        int n=side*side;
        cost=new int[n];parent=new int[n];stamp=new int[n];heap=new int[n*8+1];heapKey=new long[n*8+1];
    }

    /// <summary>
    /// The next point for a body of <paramref name="radius"/> at (x, z) walking to (gx, gz) inside a window of
    /// <paramref name="halfCells"/> cells round its cell (at most the constructor's). False when the goal lies outside the
    /// window, the body cannot stand at its start cell's centre nor sweep to it, or no path inside the window reaches a cell
    /// from which the goal is swept to. A straight clear sweep to the goal answers the goal at once.
    /// </summary>
    public bool Step(NavigationRaster raster,int x,int z,int gx,int gz,int radius,int halfCells,out int tx,out int tz)
    {
        tx=x;tz=z;
        if(raster.ClearSweep(x,z,gx,gz,radius)){tx=gx;tz=gz;return true;}
        int half=Math.Min(Math.Max(1,halfCells),maxHalf);
        int scx=raster.CellX(x),scz=raster.CellZ(z),gcx=raster.CellX(gx),gcz=raster.CellZ(gz);
        if(Math.Abs(gcx-scx)>half || Math.Abs(gcz-scz)>half)return false;
        int ox=scx-half,oz=scz-half,w=2*half+1;
        if(++generation==int.MaxValue){Array.Clear(stamp);generation=1;}
        heapCount=0;
        // The start: its own cell's centre when the body reaches it (an off-centre start may need it first).
        int sx=raster.CenterX(scx),sz=raster.CenterZ(scz);
        if(!raster.ClearSweep(x,z,sx,sz,radius))return false;
        int startLocal=half*w+half;
        Visit(startLocal,0,-1);
        Push(startLocal,0);
        int found=-1;
        while(heapCount>0)
        {
            int local=Pop(out long key);
            int c=(int)(key>>20);
            if(c!=cost[local])continue;
            int cx=ox+local%w,cz=oz+local/w;
            int px=raster.CenterX(cx),pz=raster.CenterZ(cz);
            if(raster.ClearSweep(px,pz,gx,gz,radius)){found=local;break;}
            for(int d=0;d<8;d++)
            {
                int nx=cx+StepX[d],nz=cz+StepZ[d];
                int lx=nx-ox,lz=nz-oz;
                if((uint)lx>=(uint)w || (uint)lz>=(uint)w || !raster.InRange(nx,nz))continue;
                int next=lz*w+lx,nc=c+(d<4?Axis:Diagonal);
                if(stamp[next]==generation && cost[next]<=nc)continue;
                int qx=raster.CenterX(nx),qz=raster.CenterZ(nz);
                if(d>=4 && (raster.Blocked(cx+StepX[d],cz) || raster.Blocked(cx,cz+StepZ[d])))continue;
                if(!raster.DiscClear(qx,qz,radius) || !raster.ClearSweep(px,pz,qx,qz,radius))continue;
                Visit(next,nc,local);
                Push(next,nc);
            }
        }
        if(found<0)return false;
        // The farthest point of the path the body sweeps to straight from where it stands: the goal, else the path's
        // cells from the goal end back toward the start.
        for(int local=found;local>=0;local=parent[local])
        {
            int qx=raster.CenterX(ox+local%w),qz=raster.CenterZ(oz+local/w);
            if(raster.ClearSweep(x,z,qx,qz,radius)){tx=qx;tz=qz;return true;}
        }
        return false;
    }

    private void Visit(int local,int c,int from){stamp[local]=generation;cost[local]=c;parent[local]=from;}

    // A binary heap keyed by (cost << 20 | cell), so equal costs pop by cell index.
    private void Push(int local,int c)
    {
        long key=((long)c<<20)|(uint)local;
        int i=heapCount++;
        while(i>0)
        {
            int p=(i-1)>>1;
            if(heapKey[p]<=key)break;
            heapKey[i]=heapKey[p];heap[i]=heap[p];i=p;
        }
        heapKey[i]=key;heap[i]=local;
    }

    private int Pop(out long key)
    {
        int top=heap[0];key=heapKey[0];
        long last=heapKey[--heapCount];int lastLocal=heap[heapCount];
        int i=0;
        while(true)
        {
            int l=2*i+1;
            if(l>=heapCount)break;
            int r=l+1,m=r<heapCount && heapKey[r]<heapKey[l]?r:l;
            if(heapKey[m]>=last)break;
            heapKey[i]=heapKey[m];heap[i]=heap[m];i=m;
        }
        heapKey[i]=last;heap[i]=lastLocal;
        return top;
    }
}
