using System.Numerics;
using CodexECS;

namespace CodexEngine.Navigation;

// The integer frame of a grid, and raster grids: one span per column built from a NavigationRaster, eight links per
// span in a fixed slot order, body classes by clearance radius, integer transit costs.
public sealed partial class LayeredNavigationGrid
{
    /// <summary>
    /// Neighbour slots of a raster grid's span, in edge order (ascending node index): (dx, dz) =
    /// (-1,-1) (0,-1) (1,-1) (-1,0) (1,0) (-1,1) (0,1) (1,1). Span n's slot s is edge n·8 + s; a slot off the grid links
    /// the span to itself with no body classes.
    /// </summary>
    public const int RasterSlots=8;
    private static readonly sbyte[] slotX=[-1,0,1,-1,1,-1,0,1],slotZ=[-1,-1,-1,0,0,1,1,1];

    /// <summary>The integer frame; <see cref="NavUnits.PerMetre"/> 0 on a grid built without units.</summary>
    public NavUnits Units{get;}
    /// <summary>The raster a grid was built from (<see cref="FromRaster"/>), else null.</summary>
    public NavigationRaster Raster{get;}
    internal readonly int[] FloorUnit;
    internal readonly int SupportUnits;
    private readonly int[] radii;
    // Set once by FromRaster before the grid is handed out.
    private GateState rasterState;

    /// <summary>The clearance radius of a body class on a raster grid (units); 0 on other grids.</summary>
    public int ProfileRadius(int profile)=>radii!=null?radii[profile]:0;

    private void RequireUnits()
    {
        if(FloorUnit==null)throw new InvalidOperationException("This grid was built without units: use the constructor with unitsPerMetre or FromRaster.");
    }

    /// <summary>The column under a point in units, or -1 outside the grid.</summary>
    public int Cell(int x,int z)
    {
        RequireUnits();
        long cx=NavMath.FloorDiv((long)x-Units.OriginX,Units.Cell),cz=NavMath.FloorDiv((long)z-Units.OriginZ,Units.Cell);
        return (ulong)cx<(ulong)Width && (ulong)cz<(ulong)Length?(int)cz*Width+(int)cx:-1;
    }
    /// <summary>The highest span in a column that a foot at height <paramref name="y"/> (units) stands on, or -1.</summary>
    public int Support(int column,int y)
    {
        if(column<0)return -1;
        long top=(long)y+SupportUnits;
        for(int i=Columns[column+1]-1;i>=Columns[column];i--)
            if(FloorUnit[i]<=top)return i;
        return -1;
    }
    /// <summary>A span's column centre at its floor, in units (centres of odd-sized cells round down).</summary>
    public NavPoint CenterOf(int node)
    {
        int c=Column[node];
        int half=Units.Cell>>1;
        return new(Units.OriginX+c%Width*Units.Cell+half,FloorUnit[node],Units.OriginZ+c/Width*Units.Cell+half);
    }
    /// <summary>A span's floor in units.</summary>
    public int FloorUnits(int node)=>FloorUnit[node];

    // ---- raster grids

    private LayeredNavigationGrid(NavigationRaster raster,int perMetre,int[] heights,int[] radii,byte[] occupancy,Link[] links,
        int supportUnits)
    {
        Width=raster.Width;Length=raster.Length;ProfileCount=radii.Length;
        CellSize=raster.CellUnits/(float)perMetre;
        Origin=new(raster.OriginX/(float)perMetre,0,raster.OriginZ/(float)perMetre);
        SupportUnits=supportUnits;
        SupportTolerance=supportUnits/(float)perMetre;
        Units=new(perMetre,raster.CellUnits,raster.OriginX,0,raster.OriginZ);
        Raster=raster;this.radii=radii;
        int nodes=Width*Length;
        Columns=new int[nodes+1];Column=new int[nodes];Edges=new int[nodes+1];
        for(int i=0;i<=nodes;i++){Columns[i]=i;Edges[i]=i*RasterSlots;}
        for(int i=0;i<nodes;i++)Column[i]=i;
        FloorUnit=heights;
        Floors=new float[nodes];Ceilings=new float[nodes];SpanFlags=new byte[nodes];
        Array.Fill(Ceilings,float.PositiveInfinity);
        LowestFloor=float.PositiveInfinity;
        for(int i=0;i<nodes;i++){Floors[i]=heights[i]/(float)perMetre;LowestFloor=Math.Min(LowestFloor,Floors[i]);}
        Occupancy=occupancy;Links=links;Gates=[];
    }

    /// <summary>
    /// A one-storey grid over a raster: a span per cell at <paramref name="heights"/> (units, row-major; empty for all
    /// 0), body class p standing where the cell is open and its <see cref="NavigationRaster.Clearance"/> is at least
    /// <paramref name="profileRadius"/>[p] (ascending, 0 = any open cell; <see cref="ClearanceClasses.Collapse"/> gives
    /// the radii that differ). Links join the eight neighbours where both spans hold the class, a diagonal only where
    /// both side cells hold it too. Transit costs are integers, so routes are the same on every machine. No gates.
    /// The raster is kept for sweeps; stamping it later does not change this grid. Routing tables for every class are
    /// built here, on <paramref name="jobs"/> when given. Load-time code.
    /// </summary>
    public static LayeredNavigationGrid FromRaster(NavigationRaster raster,ReadOnlySpan<int> heights,ReadOnlySpan<int> profileRadius,
        int perMetre,JobScheduler jobs=null)
    {
        ArgumentNullException.ThrowIfNull(raster);
        if(perMetre<=0)throw new ArgumentOutOfRangeException(nameof(perMetre));
        if(profileRadius.Length is <1 or >MaxProfiles)throw new ArgumentOutOfRangeException(nameof(profileRadius),"One to eight body classes.");
        for(int p=0;p<profileRadius.Length;p++)
        {
            if(profileRadius[p]<0 || profileRadius[p]>raster.ClearanceCap)
                throw new ArgumentOutOfRangeException(nameof(profileRadius),$"Radius {profileRadius[p]} is outside 0..{raster.ClearanceCap}.");
            if(p>0 && profileRadius[p]<profileRadius[p-1])throw new ArgumentException("Profile radii must ascend.");
        }
        int width=raster.Width,length=raster.Length,nodes=width*length,cell=raster.CellUnits;
        if(heights.Length!=0 && heights.Length!=nodes)throw new ArgumentException("One height per cell, or none.");
        var h=heights.Length==0?new int[nodes]:heights.ToArray();
        var radii=profileRadius.ToArray();
        var occupancy=new byte[nodes];
        var links=new Link[nodes*RasterSlots];
        int profiles=radii.Length;
        void Rows(int start,int end,bool linkPass)
        {
            for(int z=start;z<end;z++)
            for(int x=0;x<width;x++)
            {
                int node=z*width+x;
                if(!linkPass)
                {
                    if(raster.Blocked(x,z))continue;
                    int clear=raster.Clearance(x,z),mask=0;
                    for(int p=0;p<profiles;p++)if(clear>=radii[p])mask|=1<<p;
                    occupancy[node]=(byte)mask;
                    continue;
                }
                for(int s=0;s<RasterSlots;s++)
                {
                    int xx=x+slotX[s],zz=z+slotZ[s];
                    if((uint)xx>=(uint)width || (uint)zz>=(uint)length){links[node*RasterSlots+s]=new(node,0,0,0,0,0);continue;}
                    int to=zz*width+xx;
                    int mask=occupancy[node]&occupancy[to];
                    bool diagonal=slotX[s]!=0 && slotZ[s]!=0;
                    if(diagonal)mask&=occupancy[z*width+xx]&occupancy[zz*width+x];
                    int straight=diagonal?14:10;
                    // The same rule as the float grid (40 per cell of rise, rounded half to even), in integers.
                    int reverse=straight+(int)NavMath.RoundHalfEven(40L*Math.Max(0,h[node]-h[to]),cell);
                    int forward=straight+(int)NavMath.RoundHalfEven(40L*Math.Max(0,h[to]-h[node]),cell);
                    links[node*RasterSlots+s]=new(to,(byte)mask,0,checked((ushort)reverse),checked((ushort)forward),(byte)mask);
                }
            }
        }
        if(jobs!=null)
        {
            jobs.Run(length,8,(a,b)=>Rows(a,b,false));
            jobs.Run(length,8,(a,b)=>Rows(a,b,true));
        }
        else{Rows(0,length,false);Rows(0,length,true);}
        long support=Math.Min(perMetre*8L/10,cell*55L/100);
        var grid=new LayeredNavigationGrid(raster,perMetre,h,radii,occupancy,links,(int)support);
        var atlases=new LayeredFlowAtlas[profiles];
        if(jobs!=null)jobs.Run(profiles,1,(a,b)=>{for(int p=a;p<b;p++)atlases[p]=new(grid,links,p);});
        else for(int p=0;p<profiles;p++)atlases[p]=new(grid,links,p);
        grid.rasterState=new GateState(links,atlases);
        return grid;
    }
}
