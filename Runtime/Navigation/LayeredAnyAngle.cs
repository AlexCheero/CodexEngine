namespace CodexEngine.Navigation;

// Any-angle queries over a raster grid's flow field: the field's descent pulled taut into straight legs, and the leg a
// body walks. Raster grids only (the legs are capsule sweeps on Grid.Raster). Built on the integer API: targets come
// from the integer Rebuild.
//
// Anchors are a lazy post-pass over the field, remembered per node as packed longs in one fixed array per class (an
// entry per node of the grid), valid per region of the class's atlas while the region's mark equals the cache's fill
// stamp (X13). An anchor is a pure function of the field, the raster's version, the leg radius and the node, so the
// order in which queries fill the cache never changes an answer. The cache starts again after a rebuild that moved a
// goal, a gate or grid change, a raster change or a new leg radius: a new stamp, and a region's old entries are cleared
// when it takes its first entry under the new one. The arrays are made with the class's field (sized to the grid's
// nodes and the atlas's region capacity, LayeredNavigationGrid.Reserve), so no query allocates, whatever it touches;
// they grow only when the atlas grew past its capacity.
//
// Threads: one job at a time may query a router (queries fill its cache); any number of routers may run in parallel.
// TryAnchor only reads, so other jobs may call it while the owner's job fills; it answers false for a node not filled
// yet, so a lockstep simulation reads another router's anchors in a phase after the owner's fill, or only as a hint
// that cannot change results.
public sealed partial class LayeredNavigation
{
    /// <summary>A scan for a farther anchor down the descent gives up after this many hidden nodes in a row.</summary>
    public const int AnchorPatience=4;

    /// <summary>
    /// How much longer (units) the route through the target <see cref="Leg"/> kept may be than the best candidate's
    /// before the leg switches. 0 means half a cell.
    /// </summary>
    public int LegKeepSlack{get;set;}

    /// <summary>
    /// The clearance (units) <see cref="Leg"/> asks of a new target beyond the body's radius, so a body that steps toward
    /// it in whole units (and drifts off the swept line by rounding) still sweeps clear next tick instead of losing a
    /// target it grazed by a fraction of a unit. The kept target is checked at the plain radius. 0 means 2 units;
    /// below 0 turns the margin off.
    /// </summary>
    public int LegSweepMargin{get;set;}

    private int SweepMargin=>LegSweepMargin==0?2:Math.Max(0,LegSweepMargin);

    private sealed class AnchorCache
    {
        // Entries[node] (Pack, 0 = not filled) counts while Marks[the node's region] equals FillStamp (1-255).
        internal long[] Entries=[];
        internal byte[] Marks=[];
        internal int FillStamp,Stamp=-1,Epoch=-1,RasterVersion,GridVersion,Radius=-1;
        internal LayeredFlowAtlas Atlas;
        // Raised before every reset or new array, so a reader on another thread (TryAnchor) never takes an entry that
        // was cleared or written under it.
        internal int Generation;
    }

    private AnchorCache[] anchorCaches;
    private int[] legRadius;
    // fieldStamp[p] rises whenever profile p's field is built; routeEpoch whenever gates or the grid change.
    private readonly int[] fieldStamp;
    private int routeEpoch;
    // A descent is filled at most this many nodes at a time (see Fill): the chain never grows.
    private const int Segment=2048;
    private int[] chain=[];

    // ---- configuration

    /// <summary>
    /// The radius (units) the anchors of a body class are drawn at: legs between node centres sweep clear at it. A
    /// negative value restores the default, the class's own <see cref="LayeredNavigationGrid.ProfileRadius"/> (the band
    /// radius). The cache of the class starts again.
    /// </summary>
    public void SetLegRadius(int profile,int radius)
    {
        legRadius??=NewLegRadii();
        legRadius[profile]=radius<0?-1:radius;
    }

    /// <summary>The radius the anchors of a body class are drawn at (<see cref="SetLegRadius"/>).</summary>
    public int LegRadius(int profile)
    {
        int r=legRadius!=null?legRadius[profile]:-1;
        return r>=0?r:Grid.ProfileRadius(profile);
    }

    private int[] NewLegRadii(){var r=new int[Grid.ProfileCount];Array.Fill(r,-1);return r;}

    // ---- anchors

    /// <summary>
    /// The end of a node's straight leg down the class's field: the goal span, or the node where the route bends round
    /// an obstruction. A node takes its successor's anchor when the capsule from its centre to that anchor's
    /// <see cref="Bend"/> sweeps clear at the leg radius; otherwise the farthest node it sees on its successor's descent
    /// toward that anchor (the scan gives up after <see cref="AnchorPatience"/> hidden nodes in a row), at least its
    /// successor. -1 when the field does not reach the node. Fills the cache.
    /// </summary>
    public int Anchor(int node,int profile)
    {
        if(node<0 || node>=Grid.NodeCount)return -1;
        var cache=Fresh(profile);
        return (int)(Fill(cache,node,profile)>>32)-2;
    }

    /// <summary>
    /// <see cref="Anchor"/> from the cache alone: false when the node is not filled yet (or the cache is out of date),
    /// and nothing is filled. Safe from other jobs while the router's own job fills (see the file's notes).
    /// </summary>
    public bool TryAnchor(int node,int profile,out int anchor)
    {
        anchor=-1;
        if(node<0 || node>=Grid.NodeCount || anchorCaches==null)return false;
        var cache=Volatile.Read(ref anchorCaches[profile]);
        if(cache==null)return false;
        int generation=Volatile.Read(ref cache.Generation);
        if(CacheStale(cache,profile))return false;
        int region=cache.Atlas.Region[node];
        if(region<0)return false;
        var marks=Volatile.Read(ref cache.Marks);
        var entries=Volatile.Read(ref cache.Entries);
        if(region>=marks.Length || node>=entries.Length || Volatile.Read(ref marks[region])!=Volatile.Read(ref cache.FillStamp))return false;
        long value=Volatile.Read(ref entries[node]);
        if(value==0 || Volatile.Read(ref cache.Generation)!=generation)return false;
        anchor=(int)(value>>32)-2;
        return true;
    }

    /// <summary>
    /// The length (units, on the ground plane) of the taut route from a node's centre to the goal: the straight distance
    /// to its anchor's <see cref="Bend"/> plus the anchor's own. 0 on the goal span (whose leg ends at the target, see
    /// <see cref="RemainingFrom"/>), int.MaxValue without a route. Fills the cache.
    /// </summary>
    public int Remaining(int node,int profile)
    {
        if(node<0 || node>=Grid.NodeCount)return int.MaxValue;
        return (int)Fill(Fresh(profile),node,profile);
    }

    /// <summary>
    /// Where a leg ending at a node bends: the node's centre, or for the goal span the last integer rebuild's target
    /// (<see cref="Target"/>) when it lies in the goal's column, at the goal's floor.
    /// </summary>
    public NavPoint Bend(int node,int profile)
    {
        var fieldOf=fields[profile];
        if(fieldOf!=null && node==fieldOf.Goal)
        {
            var t=targets[profile];
            if(Grid.Cell(t.X,t.Z)==Grid.Column[node])return new(t.X,Grid.FloorUnit[node],t.Z);
        }
        return Grid.CenterOf(node);
    }

    /// <summary>
    /// The taut route's length from a point that routes from <paramref name="node"/>: the straight distance to the end
    /// of the node's leg plus the route beyond it. While a body walks toward its leg's end it drops by the distance
    /// walked, wherever in the node the body stands. int.MaxValue without a route.
    /// </summary>
    public int RemainingFrom(NavPoint from,int node,int profile)
    {
        if(node<0 || node>=Grid.NodeCount)return int.MaxValue;
        var cache=Fresh(profile);
        int anchor=(int)(Fill(cache,node,profile)>>32)-2;
        if(anchor<0)return int.MaxValue;
        long onward=(int)Fill(cache,anchor,profile);
        if(onward==int.MaxValue)return int.MaxValue;
        return (int)Math.Min(onward+Distance(from,Bend(anchor,profile)),int.MaxValue-1);
    }

    /// <summary>
    /// The node a point routes from: the span under it when its class stands there and the field reaches it, else
    /// (a body just off the class's ground, beside a wall) the nearest such span within two cells by squared distance
    /// to its centre, ties in row-major order. -1 for none.
    /// </summary>
    public int LegNode(NavPoint from,int profile)
    {
        int column=Grid.Cell(from.X,from.Z);
        if(column<0)return -1;
        int mask=1<<profile;
        int node=Grid.Support(column,from.Y);
        if(node>=0 && (Grid.Occupancy[node]&mask)!=0 && Routes(node,profile))return node;
        int width=Grid.Width,cx=column%width,cz=column/width,best=-1;
        long nearest=long.MaxValue;
        for(int z=Math.Max(0,cz-2);z<=Math.Min(Grid.Length-1,cz+2);z++)
        for(int x=Math.Max(0,cx-2);x<=Math.Min(width-1,cx+2);x++)
        {
            int n=Grid.Support(z*width+x,from.Y);
            if(n<0 || (Grid.Occupancy[n]&mask)==0 || !Routes(n,profile))continue;
            var c=Grid.CenterOf(n);
            long dx=(long)c.X-from.X,dz=(long)c.Z-from.Z,d=dx*dx+dz*dz;
            if(d<nearest){nearest=d;best=n;}
        }
        return best;
    }

    // ---- legs

    /// <summary>
    /// The point a body walks toward this tick, and a key for it. The body routes from <see cref="LegNode"/>. A
    /// candidate is taken only when the whole capsule from the body to it sweeps clear at
    /// <paramref name="bodyRadius"/>, so walking toward it keeps it clear. Candidates, in order:
    /// <list type="number">
    /// <item>with a <paramref name="beside"/> offset (X, Z: the body's offset from its group's centre), the lane leg:
    /// the leg of the centre (below) moved by the offset, so a group walks parallel and turns together;</item>
    /// <item>the own leg's <see cref="Bend"/>, or when it lies within <paramref name="reach"/> the end of the next leg;</item>
    /// <item>the farthest node down the descent within <paramref name="reach"/>;</item>
    /// <item>the node's own <see cref="Bend"/> (its centre); when even that is not clear it is taken unswept.</item>
    /// </list>
    /// New targets are first sought with <see cref="LegSweepMargin"/> added to the radius, then at the plain radius. A
    /// target found only at the plain radius is grazed: a body stepping toward it in whole units drifts off the line and
    /// loses it next tick, and a small sideways share never moves it. It then walks back onto the line from its node's
    /// centre to the target (when that line clears with the margin), at 45 degrees ahead and at least a quarter cell on.
    /// A body whose disc already overlaps blocked ground sweeps at the largest radius its start is clear at.
    /// The target of <paramref name="keep"/> (the key returned last tick, or -1) stays while it sweeps clear, is more
    /// than a quarter cell away and its route is no more than <see cref="LegKeepSlack"/> longer than the best
    /// candidate's. Returns the key (node · 2, plus 1 for a lane leg), or -1 when the body has no route; then
    /// <paramref name="end"/> is <paramref name="from"/>.
    /// </summary>
    public int Leg(NavPoint from,int profile,int bodyRadius,int reach,int keep,out NavPoint end,NavPoint beside=default)
    {
        end=from;
        int node=LegNode(from,profile);
        if(node<0)return -1;
        var cache=Fresh(profile);
        bodyRadius=StartRadius(from,bodyRadius);
        int key=-1;NavPoint target=default;
        // New targets first with the margin, then at the plain radius. A target found only at the plain radius is grazed:
        // the body heads back onto the clear line from its node's centre to it, at 45 degrees, so it does not lose the
        // target to a rounded step (a small sideways share rounds away).
        int margin=bodyRadius<0?0:SweepMargin;
        if(margin>0)Candidates(cache,from,node,profile,bodyRadius+margin,reach,beside,ref key,ref target);
        if(key<0)
        {
            Candidates(cache,from,node,profile,bodyRadius,reach,beside,ref key,ref target);
            if(key>=0 && margin>0)target=Rejoin(from,Bend(node,profile),target,bodyRadius,margin);
        }
        bool swept=true;
        if(key<0 && bodyRadius>=0)
        {
            // Nothing down the descent sweeps clear, not even the next node: a body a few units off its node's line grazes the
            // corner where the descent passes a wall. It walks back onto the line from its node's centre to the next node, ahead
            // of its foot, rather than back to the centre it has passed (which turned it round on every tick there).
            int next=Next(node,profile);
            if(next>=0 && next!=node)
            {
                var own=Bend(node,profile);var ahead=Bend(next,profile);
                var p=Rejoin(from,own,ahead,bodyRadius,0); // the next node itself when the line or the walk is not clear
                if((p.X!=ahead.X || p.Z!=ahead.Z) && Sweep(from,p,bodyRadius+margin)){key=node*2;target=p;}
                else if(Sweep(own,ahead,bodyRadius))
                {
                    // Too close to the corner for the 45-degree walk with the margin: onto the line a quarter cell, then an
                    // eighth, ahead of its foot (a target nearer than that yields no step) with the margin, then an eighth
                    // ahead at the plain radius (steep, so a rounded step keeps its sideways share), then straight across
                    // onto the foot when that is an eighth of a cell away.
                    long lx=(long)ahead.X-own.X,lz=(long)ahead.Z-own.Z,len2=lx*lx+lz*lz;
                    long dot=((long)from.X-own.X)*lx+((long)from.Z-own.Z)*lz;
                    if(len2>0 && dot>0 && dot<len2)
                    {
                        long len=(long)NavMath.Isqrt((ulong)len2),at=dot/len,eighth=Math.Max(1,Grid.Units.Cell/8);
                        for(int m=margin;m>=0 && key<0;m=m>0?0:-1) // with the margin first (a rounded step keeps its sideways share)
                            for(long a=m>0?Math.Max(Grid.Units.Cell/4,eighth):eighth;a>=eighth && key<0;a/=2)
                            {
                                long along=Math.Min(len,at+a);
                                var p2=new NavPoint((int)(own.X+lx*along/len),from.Y,(int)(own.Z+lz*along/len));
                                if(Sweep(from,p2,bodyRadius+m)){key=node*2;target=p2;}
                            }
                        var foot=new NavPoint((int)(own.X+lx*dot/len2),from.Y,(int)(own.Z+lz*dot/len2));
                        if(key<0 && Distance(from,foot)*8>=Grid.Units.Cell && Sweep(from,foot,bodyRadius)){key=node*2;target=foot;}
                    }
                }
            }
        }
        if(key<0)
        {
            key=node*2;target=Bend(node,profile);
            swept=Sweep(from,target,bodyRadius); // unswept: any clear kept target beats it
        }
        if(keep>=0 && keep!=key && (keep>>1)<Grid.NodeCount)
        {
            int kept=keep>>1;
            long keptRoute=(int)Fill(cache,kept,profile);
            if(keptRoute!=int.MaxValue)
            {
                var k=Bend(kept,profile);
                if((keep&1)!=0)k=new(k.X+beside.X,k.Y,k.Z+beside.Z);
                long slack=LegKeepSlack>0?LegKeepSlack:Grid.Units.Cell/2;
                long toKept=Distance(from,k);
                if(toKept*4>Grid.Units.Cell && Sweep(from,k,bodyRadius))
                {
                    long best=Distance(from,target)+(int)Fill(cache,key>>1,profile);
                    if(!swept || toKept+keptRoute<=best+slack){key=keep;target=k;}
                }
            }
        }
        end=target;
        return key;
    }

    /// <summary>
    /// The farthest of the next <paramref name="lookahead"/> leg ends down the field from <paramref name="node"/> (each
    /// leg's <see cref="Bend"/>, the last one the target) that a body reaches from <paramref name="from"/> in a capsule
    /// sweep at <paramref name="bodyRadius"/>, stopping at the first it does not. False when not even the first: aim
    /// at the crossings ahead without a group's lane (a vehicle, a lone mover).
    /// </summary>
    public bool FarthestLegEnd(NavPoint from,int node,int profile,int bodyRadius,int lookahead,out NavPoint end)
    {
        end=from;
        if(node<0 || node>=Grid.NodeCount)return false;
        var cache=Fresh(profile);
        bool found=false;
        int span=node;
        for(int k=0;k<lookahead;k++)
        {
            int anchor=(int)(Fill(cache,span,profile)>>32)-2;
            if(anchor<0)break;
            var b=Bend(anchor,profile);
            if(!Sweep(from,b,bodyRadius))break;
            end=b;found=true;
            if(anchor==span)break; // the goal
            span=anchor;
        }
        return found;
    }

    /// <summary>
    /// A leg from <see cref="Leg"/> (its key and end) taken wide at the bend it ends at, for a body that keeps its place
    /// across a group: the end moves outward from the turn, along the bisector of the way in (from the body) and the way
    /// out (to the next leg's end), by <paramref name="spreadCcw"/> at a counter-clockwise turn in (X, Z) and by
    /// <paramref name="spreadCw"/> at a clockwise one. The distance is halved until the body sweeps clear to the point and
    /// the point sweeps clear on to the next leg's end, both at <paramref name="bodyRadius"/> plus <see cref="LegSweepMargin"/>; below a quarter cell the
    /// end stays. The end stays at the goal, at a turn under 30 degrees, and with a spread of 0. A body
    /// within <paramref name="reach"/> of its point (where <see cref="Leg"/> would take the next leg had it been at the
    /// bend) takes the next leg, spread the same way, when it sweeps clear to it, else walks to the bend itself so it does
    /// not stand at its point. A body nearer the bend than its spread counts as at its point. At most two legs on. Returns the key
    /// of the leg taken (to pass back to <see cref="Leg"/> as its keep); <paramref name="end"/> is the point to walk to.
    /// Reads the field and the raster only; nothing allocated.
    /// </summary>
    public int SpreadLeg(NavPoint from,int profile,int bodyRadius,int reach,int key,ref NavPoint end,int spreadCcw,int spreadCw)
    {
        if(key<0 || (spreadCcw<=0 && spreadCw<=0))return key;
        var cache=Fresh(profile);
        int radius=StartRadius(from,bodyRadius);
        if(radius>=0)radius+=SweepMargin; // new targets, as in Leg
        for(int step=0;step<3;step++)
        {
            int node=key>>1;
            if(node>=Grid.NodeCount)return key;
            int after=(int)(Fill(cache,node,profile)>>32)-2;
            if(after<0 || after==node)return key;   // the goal's leg
            var next=Bend(after,profile);
            var wide=Widen(from,end,next,radius,spreadCcw,spreadCw);
            // A body nearer the bend than its spread is already at the corner (pushed in, or the bend came up close).
            bool atCorner=Distance(from,end)<=Distance(end,wide);
            if(step==2 || (!atCorner && Distance(from,wide)>reach)){end=wide;return key;}
            // Close to its point but the next leg's end is out of sight: on to the bend itself, round the corner.
            if(!Sweep(from,next,radius))return key;
            // Close to its point: on to the next leg, as Leg moves on within reach of a bend.
            key=after*2;end=next;
        }
        return key;
    }

    // The bend moved outward from the turn by the spread of the turn's direction, halved until both sweeps are clear.
    private NavPoint Widen(NavPoint from,NavPoint bend,NavPoint next,int radius,int spreadCcw,int spreadCw)
    {
        long ix=(long)bend.X-from.X,iz=(long)bend.Z-from.Z,ox=(long)next.X-bend.X,oz=(long)next.Z-bend.Z;
        long il=(long)NavMath.Isqrt((ulong)(ix*ix+iz*iz)),ol=(long)NavMath.Isqrt((ulong)(ox*ox+oz*oz));
        if(il==0 || ol==0)return bend;
        long ux=ix*1024/il,uz=iz*1024/il,vx=ox*1024/ol,vz=oz*1024/ol;
        long cross=ux*vz-uz*vx;
        // Only a corner: a turn under 30 degrees (the many small bends round a curved obstacle) is taken as it is, else a group would
        // swerve out at each of them.
        if(Math.Abs(cross)<1024L*1024/2 && ux*vx+uz*vz>0)return bend;
        int spread=cross>0?spreadCcw:spreadCw;
        long bx=ux-vx,bz=uz-vz,bl=(long)NavMath.Isqrt((ulong)(bx*bx+bz*bz));
        if(spread<=0 || bl==0)return bend;
        for(long d=spread;d*4>=Grid.Units.Cell;d/=2)
        {
            var p=new NavPoint((int)(bend.X+bx*d/bl),bend.Y,(int)(bend.Z+bz*d/bl));
            if(Sweep(from,p,radius) && Sweep(p,next,radius))return p;
        }
        return bend;
    }

    // A body whose disc already overlaps blocked ground (pressed against a wall, or a unit off by rounding) sweeps at the
    // largest radius its start is clear at, so it never comes closer than it already is; -1 when even its centre is not.
    private int StartRadius(NavPoint from,int radius)
    {
        var raster=Grid.Raster;
        if(raster.DiscClear(from.X,from.Z,radius))return radius;
        if(!raster.DiscClear(from.X,from.Z,0))return -1;
        int lo=0,hi=radius;
        while(hi-lo>1){int mid=(lo+hi)>>1;if(raster.DiscClear(from.X,from.Z,mid))lo=mid;else hi=mid;}
        return lo;
    }

    // The own leg of a point that routes from node, moved by an offset; the next leg's end first when the bend lies
    // within reach of origin. Swept from the body.
    private void LegOf(AnchorCache cache,NavPoint from,NavPoint origin,int node,int profile,int bodyRadius,int reach,int offsetX,int offsetZ,
        int lane,ref int key,ref NavPoint target)
    {
        int anchor=(int)(Fill(cache,node,profile)>>32)-2;
        if(anchor<0)return;
        var bend=Bend(anchor,profile);
        if(Next(anchor,profile)!=anchor && Distance(origin,bend)<=reach)
        {
            int after=(int)(Fill(cache,anchor,profile)>>32)-2;
            if(after>=0 && after!=anchor)
            {
                var b=Bend(after,profile);b=new(b.X+offsetX,b.Y,b.Z+offsetZ);
                if(Sweep(from,b,bodyRadius)){key=after*2+lane;target=b;return;}
            }
        }
        bend=new(bend.X+offsetX,bend.Y,bend.Z+offsetZ);
        if(Sweep(from,bend,bodyRadius)){key=anchor*2+lane;target=bend;}
    }

    /// <summary>
    /// The first choke down the route from <paramref name="from"/>: walking the descent from <see cref="LegNode"/> (the own
    /// node first) up to <paramref name="reach"/> units of route, the first node whose passage across the way on (the open
    /// ground through its centre, square to the step to the next node, out to the first blocked cell on each side) is at most
    /// <paramref name="maxWidth"/> wide. Returns the node, or -1 when there is none within reach (or no route);
    /// <paramref name="at"/> is its centre and <paramref name="distance"/> the route length to it (from the body to the
    /// own node's centre, then centre to centre). Reads the field and the raster only; nothing allocated.
    /// </summary>
    public int Choke(NavPoint from,int profile,int reach,int maxWidth,out NavPoint at,out int distance)
    {
        at=from;distance=0;
        int node=LegNode(from,profile);
        if(node<0 || maxWidth<=0)return -1;
        var c=Grid.CenterOf(node);
        long walked=Distance(from,c);
        int limit=Math.Min(256,reach/Math.Max(1,Grid.Units.Cell)*2+4);
        for(int s=0;s<limit && walked<=reach;s++)
        {
            int next=Next(node,profile);
            if(next<0 || next==node)return -1;   // the goal: nothing narrow before it
            var n=Grid.CenterOf(next);
            if(Across(c,n,maxWidth)<=maxWidth){at=c;distance=(int)walked;return node;}
            walked+=Distance(c,n);
            node=next;c=n;
        }
        return -1;
    }

    // The open width (units) through a, square to the step a -> b, out to the first blocked cell on each side, sampled every
    // quarter cell; more than cap once it passes it.
    private int Across(NavPoint a,NavPoint b,int cap)
    {
        long dx=(long)b.X-a.X,dz=(long)b.Z-a.Z,len=(long)NavMath.Isqrt((ulong)(dx*dx+dz*dz));
        if(len==0)return cap+1;
        var raster=Grid.Raster;
        int step=Math.Max(1,Grid.Units.Cell/4),width=0;
        for(int side=-1;side<=1;side+=2)
        {
            int d=step;
            for(;width+d<=cap+step;d+=step)
            {
                int x=(int)(a.X+side*-dz*d/len),z=(int)(a.Z+side*dx*d/len);
                if(raster.Blocked(raster.CellX(x),raster.CellZ(z)))break;
            }
            width+=d;
            if(width>cap)return width;
        }
        return width;
    }

    // A grazed target: the point on the line from the own centre to it that lies as far ahead of the body's foot on the line
    // as the body is off it (at least a quarter cell, so the point is never under the body's feet), when that line sweeps clear with the margin and the body sweeps clear to the point; else the
    // target as it is.
    private NavPoint Rejoin(NavPoint from,NavPoint own,NavPoint target,int radius,int margin)
    {
        long lx=(long)target.X-own.X,lz=(long)target.Z-own.Z,len2=lx*lx+lz*lz;
        if(len2==0 || !Sweep(own,target,radius+margin))return target;
        long fx=(long)from.X-own.X,fz=(long)from.Z-own.Z;
        long dot=fx*lx+fz*lz;
        long len=(long)NavMath.Isqrt((ulong)len2);
        long cross=Math.Abs(fx*lz-fz*lx)/Math.Max(1,len);      // the body's distance off the line
        long along=Math.Min(len,Math.Max(0,dot/len)+Math.Max(Math.Max(1,Grid.Units.Cell/4),cross)); // its foot (not behind the centre), moved ahead by that distance, at least a quarter cell
        var p=new NavPoint((int)(own.X+lx*along/len),target.Y,(int)(own.Z+lz*along/len));
        return Sweep(from,p,radius)?p:target;
    }

    // The lane leg, the own leg, then the farthest node down the descent within reach, each swept at the radius.
    private void Candidates(AnchorCache cache,NavPoint from,int node,int profile,int radius,int reach,NavPoint beside,ref int key,ref NavPoint target)
    {
        if(beside.X!=0 || beside.Z!=0)
        {
            var centre=new NavPoint(from.X-beside.X,from.Y,from.Z-beside.Z);
            int lane=LegNode(centre,profile);
            if(lane>=0)LegOf(cache,from,centre,lane,profile,radius,reach,beside.X,beside.Z,1,ref key,ref target);
        }
        if(key<0)LegOf(cache,from,from,node,profile,radius,reach,0,0,0,ref key,ref target);
        if(key>=0)return;
        int at=node,limit=Math.Min(64,reach/Math.Max(1,Grid.Units.Cell)*2+4);
        for(int s=0;s<limit;s++)
        {
            int next=Next(at,profile);
            if(next<0 || next==at)break;
            at=next;
            var b=Bend(at,profile);
            if(Distance(from,b)>reach)break;
            if(Sweep(from,b,radius)){key=at*2;target=b;}
        }
    }

    // ---- the cache

    private bool Sweep(NavPoint a,NavPoint b,int radius)=>radius>=0 && Grid.Raster.ClearSweep(a.X,a.Z,b.X,b.Z,radius);

    private static long Distance(NavPoint a,NavPoint b)
    {
        long dx=(long)b.X-a.X,dz=(long)b.Z-a.Z;
        return (long)NavMath.Isqrt((ulong)(dx*dx+dz*dz));
    }

    private bool CacheStale(AnchorCache cache,int profile)=>
        cache.Stamp!=fieldStamp[profile] || cache.Epoch!=routeEpoch || cache.RasterVersion!=Grid.Raster.Version || cache.GridVersion!=Grid.Version
        || cache.Radius!=LegRadius(profile) || cache.Atlas!=atlases[profile];

    // The class's cache, started again when out of date: a new fill stamp (the marks are cleared once every 255
    // starts), nothing else. Runs on the router's own job.
    private AnchorCache Fresh(int profile)
    {
        if(Grid.Raster==null)RasterOf();
        var cache=ReserveAnchors(profile);
        if(!CacheStale(cache,profile))return cache;
        Volatile.Write(ref cache.Generation,cache.Generation+1);
        int stamp=cache.FillStamp+1;
        if(stamp>byte.MaxValue){Array.Clear(cache.Marks);stamp=1;}
        Volatile.Write(ref cache.FillStamp,stamp);
        cache.Atlas=atlases[profile];cache.Stamp=fieldStamp[profile];cache.Epoch=routeEpoch;
        cache.RasterVersion=Grid.Raster.Version;cache.GridVersion=Grid.Version;cache.Radius=LegRadius(profile);
        return cache;
    }

    // The class's cache with room for every node of the grid and every region the atlas can hold, made when its field
    // is (on the thread that prepares builds, LayeredNavigation.Rebuild and PrepareBuild) and only past that when the
    // atlas grew beyond its capacity or the grid was swapped. New arrays start the cache again.
    private AnchorCache ReserveAnchors(int profile)
    {
        anchorCaches??=new AnchorCache[Grid.ProfileCount];
        var cache=anchorCaches[profile];
        if(cache==null)Volatile.Write(ref anchorCaches[profile],cache=new AnchorCache());
        int regions=atlases[profile].Sectors.Length;
        if(cache.Entries.Length<Grid.NodeCount || cache.Marks.Length<regions)
        {
            Volatile.Write(ref cache.Generation,cache.Generation+1);
            cache.Stamp=-1;
            if(cache.Entries.Length<Grid.NodeCount)Volatile.Write(ref cache.Entries,new long[Grid.NodeCount]);
            if(cache.Marks.Length<regions)Volatile.Write(ref cache.Marks,new byte[regions]);
        }
        if(chain.Length<Segment)chain=new int[Segment];
        return cache;
    }

    private static long Read(AnchorCache cache,int node)
    {
        int region=cache.Atlas.Region[node];
        return region>=0 && cache.Marks[region]==cache.FillStamp?cache.Entries[node]:0;
    }

    // An entry: (anchor + 2) << 32 | onward, 0 = not filled. Nodes off the class's regions are never stored.
    private static long Pack(int anchor,int onward)=>((long)(anchor+2)<<32)|(uint)onward;

    private static void Write(AnchorCache cache,int node,long value)
    {
        int region=cache.Atlas.Region[node];
        if(region<0)return;
        if(cache.Marks[region]!=cache.FillStamp)
        {
            // The region's first entry since the cache started again: its old entries go, then the mark (a release
            // after the clears), so a reader that sees the mark sees no entry of an earlier fill.
            var s=cache.Atlas.Sectors[region];
            for(int k=0;k<s.Count;k++)cache.Entries[s.Node(k)]=0;
            Volatile.Write(ref cache.Marks[region],(byte)cache.FillStamp);
        }
        Volatile.Write(ref cache.Entries[node],value);
    }

    // The node's entry, filling its descent first (the old any-angle post-pass, iteratively). Every filled node's whole
    // descent is filled too, so the scan below only reads.
    private long Fill(AnchorCache cache,int node,int profile)
    {
        long known=Read(cache,node);
        return known!=0?known:FillDescent(cache,node,profile,Grid.NodeCount);
    }

    // The chain holds at most Segment nodes of the descent: when it goes on past them, the rest is filled first (a
    // recursion as deep as the descent's length over Segment) and the segment walked again. Every entry is the same
    // as from one chain over the whole descent. budget: the steps left before a descent counts as endless (a field's
    // never is: it always arrives).
    private long FillDescent(AnchorCache cache,int node,int profile,int budget)
    {
        int count=0,n=node;
        long terminal;
        while(true)
        {
            terminal=Read(cache,n);
            if(terminal!=0)break;
            int next=Next(n,profile);
            if(next<0 || count>=budget){terminal=Pack(-1,int.MaxValue);Write(cache,n,terminal);break;}
            if(next==n){terminal=Pack(n,0);Write(cache,n,terminal);break;}
            if(count==Segment)
            {
                terminal=FillDescent(cache,n,profile,budget-Segment);
                for(int i=0,at=node;i<count;i++){chain[i]=at;at=Next(at,profile);}
                break;
            }
            chain[count++]=n;
            n=next;
        }
        int radius=cache.Radius;
        long afterValue=terminal;
        for(int i=count-1;i>=0;i--)
        {
            int at=chain[i],after=i+1<count?chain[i+1]:n;
            int far=(int)(afterValue>>32)-2;
            long value;
            if(far<0)value=Pack(-1,int.MaxValue);
            else
            {
                var c=Grid.CenterOf(at);
                int chosen=after;
                if(far!=after && Sweep(c,Bend(far,profile),radius))chosen=far;
                else
                {
                    // Across the edge of the anchor's shadow: walk the successor's descent toward its anchor.
                    for(int k=Next(after,profile),misses=0;k>=0 && k!=far && misses<AnchorPatience;k=Next(k,profile))
                    {
                        if(Sweep(c,Bend(k,profile),radius)){chosen=k;misses=0;}
                        else misses++;
                        if(Next(k,profile)==k)break;
                    }
                }
                long onward=(int)(chosen==after?afterValue:Read(cache,chosen));
                value=onward==int.MaxValue?Pack(chosen,int.MaxValue)
                    :Pack(chosen,(int)Math.Min(onward+Distance(c,Bend(chosen,profile)),int.MaxValue-1));
            }
            Write(cache,at,value);
            afterValue=value;
        }
        return count>0?afterValue:terminal;
    }
}
