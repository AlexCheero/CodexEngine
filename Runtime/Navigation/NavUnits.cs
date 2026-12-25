namespace CodexEngine.Navigation;

/// <summary>A point in grid units: X and Z span the ground plane, Y is up. See <see cref="NavUnits"/>.</summary>
public readonly record struct NavPoint(int X,int Y,int Z);

/// <summary>
/// The integer frame of a <see cref="LayeredNavigationGrid"/>: <see cref="PerMetre"/> units make a metre, a cell is
/// <see cref="Cell"/> units wide and the grid's corner lies at the origin. <see cref="PerMetre"/> 0 marks a grid that
/// only takes float queries.
/// </summary>
public readonly record struct NavUnits(int PerMetre,int Cell,int OriginX,int OriginY,int OriginZ)
{
    public bool Integral=>PerMetre>0;
}

/// <summary>Exact integer helpers of the integer navigation API.</summary>
public static class NavMath
{
    /// <summary>floor(sqrt(v)).</summary>
    public static ulong Isqrt(ulong v)
    {
        if(v<2)return v;
        ulong r=(ulong)Math.Sqrt(v);
        while(r>uint.MaxValue || r*r>v)r--;
        while(r<uint.MaxValue && (r+1)*(r+1)<=v)r++;
        return r;
    }
    /// <summary>floor(sqrt(v)) of a 128-bit value.</summary>
    public static ulong Isqrt(UInt128 v)
    {
        if(v<=ulong.MaxValue)return Isqrt((ulong)v);
        // (the root of a value next to the largest rounds up to 2^64, whose square is out of range)
        var r=UInt128.Min((UInt128)Math.Sqrt((double)v),ulong.MaxValue);
        while(r*r>v)r--;
        while(r<ulong.MaxValue && (r+1)*(r+1)<=v)r++;
        return (ulong)r;
    }
    /// <summary>floor(a / b) for b &gt; 0.</summary>
    public static long FloorDiv(long a,long b)
    {
        long q=a/b;
        return (a%b!=0 && a<0)?q-1:q;
    }
    /// <summary>a / b rounded half to even (as <see cref="MathF.Round(float)"/>), for a &gt;= 0 and b &gt; 0.</summary>
    internal static long RoundHalfEven(long a,long b)
    {
        long q=a/b,twice=2*(a%b);
        return twice>b || twice==b && (q&1)!=0?q+1:q;
    }
}

/// <summary>
/// Clearance classes on a raster of square cells. A cell centre's clearance (<see cref="NavigationRaster.Clearance"/>)
/// only takes the floored values (cell/2)·sqrt(u² + v²) with u and v 0 or odd, so body radii between two of those
/// values erode the same cells and can share one profile.
/// </summary>
public static class ClearanceClasses
{
    /// <summary>
    /// Groups radii (any order, 0 allowed) into classes: <paramref name="classOf"/>[i] is the class of radius i, and
    /// <paramref name="classRadius"/>[k] the smallest clearance a centre can have that admits class k, ascending. A
    /// radius up to half a cell gets cellUnits / 2 (any open cell). Returns the class count. Load-time code.
    /// </summary>
    public static int Collapse(int cellUnits,ReadOnlySpan<int> radii,Span<int> classOf,Span<int> classRadius)
    {
        if(cellUnits<=0)throw new ArgumentOutOfRangeException(nameof(cellUnits));
        if(classOf.Length<radii.Length)throw new ArgumentException("classOf is shorter than radii.");
        int count=0;
        for(int i=0;i<radii.Length;i++)
        {
            int value=Admit(cellUnits,radii[i]);
            int k=classRadius[..count].IndexOf(value);
            if(k<0)
            {
                if(count>=classRadius.Length)throw new ArgumentException("classRadius is too short.");
                classRadius[count++]=value;
            }
        }
        classRadius[..count].Sort();
        for(int i=0;i<radii.Length;i++)classOf[i]=classRadius[..count].IndexOf(Admit(cellUnits,radii[i]));
        return count;
    }

    /// <summary>The smallest achievable floored centre clearance that is at least <paramref name="radius"/>.</summary>
    public static int Admit(int cellUnits,int radius)
    {
        long c=cellUnits;
        long best=long.MaxValue;
        // u, v in {0, 1, 3, 5, ...}; stop once the axis value alone passes the radius.
        for(long u=0;;u=u==0?1:u+2)
        {
            long axis=(long)NavMath.Isqrt((ulong)(u*c*u*c))>>1;
            if(u>1 && axis>=best)break;
            for(long v=0;v<=u;v=v==0?1:v+2)
            {
                if(u==0 && v==0)continue;
                long value=(long)NavMath.Isqrt((ulong)(u*c*u*c+v*c*v*c))>>1;
                if(value>=radius && value<best)best=value;
                if(value>=radius)break;
            }
            if(u>2*(long)radius/c+3)break;
        }
        return (int)best;
    }
}
