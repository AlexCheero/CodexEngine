using System.Numerics;

namespace CodexEngine.Navigation;

// Regions are connected components within 12x12 X/Z tiles, separated by body class
// and storey. A portal groups all legal crossings from one region to its neighbor.
// Regions join only over two-way links. A one-way link (a drop off a ledge) is always
// a portal or a link inside one region, and integration follows it against its direction.
// Moving the target a cell only reintegrates its own region. Leaving that region
// also updates the much smaller portal graph. Each local portal flow is immutable.
internal sealed partial class LayeredFlowAtlas
{
    internal const int Tile=12;
    internal readonly LayeredNavigationGrid Grid;
    internal readonly LayeredNavigationGrid.Link[] Links;
    internal readonly int Mask;
    internal readonly int[] Region,Local;
    // One-way links into each span for this class: InFrom[InStart[n]..InStart[n+1]) with their costs.
    private readonly int[] inStart,inFrom;
    private readonly int[] inCost;
    // Sectors[0..SectorCount) are the regions; a raster atlas keeps spare capacity past the count.
    internal Sector[] Sectors;
    internal int SectorCount;
    internal readonly int Largest;
    internal sealed class Sector(int[] nodes)
    {
        // The region id: its index in Sectors (a raster refresh renumbers it).
        internal int Id;
        // Nodes[First..First+Count) in flood order. Legacy atlases: an array per region (First 0). Raster atlases (X12):
        // one array per class, 144 slots per tile; First is the tile's block plus the region's offset in its tile, which
        // also places the region in a field's page slab.
        internal readonly int[] Nodes=nodes;
        internal int First;
        internal int Count=nodes.Length;
        // Exits[ExitStart..ExitStart+ExitCount); raster atlases: one array per class, TilePortals slots per tile.
        internal Portal[] Exits;
        internal int ExitStart,ExitCount;
        // Portals of neighbouring regions that lead here, in the order of this region's own exits back to them,
        // then those with no way back: Entrances[EntranceStart..EntranceStart+EntranceCount), laid out as the exits.
        internal Portal[] Entrances;
        internal int EntranceStart,EntranceCount;
        internal Vector3 Center;
        // Raster grids: sums of column x, column z and floor units, for an exact integer centre distance.
        internal long SumX,SumZ,SumH;
        // Raster grids: the exits' portal ids, beside the exits (ExitIndex[ExitStart + j] is exit j's).
        internal int[] ExitIndex;
        internal int Node(int i)=>Nodes[First+i];
        internal Portal Exit(int j)=>Exits[ExitStart+j];
        internal Portal Entrance(int i)=>Entrances[EntranceStart+i];
        internal int ExitId(int j)=>ExitIndex[ExitStart+j];
    }
    // Portals name their regions by object, so renumbering regions only touches the sectors.
    internal sealed class Portal(Sector target,int size)
    {
        internal Sector Target=target,Source;
        internal int To=>Target.Id;
        internal int From=>Source.Id;
        internal readonly int[] Next=new int[size];
        internal readonly int[] Distance=new int[size];
        internal int TransitCost;
        internal Portal Reverse;
        // Raster atlases: the portal's id among the atlas's portals (kept in the pool), its run along the tile edge,
        // and the nodes its crossings land on in the target region (Lands[0..LandCount)); its relaxations in a field's
        // Dijkstra are in LayeredFlowAtlas.Relax.
        internal int Run,Index;
        internal int[] Lands;
        internal int LandCount;
    }

    internal LayeredFlowAtlas(LayeredNavigationGrid grid,LayeredNavigationGrid.Link[] links,int profile)
    {
        Grid=grid;Links=links;Mask=1<<profile;
        int width=grid.Width;float cellSize=grid.CellSize;
        int count=grid.NodeCount;
        Region=new int[count];Array.Fill(Region,-1);
        Local=new int[count];
        inStart=new int[count+1];
        for(int node=0;node<count;node++)
        for(int e=grid.Edges[node];e<grid.Edges[node+1];e++)
            if((links[e].Profiles&~links[e].Back&Mask)!=0)inStart[links[e].To+1]++;
        for(int node=0;node<count;node++)inStart[node+1]+=inStart[node];
        inFrom=new int[inStart[count]];inCost=new int[inStart[count]];
        var fill=inStart[..count];
        for(int node=0;node<count;node++)
        for(int e=grid.Edges[node];e<grid.Edges[node+1];e++)
            if((links[e].Profiles&~links[e].Back&Mask)!=0){int at=fill[links[e].To]++;inFrom[at]=node;inCost[at]=links[e].ForwardCost;}
        var queue=new int[count];List<Sector> sectors=[];
        for(int seed=0;seed<count;seed++)
        {
            if(Region[seed]>=0 || (grid.Occupancy[seed]&Mask)==0)continue;
            int tileX=grid.Column[seed]%width/Tile,tileZ=grid.Column[seed]/width/Tile;
            int head=0,tail=1,region=sectors.Count;
            Region[seed]=region;queue[0]=seed;
            Vector3 center=default;
            bool integral=grid.Raster!=null;
            long sumX=0,sumZ=0,sumH=0;
            while(head<tail)
            {
                int node=queue[head];Local[node]=head++;
                int column=grid.Column[node];
                if(integral){sumX+=column%width;sumZ+=column/width;sumH+=grid.FloorUnit[node];}
                else center+=new Vector3(column%width,grid.Floors[node]/cellSize,column/width);
                for(int e=grid.Edges[node];e<grid.Edges[node+1];e++)
                {
                    ref readonly var edge=ref links[e];
                    int to=edge.To,c=grid.Column[to];
                    if((edge.Profiles&edge.Back&Mask)==0 || Region[to]>=0 || c%width/Tile!=tileX || c/width/Tile!=tileZ)continue;
                    Region[to]=region;queue[tail++]=to;
                }
            }
            sectors.Add(new(queue.AsSpan(0,tail).ToArray()){Id=region,Center=integral?default:center/tail,SumX=sumX,SumZ=sumZ,SumH=sumH});
            Largest=Math.Max(Largest,tail);
        }
        Sectors=sectors.ToArray();SectorCount=Sectors.Length;
        Dictionary<int,Portal> exits=[];
        var frontier=new PriorityQueue<int,int>();
        for(int region=0;region<Sectors.Length;region++)
        {
            var sector=Sectors[region];exits.Clear();
            foreach(int node in sector.Nodes)
            for(int e=grid.Edges[node];e<grid.Edges[node+1];e++)
            {
                ref readonly var edge=ref links[e];
                if((edge.Profiles&Mask)==0)continue;
                int other=Region[edge.To];
                if(other==region)continue;
                if(!exits.TryGetValue(other,out var portal))
                {
                    exits.Add(other,portal=new(Sectors[other],sector.Nodes.Length){Source=sector});
                    Array.Fill(portal.Distance,int.MaxValue);
                }
                // Pick a downhill crossing before a climb when both reach this neighbor.
                int local=Local[node];
                int crossing=edge.ForwardCost;
                if(crossing<portal.Distance[local]){portal.Distance[local]=crossing;portal.Next[local]=edge.To;}
            }
            sector.Exits=exits.Values.ToArray();sector.ExitCount=sector.Exits.Length;
            foreach(var portal in sector.Exits)
            {
                int cheapest=int.MaxValue;
                for(int i=0;i<sector.Nodes.Length;i++){
                    int distance=portal.Distance[i];if(distance==int.MaxValue)continue;
                    frontier.Enqueue(sector.Nodes[i],distance);cheapest=Math.Min(cheapest,distance);
                }
                portal.TransitCost=cheapest+(grid.Raster!=null?TenCentreDistance(sector,Sectors[portal.To],grid.Units.Cell)
                    :(int)(10*Vector3.Distance(sector.Center,Sectors[portal.To].Center)));
                Integrate(region,portal.Next,portal.Distance,frontier);
            }
        }
        for(int r=0;r<Sectors.Length;r++)
        foreach(var portal in Sectors[r].Exits)
        foreach(var reverse in Sectors[portal.To].Exits)
            if(reverse.To==r){portal.Reverse=reverse;break;}
        var entrances=new List<Portal>[Sectors.Length];
        for(int r=0;r<Sectors.Length;r++)
        {
            var list=entrances[r]=[];
            foreach(var exit in Sectors[r].Exits)if(exit.Reverse!=null)list.Add(exit.Reverse);
        }
        for(int r=0;r<Sectors.Length;r++)
        foreach(var portal in Sectors[r].Exits)
            if(portal.Reverse==null)entrances[portal.To].Add(portal);
        for(int r=0;r<Sectors.Length;r++){Sectors[r].Entrances=entrances[r].ToArray();Sectors[r].EntranceCount=Sectors[r].Entrances.Length;}
    }

    // floor(10 · the distance between two regions' mean centres, in cells, floors scaled by the cell size), exactly.
    private static int TenCentreDistance(Sector a,Sector b,int cell)
    {
        long na=a.Count,nb=b.Count;
        Int128 dx=(Int128)a.SumX*nb-(Int128)b.SumX*na,dz=(Int128)a.SumZ*nb-(Int128)b.SumZ*na,dh=(Int128)a.SumH*nb-(Int128)b.SumH*na;
        var sum=(UInt128)(100*((dx*dx+dz*dz)*cell*cell+dh*dh));
        return (int)(NavMath.Isqrt(sum)/(ulong)(na*nb*cell));
    }

    internal void Integrate(int region,int[] next,int[] distances,PriorityQueue<int,int> frontier)
    {
        while(frontier.TryDequeue(out int node,out int cost))
        {
            if(distances[Local[node]]!=cost)continue;
            for(int e=Grid.Edges[node];e<Grid.Edges[node+1];e++)
            {
                ref readonly var edge=ref Links[e];int to=edge.To;
                if((edge.Profiles&edge.Back&Mask)==0 || Region[to]!=region)continue;
                int at=Local[to],d=cost+edge.ReverseCost;
                if(d>=distances[at])continue;
                distances[at]=d;next[at]=node;frontier.Enqueue(to,d);
            }
            // Spans that only drop onto this one.
            for(int i=inStart[node];i<inStart[node+1];i++)
            {
                int from=inFrom[i];
                if(Region[from]!=region)continue;
                int at=Local[from],d=cost+inCost[i];
                if(d>=distances[at])continue;
                distances[at]=d;next[at]=node;frontier.Enqueue(from,d);
            }
        }
    }
}

// The route of one body class toward one goal span: a local flow inside the goal's region and
// precomputed portal flows everywhere else.
//
// Legacy atlases cost the region graph by centre distances, and every node of a region takes its region's one exit.
// Raster atlases (X11) cost each exit by what lies beyond it: its F bounds the base potential of every node it lands
// on, where a node's base potential is the least over its region's exits of the flow distance plus F (and its exact
// cost within the window of tiles around the goal). A node takes the least of its base potential and, on a tile's
// edge, a step across onto a neighbour's base potential. Because F never undercuts a landing, the potential falls by
// at least the link cost on every step, so a descent always arrives.
internal sealed class LayeredFlowField(LayeredFlowAtlas atlas)
{
    internal int Goal=-2;
    private int region=-2;
    // The grid version the field was built on: a raster grid's Refresh changes the atlas in place, and a field built
    // before it answers no route until it is built again.
    private int builtVersion=-1;
    private int[] remaining=new int[atlas.Raster?0:atlas.Sectors.Length];
    private LayeredFlowAtlas.Portal[] exits=new LayeredFlowAtlas.Portal[atlas.Raster?0:atlas.Sectors.Length];
    // The local flow: over the goal's region, or on a raster atlas over the window of tiles within Reach of the goal's
    // tile (indexed by cell in the window).
    private const int Reach=1,Window=(2*Reach+1)*LayeredFlowAtlas.Tile;
    private readonly int[] localNext=new int[atlas.Raster?Window*Window:atlas.Largest],localCost=new int[atlas.Raster?Window*Window:atlas.Largest];
    private int windowX,windowZ,windowW,windowL,goalLabel=-1;
    // The heap: a raster window with a link of LinkRing or more takes it (sized for the window: every span once plus a
    // push per link); legacy atlases grow it.
    private readonly PriorityQueue<int,int> queue=new(atlas.Raster && atlas.MaxLinkCost>=LinkRing?WindowEntries:0);
    // Raster atlases (X12): F per portal id (LayeredFlowAtlas.PortalIds); each node's step (PageOf) in a slab of one
    // 144-byte block per tile (region r's page at Sectors[r].First), a page filled on first query and marked by the
    // build's stamp in filled[r]. All sized to the atlas's capacity: a build allocates only after it grew.
    private int[] beyond=new int[atlas.Raster?atlas.PortalIds:0];
    private readonly byte[] slab=new byte[atlas.Raster?atlas.TilesX*atlas.TilesZ*LayeredFlowAtlas.Tile*LayeredFlowAtlas.Tile:0];
    private byte[] filled=new byte[atlas.Raster?atlas.Sectors.Length:0];
    private int fillStamp;

    internal bool Current=>builtVersion==atlas.Grid.Version;
    internal bool ChangesRegion(int goal)=>goal>=0 && (region!=atlas.Region[goal] || !Current || atlas.Raster);

    internal void Build(int goal)
    {
        Goal=goal;
        if(!Current)
        {
            builtVersion=atlas.Grid.Version;region=-2;
            // Only a raster atlas grows, and only when a refresh made more regions than it had room for.
            if(!atlas.Raster && remaining.Length<atlas.Sectors.Length)
            {
                remaining=new int[atlas.Sectors.Length];
                exits=new LayeredFlowAtlas.Portal[atlas.Sectors.Length];
            }
        }
        if(atlas.Raster)ResetPages();
        if(goal<0){region=-1;return;}
        int target=atlas.Region[goal];
        if(atlas.Raster)
        {
            region=target;goalLabel=atlas.Label[target];
            LocalWindow(goal);
            BuildPortals();
            return;
        }
        if(region!=target)
        {
            region=target;Array.Fill(remaining,int.MaxValue,0,atlas.SectorCount);
            remaining[region]=0;queue.Enqueue(region,0);
            while(queue.TryDequeue(out int sector,out int cost))
            {
                if(cost!=remaining[sector])continue;
                var into=atlas.Sectors[sector];
                for(int i=0;i<into.EntranceCount;i++)
                {
                    var incoming=into.Entrance(i);
                    int neighbor=incoming.From;
                    int d=cost+incoming.TransitCost;
                    if(d>=remaining[neighbor])continue;
                    remaining[neighbor]=d;exits[neighbor]=incoming;queue.Enqueue(neighbor,d);
                }
            }
        }
        Array.Fill(localCost,int.MaxValue,0,atlas.Sectors[region].Count);
        int local=atlas.Local[goal];
        localCost[local]=0;localNext[local]=goal;queue.Enqueue(goal,0);
        atlas.Integrate(region,localNext,localCost,queue);
    }

    // ---- raster atlases

    // Pages filled by the last build go: a new stamp (the marks are cleared once every 255 builds). The arrays grow
    // only when the atlas's capacity did (a Reserve, or a refresh past it). Portal ids rise one portal at a time past the
    // capacity, so beyond doubles at least (as the atlas's own tables do): a grid that is not reserved does not leave an array behind per portal.
    private void ResetPages()
    {
        if(beyond.Length<atlas.PortalIds)beyond=new int[Math.Max(atlas.PortalIds,beyond.Length*2)];
        if(filled.Length<atlas.Sectors.Length)filled=new byte[atlas.Sectors.Length];
        if(++fillStamp>byte.MaxValue){Array.Clear(filled);fillStamp=1;}
    }

    // The exact flow over the tiles within Reach of the goal's tile, over every link of the class inside the window: on
    // a bucket ring while every link costs less than LinkRing, else (a steep link met) again on the heap. Either way
    // the choice depends only on the window, so equal grids give equal fields.
    private void LocalWindow(int goal)
    {
        const int Tile=LayeredFlowAtlas.Tile;
        var grid=atlas.Grid;
        int width=grid.Width,gx=goal%width/Tile,gz=goal/width/Tile;
        int tx0=Math.Max(0,gx-Reach),tz0=Math.Max(0,gz-Reach);
        int tx1=Math.Min(atlas.TilesX-1,gx+Reach),tz1=Math.Min(atlas.TilesZ-1,gz+Reach);
        windowX=tx0*Tile;windowZ=tz0*Tile;
        windowW=Math.Min(width,(tx1+1)*Tile)-windowX;windowL=Math.Min(grid.Length,(tz1+1)*Tile)-windowZ;
        if(!WindowOnRing(goal))WindowOnHeap(goal);
    }

    private const int LinkRing=256;

    private bool WindowOnRing(int goal)
    {
        var scratch=Scratch.Get();
        var head=scratch.Head;
        Array.Fill(head,-1,0,LinkRing);
        Array.Fill(localCost,int.MaxValue,0,Window*Window);
        int at=WindowIndex(goal);
        localCost[at]=0;localNext[at]=goal;
        int entries=0,pending=1;
        scratch.Node[0]=goal;scratch.Link[0]=-1;head[0]=entries++;
        var links=atlas.Links;var edges=atlas.Grid.Edges;var regionOf=atlas.Region;
        for(int cost=0;pending>0;cost++)
        {
            int b=cost&(LinkRing-1);
            while(head[b]>=0)
            {
                int entry=head[b];
                head[b]=scratch.Link[entry];pending--;
                int node=scratch.Node[entry];
                if(localCost[WindowIndex(node)]!=cost)continue;
                for(int e=edges[node];e<edges[node+1];e++)
                {
                    ref readonly var edge=ref links[e];
                    int to=edge.To;
                    if((edge.Profiles&edge.Back&atlas.Mask)==0 || regionOf[to]<0)continue;
                    int w=WindowIndex(to);
                    if(w<0)continue;
                    if(edge.ReverseCost>=LinkRing)return false;
                    int d=cost+edge.ReverseCost;
                    if(d>=localCost[w])continue;
                    localCost[w]=d;localNext[w]=node;
                    if(entries==scratch.Node.Length)scratch.Grow();
                    int bucket=d&(LinkRing-1);
                    scratch.Node[entries]=to;scratch.Link[entries]=head[bucket];head[bucket]=entries++;pending++;
                }
            }
        }
        return true;
    }

    private void WindowOnHeap(int goal)
    {
        Array.Fill(localCost,int.MaxValue,0,Window*Window);
        int at=WindowIndex(goal);
        localCost[at]=0;localNext[at]=goal;queue.Enqueue(goal,0);
        var links=atlas.Links;var edges=atlas.Grid.Edges;var regionOf=atlas.Region;
        while(queue.TryDequeue(out int node,out int cost))
        {
            if(localCost[WindowIndex(node)]!=cost)continue;
            for(int e=edges[node];e<edges[node+1];e++)
            {
                ref readonly var edge=ref links[e];
                int to=edge.To;
                if((edge.Profiles&edge.Back&atlas.Mask)==0 || regionOf[to]<0)continue;
                int w=WindowIndex(to);
                if(w<0)continue;
                int d=cost+edge.ReverseCost;
                if(d>=localCost[w])continue;
                localCost[w]=d;localNext[w]=node;queue.Enqueue(to,d);
            }
        }
    }

    // A node's cell in the local window, or -1 outside it.
    private int WindowIndex(int node)
    {
        int width=atlas.Grid.Width,x=node%width-windowX,z=node/width-windowZ;
        return (uint)x<(uint)windowW && (uint)z<(uint)windowL?z*Window+x:-1;
    }

    // A window's ring holds every span once plus one entry per link relaxed (each span settles once).
    private const int WindowEntries=1+Window*Window*LayeredNavigationGrid.RasterSlots;

    // Per-thread scratch: the window's bucket ring (heads, and entries: a node and the next entry in its bucket); the
    // portal Dijkstra's ring (heads, and per portal id its neighbours in its bucket) and its seeds. Sized on a
    // thread's first build for an atlas (the portal arrays to its portal ids, the ring to its weight bound), then
    // fixed while the atlas's capacity holds.
    private sealed class Scratch
    {
        [ThreadStatic] private static Scratch current;
        internal int[] Head=new int[LinkRing],Node=new int[WindowEntries],Link=new int[WindowEntries];
        internal int[] Ring=[],After=[],Before=[],SeedId=new int[256],SeedValue=new int[256];
        internal static Scratch Get()=>current??=new();
        internal void Grow(){Array.Resize(ref Node,Node.Length*2);Array.Resize(ref Link,Link.Length*2);}
        internal void Fit(int portals,int ring)
        {
            if(After.Length<portals){After=new int[portals];Before=new int[portals];}
            if(Ring.Length<ring)Ring=new int[ring];
        }
        internal void GrowSeeds(){Array.Resize(ref SeedId,SeedId.Length*2);Array.Resize(ref SeedValue,SeedValue.Length*2);}
    }

    // F over every portal of a raster atlas: a plain Dijkstra over the portals with the regions' static weights
    // (LayeredFlowAtlas.Relax), seeded by the local costs of the landings of the window's entrances. A portal's F is
    // at least every landing's base potential, because each weight bounds every landing of its entrance. F is the
    // least such value, so the order equal values settle in does not matter. It runs on a bucket ring wider than every
    // weight (Dial's algorithm) over portal ids, each pending portal once in its bucket's list (moved when its value
    // falls), so the scratch is one entry per portal id; seeds join when the sweep reaches their value (X12).
    private void BuildPortals()
    {
        int count=atlas.PortalIds;
        Array.Fill(beyond,int.MaxValue,0,count);
        var sectors=atlas.Sectors;
        var scratch=Scratch.Get();
        scratch.Fit(count,atlas.WeightRing);
        const int Tile=LayeredFlowAtlas.Tile;
        int seeds=0;
        var seedId=scratch.SeedId;var seedValue=scratch.SeedValue;
        // Seeds: the window's entrances by their farthest landing's local cost, in ascending order.
        for(int tz=windowZ/Tile;tz*Tile<windowZ+windowL;tz++)
        for(int tx=windowX/Tile;tx*Tile<windowX+windowW;tx++)
        {
            int t=tz*atlas.TilesX+tx;
            for(int r=atlas.FirstRegion(t);r<atlas.FirstRegion(t+1);r++)
            {
                var into=sectors[r];
                for(int i=0;i<into.EntranceCount;i++)
                {
                    var e=into.Entrance(i);
                    int worst=0;
                    for(int k=0;k<e.LandCount && worst!=int.MaxValue;k++)worst=Math.Max(worst,localCost[WindowIndex(e.Lands[k])]);
                    if(worst==int.MaxValue)continue;
                    if(seeds==seedId.Length){scratch.GrowSeeds();seedId=scratch.SeedId;seedValue=scratch.SeedValue;}
                    int at=seeds++;
                    while(at>0 && seedValue[at-1]>worst){seedValue[at]=seedValue[at-1];seedId[at]=seedId[at-1];at--;}
                    seedValue[at]=worst;seedId[at]=e.Index;
                }
            }
        }
        int ring=LinkRing;
        while(ring<=atlas.HeaviestWeight)ring*=2;
        if(scratch.Ring.Length<ring)scratch.Ring=new int[ring];
        var head=scratch.Ring;var after=scratch.After;var before=scratch.Before;
        Array.Fill(head,-1,0,ring);
        int mask=ring-1;
        var relax=atlas.Relax;
        int stride=atlas.RelaxStride;
        int pending=0,next=0,value=0;
        while(true)
        {
            if(pending==0)
            {
                if(next==seeds)break;
                value=seedValue[next];
            }
            for(;next<seeds && seedValue[next]==value;next++)
            {
                int id=seedId[next];
                if(value<beyond[id])Lower(id,value,ref pending);
            }
            int b=value&mask;
            while(head[b]>=0)
            {
                // Every portal in this bucket has F = value: the pending values lie within a ring of it.
                int id=head[b],n=after[id];
                head[b]=n;
                if(n>=0)before[n]=-1;
                pending--;
                int at=id*stride;
                for(int k=at+1,end=at+1+2*relax[at];k<end;k+=2)
                {
                    int to=relax[k],d=relax[k+1]+value;
                    if(d<beyond[to])Lower(to,d,ref pending);
                }
            }
            value++;
        }

        // A portal's value falls to d: out of its old bucket (when pending), into d's.
        void Lower(int id,int d,ref int pending)
        {
            int old=beyond[id];
            if(old!=int.MaxValue)
            {
                int p=before[id],n=after[id];
                if(p>=0)after[p]=n;else head[old&mask]=n;
                if(n>=0)before[n]=p;
            }
            else pending++;
            beyond[id]=d;
            int b=d&mask,first=head[b];
            after[id]=first;before[id]=-1;
            if(first>=0)before[first]=id;
            head[b]=id;
        }
    }

    // A node's base potential: its local cost in the window, else the least exit distance plus F; the exit taken
    // (-1 for the local flow) in exit order on ties. x and z are the node's cell.
    private int Base(int node,int x,int z,int r,out int exit)
    {
        int at=atlas.Local[node],best=int.MaxValue;
        exit=-1;
        x-=windowX;z-=windowZ;
        if((uint)x<(uint)windowW && (uint)z<(uint)windowL)best=localCost[z*Window+x];
        var s=atlas.Sectors[r];
        var f=beyond;var ids=s.ExitIndex;var exits=s.Exits;
        for(int j=0,first=s.ExitStart;j<s.ExitCount;j++)
        {
            int value=f[ids[first+j]];
            if(value==int.MaxValue)continue;
            int d=exits[first+j].Distance[at]+value;
            if(d<best){best=d;exit=j;}
        }
        return best;
    }

    // A region's page: the step of each of its nodes, as its slot toward the next span (LayeredNavigationGrid's raster
    // slot order), Self at the goal, None without a route. A node's potential is its base potential, or on a tile's
    // edge a step across onto a neighbour's base potential when that is less (links into another region always cross
    // a tile edge: a tile's linked spans are one region); the step goes where the least is, ties to the local flow,
    // then the exits in order, then the slots in order. Filled on first use, exit by exit, into the region's block of
    // the slab, then marked filled (a release after the bytes). A page is a pure function of the field, so when two
    // jobs fill one at once they write the same bytes. Returns where the page starts in the slab.
    private const byte Self=8,None=255;

    private int PageOf(int r)
    {
        var s=atlas.Sectors[r];
        int page=s.First;
        if(Volatile.Read(ref filled[r])==fillStamp)return page;
        const int Tile=LayeredFlowAtlas.Tile;
        int count=s.Count,width=atlas.Grid.Width;
        Span<int> best=stackalloc int[Tile*Tile];
        Span<short> exit=stackalloc short[Tile*Tile];
        var nodes=s.Nodes.AsSpan(s.First,count);
        var exits=s.Exits;
        int first=s.ExitStart;
        // The window's local costs first, then each exit in order: ties keep the earlier.
        for(int k=0;k<count;k++)
        {
            int node=nodes[k],x=node%width-windowX,z=node/width-windowZ;
            best[k]=(uint)x<(uint)windowW && (uint)z<(uint)windowL?localCost[z*Window+x]:int.MaxValue;
            exit[k]=-1;
        }
        for(int j=0;j<s.ExitCount;j++)
        {
            int value=beyond[s.ExitIndex[first+j]];
            if(value==int.MaxValue)continue;
            var distance=exits[first+j].Distance;
            for(int k=0;k<count;k++)
            {
                int d=distance[k]+value;
                if(d<best[k]){best[k]=d;exit[k]=(short)j;}
            }
        }
        for(int k=0;k<count;k++)
        {
            int node=nodes[k],cost=best[k],next=-1;
            if(cost!=int.MaxValue)
                next=exit[k]>=0?exits[first+exit[k]].Next[k]:localNext[(node/width-windowZ)*Window+node%width-windowX];
            Across(node,r,ref cost,ref next);
            slab[page+k]=SlotOf(node,next,width);
        }
        Volatile.Write(ref filled[r],(byte)fillStamp);
        return page;
    }

    // On a tile's edge, a step across onto a neighbour region's base potential when that is less than cost.
    private void Across(int node,int r,ref int cost,ref int next)
    {
        const int Tile=LayeredFlowAtlas.Tile;
        int width=atlas.Grid.Width,lx=node%width%Tile,lz=node/width%Tile;
        if(cost==int.MaxValue || lx is > 0 and < Tile-1 && lz is > 0 and < Tile-1)return;
        var links=atlas.Links;var edges=atlas.Grid.Edges;var regionOf=atlas.Region;
        for(int e=edges[node];e<edges[node+1];e++)
        {
            ref readonly var edge=ref links[e];
            if((edge.Profiles&atlas.Mask)==0)continue;
            int to=edge.To,other=regionOf[to];
            if(other==r || other<0)continue;
            int across=Base(to,to%width,to/width,other,out _);
            if(across==int.MaxValue)continue;
            int d=across+edge.ForwardCost;
            if(d<cost){cost=d;next=to;}
        }
    }

    // A raster node's potential (RouteCost): as its page entry's, computed for the one node.
    private int Potential(int node,int r)
    {
        int width=atlas.Grid.Width;
        int cost=Base(node,node%width,node/width,r,out _),next=-1;
        Across(node,r,ref cost,ref next);
        return cost;
    }

    private static byte SlotOf(int node,int next,int width)
    {
        if(next<0)return None;
        if(next==node)return Self;
        int dx=next%width-node%width,dz=next/width-node/width,k=(dz+1)*3+dx+1;
        return (byte)(k<4?k:k-1);
    }

    private static readonly int[] stepX=[-1,0,1,-1,1,-1,0,1],stepZ=[-1,-1,-1,0,0,1,1,1];

    /// <summary>Whether a node has a route: on a raster atlas, whether its region is in the goal's component.</summary>
    internal bool Reaches(int node)
    {
        int r=atlas.Region[node];
        if(r<0 || region<0 || builtVersion!=atlas.Grid.Version)return false;
        return atlas.Raster?atlas.Label[r]==goalLabel:Cost(node)!=int.MaxValue;
    }

    internal int Next(int node)
    {
        int r=atlas.Region[node];
        if(r<0 || region<0 || builtVersion!=atlas.Grid.Version)return -1;
        if(atlas.Raster)
        {
            if(atlas.Label[r]!=goalLabel)return -1;
            int slot=slab[PageOf(r)+atlas.Local[node]];
            return slot<Self?node+stepX[slot]+stepZ[slot]*atlas.Grid.Width:slot==Self?node:-1;
        }
        if(remaining[r]==int.MaxValue)return -1;
        return r==region?localNext[atlas.Local[node]]:exits[r].Next[atlas.Local[node]];
    }
    internal int Cost(int node)
    {
        int r=atlas.Region[node];
        if(r<0 || region<0 || builtVersion!=atlas.Grid.Version)return int.MaxValue;
        if(atlas.Raster)return atlas.Label[r]!=goalLabel?int.MaxValue:Potential(node,r);
        if(remaining[r]==int.MaxValue)return int.MaxValue;
        return r==region?localCost[atlas.Local[node]]:remaining[r]*1024+exits[r].Distance[atlas.Local[node]];
    }
}
