using RangeWorkers=CodexEngine.Runtime.RangeWorkers;

namespace CodexEngine.Navigation;

// The integer API: the float queries' rules on NavPoint units, with exact tie rules, so lockstep simulations get the
// same answers on every machine. Needs a grid with units (FromRaster, or the constructor with unitsPerMetre).
// Every query here allocates nothing once warm; the read-only ones (Resolve, ClearWalkSegment, Seek, ClearSweep,
// Target) are safe from any number of jobs while nobody rebuilds.
public sealed partial class LayeredNavigation
{
    private readonly NavPoint[] targets;
    private bool cachedIntegral;

    // Q14 cosines and sines of 0, 30, 60 and 90 degrees.
    private static readonly int[] cos30=[16384,14189,8192,0],sin30=[0,8192,14189,16384];

    /// <summary>The span a body class stands on at these feet (units), or -1 if it does not fit there.</summary>
    public int Resolve(NavPoint feet,int profile)
    {
        int node=Grid.Support(Grid.Cell(feet.X,feet.Z),feet.Y);
        return node>=0 && (Grid.Occupancy[node]&(1<<profile))!=0?node:-1;
    }

    private int Adjacent(int node,int column,int profile,long y,out bool climb)
    {
        int best=-1;long difference=long.MaxValue;climb=false;
        for(int i=Grid.Edges[node];i<Grid.Edges[node+1];i++)
        {
            ref readonly var e=ref links[i];
            if(Grid.Column[e.To]!=column || (e.Profiles&(1<<profile))==0)continue;
            long d=Math.Abs(Grid.FloorUnit[e.To]-y);
            if(d<difference){difference=d;best=e.To;climb=(e.Climb&(1<<profile))!=0;}
        }
        return best;
    }

    /// <summary>As <see cref="ClearWalkSegment(System.Numerics.Vector3,System.Numerics.Vector3,int)"/> in units.</summary>
    public bool ClearWalkSegment(NavPoint from,NavPoint to,int profile)
    {
        int start=Resolve(from,profile),end=Resolve(to,profile);
        return start>=0 && end>=0 && ClearWalkSegment(from,to,profile,start,end);
    }

    /// <summary>
    /// As the float overload with known start and end spans, by an integer grid walk: the next boundary is chosen by an
    /// exact cross-multiplied compare, and an exact tie (the walk crosses a cell corner) steps diagonally.
    /// </summary>
    public bool ClearWalkSegment(NavPoint from,NavPoint to,int profile,int node,int end)
    {
        var units=Grid.Units;
        int width=Grid.Width,cell=units.Cell;
        int first=node,c=Grid.Column[node],last=Grid.Column[end];
        int x=c%width,z=c/width,endX=last%width,endZ=last/width;
        long dx=(long)to.X-from.X,dz=(long)to.Z-from.Z,dy=(long)to.Y-from.Y;
        int sx=Math.Sign(dx),sz=Math.Sign(dz);
        if(sx==0 && sz==0)return node==end;
        long adx=Math.Abs(dx),adz=Math.Abs(dz);
        // Distance along each axis from the start to the next cell boundary in the walk's direction.
        long nx=sx>0?units.OriginX+(long)(x+1)*cell-from.X:from.X-(units.OriginX+(long)x*cell);
        long nz=sz>0?units.OriginZ+(long)(z+1)*cell-from.Z:from.Z-(units.OriginZ+(long)z*cell);
        while(x!=endX || z!=endZ)
        {
            // tx = nx / adx against tz = nz / adz; an axis the walk does not move along never comes first.
            int compare=sx==0?1:sz==0?-1:(nx*adz).CompareTo(nz*adx);
            long num=compare<=0?nx:nz,den=compare<=0?adx:adz;
            if(x!=endX && z!=endZ && compare==0){x+=sx;z+=sz;nx+=cell;nz+=cell;}
            else if(z==endZ || x!=endX && compare<0){x+=sx;nx+=cell;}
            else{z+=sz;nz+=cell;}
            if((uint)x>=(uint)width || (uint)z>=(uint)Grid.Length)return false;
            int previous=node;
            node=Adjacent(previous,z*width+x,profile,from.Y+dy*num/den,out bool climb);
            if(node<0 || climb && (previous!=first || node!=end))return false;
        }
        return node==end;
    }

    /// <summary>
    /// As the float <see cref="Seek(System.Numerics.Vector3,System.Numerics.Vector3,int,float,int)"/> in units: the
    /// heading as a Q14 unit vector (16384 = 1) in <paramref name="dirX"/>, <paramref name="dirZ"/>, turned in exact
    /// 30 degree steps. Returns the step taken: 0 straight on, 1 to 6 turned (odd toward <paramref name="side"/>), -1
    /// none (zero heading).
    /// </summary>
    public int Seek(NavPoint from,NavPoint to,int profile,int lookAhead,int side,out int dirX,out int dirZ)
    {
        dirX=dirZ=0;
        int node=Resolve(from,profile);
        if(node<0)return -1;
        long dx=(long)to.X-from.X,dz=(long)to.Z-from.Z,dy=(long)to.Y-from.Y;
        ulong squared=(ulong)(dx*dx+dz*dz);
        if(squared==0)return -1;
        long distance=(long)NavMath.Isqrt(squared);
        // The unit vector in Q14, from sqrt(squared · 2^28) = |d| · 2^14.
        long scaled=(long)NavMath.Isqrt((UInt128)squared<<28);
        long fx=(dx<<28)/scaled,fz=(dz<<28)/scaled;
        long reach=Math.Min(distance,Math.Max(0,lookAhead));
        side=side<0?-1:1;
        for(int i=0;i<7;i++)
        {
            int k=(i+1)/2,sign=(i&1)==1?side:-side;
            long cos=cos30[k],sin=sin30[k]*sign;
            long hx=(fx*cos-fz*sin+8192)>>14,hz=(fx*sin+fz*cos+8192)>>14;
            for(long length=reach;length*5>=reach*2;length>>=1)
            {
                NavPoint probe;
                if(i==0)probe=new((int)(from.X+dx*length/distance),(int)(from.Y+dy*length/distance),(int)(from.Z+dz*length/distance));
                else probe=new((int)(from.X+(hx*length>>14)),from.Y,(int)(from.Z+(hz*length>>14)));
                int end=Resolve(probe,profile);
                if(end>=0 && ClearWalkSegment(from,probe,profile,node,end)){dirX=(int)hx;dirZ=(int)hz;return i;}
                if(i!=0 || length==0)break;
            }
        }
        return -1;
    }

    /// <summary>
    /// The goal span a rebuild toward <paramref name="target"/> uses for a body class: the span under it when the class
    /// stands there, else the nearest one on its storey within <see cref="GoalSearchCells"/>, then moved under a ledge
    /// as <see cref="ApproachSearchCells"/> says. Ties: the smallest squared distance, then row-major order. -1 for none.
    /// </summary>
    public int SnapGoal(NavPoint target,int profile)
    {
        int column=Grid.Cell(target.X,target.Z);
        int goal=GoalNear(target,profile,column,Grid.Support(column,target.Y));
        return goal>=0?Approach(goal,target,profile):goal;
    }

    private int GoalNear(NavPoint target,int profile,int c,int support)
    {
        if(c<0)return -1;
        int mask=1<<profile;
        if(support>=0 && (Grid.Occupancy[support]&mask)!=0 && Grid.NeighborCount(support)>0)return support;
        int reference=support>=0?Grid.FloorUnit[support]:target.Y;
        long tolerance=(long)Math.Floor((double)GoalStoreyTolerance*Grid.Units.PerMetre);
        int width=Grid.Width,cx=c%width,cz=c/width,closest=-1,reach=GoalSearchCells;long best=long.MaxValue;
        for(int z=Math.Max(0,cz-reach);z<=Math.Min(Grid.Length-1,cz+reach);z++)
        for(int x=Math.Max(0,cx-reach);x<=Math.Min(width-1,cx+reach);x++)
        {
            int n=Grid.Support(z*width+x,reference);
            if(n<0 || (Grid.Occupancy[n]&mask)==0 || Math.Abs((long)Grid.FloorUnit[n]-reference)>tolerance)continue;
            var at=Grid.CenterOf(n);
            long ddx=(long)at.X-target.X,ddy=(long)at.Y-reference,ddz=(long)at.Z-target.Z;
            long d=ddx*ddx+ddy*ddy+ddz*ddz;
            if(d<best){best=d;closest=n;}
        }
        return closest;
    }

    private int Approach(int goal,NavPoint target,int profile)
    {
        if(ApproachSearchCells<=0 || Approachable(goal,profile))return goal;
        int mask=1<<profile,width=Grid.Width,c=Grid.Column[goal],cx=c%width,cz=c/width,r=ApproachSearchCells,best=-1;
        int floor=Grid.FloorUnit[goal]-Grid.Units.PerMetre;
        long bestDistance=long.MaxValue;
        for(int z=Math.Max(0,cz-r);z<=Math.Min(Grid.Length-1,cz+r);z++)
        for(int x=Math.Max(0,cx-r);x<=Math.Min(width-1,cx+r);x++)
        {
            int n=Grid.Support(z*width+x,floor);
            if(n<0 || Grid.FloorUnit[n]>floor || !Grid.Approachable(n,profile) || (Grid.Occupancy[n]&mask)==0)continue;
            var at=Grid.CenterOf(n);
            long ddx=(long)at.X-target.X,ddz=(long)at.Z-target.Z;
            long d=ddx*ddx+ddz*ddz;
            if(d<bestDistance){bestDistance=d;best=n;}
        }
        return best>=0?best:goal;
    }

    /// <summary>The target of the last integer <see cref="Rebuild(NavPoint,int)"/> that included this class.</summary>
    public NavPoint Target(int profile)=>targets[profile];

    /// <summary>As the float rebuild, toward a target in units, building on this thread.</summary>
    public void Rebuild(NavPoint target,int activeProfileMask)=>Rebuild(target,activeProfileMask,null);

    /// <summary>
    /// As <see cref="Rebuild(System.Numerics.Vector3,int,RangeWorkers)"/> toward a target in units (goals from
    /// <see cref="SnapGoal"/>). Null <paramref name="workers"/> builds on this thread.
    /// </summary>
    public void Rebuild(NavPoint target,int activeProfileMask,RangeWorkers workers)
    {
        int count=PrepareBuild(target,activeProfileMask,out int changedRegions);
        CommitTargets(target,activeProfileMask);
        if(count==0)return;
        if(workers!=null && (changedRegions>=2 || count>=4))workers.Run(count,1,buildRange);
        else BuildRange(0,count);
    }

    // The first half of an integer rebuild, on the driver thread: snaps the goals (cached while the target's cell and the
    // grid stay the same) and lists the classes whose fields must build in dirty[0..count). Changes no answer: a field
    // is only replaced by BuildField. Used by Rebuild and LayeredRouteBatch.
    internal int PrepareBuild(NavPoint target,int activeProfileMask,out int changedRegions)
    {
        int column=Grid.Cell(target.X,target.Z),support=Grid.Support(column,target.Y);
        int elevation=support<0?(int)NavMath.FloorDiv(target.Y,Grid.Units.PerMetre):0;
        if(cachedColumn!=column || cachedSupport!=support || cachedY!=elevation || !cachedIntegral || gridVersion!=Grid.Version)
        {
            gridVersion=Grid.Version;
            cachedColumn=column;cachedSupport=support;cachedY=elevation;cachedMask=0;cachedIntegral=true;
        }
        int count=0;changedRegions=0;
        for(int p=0;p<fields.Length;p++)
        {
            if((activeProfileMask&(1<<p))==0)continue;
            var field=fields[p]??=new(atlases[p]);
            if(Grid.Raster!=null)ReserveAnchors(p);
            if((cachedMask&(1<<p))==0)
            {
                int goal=GoalNear(target,p,column,support);
                goals[p]=goal>=0?Approach(goal,target,p):goal;cachedMask|=1<<p;
            }
            if(field.Goal==goals[p] && field.Current)continue;
            dirty[count++]=p;
            if(field.ChangesRegion(goals[p]))changedRegions++;
        }
        return count;
    }

    // The target every class of the mask answers for (Target, Bend) once its field is built. A target that moved within the
    // goal span leaves the field as it is (no build), but the goal's Bend moved with it, and the anchors and remaining
    // lengths cached under the old Bend would answer by the order of earlier queries: the class's field stamp rises so its
    // anchor cache starts again.
    internal void CommitTargets(NavPoint target,int activeProfileMask)
    {
        for(int p=0;p<fields.Length;p++)
        {
            if((activeProfileMask&(1<<p))==0 || targets[p]==target)continue;
            targets[p]=target;
            fieldStamp[p]++;
        }
    }

    // The class listed i-th by the last PrepareBuild.
    internal int DirtyProfile(int i)=>dirty[i];

    // Builds one class's field toward the goal PrepareBuild snapped. Job-safe: writes only that field and its stamp, so
    // the classes of one router, and any number of routers, build in parallel.
    internal void BuildField(int profile){fields[profile].Build(goals[profile]);fieldStamp[profile]++;}

    /// <summary>
    /// The cost units <see cref="LayeredRouteBatch"/> charges for building this class's field: the regions of its atlas
    /// (on a raster grid the same on every machine, and on a refreshed grid the same as on a fresh one).
    /// </summary>
    public int BuildCost(int profile)=>Math.Max(1,atlases[profile].SectorCount);

    // The batch this router waits in, and its slot there; a router waits in one batch at a time.
    internal LayeredRouteBatch QueuedIn;
    internal int QueuedSlot;
    internal bool Building;

    // ---- sweeps on raster grids

    /// <summary>
    /// The exact capsule sweep of <see cref="NavigationRaster.ClearSweep"/> on the grid's raster, at a radius in units.
    /// Throws on a grid without a raster.
    /// </summary>
    public bool ClearSweep(NavPoint a,NavPoint b,int radius,int ignoredOwner=0)=>RasterOf().ClearSweep(a.X,a.Z,b.X,b.Z,radius,ignoredOwner);

    /// <summary>
    /// <see cref="ClearSweep(NavPoint,NavPoint,int,int)"/> at a body class's radius
    /// (<see cref="LayeredNavigationGrid.ProfileRadius"/>).
    /// </summary>
    public bool ClearProfileSweep(NavPoint a,NavPoint b,int profile,int ignoredOwner=0)=>
        RasterOf().ClearSweep(a.X,a.Z,b.X,b.Z,Grid.ProfileRadius(profile),ignoredOwner);

    private NavigationRaster RasterOf()=>Grid.Raster??throw new InvalidOperationException("The grid has no raster: build it with LayeredNavigationGrid.FromRaster.");
}
