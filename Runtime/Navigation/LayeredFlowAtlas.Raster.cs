namespace CodexEngine.Navigation;

// Raster atlases: the regions of a raster grid's body class, numbered tile-major (12 x 12 tiles in row-major order,
// then by each region's lowest node), and rebuilt tile by tile when LayeredNavigationGrid.Refresh changes the grid.
// The first build is the same procedure with every tile changed, so a refreshed atlas equals a fresh one exactly.
//
// Every link of a raster grid is two-way, so regions, portals and their reverses are symmetric: a region's entrances
// are its exits' reverses, and the components of the region graph are its strongly connected components (labels, X8).
// Sectors and portals come from the atlas's own pools with buffers the size of a tile; the scratch only grows. After a
// few refreshes nothing allocates.
internal sealed partial class LayeredFlowAtlas
{
    private const int TileNodes=Tile*Tile;
    /// <summary>
    /// Crossings per portal along a tile edge: a raster region's crossings into one neighbour are split into runs of
    /// this many cells, so the flow toward a portal never heads for a crossing far from the one the route needs (X11).
    /// </summary>
    internal const int PortalRun=4;
    /// <summary>
    /// Portal ids: a portal keeps the id it was made with through the pool, so fields keep per-portal values in flat
    /// arrays of PortalIds entries.
    /// </summary>
    internal int PortalIds;
    /// <summary>
    /// The portals' relaxations in a field's Dijkstra, side by side for a fast walk: portal id i's block starts at
    /// i * RelaxStride, [0] the count, then pairs of (entrance id, weight), one per entrance of its source region. The
    /// stride only grows, when a region has more entrances than a block holds.
    /// </summary>
    internal int[] Relax=[];
    internal int RelaxStride=1+2*16;
    /// <summary>At least every region's heaviest weight (only grows; sizes the fields' bucket rings).</summary>
    internal int HeaviestWeight;
    /// <summary>Whether this is a raster atlas: regions in tiles, portals in runs, costs by what lies beyond (X11).</summary>
    internal bool Raster=>tileFirst!=null;
    private readonly int tilesX,tilesZ;
    // First region of each tile, plus the region count at the end; nextFirst is the buffer a refresh builds into.
    private int[] tileFirst,nextFirst;
    private Sector[] spare=[];
    private Sector[] sectorPool=[];
    private int sectorsPooled;
    private Portal[] portalPool=[];
    private int portalsPooled;
    // The changed tiles, ascending, and the unchanged tiles beside them; tileState 1 = changed, 2 = beside.
    private int[] changed=[],around=[];
    private int changedCount,aroundCount;
    private readonly byte[] tileState;
    // The new regions of the changed tiles, tile after tile: floodStart[k] is new region k's first node in floodNodes,
    // tileRegions[i] the first new region of changed tile i (one more entry at the end).
    private int[] floodNodes=[],floodStart=[],tileRegions=[];
    private readonly int[] visited=new int[TileNodes];
    private int visitStamp;
    private Portal[] scan=[];
    private bool[] scanNew=[],kept=[];
    private readonly PriorityQueue<int,int> frontier=new();

    /// <summary>Component label of each region (X8), in order of each component's first region.</summary>
    internal int[] Label=[];
    internal int LabelCount;
    /// <summary>The heaviest component (most nodes; ties to the lowest label), or -1 without regions.</summary>
    internal int Main=-1;
    // Per region its node count; per label its node count; scratch for the label update.
    private int[] size=[],spareLabel=[],spareSize=[];
    private long[] labelWeight=[];
    private int[] labelQueue=[],touchedLabels=[],parent=[],labelOf=[],localOf=[],localParent=[],rootOfLabel=[];
    private int touchedCount,oldLabelCount;
    // How each refresh brought the labels up to date: by the union of the changed components, or a full flood.
    internal int IncrementalLabels,FullLabels;

    /// <summary>A raster grid's atlas: every link two-way, built with every tile changed.</summary>
    internal LayeredFlowAtlas(LayeredNavigationGrid grid,LayeredNavigationGrid.Link[] links,int profile,bool raster)
    {
        if(!raster)throw new ArgumentException("Use the other constructor.",nameof(raster));
        Grid=grid;Links=links;Mask=1<<profile;
        int count=grid.NodeCount;
        Region=new int[count];Array.Fill(Region,-1);
        Local=new int[count];
        inStart=new int[count+1];inFrom=[];inCost=[];
        Largest=TileNodes;
        tilesX=(grid.Width+Tile-1)/Tile;tilesZ=(grid.Length+Tile-1)/Tile;
        int tiles=tilesX*tilesZ;
        tileFirst=new int[tiles+1];nextFirst=new int[tiles+1];
        tileState=new byte[tiles];
        Sectors=[];
        var all=new int[tiles];
        for(int t=0;t<tiles;t++)all[t]=t;
        Refresh(all,tiles,null);
    }

    internal int TilesX=>tilesX;
    internal int TilesZ=>tilesZ;
    /// <summary>The first region of a tile; the next tile's first ends its range.</summary>
    internal int FirstRegion(int tile)=>tileFirst[tile];

    private int TileOf(int node)
    {
        int width=Grid.Width;
        return node/width/Tile*tilesX+node%width/Tile;
    }

    /// <summary>
    /// Rebuilds the regions of the tiles whose bit for this class is set in <paramref name="tileBits"/> (all of
    /// <paramref name="tiles"/> when null), the exits of their neighbours into them, and the labels.
    /// <paramref name="tiles"/> ascends. Returns the tiles rebuilt.
    /// </summary>
    internal int Refresh(int[] tiles,int count,byte[] tileBits)
    {
        changedCount=0;
        Grow(ref changed,count);
        for(int i=0;i<count;i++)
            if(tileBits==null || (tileBits[tiles[i]]&Mask)!=0)changed[changedCount++]=tiles[i];
        if(changedCount==0)return 0;
        bool first=SectorCount==0 && LabelCount==0;
        Flood();
        Renumber();
        Place();
        // Exits: every region of a changed tile, and the regions beside them (whose exits into them change).
        aroundCount=0;
        for(int i=0;i<changedCount;i++)tileState[changed[i]]=1;
        for(int i=0;i<changedCount;i++)
        {
            int t=changed[i],tx=t%tilesX,tz=t/tilesX;
            for(int dz=-1;dz<=1;dz++)
            for(int dx=-1;dx<=1;dx++)
            {
                int x=tx+dx,z=tz+dz;
                if((uint)x>=(uint)tilesX || (uint)z>=(uint)tilesZ)continue;
                int n=z*tilesX+x;
                if(tileState[n]!=0)continue;
                tileState[n]=2;
                Grow(ref around,aroundCount+1);
                around[aroundCount++]=n;
            }
        }
        for(int i=0;i<changedCount;i++)
            for(int r=tileFirst[changed[i]];r<tileFirst[changed[i]+1];r++)Exits(r,false);
        for(int i=0;i<aroundCount;i++)
            for(int r=tileFirst[around[i]];r<tileFirst[around[i]+1];r++)Exits(r,true);
        for(int i=0;i<changedCount;i++)
            for(int r=tileFirst[changed[i]];r<tileFirst[changed[i]+1];r++)Reverses(r);
        for(int i=0;i<aroundCount;i++)
            for(int r=tileFirst[around[i]];r<tileFirst[around[i]+1];r++)Reverses(r);
        if(first || !UpdateLabels()){FloodLabels();FullLabels++;}
        else IncrementalLabels++;
        for(int i=0;i<changedCount;i++)tileState[changed[i]]=0;
        for(int i=0;i<aroundCount;i++)tileState[around[i]]=0;
        return changedCount;
    }

    // The new regions of every changed tile: the flood of the old constructor, restricted to the tile.
    private void Flood()
    {
        Grow(ref floodNodes,changedCount*TileNodes);
        Grow(ref floodStart,changedCount*TileNodes+1);
        Grow(ref tileRegions,changedCount+1);
        int width=Grid.Width,length=Grid.Length,nodes=0,regions=0;
        var edges=Grid.Edges;var occupancy=Grid.Occupancy;
        for(int i=0;i<changedCount;i++)
        {
            tileRegions[i]=regions;
            int t=changed[i],x0=t%tilesX*Tile,z0=t/tilesX*Tile;
            int x1=Math.Min(width,x0+Tile),z1=Math.Min(length,z0+Tile);
            if(++visitStamp==int.MaxValue){Array.Clear(visited);visitStamp=1;}
            for(int z=z0;z<z1;z++)
            for(int x=x0;x<x1;x++)
            {
                int seed=z*width+x,at=(z-z0)*Tile+x-x0;
                if(visited[at]==visitStamp || (occupancy[seed]&Mask)==0)continue;
                visited[at]=visitStamp;
                floodStart[regions++]=nodes;
                int head=nodes;
                floodNodes[nodes++]=seed;
                while(head<nodes)
                {
                    int node=floodNodes[head++];
                    for(int e=edges[node];e<edges[node+1];e++)
                    {
                        ref readonly var edge=ref Links[e];
                        if((edge.Profiles&edge.Back&Mask)==0)continue;
                        int to=edge.To,tx=to%width-x0,tz=to/width-z0;
                        if((uint)tx>=Tile || (uint)tz>=Tile)continue;
                        int local=tz*Tile+tx;
                        if(visited[local]==visitStamp)continue;
                        visited[local]=visitStamp;
                        floodNodes[nodes++]=to;
                    }
                }
            }
        }
        tileRegions[changedCount]=regions;
        floodStart[regions]=nodes;
    }

    // New first regions per tile. The old sectors of the changed tiles go back to the pool (their labels noted as
    // touched); when a count changed, the unchanged tiles' sectors, labels and nodes move to their new ids (the remap
    // pass). Portals name sectors by object, so they need nothing.
    private void Renumber()
    {
        int tiles=tilesX*tilesZ,old=SectorCount;
        oldLabelCount=LabelCount;
        int firstShift=-1;
        for(int t=0,i=0;t<tiles;t++)
        {
            int n;
            if(i<changedCount && changed[i]==t){n=tileRegions[i+1]-tileRegions[i];i++;}
            else n=tileFirst[t+1]-tileFirst[t];
            nextFirst[t+1]=nextFirst[t]+n;
            if(firstShift<0 && nextFirst[t+1]!=tileFirst[t+1])firstShift=t+1;
        }
        // The touched labels, each once (a label is marked by flipping its weight negative).
        touchedCount=0;
        Grow(ref touchedLabels,LabelCount);
        for(int i=0;i<changedCount;i++)
        {
            int t=changed[i];
            for(int r=tileFirst[t];r<tileFirst[t+1];r++)
            {
                int l=Label[r];
                if(labelWeight[l]>=0){labelWeight[l]=-1-labelWeight[l];touchedLabels[touchedCount++]=l;}
                ReleaseSector(Sectors[r]);Sectors[r]=null;
            }
        }
        for(int i=0;i<touchedCount;i++){int l=touchedLabels[i];labelWeight[l]=-1-labelWeight[l];}
        int total=nextFirst[tiles];
        Grow(ref Label,total);Grow(ref size,total);
        if(firstShift<0)
        {
            (tileFirst,nextFirst)=(nextFirst,tileFirst);
            SectorCount=total;
            return;
        }
        if(spare.Length<total)spare=new Sector[Math.Max(total,Sectors.Length+Sectors.Length/2)];
        Grow(ref spareLabel,total);Grow(ref spareSize,total);
        // The tiles before the first shift keep their ids.
        int keep=tileFirst[firstShift-1];
        Array.Copy(Sectors,spare,keep);Array.Copy(Label,spareLabel,keep);Array.Copy(size,spareSize,keep);
        for(int t=firstShift-1,i=0;t<tiles;t++)
        {
            while(i<changedCount && changed[i]<t)i++;
            if(i<changedCount && changed[i]==t)continue;
            int from=tileFirst[t],to=nextFirst[t],n=tileFirst[t+1]-from;
            if(n==0)continue;
            Array.Copy(Sectors,from,spare,to,n);Array.Copy(Label,from,spareLabel,to,n);Array.Copy(size,from,spareSize,to,n);
            if(from!=to)for(int r=to;r<to+n;r++)spare[r].Id=r;
        }
        // The nodes of the moved regions, row by row (the changed tiles' nodes are placed afresh after this).
        int width=Grid.Width,length=Grid.Length,tz0=(firstShift-1)/tilesX;
        for(int z=tz0*Tile;z<length;z++)
        {
            int tz=z/Tile,row=z*width;
            for(int tx=0;tx<tilesX;tx++)
            {
                int t=tz*tilesX+tx,delta=nextFirst[t]-tileFirst[t];
                if(delta==0 || tileFirst[t+1]==tileFirst[t])continue;
                for(int x=tx*Tile,end=Math.Min(width,x+Tile);x<end;x++)
                    if(Region[row+x]>=0)Region[row+x]+=delta;
            }
        }
        (Sectors,spare)=(spare,Sectors);
        (Label,spareLabel)=(spareLabel,Label);
        (size,spareSize)=(spareSize,size);
        Array.Clear(spare,0,Math.Min(spare.Length,Math.Max(old,total)));
        (tileFirst,nextFirst)=(nextFirst,tileFirst);
        SectorCount=total;
    }

    // The new sectors of the changed tiles.
    private void Place()
    {
        int width=Grid.Width,length=Grid.Length;
        for(int i=0;i<changedCount;i++)
        {
            int t=changed[i],x0=t%tilesX*Tile,z0=t/tilesX*Tile;
            int x1=Math.Min(width,x0+Tile),z1=Math.Min(length,z0+Tile);
            for(int z=z0;z<z1;z++)
            {
                Array.Fill(Region,-1,z*width+x0,x1-x0);
                Array.Clear(Local,z*width+x0,x1-x0);
            }
            int id=tileFirst[t];
            for(int k=tileRegions[i];k<tileRegions[i+1];k++,id++)
            {
                var s=RentSector();
                int start=floodStart[k],n=floodStart[k+1]-start;
                long sumX=0,sumZ=0,sumH=0;
                for(int j=0;j<n;j++)
                {
                    int node=floodNodes[start+j];
                    s.Nodes[j]=node;Region[node]=id;Local[node]=j;
                    sumX+=node%width;sumZ+=node/width;sumH+=Grid.FloorUnit[node];
                }
                s.Id=id;s.Count=n;s.SumX=sumX;s.SumZ=sumZ;s.SumH=sumH;
                Sectors[id]=s;
                size[id]=n;Label[id]=-1;
            }
        }
    }

    // A region's exits, as the old constructor found them: targets in order of discovery over the region's flood
    // order and slot order, the cheapest crossing per node, then each portal integrated over the region. With
    // reuse (a region beside the changed tiles, itself unchanged) a portal to an unchanged tile is kept as it was.
    private void Exits(int r,bool reuse)
    {
        var s=Sectors[r];
        int m=0,old=reuse?s.ExitCount:0;
        Grow(ref kept,old);
        Array.Clear(kept,0,old);
        var edges=Grid.Edges;
        int dearest=0;
        for(int i=0;i<s.Count;i++)
        {
            int node=s.Nodes[i];
            for(int e=edges[node];e<edges[node+1];e++)
            {
                ref readonly var edge=ref Links[e];
                if((edge.Profiles&Mask)==0)continue;
                dearest=Math.Max(dearest,Math.Max(edge.ForwardCost,edge.ReverseCost));
                int other=Region[edge.To];
                if(other==r)continue;
                var target=Sectors[other];
                int run=RunOf(node,edge.To);
                int j=0;
                while(j<m && (scan[j].Target!=target || scan[j].Run!=run))j++;
                if(j==m)
                {
                    Portal p=null;
                    if(reuse && tileState[TileOf(edge.To)]!=1)
                        for(int k=0;k<old;k++)
                            if(s.Exits[k].Target==target && s.Exits[k].Run==run){p=s.Exits[k];kept[k]=true;break;}
                    Grow(ref scan,m+1);Grow(ref scanNew,m+1);
                    scanNew[m]=p==null;
                    scan[m++]=p??RentPortal(target,s,run);
                }
                if(!scanNew[j])continue;
                var portal=scan[j];
                // Pick a downhill crossing before a climb when both reach this neighbor.
                int crossing=edge.ForwardCost;
                if(crossing<portal.Distance[i]){portal.Distance[i]=crossing;portal.Next[i]=edge.To;}
            }
        }
        for(int k=0;k<old;k++)if(!kept[k])ReleasePortal(s.Exits[k]);
        Grow(ref s.Exits,m);
        Array.Copy(scan,s.Exits,m);
        if(s.ExitCount>m)Array.Clear(s.Exits,m,s.ExitCount-m);
        s.ExitCount=m;
        Grow(ref s.ExitIndex,m);
        for(int j=0;j<m;j++)s.ExitIndex[j]=s.Exits[j].Index;
        int cell=Grid.Units.Cell;
        bool tabled=false;
        for(int j=0;j<m;j++)
        {
            if(!scanNew[j])continue;
            var portal=s.Exits[j];
            int cheapest=int.MaxValue,lands=0;
            bool ring=dearest<Ring;
            for(int i=0;i<s.Count;i++)
            {
                int distance=portal.Distance[i];
                if(distance==int.MaxValue)continue;
                if(!ring)frontier.Enqueue(s.Nodes[i],distance);
                cheapest=Math.Min(cheapest,distance);
                // The landings: where the portal's crossings arrive, each once, in flood order.
                int land=portal.Next[i],k=0;
                while(k<lands && portal.Lands[k]!=land)k++;
                if(k==lands)portal.Lands[lands++]=land;
            }
            portal.LandCount=lands;
            portal.TransitCost=cheapest+TenCentreDistance(s,portal.Target,cell);
            if(ring)
            {
                if(!tabled){Neighbours(s);tabled=true;}
                IntegrateRing(s,portal.Next,portal.Distance,cheapest);
            }
            else Integrate(r,portal.Next,portal.Distance,frontier);
        }
        Array.Clear(scan,0,m);
    }

    // Integrate with a bucket ring (Dial's algorithm) instead of a heap, for regions whose link costs are all below
    // Ring: every pending distance then lies within Ring of the one being settled. Seeds are the nodes with a distance;
    // equal distances settle in a fixed order, so the result depends only on the region.
    private const int Ring=256,Slots=LayeredNavigationGrid.RasterSlots;
    private readonly int[] ringHead=new int[Ring];
    private readonly int[] ringNode=new int[TileNodes*(Slots+1)],ringNext=new int[TileNodes*(Slots+1)];
    // The region being integrated, per node and slot: the neighbour's index in the region (-1 for none: no two-way
    // link of the class, or another region) and the cost of stepping from it to the node.
    private readonly int[] tableLocal=new int[TileNodes*Slots],tableCost=new int[TileNodes*Slots];

    private void Neighbours(Sector s)
    {
        var edges=Grid.Edges;
        int r=s.Id;
        for(int i=0;i<s.Count;i++)
        {
            int node=s.Nodes[i],at=i*Slots,e0=edges[node];
            for(int k=0;k<Slots;k++)
            {
                ref readonly var edge=ref Links[e0+k];
                int to=edge.To;
                bool inside=(edge.Profiles&edge.Back&Mask)!=0 && Region[to]==r;
                tableLocal[at+k]=inside?Local[to]:-1;
                tableCost[at+k]=edge.ReverseCost;
            }
        }
    }

    private void IntegrateRing(Sector s,int[] next,int[] distance,int from)
    {
        Array.Fill(ringHead,-1);
        int entries=0,pending=0;
        for(int i=0;i<s.Count;i++)
        {
            int d=distance[i];
            if(d==int.MaxValue)continue;
            int b=d&(Ring-1);
            ringNode[entries]=i;ringNext[entries]=ringHead[b];ringHead[b]=entries++;pending++;
        }
        for(int at=from;pending>0;at++)
        {
            int b=at&(Ring-1);
            while(ringHead[b]>=0)
            {
                int entry=ringHead[b];
                ringHead[b]=ringNext[entry];pending--;
                int i=ringNode[entry];
                if(distance[i]!=at)continue;
                int node=s.Nodes[i];
                for(int k=i*Slots,end=k+Slots;k<end;k++)
                {
                    int local=tableLocal[k];
                    if(local<0)continue;
                    int d=at+tableCost[k];
                    if(d>=distance[local])continue;
                    distance[local]=d;next[local]=node;
                    int bucket=d&(Ring-1);
                    ringNode[entries]=local;ringNext[entries]=ringHead[bucket];ringHead[bucket]=entries++;pending++;
                }
            }
        }
    }

    // Each exit's reverse (the first portal back from its target, the same run when there is one), and the entrances:
    // every portal of a neighbour into this region, neighbours in order of this region's first exit to them, each
    // neighbour's portals in its exit order (every raster link is two-way, so the neighbours are the exits' targets).
    private void Reverses(int r)
    {
        var s=Sectors[r];
        int n=0;
        for(int j=0;j<s.ExitCount;j++)
        {
            var p=s.Exits[j];
            var target=p.Target;
            Portal back=null;
            bool seen=false;
            for(int k=0;k<j && !seen;k++)seen=s.Exits[k].Target==target;
            for(int k=0;k<target.ExitCount;k++)
            {
                var q=target.Exits[k];
                if(q.Target!=s)continue;
                if(back==null || q.Run==p.Run && back.Run!=p.Run)back=q;
                if(seen)continue;
                Grow(ref s.Entrances,n+1);
                s.Entrances[n++]=q;
            }
            p.Reverse=back;
        }
        if(s.EntranceCount>n)Array.Clear(s.Entrances,n,s.EntranceCount-n);
        s.EntranceCount=n;
        // Each exit's relaxations: per entrance, the farthest of its landings from the exit, an upper bound on the way
        // on through the exit for every body the entrance lands.
        for(int j=0;j<s.ExitCount;j++)
        {
            var p=s.Exits[j];
            var distance=p.Distance;
            if(RelaxStride<1+2*n)WidenRelax(n);
            var relax=Relax;
            int at=p.Index*RelaxStride;
            relax[at]=n;
            for(int i=0;i<n;i++)
            {
                var e=s.Entrances[i];
                int worst=0;
                for(int k=0;k<e.LandCount;k++)worst=Math.Max(worst,distance[Local[e.Lands[k]]]);
                relax[at+1+2*i]=e.Index;relax[at+2+2*i]=worst;
                if(worst>HeaviestWeight)HeaviestWeight=worst;
            }
        }
    }

    // ---- labels

    // Components of the region graph by a flood, labelled in order of their first region.
    private void FloodLabels()
    {
        int count=SectorCount;
        Grow(ref labelQueue,count);Grow(ref labelWeight,count);
        Array.Fill(Label,-1,0,count);
        int labels=0;
        for(int root=0;root<count;root++)
        {
            if(Label[root]>=0)continue;
            int l=labels++,head=0,tail=0;
            long weight=0;
            Label[root]=l;labelQueue[tail++]=root;
            while(head<tail)
            {
                int r=labelQueue[head++];
                weight+=size[r];
                var s=Sectors[r];
                for(int j=0;j<s.ExitCount;j++)
                {
                    int to=s.Exits[j].Target.Id;
                    if(Label[to]<0){Label[to]=l;labelQueue[tail++]=to;}
                }
            }
            labelWeight[l]=weight;
        }
        FinishLabels(labels);
    }

    private void FinishLabels(int labels)
    {
        long heaviest=-1;int main=-1;
        for(int l=0;l<labels;l++)if(labelWeight[l]>heaviest){heaviest=labelWeight[l];main=l;}
        LabelCount=labels;Main=main;
    }

    private static int Find(int[] set,int x)
    {
        while(set[x]!=x){set[x]=set[set[x]];x=set[x];}
        return x;
    }

    private static void Union(int[] set,int a,int b)
    {
        a=Find(set,a);b=Find(set,b);
        if(a<b)set[b]=a;else if(b<a)set[a]=b;
    }

    // The labels after a refresh without a flood of the whole graph. Old components change only where they touch the
    // changed tiles: the new regions may join several, and taking a component's old regions away may split it. Every
    // piece of a split component keeps a region beside the change that has an exit into a changed tile, so a component
    // stays whole when the new regions and the regions beside the change join all of those. When that check fails for a
    // touched component this returns false and the caller floods. Otherwise old components and new regions are
    // united over the new regions' exits and renumbered in order of first region, in one pass over the regions.
    private bool UpdateLabels()
    {
        int count=SectorCount,labels=oldLabelCount;
        // Local indices: the new regions, then the regions beside the change.
        Grow(ref localOf,count);
        int locals=0;
        for(int i=0;i<changedCount;i++)
            for(int r=tileFirst[changed[i]];r<tileFirst[changed[i]+1];r++)localOf[r]=locals++;
        int fresh=locals;
        for(int i=0;i<aroundCount;i++)
            for(int r=tileFirst[around[i]];r<tileFirst[around[i]+1];r++)localOf[r]=locals++;
        Grow(ref localParent,locals);
        for(int i=0;i<locals;i++)localParent[i]=i;
        for(int pass=0;pass<2;pass++)
        {
            var list=pass==0?changed:around;
            int n=pass==0?changedCount:aroundCount;
            for(int i=0;i<n;i++)
            for(int r=tileFirst[list[i]];r<tileFirst[list[i]+1];r++)
            {
                var s=Sectors[r];
                for(int j=0;j<s.ExitCount;j++)
                {
                    var target=s.Exits[j].Target;
                    if(tileState[TileOf(target.Nodes[0])]!=0)Union(localParent,localOf[r],localOf[target.Id]);
                }
            }
        }
        // Each touched component's regions beside the change share one local root.
        Grow(ref rootOfLabel,Math.Max(1,labels));
        for(int i=0;i<touchedCount;i++){int l=touchedLabels[i];rootOfLabel[l]=-1;labelWeight[l]=-1-labelWeight[l];}
        bool whole=true;
        for(int i=0;i<aroundCount && whole;i++)
            for(int r=tileFirst[around[i]];r<tileFirst[around[i]+1];r++)
            {
                int l=Label[r];
                if(labelWeight[l]>=0 || !Frontier(Sectors[r]))continue;
                int root=Find(localParent,localOf[r]);
                if(rootOfLabel[l]<0)rootOfLabel[l]=root;
                else if(rootOfLabel[l]!=root){whole=false;break;}
            }
        for(int i=0;i<touchedCount;i++){int l=touchedLabels[i];labelWeight[l]=-1-labelWeight[l];}
        if(!whole)return false;
        // Union: old labels 0..labels-1, then the new regions.
        Grow(ref parent,labels+fresh);
        for(int i=0;i<labels+fresh;i++)parent[i]=i;
        for(int i=0;i<changedCount;i++)
            for(int r=tileFirst[changed[i]];r<tileFirst[changed[i]+1];r++)
            {
                var s=Sectors[r];
                int me=labels+localOf[r];
                for(int j=0;j<s.ExitCount;j++)
                {
                    var target=s.Exits[j].Target;
                    int other=tileState[TileOf(target.Nodes[0])]==1?labels+localOf[target.Id]:Label[target.Id];
                    Union(parent,me,other);
                }
            }
        // Renumber in order of first region.
        Grow(ref labelOf,labels+fresh);
        Array.Fill(labelOf,-1,0,labels+fresh);
        Grow(ref labelWeight,count);
        int next=0;
        for(int t=0,i=0;t<tilesX*tilesZ;t++)
        {
            bool isChanged=i<changedCount && changed[i]==t;
            if(isChanged)i++;
            for(int r=tileFirst[t];r<tileFirst[t+1];r++)
            {
                int root=Find(parent,isChanged?labels+localOf[r]:Label[r]);
                int l=labelOf[root];
                if(l<0){labelOf[root]=l=next++;labelWeight[l]=0;}
                Label[r]=l;
                labelWeight[l]+=size[r];
            }
        }
        FinishLabels(next);
        return true;
    }

    // A region beside the change with an exit into a changed tile. Links between an unchanged and a changed tile are
    // unchanged (a changed link marks both tiles), so these are exactly the regions that touched the old regions
    // taken away: every piece of a split component holds one.
    private bool Frontier(Sector s)
    {
        for(int j=0;j<s.ExitCount;j++)if(tileState[TileOf(s.Exits[j].Target.Nodes[0])]==1)return true;
        return false;
    }

    /// <summary>The component of a node's region for this class, or -1 when the class does not stand there.</summary>
    internal int ComponentOf(int node)
    {
        int r=Region[node];
        return r>=0?Label[r]:-1;
    }

    internal long Weight(int label)=>labelWeight[label];

    // ---- pools

    private Sector RentSector()
    {
        if(sectorsPooled>0)return sectorPool[--sectorsPooled];
        return new Sector(new int[TileNodes]){Exits=new Portal[32],Entrances=new Portal[32],ExitIndex=new int[32]};
    }

    private void ReleaseSector(Sector s)
    {
        for(int j=0;j<s.ExitCount;j++)ReleasePortal(s.Exits[j]);
        Array.Clear(s.Exits,0,s.ExitCount);
        Array.Clear(s.Entrances,0,s.EntranceCount);
        s.ExitCount=s.EntranceCount=0;s.Count=0;s.Id=-1;
        if(sectorsPooled==sectorPool.Length)Array.Resize(ref sectorPool,Math.Max(64,sectorPool.Length*2));
        sectorPool[sectorsPooled++]=s;
    }

    // The run of a crossing from a node to a neighbour in another tile: its cell along the shared tile edge divided by
    // PortalRun; 0 for a crossing at a tile corner.
    private int RunOf(int node,int to)
    {
        int width=Grid.Width,x=node%width,z=node/width;
        bool acrossX=x/Tile!=to%width/Tile,acrossZ=z/Tile!=to/width/Tile;
        if(acrossX && acrossZ)return 0;
        return (acrossX?z%Tile:x%Tile)/PortalRun;
    }

    private Portal NewPortal(Sector target)
    {
        var p=new Portal(target,TileNodes){Lands=new int[PortalRun],Index=PortalIds++};
        Grow(ref Relax,PortalIds*RelaxStride);
        return p;
    }

    // A wider block for every portal (a region with more entrances than a block holds).
    private void WidenRelax(int entrances)
    {
        int stride=1+2*Math.Max(entrances,RelaxStride-1);
        var wider=new int[Math.Max(PortalIds,Relax.Length/RelaxStride)*stride];
        for(int id=0;id<PortalIds;id++)Array.Copy(Relax,id*RelaxStride,wider,id*stride,RelaxStride);
        Relax=wider;RelaxStride=stride;
    }

    private Portal RentPortal(Sector target,Sector source,int run)
    {
        var p=portalsPooled>0?portalPool[--portalsPooled]:NewPortal(target);
        p.Target=target;p.Source=source;p.TransitCost=0;p.Reverse=null;p.Run=run;p.LandCount=0;
        Array.Fill(p.Distance,int.MaxValue,0,source.Count);
        Array.Clear(p.Next,0,source.Count);
        return p;
    }

    private void ReleasePortal(Portal p)
    {
        p.Reverse=null;p.Target=p.Source=null;
        if(portalsPooled==portalPool.Length)Array.Resize(ref portalPool,Math.Max(256,portalPool.Length*2));
        portalPool[portalsPooled++]=p;
    }

    private static void Grow<T>(ref T[] array,int size)
    {
        if(array.Length<size)Array.Resize(ref array,Math.Max(size,array.Length*2));
    }
}
