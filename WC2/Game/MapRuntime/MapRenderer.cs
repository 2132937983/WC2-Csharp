using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WC2.MapRuntime;

public readonly record struct MapOverlay(int AreaId, Color Color, bool AfterFill = false);

/// <summary>Map-object GPU renderer usable inside the game UI's current viewport.</summary>
public sealed class MapRenderer : IDisposable
{
    private readonly MapDocument document;
    private readonly MapGeometry geometry;
    private readonly MapMesh mesh;
    private readonly MapBackgroundCache background;
    private readonly GraphicsDevice device;
    private readonly BasicEffect effect;
    private readonly SpriteBatch sprites;
    private readonly VertexBuffer vertices;
    private readonly IndexBuffer fills, lines;
    private readonly RasterizerState rasterizer = new() { CullMode = CullMode.None, ScissorTestEnable = true };
    private readonly Dictionary<(int, int, int), (Texture2D Texture, long Used)> tiles = new();
    private readonly Dictionary<(int, int, int), Task<string>> pending = new();
    private readonly HashSet<(int, int, int)> failedTiles = new();
    private readonly Color[] colors;
    private readonly MapAttributes attributes;
    private readonly MapDecoration decoration;
    private long frame;
    public MapRenderer(GraphicsDevice device, MapGeometry geometry, MapMesh mesh, MapAttributes attributes = null, MapPresentation presentation = null)
    {
        this.device = device; this.geometry = geometry; this.mesh = mesh; document = geometry.Document;
        this.attributes = attributes ?? new(geometry, document.Links == null ? null : new MapLinks(geometry, document.Links));
        decoration = new(device,geometry,mesh,this.attributes,presentation??new(geometry,mesh));
        background = new(document, GetDocumentPath("map-cache"));
        effect = new(device) { VertexColorEnabled = true, LightingEnabled = false };
        sprites = new(device);
        vertices = new(device, typeof(VertexPositionColor), mesh.Vertices.Length, BufferUsage.WriteOnly); vertices.SetData(mesh.Vertices);
        fills = new(device, IndexElementSize.ThirtyTwoBits, mesh.FillIndices.Length, BufferUsage.WriteOnly); fills.SetData(mesh.FillIndices);
        lines = new(device, IndexElementSize.ThirtyTwoBits, mesh.BorderIndices.Length, BufferUsage.WriteOnly); lines.SetData(mesh.BorderIndices);
        colors = geometry.Regions.Select(region => MapMesh.RegionColor(document, region)).ToArray();
    }
    private void UploadCompletedTiles()
    {
        foreach (var item in pending.Where(pair => pair.Value.IsCompleted).ToArray())
        {
            pending.Remove(item.Key);
            try { using var stream = File.OpenRead(item.Value.GetAwaiter().GetResult()); tiles[item.Key] = (Texture2D.FromStream(device, stream), frame); }
            catch (Exception error) { failedTiles.Add(item.Key); Log("Map tile failed: " + error.Message); }
        }
    }
    // Called on the graphics thread while the loading screen is still visible.
    // Tile rasterization runs in the background; GPU uploads stay on this thread.
    public bool PrepareView(MapBounds view, float pixelsPerUnit)
    {
        UploadCompletedTiles();
        int level = Math.Clamp((int)Math.Floor(Math.Log2(1 / Math.Max(.00001f, pixelsPerUnit))), -3, 8);
        float span = (float)(MapBackgroundCache.TilePixels * MapBackgroundCache.UnitsPerPixel(level));
        int minX = Math.Max(0, (int)MathF.Floor(view.X / span)), minY = Math.Max(0, (int)MathF.Floor(view.Y / span));
        int maxX = Math.Min((int)Math.Ceiling(document.Crop.Width / span) - 1, (int)MathF.Floor((view.X + view.Width) / span));
        int maxY = Math.Min((int)Math.Ceiling(document.Crop.Height / span) - 1, (int)MathF.Floor((view.Y + view.Height) / span));
        bool ready = true;
        for (int y = minY; y <= maxY; y++) for (int x = minX; x <= maxX; x++) {
            var key = (level, x, y);
            if (tiles.ContainsKey(key) || failedTiles.Contains(key)) continue;
            ready = false;
            if (!pending.ContainsKey(key) && pending.Count < 8) pending[key] = background.GetTileAsync(level, x, y);
        }
        return ready;
    }
    public void Draw(Matrix transform, MapBounds view, float pixelsPerUnit, Rectangle clip,
        Func<int, Color> colorForRegion, IReadOnlyList<MapOverlay> overlays, int selectedArea = -1, Func<int,bool> enabled = null, bool annotations = true)
    {
        ++frame;
        UploadCompletedTiles();
        while (tiles.Count > 32) { var oldest = tiles.OrderBy(pair => pair.Value.Used).First(); oldest.Value.Texture.Dispose(); tiles.Remove(oldest.Key); }
        for (int id = 0; id < colors.Length; id++)
        {
            var color = colorForRegion(id); if (colors[id] == color) continue;
            colors[id] = color; var range = mesh.AreaVertices[id];
            for (int i = range.FirstIndex; i < range.FirstIndex + range.IndexCount; i++) mesh.Vertices[i].Color = color;
            vertices.SetData(range.FirstIndex * VertexPositionColor.VertexDeclaration.VertexStride, mesh.Vertices,
                range.FirstIndex, range.IndexCount, VertexPositionColor.VertexDeclaration.VertexStride);
        }
        var oldRaster = device.RasterizerState; var oldBlend = device.BlendState;
        var oldDepth = device.DepthStencilState; var oldClip = device.ScissorRectangle;
        var oldSampler = device.SamplerStates[0];
        try
        {
            device.ScissorRectangle = clip;
            effect.World = transform; effect.View = Matrix.Identity;
            effect.Projection = Matrix.CreateOrthographicOffCenter(0, device.Viewport.Width, device.Viewport.Height, 0, 0, 1);
            void DrawTerrain(bool waterOnly) {
                if(document.Source.Appearance != "geography-neutral")return;
                device.SetVertexBuffer(vertices); device.Indices=fills;device.BlendState=BlendState.NonPremultiplied;
                device.DepthStencilState=DepthStencilState.None;device.RasterizerState=rasterizer;
                effect.VertexColorEnabled=false;effect.Alpha=1;
                for(int id=0;id<attributes.Domains.Length;id++){
                    bool sea=attributes.Domains[id]=="sea";if(waterOnly&&!sea||!geometry.Regions[id].Bounds.Intersects(view))continue;
                    effect.DiffuseColor=(sea?new Color(177,204,215):new Color(233,226,207)).ToVector3();var range=mesh.Areas[id];
                    foreach(var pass in effect.CurrentTechnique.Passes){pass.Apply();device.DrawIndexedPrimitives(PrimitiveType.TriangleList,0,range.FirstIndex,range.IndexCount/3);}
                }
            }
            DrawTerrain(false);
            int level = Math.Clamp((int)Math.Floor(Math.Log2(1 / Math.Max(.00001f, pixelsPerUnit))), -3, 8);
            float span = (float)(MapBackgroundCache.TilePixels * MapBackgroundCache.UnitsPerPixel(level));
            int minX = Math.Max(0, (int)MathF.Floor(view.X / span)), minY = Math.Max(0, (int)MathF.Floor(view.Y / span));
            int maxX = Math.Min((int)Math.Ceiling(document.Crop.Width / span) - 1, (int)MathF.Floor((view.X + view.Width) / span));
            int maxY = Math.Min((int)Math.Ceiling(document.Crop.Height / span) - 1, (int)MathF.Floor((view.Y + view.Height) / span));
            sprites.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied, SamplerState.LinearClamp,
                DepthStencilState.None, rasterizer, transformMatrix: transform);
            for (int y = minY; y <= maxY; y++) for (int x = minX; x <= maxX; x++)
            {
                var key = (level, x, y);
                if (tiles.TryGetValue(key, out var tile)) {
                    sprites.Draw(tile.Texture, new Vector2(x * span, y * span), null, Color.White, 0, Vector2.Zero,
                        span / MapBackgroundCache.TilePixels, SpriteEffects.None, 0); tiles[key] = (tile.Texture, frame);
                } else if (!pending.ContainsKey(key) && !failedTiles.Contains(key) && pending.Count < 8) pending[key] = background.GetTileAsync(level, x, y);
            }
            sprites.End();
            DrawTerrain(true);
            device.SetVertexBuffer(vertices); device.BlendState = BlendState.NonPremultiplied;
            device.DepthStencilState = DepthStencilState.None; device.RasterizerState = rasterizer;
            effect.World = transform; effect.View = Matrix.Identity;
            effect.Projection = Matrix.CreateOrthographicOffCenter(0, device.Viewport.Width, device.Viewport.Height, 0, 0, 1);
            void DrawOverlays(bool afterFill) {
                effect.VertexColorEnabled = false; device.Indices = fills;
                foreach (var overlay in overlays) {
                    int id = overlay.AreaId;
                    if (overlay.Color.A == 0 || overlay.AfterFill != afterFill || id < 0 || id >= mesh.Areas.Length ||
                        !geometry.Regions[id].Bounds.Intersects(view)) continue;
                    effect.Alpha = overlay.Color.A / 255f;
                    // BasicEffect premultiplies its material RGB by Alpha.
                    // The engine uses NonPremultiplied blending and straight
                    // sprite colors; keep the same RGB for polygon overlays.
                    effect.DiffuseColor = overlay.Color.ToVector3() / effect.Alpha;
                    var fill = mesh.Areas[id];
                    foreach (var pass in effect.CurrentTechnique.Passes) { pass.Apply();
                        device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, fill.FirstIndex, fill.IndexCount / 3); }
                }
            }
            DrawOverlays(false);
            effect.VertexColorEnabled = true; effect.DiffuseColor = Vector3.One; effect.Alpha = 1; device.Indices = fills;
            foreach (var pass in effect.CurrentTechnique.Passes) { pass.Apply(); foreach (var batch in mesh.FillBatches)
                if (batch.Bounds.Intersects(view)) device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, batch.FirstIndex, batch.IndexCount / 3); }
            DrawOverlays(true);
            effect.VertexColorEnabled = false; effect.DiffuseColor = new(.08f, .1f, .11f); effect.Alpha = 1; device.Indices = lines;
            foreach (var pass in effect.CurrentTechnique.Passes) { pass.Apply(); foreach (var batch in mesh.BorderBatches)
                if (batch.Bounds.Intersects(view)) device.DrawIndexedPrimitives(PrimitiveType.LineList, 0, batch.FirstIndex, batch.IndexCount / 2); }
            if (selectedArea >= 0 && selectedArea < mesh.AreaBorders.Length && geometry.Regions[selectedArea].Bounds.Intersects(view))
            {
                var border = mesh.AreaBorders[selectedArea];
                var outline = new Color { PackedValue = CScene.SelectedOutlineColor };
                // Feather outward in physical pixels: a quiet halo, a soft
                // shoulder, then a thin warm center instead of an opaque band.
                for (int stroke = 0; stroke < 13; stroke++) {
                    int dx, dy;
                    if (stroke < 8) {
                        dx = stroke < 4 ? (stroke == 0 ? -2 : stroke == 1 ? 2 : 0) : ((stroke & 1) == 0 ? -1 : 1);
                        dy = stroke < 4 ? (stroke == 2 ? -2 : stroke == 3 ? 2 : 0) : (stroke < 6 ? -1 : 1);
                        effect.Alpha = .12f;
                    } else if (stroke < 12) {
                        dx = stroke == 8 ? -1 : stroke == 9 ? 1 : 0;
                        dy = stroke == 10 ? -1 : stroke == 11 ? 1 : 0;
                        effect.Alpha = .32f;
                    } else { dx = dy = 0; effect.Alpha = outline.A / 255f; }
                    effect.DiffuseColor = outline.ToVector3() / effect.Alpha;
                    effect.World = transform * Matrix.CreateTranslation(dx, dy, 0);
                    foreach (var pass in effect.CurrentTechnique.Passes) { pass.Apply();
                        device.DrawIndexedPrimitives(PrimitiveType.LineList, 0, border.FirstIndex, border.IndexCount / 2); }
                }
            }
            decoration.DrawRivers(device,effect,transform,pixelsPerUnit);
            sprites.Begin(SpriteSortMode.Deferred,BlendState.NonPremultiplied,SamplerState.LinearClamp,DepthStencilState.None,rasterizer);
            if(annotations)decoration.DrawAnnotations(sprites,transform,pixelsPerUnit,clip,geometry,view,enabled??(_=>true));
            sprites.End();
        }
        finally { device.RasterizerState = oldRaster; device.BlendState = oldBlend; device.DepthStencilState = oldDepth;
            device.ScissorRectangle = oldClip; device.SamplerStates[0] = oldSampler; }
    }
    public void DrawAnnotations(Matrix transform,MapBounds view,float pixelsPerUnit,Rectangle clip,Func<int,bool> enabled,bool markers=true,bool names=true)
    {
        var raster=device.RasterizerState;var blend=device.BlendState;var depth=device.DepthStencilState;
        var scissor=device.ScissorRectangle;var sampler=device.SamplerStates[0];
        try{
            device.ScissorRectangle=clip;
            sprites.Begin(SpriteSortMode.Deferred,BlendState.NonPremultiplied,SamplerState.LinearClamp,DepthStencilState.None,rasterizer);
            decoration.DrawAnnotations(sprites,transform,pixelsPerUnit,clip,geometry,view,enabled,markers,names);sprites.End();
        }finally{device.RasterizerState=raster;device.BlendState=blend;device.DepthStencilState=depth;device.ScissorRectangle=scissor;device.SamplerStates[0]=sampler;}
    }
    public void Dispose()
    {
        background.Dispose(); decoration.Dispose(); foreach (var tile in tiles.Values) tile.Texture.Dispose();
        vertices.Dispose(); fills.Dispose(); lines.Dispose(); effect.Dispose(); sprites.Dispose(); rasterizer.Dispose();
    }
}
