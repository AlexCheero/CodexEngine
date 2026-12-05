namespace CodexEngine.Navigation;

/// <summary>
/// A blocked/open raster of square cells on the X/Z plane, in integer units, with exact disc and swept-disc (capsule)
/// tests against the blocked cells. Cell (cx, cz) covers [OriginX + cx·CellUnits, + CellUnits) by
/// [OriginZ + cz·CellUnits, + CellUnits). Everything outside the raster counts as blocked.
/// <para>
/// A cell is blocked by its terrain byte or by stamps. Each cell keeps a stamp count and the XOR of the stampers'
/// owner keys, so <see cref="Owner"/> names the one stamper of a cell exactly and unstamping is exact. Every cell also
/// keeps its <see cref="Clearance"/>, the exact distance from its centre to the nearest blocked cell, which lets sweeps
/// through open ground skip the exact tests.
/// </para>
/// <para>Queries only read: any number of jobs may run them while nobody stamps. Touching is never a hit for a disc of
/// positive radius; a radius of 0 is a segment, and it hits a blocked cell it touches.</para>
/// </summary>
public sealed class NavigationRaster
{
    /// <summary>Clearance is exact up to this many cells and capped there.</summary>
    public const int ClearanceCapCells=16;

    public readonly int Width,Length,CellUnits,OriginX,OriginZ;
    private readonly byte[] terrain;
    private readonly ushort[] stamps;
    private readonly int[] owners;
    private readonly int[] clearance;
    // Per cell: cells to the nearest blocked cell in its own row (outside counts), capped at ClearanceCapCells + 1.
    private readonly byte[] rowNear;

    /// <summary>Raised by every change to the blocked cells; caches over the raster compare it.</summary>
    public int Version{get;private set;}
    /// <summary>The largest value <see cref="Clearance"/> returns.</summary>
    public int ClearanceCap=>ClearanceCapCells*CellUnits;
    public int CellCount=>Width*Length;

    /// <param name="terrain">One byte per cell, row-major with Z outer; non-zero is blocked.</param>
    public NavigationRaster(int width,int length,int cellUnits,int originX,int originZ,ReadOnlySpan<byte> terrain)
    {
        if(width<=0 || length<=0)throw new ArgumentException("Raster size must be positive.");
        if(cellUnits<2 || (cellUnits&1)!=0)throw new ArgumentException("Cell units must be even and positive, so cell centres are integral.");
        if(terrain.Length!=width*length)throw new ArgumentException("One terrain byte per cell.");
        if((long)width*cellUnits+Math.Abs((long)originX)>1L<<30 || (long)length*cellUnits+Math.Abs((long)originZ)>1L<<30)
            throw new ArgumentException("Raster extent beyond ±2^30 units.");
        Width=width;Length=length;CellUnits=cellUnits;OriginX=originX;OriginZ=originZ;
        this.terrain=terrain.ToArray();
        stamps=new ushort[width*length];owners=new int[width*length];
        clearance=new int[width*length];rowNear=new byte[width*length];
        Recompute(0,0,width-1,length-1);
    }

    // ---- cells

    public bool InRange(int cx,int cz)=>(uint)cx<(uint)Width && (uint)cz<(uint)Length;
    /// <summary>The column of a coordinate (may lie outside the raster).</summary>
    public int CellX(int x)=>(int)NavMath.FloorDiv((long)x-OriginX,CellUnits);
    public int CellZ(int z)=>(int)NavMath.FloorDiv((long)z-OriginZ,CellUnits);
    public int CenterX(int cx)=>OriginX+cx*CellUnits+CellUnits/2;
    public int CenterZ(int cz)=>OriginZ+cz*CellUnits+CellUnits/2;

    public bool Blocked(int cx,int cz)
    {
        if(!InRange(cx,cz))return true;
        int i=cz*Width+cx;
        return terrain[i]!=0 || stamps[i]!=0;
    }
    private bool BlockedAt(int i)=>terrain[i]!=0 || stamps[i]!=0;
    /// <summary>The single stamper of a blocked cell, else 0 (open, terrain, or stamped by more than one).</summary>
    public int Owner(int cx,int cz)
    {
        if(!InRange(cx,cz))return 0;
        int i=cz*Width+cx;
        return terrain[i]==0 && stamps[i]==1?owners[i]:0;
    }
    /// <summary>
    /// The exact distance from the cell's centre to the nearest blocked cell or the raster's outside, floored and capped
    /// at <see cref="ClearanceCap"/>; 0 on a blocked cell or outside.
    /// </summary>
    public int Clearance(int cx,int cz)=>InRange(cx,cz)?clearance[cz*Width+cx]:0;

    // ---- stamps

    /// <summary>
    /// Blocks the cells of a w by h mask (row-major, non-zero = stamped) placed at (cx0, cz0) for a non-zero owner key.
    /// Cells off the raster are ignored. Clearance is brought up to date around the stamp; the cells whose blocked state
    /// changed go to the dirty log (<see cref="DirtySince"/>), which <see cref="LayeredNavigationGrid.Refresh"/> reads.
    /// </summary>
    public void Stamp(int owner,int cx0,int cz0,int w,int h,ReadOnlySpan<byte> mask)=>Apply(owner,cx0,cz0,w,h,mask,true);
    /// <summary>Takes back a <see cref="Stamp"/> of the same owner and mask.</summary>
    public void Unstamp(int owner,int cx0,int cz0,int w,int h,ReadOnlySpan<byte> mask)=>Apply(owner,cx0,cz0,w,h,mask,false);

    private void Apply(int owner,int cx0,int cz0,int w,int h,ReadOnlySpan<byte> mask,bool add)
    {
        if(owner==0)throw new ArgumentException("Owner keys are non-zero.");
        if(w<0 || h<0 || mask.Length<w*h)throw new ArgumentException("The mask is smaller than w by h.");
        int x0=Math.Max(0,cx0),z0=Math.Max(0,cz0),x1=Math.Min(Width-1,cx0+w-1),z1=Math.Min(Length-1,cz0+h-1);
        if(x0>x1 || z0>z1)return;
        // The cells whose blocked state flips: the dirty rectangle of this change.
        int dx0=int.MaxValue,dz0=int.MaxValue,dx1=-1,dz1=-1;
        for(int z=z0;z<=z1;z++)
        for(int x=x0;x<=x1;x++)
        {
            if(mask[(z-cz0)*w+x-cx0]==0)continue;
            int i=z*Width+x;
            if(terrain[i]==0 && stamps[i]==(add?0:1))
            {
                dx0=Math.Min(dx0,x);dz0=Math.Min(dz0,z);dx1=Math.Max(dx1,x);dz1=Math.Max(dz1,z);
            }
            if(add)
            {
                if(stamps[i]==ushort.MaxValue)throw new InvalidOperationException("Too many stamps on one cell.");
                stamps[i]++;
            }
            else
            {
                if(stamps[i]==0)throw new InvalidOperationException("Unstamping a cell that holds no stamp.");
                stamps[i]--;
            }
            owners[i]^=owner;
        }
        Version++;
        if(dx1>=0)LogDirty(dx0,dz0,dx1,dz1);
        Recompute(x0,z0,x1,z1);
    }

    // ---- the dirty log: for each change of blocked cells, the version it made and the cells' bounding rectangle.
    // When full, the two oldest entries merge (their union, the newer version), so an old reader gets a superset.

    private const int DirtyLogSize=32;
    private readonly int[] dirtyVersion=new int[DirtyLogSize];
    private readonly int[] dirtyRect=new int[DirtyLogSize*4];
    private int dirtyCount;

    private void LogDirty(int x0,int z0,int x1,int z1)
    {
        if(dirtyCount==DirtyLogSize)
        {
            dirtyRect[4]=Math.Min(dirtyRect[0],dirtyRect[4]);dirtyRect[5]=Math.Min(dirtyRect[1],dirtyRect[5]);
            dirtyRect[6]=Math.Max(dirtyRect[2],dirtyRect[6]);dirtyRect[7]=Math.Max(dirtyRect[3],dirtyRect[7]);
            Array.Copy(dirtyVersion,1,dirtyVersion,0,DirtyLogSize-1);
            Array.Copy(dirtyRect,4,dirtyRect,0,(DirtyLogSize-1)*4);
            dirtyCount--;
        }
        dirtyVersion[dirtyCount]=Version;
        dirtyRect[dirtyCount*4]=x0;dirtyRect[dirtyCount*4+1]=z0;dirtyRect[dirtyCount*4+2]=x1;dirtyRect[dirtyCount*4+3]=z1;
        dirtyCount++;
    }

    /// <summary>
    /// The cells whose blocked state changed after <paramref name="version"/> (a <see cref="Version"/> read earlier):
    /// false when none did; else a rectangle of cells (inclusive) holding every one of them, at most a little larger
    /// for readers more than 32 changes behind. Grids built from the raster use it to refresh. 0 B.
    /// </summary>
    public bool DirtySince(int version,out int x0,out int z0,out int x1,out int z1)
    {
        x0=z0=int.MaxValue;x1=z1=-1;
        for(int i=dirtyCount-1;i>=0 && dirtyVersion[i]-version>0;i--)
        {
            x0=Math.Min(x0,dirtyRect[i*4]);z0=Math.Min(z0,dirtyRect[i*4+1]);
            x1=Math.Max(x1,dirtyRect[i*4+2]);z1=Math.Max(z1,dirtyRect[i*4+3]);
        }
        if(x1>=0)return true;
        x0=z0=0;
        return false;
    }

    // Row distances in the changed rows, clearance wherever it can see them.
    private void Recompute(int x0,int z0,int x1,int z1)
    {
        const int cap=ClearanceCapCells+1;
        for(int z=z0;z<=z1;z++)
        {
            int row=z*Width,near=0; // the outside starts one cell left of column 0
            for(int x=0;x<Width;x++)
            {
                near=BlockedAt(row+x)?0:Math.Min(cap,near+1);
                rowNear[row+x]=(byte)near;
            }
            near=0;
            for(int x=Width-1;x>=0;x--)
            {
                near=BlockedAt(row+x)?0:Math.Min(cap,near+1);
                if(near<rowNear[row+x])rowNear[row+x]=(byte)near;
            }
        }
        int cx0=Math.Max(0,x0-ClearanceCapCells),cx1=Math.Min(Width-1,x1+ClearanceCapCells);
        int cz0=Math.Max(0,z0-ClearanceCapCells),cz1=Math.Min(Length-1,z1+ClearanceCapCells);
        for(int z=cz0;z<=cz1;z++)
        for(int x=cx0;x<=cx1;x++)clearance[z*Width+x]=ComputeClearance(x,z);
    }

    private int ComputeClearance(int x,int z)
    {
        long c=CellUnits;
        // Four times the squared distance, so half-cell offsets stay integral: (u·c)² + (v·c)² with u, v odd or 0.
        long Edge(long cells)=>(2*cells+1)*c*((2*cells+1)*c);
        long best=Math.Min(Math.Min(Edge(x),Edge(Width-1-x)),Math.Min(Edge(z),Edge(Length-1-z)));
        for(int k=0;k<=ClearanceCapCells;k++)
        {
            long v=k==0?0:(2*k-1)*c;
            if(v*v>=best)break;
            for(int side=0;side<2;side++)
            {
                if(k==0 && side==1)break;
                int row=side==0?z+k:z-k;
                if((uint)row>=(uint)Length)continue;
                int a=rowNear[row*Width+x];
                if(a>ClearanceCapCells)continue;
                long u=a==0?0:(2*a-1)*c;
                best=Math.Min(best,u*u+v*v);
            }
        }
        long d=(long)NavMath.Isqrt((ulong)best)>>1;
        return (int)Math.Min(d,ClearanceCap);
    }

    // ---- exact disc and capsule tests

    /// <summary>
    /// Whether the disc of a radius swept from a to b (a capsule) hits the closed box [l, r] x [t, d]: its distance to
    /// the box is below the radius. Touching is not a hit, except for radius 0, where touching the box is a hit.
    /// </summary>
    public static bool CapsuleHitsBox(int ax,int ay,int bx,int by,int l,int t,int r,int d,int radius)
    {
        long radiusSq=(long)radius*radius;
        if(Inside(ax,ay,l,t,r,d,radiusSq) || Inside(bx,by,l,t,r,d,radiusSq))return true;
        long vx=(long)bx-ax,vy=(long)by-ay;
        long length=vx*vx+vy*vy;
        if(length==0)return radius==0 && ax>=l && ax<=r && ay>=t && ay<=d;
        // A segment missing the box comes closest to it at an endpoint or at the projection of a box corner.
        long minCross=long.MaxValue,maxCross=long.MinValue;
        for(int i=0;i<4;i++)
        {
            long cx=(i&1)==0?l:r,cy=(i&2)==0?t:d;
            long dx=cx-ax,dy=cy-ay;
            long dot=dx*vx+dy*vy,cross=dx*vy-dy*vx;
            minCross=Math.Min(minCross,cross);maxCross=Math.Max(maxCross,cross);
            if(dot>0 && dot<length && (Int128)Math.Abs(cross)*Math.Abs(cross)<(Int128)radiusSq*length)return true;
        }
        // Separating axes: the segment's normal and the box's two axes.
        return minCross<=0 && maxCross>=0 && Math.Max(ax,bx)>=l && Math.Min(ax,bx)<=r && Math.Max(ay,by)>=t && Math.Min(ay,by)<=d;
    }

    private static bool Inside(long px,long py,long l,long t,long r,long d,long radiusSq)
    {
        long x=Math.Max(Math.Max(l-px,px-r),0),y=Math.Max(Math.Max(t-py,py-d),0);
        return x*x+y*y<radiusSq;
    }

    /// <summary>A body of the radius stands at the point: its disc touches no blocked cell (see the class notes).</summary>
    public bool DiscClear(int x,int z,int radius)=>ClearSweep(x,z,x,z,radius);

    /// <summary>
    /// The disc of the radius swept from a to b touches no blocked cell, leaving out the cells whose single
    /// <see cref="Owner"/> is <paramref name="ignoredOwner"/> (0 leaves out none). Exact; 0 B; safe from any number of jobs.
    /// </summary>
    public bool ClearSweep(int ax,int az,int bx,int bz,int radius,int ignoredOwner=0)=>Sweep(ax,az,bx,bz,radius,ignoredOwner,true);

    internal bool Sweep(int ax,int az,int bx,int bz,int radius,int ignoredOwner,bool fast)
    {
        if(radius<0)radius=0;
        // The outside: both ends far enough inside the (convex) raster rectangle.
        long margin=Math.Max(radius,1),left=OriginX,right=OriginX+(long)Width*CellUnits,top=OriginZ,bottom=OriginZ+(long)Length*CellUnits;
        if(ax-left<margin || right-ax<margin || az-top<margin || bottom-az<margin ||
           bx-left<margin || right-bx<margin || bz-top<margin || bottom-bz<margin)return false;
        long dx=(long)bx-ax,dz=(long)bz-az;
        long span=Math.Max(Math.Abs(dx),Math.Abs(dz));
        int pieces=(int)Math.Max(1,(span+CellUnits-1)/CellUnits);
        long px=ax,pz=az;
        int grow=radius+1,c=CellUnits;
        for(int i=1;i<=pieces;i++)
        {
            long qx=ax+dx*i/pieces,qz=az+dz*i/pieces;
            if(fast)
            {
                // Open ground: the cell under the piece's middle sees nothing blocked within the radius plus the
                // farthest end of the piece (and a unit for the rounded ends), so the piece's capsule is clear.
                int cx=CellX((int)((px+qx)>>1)),cz=CellZ((int)((pz+qz)>>1));
                if(InRange(cx,cz))
                {
                    long spare=clearance[cz*Width+cx]-Math.Max(radius,1)-1; // radius 0 must not even touch
                    long ex=CenterX(cx),ez=CenterZ(cz);
                    long far=Math.Max((px-ex)*(px-ex)+(pz-ez)*(pz-ez),(qx-ex)*(qx-ex)+(qz-ez)*(qz-ez));
                    if(spare>0 && spare*spare>=far){px=qx;pz=qz;continue;}
                }
            }
            // Every cell the piece's box grown by the radius (and a unit of rounding) reaches, against the whole segment.
            int x0=Math.Max(0,CellX((int)(Math.Min(px,qx)-grow))),x1=Math.Min(Width-1,CellX((int)(Math.Max(px,qx)+grow)));
            int z0=Math.Max(0,CellZ((int)(Math.Min(pz,qz)-grow))),z1=Math.Min(Length-1,CellZ((int)(Math.Max(pz,qz)+grow)));
            for(int z=z0;z<=z1;z++)
            {
                int row=z*Width,boxTop=OriginZ+z*c;
                for(int x=x0;x<=x1;x++)
                {
                    int cell=row+x;
                    if(terrain[cell]==0)
                    {
                        if(stamps[cell]==0)continue;
                        if(ignoredOwner!=0 && stamps[cell]==1 && owners[cell]==ignoredOwner)continue;
                    }
                    int boxLeft=OriginX+x*c;
                    if(CapsuleHitsBox(ax,az,bx,bz,boxLeft,boxTop,boxLeft+c,boxTop+c,radius))return false;
                }
            }
            px=qx;pz=qz;
        }
        return true;
    }

    /// <summary>
    /// How much of the sweep from a toward b is clear, in 1024ths: the largest k for which the sweep from a to
    /// a + (b - a)·k / 1024 (truncated) is clear. 1024 when the whole sweep is clear; 0 when only the start or not even
    /// it is (test the start with <see cref="DiscClear"/>).
    /// </summary>
    public int SweepLimit(int ax,int az,int bx,int bz,int radius,int ignoredOwner=0)
    {
        if(ClearSweep(ax,az,bx,bz,radius,ignoredOwner))return 1024;
        long dx=(long)bx-ax,dz=(long)bz-az;
        int lo=0,hi=1024;
        while(hi-lo>1)
        {
            int mid=(lo+hi)>>1;
            if(ClearSweep(ax,az,(int)(ax+dx*mid/1024),(int)(az+dz*mid/1024),radius,ignoredOwner))lo=mid;
            else hi=mid;
        }
        return lo;
    }
}
