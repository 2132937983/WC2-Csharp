using Microsoft.Xna.Framework;

namespace WC2.MapRuntime;

/// <summary>Display-only label fitting. Authored baselines stay fixed; the ink
/// rectangle keeps at least two thirds of its area in its region. No picking
/// or adjacency uses this geometry.</summary>
public static class MapLabelLayout
{
    public static float FitScale(MapRegion region, Vector2 baseline, float span, MapBounds ink)
    {
        if (ink.Width <= 0 || ink.Height <= 0 || span <= 0) return 0;
        float upper = Math.Min(span * .32f * .765f / MapFontAtlas.FontPixels, span * .85f / (2f / 3f) / ink.Width);
        // Labels are allowed to be explicitly authored outside a region. Keep
        // those placements, while still sizing them from the region, not pixels.
        if (!region.Contains(baseline.X, baseline.Y)) return upper;
        if (Fits(region, baseline, ink, upper)) return upper;
        float lower = 0;
        for (int i = 0; i < 18; i++)
        {
            float middle = (lower + upper) * .5f;
            if (Fits(region, baseline, ink, middle)) lower = middle;
            else upper = middle;
        }
        float fitted = lower * .97f;
        return Fits(region, baseline, ink, fitted) ? fitted : lower;
    }

    public static bool Fits(MapRegion region, Vector2 baseline, MapBounds ink, float scale)
    {
        if (scale <= 0) return true;
        return Coverage(region, baseline, ink, scale) >= 2d / 3d - 1e-6;
    }

    // Clip contour rings to the ink rectangle and measure actual overlap.
    // Subtract holes, rather than accepting a handful of points on land.
    public static double Coverage(MapRegion region, Vector2 baseline, MapBounds ink, float scale)
    {
        if (scale <= 0 || ink.Width <= 0 || ink.Height <= 0) return 1;
        float left = baseline.X + ink.X * scale, top = baseline.Y + ink.Y * scale;
        float right = left + ink.Width * scale, bottom = top + ink.Height * scale;
        double overlap=0;
        foreach(var polygon in region.Polygons)
            for(int ring=0;ring<polygon.Length;ring++)
                overlap+=(ring==0?1:-1)*ClippedArea(polygon[ring],left,top,right,bottom);
        return Math.Clamp(overlap/((double)(right-left)*(bottom-top)),0,1);
    }

    private static double ClippedArea(Vector2[] ring,double left,double top,double right,double bottom)
    {
        var points=ring.Select(v=>(X:(double)v.X,Y:(double)v.Y)).ToList();
        foreach(var (axis,bound,greater) in new[]{(0,left,true),(0,right,false),(1,top,true),(1,bottom,false)}){
            if(points.Count==0)return 0;
            var clipped=new List<(double X,double Y)>();var previous=points[^1];
            double Coordinate((double X,double Y) p)=>axis==0?p.X:p.Y;
            bool Inside((double X,double Y) p)=>greater?Coordinate(p)>=bound:Coordinate(p)<=bound;
            foreach(var current in points){
                if(Inside(current)!=Inside(previous)){
                    double t=(bound-Coordinate(previous))/(Coordinate(current)-Coordinate(previous));
                    clipped.Add((previous.X+(current.X-previous.X)*t,previous.Y+(current.Y-previous.Y)*t));
                }
                if(Inside(current))clipped.Add(current);
                previous=current;
            }
            points=clipped;
        }
        double area=0;
        for(int i=1;i+1<points.Count;i++)
            area+=(points[i].X-points[0].X)*(points[i+1].Y-points[0].Y)-(points[i+1].X-points[0].X)*(points[i].Y-points[0].Y);
        return Math.Abs(area)*.5;
    }
}
