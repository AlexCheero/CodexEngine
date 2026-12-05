namespace CodexEngine.Navigation;

// X9: the way out for a body caught in blocked ground (a blocker stamped on top of it, a push into a wall).
public sealed partial class LayeredNavigationGrid
{
    /// <summary>
    /// The nearest place a body can stand, for a body at <paramref name="p"/> whose disc may overlap blocked ground.
    /// Raster grids only; integer and exact, 0 B, safe from any number of jobs while nobody stamps or refreshes.
    /// <para>
    /// A cell qualifies when the disc of <paramref name="radius"/> at its centre touches no blocked cell, leaving out the
    /// cells whose single owner is <paramref name="ignoredOwner"/> (the body's own footprint; 0 leaves out none), and,
    /// for <paramref name="profile"/> 0 or more, when the class stands on it (its occupancy at the last
    /// <see cref="Refresh"/>) and, for <paramref name="component"/> 0 or more, when it lies in that component
    /// (<see cref="Component"/>, <see cref="MainComponent"/>). Cells are searched in square rings out to
    /// <paramref name="maxCells"/> rings from the cell of p. The answer is the qualifying centre nearest to p on the
    /// ground plane, ties to the smallest <c>long</c> squared distance, then the lower node (row-major). When the disc
    /// at p is already clear and p's own cell qualifies, the answer is p itself.
    /// </para>
    /// </summary>
    /// <param name="standAt">Where to stand: the centre found (at the floor), or p.</param>
    /// <param name="step">
    /// The farthest point toward <paramref name="standAt"/> the body can sweep to from p at the radius
    /// (<see cref="NavigationRaster.SweepLimit"/>, owner left out the same way): standAt when it can walk there, p when
    /// its disc at p already overlaps blocked ground (push or place it instead).
    /// </param>
    /// <returns>The node found (on a raster grid, the cell index), or -1 when no cell within the rings qualifies.</returns>
    public int Escape(NavPoint p,int radius,int profile,int component,int maxCells,int ignoredOwner,out NavPoint standAt,out NavPoint step)
    {
        var raster=Raster??throw new InvalidOperationException("Escape needs a raster grid (FromRaster).");
        if(profile>=ProfileCount)throw new ArgumentOutOfRangeException(nameof(profile));
        standAt=step=p;
        if(radius<0)radius=0;
        int[] label=component>=0 && profile>=0?RasterAtlas(profile).Label:null;
        int[] region=label!=null?RasterAtlas(profile).Region:null;
        int cell=Units.Cell;
        long tx=NavMath.FloorDiv((long)p.X-Units.OriginX,cell),tz=NavMath.FloorDiv((long)p.Z-Units.OriginZ,cell);
        bool here=raster.ClearSweep(p.X,p.Z,p.X,p.Z,radius,ignoredOwner);
        if(here && tx>=0 && tx<Width && tz>=0 && tz<Length)
        {
            int own=(int)(tz*Width+tx);
            if(Qualifies(own,(int)tx,(int)tz,radius,profile,component,ignoredOwner,label,region,raster))
            {
                standAt=new(p.X,FloorUnit[own],p.Z);step=standAt;
                return own;
            }
        }
        int best=-1;long bestDistance=long.MaxValue;
        long last=Math.Min(maxCells,Math.Max(Math.Max(Math.Abs(tx),Math.Abs(Width-1-tx)),Math.Max(Math.Abs(tz),Math.Abs(Length-1-tz))));
        for(long k=0;k<=last;k++)
        {
            // Every centre on ring k lies at least (k - 1/2) cells from p.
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
                        EscapeCandidate(p,(int)x,(int)z,radius,profile,component,ignoredOwner,label,region,raster,ref best,ref bestDistance);
                    continue;
                }
                if(tx-k>=0)EscapeCandidate(p,(int)(tx-k),(int)z,radius,profile,component,ignoredOwner,label,region,raster,ref best,ref bestDistance);
                if(tx+k<Width)EscapeCandidate(p,(int)(tx+k),(int)z,radius,profile,component,ignoredOwner,label,region,raster,ref best,ref bestDistance);
            }
        }
        if(best<0)return -1;
        standAt=CenterOf(best);
        if(here)
        {
            int k=raster.SweepLimit(p.X,p.Z,standAt.X,standAt.Z,radius,ignoredOwner);
            long dx=(long)standAt.X-p.X,dz=(long)standAt.Z-p.Z;
            step=k==1024?standAt:new(p.X+(int)(dx*k/1024),p.Y,p.Z+(int)(dz*k/1024));
        }
        return best;
    }

    private void EscapeCandidate(NavPoint p,int x,int z,int radius,int profile,int component,int ignoredOwner,int[] label,int[] region,
                                 NavigationRaster raster,ref int best,ref long bestDistance)
    {
        int half=Units.Cell>>1,node=z*Width+x;
        long dx=Units.OriginX+(long)x*Units.Cell+half-p.X,dz=Units.OriginZ+(long)z*Units.Cell+half-p.Z;
        long d=dx*dx+dz*dz;
        if(d>bestDistance || d==bestDistance && node>best)return;
        if(!Qualifies(node,x,z,radius,profile,component,ignoredOwner,label,region,raster))return;
        bestDistance=d;best=node;
    }

    private bool Qualifies(int node,int x,int z,int radius,int profile,int component,int ignoredOwner,int[] label,int[] region,NavigationRaster raster)
    {
        if(profile>=0)
        {
            if((Occupancy[node]&(1<<profile))==0)return false;
            if(label!=null){int r=region[node];if(r<0 || label[r]!=component)return false;}
        }
        // The clearance (floored, and blind to owners) admits the disc at once; otherwise the exact test decides.
        if(radius<=raster.ClearanceCap && raster.Clearance(x,z)>=radius && (radius>0 || !raster.Blocked(x,z)))return true;
        int cx=raster.CenterX(x),cz=raster.CenterZ(z);
        return raster.ClearSweep(cx,cz,cx,cz,radius,ignoredOwner);
    }
}
