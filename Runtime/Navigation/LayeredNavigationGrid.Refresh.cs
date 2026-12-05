using CodexECS;

namespace CodexEngine.Navigation;

// Raster grids after their raster changes (X3), connectivity labels (X8) and approachability without allocation (X4).
public sealed partial class LayeredNavigationGrid
{
    /// <summary>
    /// Raised by every <see cref="Refresh"/> that changed the grid. Routers built on an older version report
    /// <see cref="LayeredNavigation.Stale"/> and answer no route until rebuilt. Always 0 on grids that are not raster grids.
    /// </summary>
    public int Version{get;private set;}

    private int rasterSeen;
    // Per 12 x 12 tile: the classes whose spans or links changed in this refresh; the tiles touched, ascending.
    private byte[] tileBits;
    private int[] touchedTiles,refreshed;
    private int touchedCount;
    private Action<int,int> refreshRange;
    // Legacy grids: per class, the approachable spans, built once on first use or at Prepare.
    private readonly bool[][] approachable=new bool[MaxProfiles][];

    // Body classes standing on a raster cell: open, and clearance at least the class's radius.
    private static byte RasterOccupancy(NavigationRaster raster,int[] radii,int x,int z)
    {
        if(raster.Blocked(x,z))return 0;
        int clear=raster.Clearance(x,z),mask=0;
        for(int p=0;p<radii.Length;p++)if(clear>=radii[p])mask|=1<<p;
        return (byte)mask;
    }

    // The classes of a raster link: both spans, and for a diagonal both side cells. The slot must lie on the grid.
    private static int RasterMask(byte[] occupancy,int width,int x,int z,int slot)
    {
        int xx=x+slotX[slot],zz=z+slotZ[slot];
        int mask=occupancy[z*width+x]&occupancy[zz*width+xx];
        if(slotX[slot]!=0 && slotZ[slot]!=0)mask&=occupancy[z*width+xx]&occupancy[zz*width+x];
        return mask;
    }

    /// <summary>
    /// Brings a raster grid up to date with its raster's stamps since the last refresh (or <see cref="FromRaster"/>):
    /// the spans and links around the changed cells, then the regions, portals, labels and approachability of the
    /// 12 x 12 tiles whose spans or links changed, per body class (classes on <paramref name="jobs"/> when given). The
    /// result equals a fresh <see cref="FromRaster"/> of the same raster exactly, on any number of threads. Returns the
    /// (tile, class) pairs rebuilt; 0 when nothing changed. Raises <see cref="Version"/> when the grid changed.
    /// <para>Call it from one ordered system, with no queries or jobs on this grid running. Every router of the grid
    /// is <see cref="LayeredNavigation.Stale"/> afterwards and must rebuild its fields. Nothing allocated while every class
    /// stays within its capacity (<see cref="Reserve"/>, <see cref="ReserveWorstCase"/>); past it the tables grow.</para>
    /// </summary>
    public int Refresh(JobScheduler jobs=null)
    {
        if(rasterState==null)throw new InvalidOperationException("Only raster grids (FromRaster) refresh.");
        var raster=Raster;
        if(raster.Version==rasterSeen)return 0;
        bool dirty=raster.DirtySince(rasterSeen,out int x0,out int z0,out int x1,out int z1);
        rasterSeen=raster.Version;
        if(!dirty)return 0;
        int cell=raster.CellUnits,tile=LayeredFlowAtlas.Tile,tilesX=(Width+tile-1)/tile;
        // A class's span changes only where its clearance crossed the class radius: within that radius of a changed cell.
        int grow=radii[^1]/cell+2;
        int ox0=Math.Max(0,x0-grow),oz0=Math.Max(0,z0-grow),ox1=Math.Min(Width-1,x1+grow),oz1=Math.Min(Length-1,z1+grow);
        bool changed=false;
        for(int z=oz0;z<=oz1;z++)
        for(int x=ox0;x<=ox1;x++)
        {
            int node=z*Width+x;
            byte mask=RasterOccupancy(raster,radii,x,z);
            int delta=Occupancy[node]^mask;
            if(delta==0)continue;
            Occupancy[node]=mask;
            tileBits[z/tile*tilesX+x/tile]|=(byte)delta;
            changed=true;
        }
        if(!changed)return 0;
        // Links of the spans next to a changed span (or a changed diagonal side cell).
        int lx0=Math.Max(0,ox0-1),lz0=Math.Max(0,oz0-1),lx1=Math.Min(Width-1,ox1+1),lz1=Math.Min(Length-1,oz1+1);
        for(int z=lz0;z<=lz1;z++)
        for(int x=lx0;x<=lx1;x++)
        {
            int node=z*Width+x,bits=0;
            for(int s=0;s<RasterSlots;s++)
            {
                if((uint)(x+slotX[s])>=(uint)Width || (uint)(z+slotZ[s])>=(uint)Length)continue;
                ref var link=ref Links[node*RasterSlots+s];
                int mask=RasterMask(Occupancy,Width,x,z,s);
                int delta=link.Profiles^mask;
                if(delta==0)continue;
                link=link with {Profiles=(byte)mask,Back=(byte)mask};
                bits|=delta;
            }
            tileBits[z/tile*tilesX+x/tile]|=(byte)bits;
        }
        touchedCount=0;
        for(int tz=lz0/tile;tz<=lz1/tile;tz++)
        for(int tx=lx0/tile;tx<=lx1/tile;tx++)
            if(tileBits[tz*tilesX+tx]!=0)touchedTiles[touchedCount++]=tz*tilesX+tx;
        Version++;
        if(jobs!=null && ProfileCount>1)jobs.Run(ProfileCount,1,refreshRange);
        else RefreshRange(0,ProfileCount);
        int total=0;
        for(int p=0;p<ProfileCount;p++)total+=refreshed[p];
        for(int i=0;i<touchedCount;i++)tileBits[touchedTiles[i]]=0;
        return total;
    }

    private void RefreshRange(int start,int end)
    {
        for(int p=start;p<end;p++)refreshed[p]=rasterState.Atlases[p].Refresh(touchedTiles,touchedCount,tileBits);
    }

    // ---- X12: capacity

    /// <summary>
    /// A raster grid's routing tables for one body class (<see cref="Capacity"/>): the regions and portals it holds
    /// now, how many it holds without allocating, and the proven most it can ever hold on this grid.
    /// </summary>
    public readonly record struct RoutingCapacity(int Regions,int Portals,int RegionCapacity,int PortalCapacity,int MaxRegions,int MaxPortals);

    /// <summary>The routing tables of a body class on a raster grid: counts, capacity and proven bounds.</summary>
    public RoutingCapacity Capacity(int profile)
    {
        var a=RasterAtlas(profile);
        return new(a.SectorCount,a.LivePortals,a.RegionCapacity,a.PortalCapacity,a.MaxRegions,a.MaxPortals);
    }

    /// <summary>
    /// Pre-allocates a body class's routing tables for <paramref name="regions"/> regions and <paramref name="portals"/>
    /// portals in all (each clamped to the class's proven <see cref="RoutingCapacity.MaxRegions"/> and
    /// <see cref="RoutingCapacity.MaxPortals"/>; less than the class holds now changes nothing). While a class stays
    /// within its capacity, <see cref="Refresh"/> and the field builds of routers on this grid allocate nothing, whatever
    /// is stamped; past it they grow the tables again (allocating, still exact). Load-time: call it after
    /// <see cref="FromRaster"/>, with no queries or jobs on the grid; fields built before it grow once at their next build.
    /// </summary>
    public void Reserve(int profile,int regions,int portals)
    {
        if((uint)profile>=(uint)ProfileCount)throw new ArgumentOutOfRangeException(nameof(profile));
        RasterAtlas(profile).Reserve(regions,portals);
    }

    /// <summary>
    /// <see cref="Reserve"/> every class to its proven bounds: afterwards no sequence of stamps and refreshes makes the
    /// grid or its routers' builds allocate. Costs memory (see Docs/Raster-navigation.md, "Capacity").
    /// </summary>
    public void ReserveWorstCase()
    {
        for(int p=0;p<ProfileCount;p++)Reserve(p,int.MaxValue,int.MaxValue);
    }

    // ---- X8: connectivity labels

    private LayeredFlowAtlas RasterAtlas(int profile)=>
        (rasterState??throw new InvalidOperationException("Connectivity labels are kept on raster grids (FromRaster) only.")).Atlases[profile];

    /// <summary>
    /// The connected component of a node for a body class on a raster grid, or -1 where the class does not stand. Every
    /// raster link is two-way, so a component is strongly connected: any two of its nodes route to each other.
    /// Labels count from 0 in order of each component's first region (regions are numbered by 12 x 12 tile, row-major,
    /// then lowest node); a <see cref="Refresh"/> may renumber them.
    /// </summary>
    public int Component(int node,int profile)=>(uint)node<(uint)NodeCount?RasterAtlas(profile).ComponentOf(node):-1;

    /// <summary>Whether a body class routes from node a to node b (and back) on a raster grid.</summary>
    public bool Connected(int a,int b,int profile)
    {
        int c=Component(a,profile);
        return c>=0 && c==Component(b,profile);
    }

    /// <summary>The heaviest component of a class (most nodes; ties to the lowest label), or -1 when it stands nowhere.</summary>
    public int MainComponent(int profile)=>RasterAtlas(profile).Main;

    /// <summary>The number of components of a class.</summary>
    public int ComponentCount(int profile)=>RasterAtlas(profile).LabelCount;

    /// <summary>
    /// The node of <paramref name="component"/> (for the class) whose cell centre lies nearest the target on the ground
    /// plane, searching square rings out from the target's cell up to <paramref name="maxCells"/> rings: the fallback
    /// goal for a target nobody in the component can reach. Ties go to the smallest <c>long</c> squared distance,
    /// then row-major order. Returns -1 (and <paramref name="at"/> default) when none lies within reach. 0 B.
    /// </summary>
    public int NearestConnected(NavPoint target,int profile,int component,int maxCells,out NavPoint at)
    {
        var atlas=RasterAtlas(profile);
        at=default;
        if(component<0)return -1;
        int cell=Units.Cell,mask=1<<profile;
        long tx=NavMath.FloorDiv((long)target.X-Units.OriginX,cell),tz=NavMath.FloorDiv((long)target.Z-Units.OriginZ,cell);
        int best=-1;long bestDistance=long.MaxValue;
        // Rings past the one that covers the whole grid hold nothing.
        long last=Math.Min(maxCells,Math.Max(Math.Max(Math.Abs(tx),Math.Abs(Width-1-tx)),Math.Max(Math.Abs(tz),Math.Abs(Length-1-tz))));
        for(long k=0;k<=last;k++)
        {
            // Every centre on ring k lies at least (k - 1/2) cells from the target.
            if(best>=0 && k>0)
            {
                long gap=(2*k-1)*cell;
                if(gap*gap>4*bestDistance)break;
            }
            long zLo=Math.Max(0,tz-k),zHi=Math.Min(Length-1,tz+k);
            if(tx+k<0 || tx-k>=Width || zLo>zHi)continue;
            for(long z=zLo;z<=zHi;z++)
            {
                if(z==tz-k || z==tz+k)
                {
                    for(long x=Math.Max(0,tx-k);x<=Math.Min(Width-1,tx+k);x++)
                        Nearer(atlas,target,component,mask,(int)x,(int)z,ref best,ref bestDistance);
                    continue;
                }
                if(tx-k>=0)Nearer(atlas,target,component,mask,(int)(tx-k),(int)z,ref best,ref bestDistance);
                if(tx+k<Width)Nearer(atlas,target,component,mask,(int)(tx+k),(int)z,ref best,ref bestDistance);
            }
        }
        if(best>=0)at=CenterOf(best);
        return best;
    }

    private void Nearer(LayeredFlowAtlas atlas,NavPoint target,int component,int mask,int x,int z,ref int best,ref long bestDistance)
    {
        int node=z*Width+x;
        if((Occupancy[node]&mask)==0)return;
        int r=atlas.Region[node];
        if(r<0 || atlas.Label[r]!=component)return;
        int half=Units.Cell>>1;
        long dx=Units.OriginX+(long)x*Units.Cell+half-target.X,dz=Units.OriginZ+(long)z*Units.Cell+half-target.Z;
        long d=dx*dx+dz*dz;
        if(d<bestDistance || d==bestDistance && node<best){bestDistance=d;best=node;}
    }

    // ---- X4: approachability

    /// <summary>
    /// Whether a body class walks to this span from the level's main walkable mass, every gate open: the largest set of
    /// spans that all reach each other, and everything it reaches by walking, climbing or dropping. Raster grids keep
    /// it with their labels (the heaviest component, ties to the lowest label; brought up to date by
    /// <see cref="Refresh"/>); other grids build it once per class on first use or at <see cref="Prepare"/>. 0 B
    /// afterwards; safe from any number of threads.
    /// </summary>
    public bool Approachable(int node,int profile)
    {
        if((uint)node>=(uint)NodeCount)return false;
        if(rasterState!=null)
        {
            var atlas=rasterState.Atlases[profile];
            int r=atlas.Region[node];
            return r>=0 && atlas.Label[r]==atlas.Main;
        }
        var reach=Volatile.Read(ref approachable[profile])??LegacyApproachable(profile);
        return reach[node];
    }

    private bool[] LegacyApproachable(int profile)
    {
        lock(approachable)
        {
            var reach=approachable[profile];
            if(reach==null)Volatile.Write(ref approachable[profile],reach=FindApproachable(profile));
            return reach;
        }
    }

    private bool[] FindApproachable(int profile)
    {
        int count=NodeCount,mask=1<<profile;
        var links=Links;
        // Iterative Tarjan: strongly connected components of the class's links.
        var index=new int[count];Array.Fill(index,-1);
        var low=new int[count];var component=new int[count];var onStack=new bool[count];
        var stack=new int[count];var call=new (int Node,int Next)[count];
        int counter=0,top=0,components=0,largest=-1,largestSize=0;
        for(int root=0;root<count;root++)
        {
            if(index[root]>=0 || (Occupancy[root]&mask)==0)continue;
            int depth=0;call[depth++]=(root,Edges[root]);
            index[root]=low[root]=counter++;stack[top++]=root;onStack[root]=true;
            while(depth>0)
            {
                ref var frame=ref call[depth-1];
                int v=frame.Node;
                if(frame.Next<Edges[v+1])
                {
                    ref readonly var e=ref links[frame.Next++];
                    if((e.Profiles&mask)==0)continue;
                    int w=e.To;
                    if(index[w]<0){index[w]=low[w]=counter++;stack[top++]=w;onStack[w]=true;call[depth++]=(w,Edges[w]);}
                    else if(onStack[w])low[v]=Math.Min(low[v],index[w]);
                    continue;
                }
                if(low[v]==index[v])
                {
                    int size=0,w;
                    do{w=stack[--top];onStack[w]=false;component[w]=components;size++;}while(w!=v);
                    if(size>largestSize){largestSize=size;largest=components;}
                    components++;
                }
                depth--;
                if(depth>0){int parent=call[depth-1].Node;low[parent]=Math.Min(low[parent],low[v]);}
            }
        }
        var reach=new bool[count];
        if(largest<0)return reach;
        int head=0,tail=0;
        for(int n=0;n<count;n++)if(index[n]>=0 && component[n]==largest){reach[n]=true;stack[tail++]=n;}
        while(head<tail)
        {
            int n=stack[head++];
            for(int i=Edges[n];i<Edges[n+1];i++)
            {
                ref readonly var e=ref links[i];
                if((e.Profiles&mask)!=0 && !reach[e.To]){reach[e.To]=true;stack[tail++]=e.To;}
            }
        }
        return reach;
    }
}
