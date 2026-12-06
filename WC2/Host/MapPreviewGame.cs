using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using WC2.MapRuntime;

namespace WC2;

/// <summary>New map-object preview. It does not initialise legacy campaigns or zone textures.</summary>
public sealed class MapPreviewGame : Game
{
    private readonly string fileName, savePath;
    private readonly GraphicsDeviceManager graphics;
    private MapDocument document;
    private MapGeometry geometry;
    private MapMesh mesh;
    private MapRenderer mapRenderer;
    private Task<(MapDocument, MapGeometry, MapMesh)> loading;
    private Vector2 center;
    private float zoom;
    private MouseState previousMouse;
    private KeyboardState previousKeys;
    private Point press;
    private bool dragged;
    private int? hovered;
    private double elapsed;
    private bool shot;
    private string status = "Loading map...";
    public MapPreviewGame(string mapFile, string output, int width, int height)
    {
        fileName = Path.GetFullPath(mapFile);
        savePath = output == null ? Path.Combine(Path.GetDirectoryName(fileName)!, "map.saved.json") : Path.GetFullPath(output);
        graphics = new(this) { PreferredBackBufferWidth = width, PreferredBackBufferHeight = height, GraphicsProfile = GraphicsProfile.HiDef,
            SynchronizeWithVerticalRetrace = true };
        IsMouseVisible = true; IsFixedTimeStep = false; Window.AllowUserResizing = true;
        Window.Title = "Map object preview";
    }
    protected override void LoadContent()
    {
        loading = Task.Run(() => { var map = MapDocument.Load(fileName); var shape = new MapGeometry(map);
            return (map, shape, new MapMesh(shape)); });
        previousMouse = Mouse.GetState(); previousKeys = Keyboard.GetState();
    }
    private void Install()
    {
        (document, geometry, mesh) = loading.GetAwaiter().GetResult();
        mapRenderer = new(GraphicsDevice, geometry, mesh);
        ResetView();
        if (document.View.Zoom > 0) { zoom = document.View.Zoom; center = new(document.View.X, document.View.Y); }
        if (document.SelectedRegion < 0 || document.SelectedRegion >= geometry.Regions.Length) document.SelectedRegion = null;
        status = $"{document.Name} | {geometry.Regions.Length} regions | S save | C color | R fit";
        Log($"Map preview ready: {document.Id}, {geometry.Regions.Length} regions; source SVG/raster crop tiles are generated on demand");
    }
    private void ResetView()
    {
        center = new((float)document.Crop.Width / 2, (float)document.Crop.Height / 2);
        zoom = Math.Min(GraphicsDevice.Viewport.Width / (float)document.Crop.Width, GraphicsDevice.Viewport.Height / (float)document.Crop.Height) * .94f;
    }
    private Vector2 World(Point p) => center + (new Vector2(p.X, p.Y) - new Vector2(GraphicsDevice.Viewport.Width, GraphicsDevice.Viewport.Height) / 2) / zoom;
    private bool Pressed(KeyboardState keys, Keys key) => keys.IsKeyDown(key) && !previousKeys.IsKeyDown(key);
    protected override void Update(GameTime time)
    {
        elapsed += time.ElapsedGameTime.TotalSeconds;
        if (WC2Game.ExitAfterSeconds > 0 && elapsed >= WC2Game.ExitAfterSeconds && shot) Exit();
        if (document == null)
        {
            if (loading?.IsCompleted == true) { try { Install(); } catch (Exception error) { status = error.Message; Log("Map preview load failed: " + error); document = null; Environment.ExitCode = 1; Exit(); } }
            Window.Title = status; return;
        }
        var mouse = Mouse.GetState(); var keys = Keyboard.GetState();
        if (keys.IsKeyDown(Keys.Escape)) Exit();
        if (IsActive)
        {
            if (mouse.LeftButton == ButtonState.Pressed && previousMouse.LeftButton == ButtonState.Released) { press = mouse.Position; dragged = false; }
            if (mouse.LeftButton == ButtonState.Pressed && previousMouse.LeftButton == ButtonState.Pressed)
            {
                if (Vector2.Distance(new(press.X, press.Y), new(mouse.X, mouse.Y)) > 3) dragged = true;
                if (dragged) center -= new Vector2(mouse.X - previousMouse.X, mouse.Y - previousMouse.Y) / zoom;
            }
            if (mouse.ScrollWheelValue != previousMouse.ScrollWheelValue)
            {
                var anchor = World(mouse.Position);
                zoom = Math.Clamp(zoom * MathF.Pow(1.15f, (mouse.ScrollWheelValue - previousMouse.ScrollWheelValue) / 120f), .002f, 64);
                center = anchor - (new Vector2(mouse.X, mouse.Y) - new Vector2(GraphicsDevice.Viewport.Width, GraphicsDevice.Viewport.Height) / 2) / zoom;
            }
            if (document.RepeatX) center.X = ((center.X % (float)document.Crop.Width) + (float)document.Crop.Width) % (float)document.Crop.Width;
            var point = World(mouse.Position); hovered = geometry.HitTest(point.X, point.Y);
            if (mouse.LeftButton == ButtonState.Released && previousMouse.LeftButton == ButtonState.Pressed && !dragged)
                document.SelectedRegion = hovered;
            if (Pressed(keys, Keys.R)) ResetView();
            if (Pressed(keys, Keys.C) && document.SelectedRegion is int id)
            {
                string[] palette = { "#ce796b80", "#76ac7980", "#678fca80", "#c7ac6980" };
                int current = Array.IndexOf(palette, document.RegionColors.GetValueOrDefault(id));
                document.RegionColors[id] = palette[(current + 1) % palette.Length];

            }
            if (Pressed(keys, Keys.S))
            {
                try { document.View = new() { X = center.X, Y = center.Y, Zoom = zoom }; document.Save(savePath); status = "Saved map object: " + savePath; Log(status); }
                catch (Exception error) { status = "Map save failed: " + error.Message; Log(status); }
            }
        }
        previousMouse = mouse; previousKeys = keys;
        Window.Title = status + (document.SelectedRegion.HasValue ? $" | selected {document.SelectedRegion} (source {geometry.Regions[document.SelectedRegion.Value].SourceId})" : "");
        base.Update(time);
    }
    protected override void Draw(GameTime time)
    {
        GraphicsDevice.Clear(new Color(30, 34, 38));
        if (document != null)
        {
            float width = (float)document.Crop.Width;
            float halfWidth = GraphicsDevice.Viewport.Width / zoom / 2, halfHeight = GraphicsDevice.Viewport.Height / zoom / 2;
            int first = document.RepeatX ? (int)Math.Floor((center.X - halfWidth) / width) : 0;
            int last = document.RepeatX ? (int)Math.Floor((center.X + halfWidth) / width) : 0;
            // Limit absurdly zoomed-out repeats while keeping picking periodic.
            first = Math.Max(first, -8); last = Math.Min(last, 8);
            for (int copy = first; copy <= last; copy++) DrawMap(copy * width, halfWidth, halfHeight);
        }
        if (!shot && WC2Game.ExitAfterSeconds > 0 && elapsed >= WC2Game.ExitAfterSeconds)
        {
            shot = true;
            if (!string.IsNullOrEmpty(WC2Game.ScreenshotPath))
            {
                var viewport = GraphicsDevice.Viewport; var data = new Color[viewport.Width * viewport.Height]; GraphicsDevice.GetBackBufferData(data);
                using var texture = new Texture2D(GraphicsDevice, viewport.Width, viewport.Height); texture.SetData(data);
                string file = Path.GetFullPath(WC2Game.ScreenshotPath); Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                using var stream = File.Create(file); texture.SaveAsPng(stream, viewport.Width, viewport.Height);
            }
        }
        base.Draw(time);
    }
    private void DrawMap(float offset, float halfWidth, float halfHeight)
    {
        var view = new MapBounds(center.X - halfWidth - offset, center.Y - halfHeight, halfWidth * 2, halfHeight * 2);
        if (!view.Intersects(new(0, 0, (float)document.Crop.Width, (float)document.Crop.Height))) return;
        Matrix transform = Matrix.CreateTranslation(offset - center.X, -center.Y, 0) * Matrix.CreateScale(zoom, zoom, 1) *
            Matrix.CreateTranslation(GraphicsDevice.Viewport.Width / 2f, GraphicsDevice.Viewport.Height / 2f, 0);
        var overlays = new List<MapOverlay>();
        if (hovered is int hover && hover != document.SelectedRegion) overlays.Add(new(hover, new Color(220,235,250,45)));
        if (document.SelectedRegion is int selected) overlays.Add(new(selected, new Color(255,207,80,110)));
        mapRenderer.Draw(transform, view, zoom, GraphicsDevice.Viewport.Bounds,
            id => MapMesh.RegionColor(document, geometry.Regions[id]), overlays, document.SelectedRegion ?? -1);
    }

    protected override void UnloadContent()
    {
        mapRenderer?.Dispose();
        base.UnloadContent();
    }
}
