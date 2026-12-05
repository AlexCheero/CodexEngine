namespace CodexEngine.Navigation;

/// <summary>
/// Integer predicates for discs moving in a plane, for lockstep simulations (no floats, the same bits on every machine):
/// a look-ahead clearance test for bodies that steer by changing their heading rather than sliding sideways (wheeled or
/// tracked bodies picking a safe heading among other moving bodies), a heading fan that rotates a direction by whole
/// degrees, and whether a swept disc touches a point (a body driving over something small in its way). Stateless; 0 B;
/// safe from any number of jobs. Coordinates and velocities are integer units (and units per tick); products are
/// taken in 128 bits where they could leave 64.
/// </summary>
public static class DiscMotion
{
    /// <summary>
    /// Whether a disc at A moving by (<paramref name="vx"/>, <paramref name="vz"/>) a tick keeps <paramref name="gap"/>
    /// (centre to centre: both radii plus any spacing) from a disc at B moving by (<paramref name="ux"/>,
    /// <paramref name="uz"/>) over the next <paramref name="horizon"/> ticks: the closest point of the relative motion over
    /// the horizon stays at or beyond the gap. Two discs already inside the gap are clear only while A does not close in
    /// (its own velocity points away from B or along the tangent).
    /// </summary>
    public static bool PredictsClearance(int ax,int az,int bx,int bz,int gap,int vx,int vz,int ux,int uz,int horizon)
    {
        long ox=(long)ax-bx,oz=(long)az-bz,gapSq=(long)gap*gap;
        if(ox*ox+oz*oz<gapSq)return (long)vx*ox+(long)vz*oz>=0;
        long rx=((long)vx-ux)*horizon,rz=((long)vz-uz)*horizon;
        long lengthSq=rx*rx+rz*rz;
        if(lengthSq==0)return true;
        long along=Math.Clamp(-(ox*rx+oz*rz),0,lengthSq);
        long cx=ox+(long)((Int128)along*rx/lengthSq),cz=oz+(long)((Int128)along*rz/lengthSq);
        return (Int128)cx*cx+(Int128)cz*cz>=gapSq;
    }

    /// <summary>
    /// A direction turned by an angle given as its unit vector in thousandths (cos·1000, sin·1000; counter-clockwise from
    /// +X toward +Z for a positive sine), truncated toward zero: the candidates of a heading fan around a wanted direction.
    /// </summary>
    public static void Rotate(int dx,int dz,int cosMilli,int sinMilli,out int rx,out int rz)
    {
        rx=(int)(((long)dx*cosMilli-(long)dz*sinMilli)/1000);
        rz=(int)(((long)dx*sinMilli+(long)dz*cosMilli)/1000);
    }

    /// <summary>
    /// Whether a disc of <paramref name="radius"/> swept from A to B passes strictly within the radius of the point P
    /// (touching is not a hit). For a body against a small round thing in its way, pass the sum of both radii.
    /// </summary>
    public static bool SweepTouchesPoint(int ax,int az,int bx,int bz,int px,int pz,int radius)
    {
        long vx=(long)bx-ax,vz=(long)bz-az,dx=(long)px-ax,dz=(long)pz-az;
        long length=vx*vx+vz*vz,dot=dx*vx+dz*vz,radiusSq=(long)radius*radius;
        if(dot<=0)return dx*dx+dz*dz<radiusSq;
        if(dot>=length){long ex=(long)px-bx,ez=(long)pz-bz;return ex*ex+ez*ez<radiusSq;}
        Int128 cross=dx*vz-dz*vx;
        return cross*cross<(Int128)radiusSq*length;
    }
}
