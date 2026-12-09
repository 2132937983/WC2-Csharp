using System.Text.Json;
using Microsoft.Xna.Framework;

namespace WC2.MapRuntime;

public sealed record MapRenderPoints(Vector2 Army, Vector2 Flag, Vector2 Marker, Vector2 Label, Vector2 Building)
{
    public Vector2 Installation {get;init;}=Building;
}

/// <summary>Map-local presentation anchors, independent of gameplay adjacency and attributes.</summary>
public sealed class MapPresentation
{
    public MapRenderPoints[] Regions { get; }
    public float[] Spans { get; }
    public MapPresentation(MapGeometry geometry, MapMesh mesh)
    {
        var map=geometry.Document;
        Regions=new MapRenderPoints[geometry.Regions.Length];Spans=new float[Regions.Length];
        for(int id=0;id<Regions.Length;id++){
            var range=mesh.Areas[id];double area=0,largest=-1;Vector2 fallback=default;
            for(int i=range.FirstIndex;i<range.FirstIndex+range.IndexCount;i+=3){
                var a=mesh.Vertices[mesh.FillIndices[i]].Position;var b=mesh.Vertices[mesh.FillIndices[i+1]].Position;var c=mesh.Vertices[mesh.FillIndices[i+2]].Position;
                double triangle=Math.Abs((double)(b.X-a.X)*(c.Y-a.Y)-(double)(b.Y-a.Y)*(c.X-a.X))/2;area+=triangle;
                if(triangle>largest){largest=triangle;fallback=new((a.X+b.X+c.X)/3,(a.Y+b.Y+c.Y)/3);}
            }
            Spans[id]=(float)Math.Sqrt(area);
            if(map.RegionPresentation==null)Regions[id]=Generate(geometry.Regions[id],fallback,Spans[id]);
        }
        if(map.RegionPresentation==null)return;
        using var json=JsonDocument.Parse(File.ReadAllText(map.Resolve(map.RegionPresentation.Uri)));var root=json.RootElement;
        if(root.GetProperty("format").GetString()!="wc2-region-presentation"||root.GetProperty("version").GetInt32()!=1||
            root.GetProperty("coordinateSpace").GetString()!="map-local"||root.GetProperty("topologyId").GetString()!=map.TopologyId)
            throw new InvalidDataException("Presentation table topology/version mismatch");
        if(root.TryGetProperty("geometryRevision",out var revision)&&revision.GetString()!=map.Revision)
            throw new InvalidDataException("Presentation points belong to another geometry revision");
        var seen=new HashSet<int>();
        foreach(var entry in root.GetProperty("entries").EnumerateArray()){
            int id=entry.GetProperty("areaId").GetInt32();
            if(id<0||id>=Regions.Length||!seen.Add(id)||entry.GetProperty("sourceRegionId").ToString()!=geometry.Regions[id].SourceId)
                throw new InvalidDataException("Presentation region ID mismatch");
            Vector2 Read(string key){var p=entry.GetProperty(key);if(p.GetArrayLength()!=2)throw new InvalidDataException("Invalid render point");
                var point=new Vector2(p[0].GetSingle(),p[1].GetSingle());if(!float.IsFinite(point.X)||!float.IsFinite(point.Y))throw new InvalidDataException("Nonfinite render point");return point;}
            var points=new MapRenderPoints(Read("army"),Read("flag"),Read("marker"),Read("label"),Read("building")){
                Installation=entry.TryGetProperty("installation",out _)?Read("installation"):Read("building")};
            foreach(var point in new[]{points.Army,points.Flag,points.Marker,points.Building,points.Installation})
                if(!geometry.Regions[id].Contains(point.X,point.Y))throw new InvalidDataException($"Render point outside its region: {id}");
            Regions[id]=points;
        }
        if(seen.Count!=Regions.Length)throw new InvalidDataException("Incomplete presentation table");
    }
    public static MapRenderPoints Generate(MapRegion region,Vector2 fallback,float span)
    {
        var candidates=new List<(Vector2 Point,float Clearance)>();
        void Add(Vector2 p){if(!region.Contains(p.X,p.Y))return;float distance=float.MaxValue;
            foreach(var polygon in region.Polygons)foreach(var ring in polygon)for(int i=0;i<ring.Length;i++){
                var a=ring[i];var delta=ring[(i+1)%ring.Length]-a;float t=Math.Clamp(Vector2.Dot(p-a,delta)/Math.Max(1e-20f,delta.LengthSquared()),0,1);
                distance=Math.Min(distance,Vector2.Distance(p,a+t*delta));}
            candidates.Add((p,distance));}
        Add(fallback);var b=region.Bounds;
        for(int y=1;y<10;y++)for(int x=1;x<10;x++)Add(new(b.X+b.Width*x/10,b.Y+b.Height*y/10));
        if(candidates.Count==0)return new(fallback,fallback,fallback,fallback,fallback);
        var center=candidates.MaxBy(p=>p.Clearance);float clearance=center.Clearance;
        Vector2 Near(Vector2 target)=>candidates.Where(p=>p.Clearance>=clearance*.2f).MinBy(p=>Vector2.DistanceSquared(p.Point,target)).Point;
        var army=center.Point;
        var building=Near(army-new Vector2(span*.32f,span*.25f));
        var marker=Near(army+new Vector2(-span*.28f,span*.28f));
        return new(army,building,
            marker,marker+new Vector2(span*.18f,span*.085f),building){Installation=Near(army+new Vector2(span*.3f,span*.28f))};
    }
}
