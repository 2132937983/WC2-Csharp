using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using SkiaSharp;
using Svg.Skia;

namespace WC2.MapRuntime;

/// <summary>Source SVG -> visible crop tiles. PNGs are disposable caches, not per-level assets.</summary>
public sealed class MapBackgroundCache : IDisposable
{
    public const int TilePixels = 512;
    private readonly MapDocument document;
    private readonly string folder;
    private readonly SKSvg svg;
    private readonly SKBitmap bitmap;
    private readonly SemaphoreSlim gate = new(1);
    private readonly CancellationTokenSource stop = new();
    private int disposed;
    public string CacheKey { get; }
    public MapBackgroundCache(MapDocument map, string cacheRoot)
    {
        document = map;
        string source = map.Resolve(map.Source.Uri);
        string sourceHash = MapDocument.HashFile(source);
        CacheKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        { format = 1, sourceHash, map.Source.Width, map.Source.Height, map.Source.RepeatX, map.Crop, TilePixels })))).ToLowerInvariant();
        folder = Path.Combine(cacheRoot, "background", CacheKey);
        Directory.CreateDirectory(folder);
        if (Path.GetExtension(source).Equals(".svg", StringComparison.OrdinalIgnoreCase))
        { svg = new SKSvg(); svg.Load(source); if (svg.Picture == null) { svg.Dispose(); throw new InvalidDataException("Cannot read source SVG"); } }
        else bitmap = SKBitmap.Decode(source) ?? throw new InvalidDataException("Cannot decode base image");
    }
    public static double UnitsPerPixel(int level) => Math.Pow(2, level);
    public string TilePath(int level, int x, int y) => Path.Combine(folder, $"{level}_{x}_{y}.png");
    public async Task<string> GetTileAsync(int level, int x, int y)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        if (level < -3 || level > 8 || x < 0 || y < 0) throw new ArgumentOutOfRangeException(nameof(level));
        string path = TilePath(level, x, y);
        if (File.Exists(path)) return path;
        await gate.WaitAsync(stop.Token).ConfigureAwait(false);
        try
        {
            stop.Token.ThrowIfCancellationRequested();
            if (File.Exists(path)) return path;
            return await Task.Run(() => Rasterize(path, level, x, y), stop.Token).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }
    private string Rasterize(string path, int level, int tileX, int tileY)
    {
        double units = UnitsPerPixel(level), span = TilePixels * units;
        double localX = tileX * span, localY = tileY * span;
        using var surface = SKSurface.Create(new SKImageInfo(TilePixels, TilePixels, SKColorType.Rgba8888, SKAlphaType.Premul));
        if (surface == null) throw new InvalidOperationException("Could not allocate background tile");
        var canvas = surface.Canvas; canvas.Clear(SKColors.Transparent);
        canvas.Scale((float)(1 / units)); canvas.Translate((float)-localX, (float)-localY);
        canvas.ClipRect(new SKRect(0, 0, (float)document.Crop.Width, (float)document.Crop.Height));
        int first = document.Source.RepeatX ? (int)Math.Floor((document.Crop.X + localX) / document.Source.Width) : 0;
        int last = document.Source.RepeatX ? (int)Math.Floor((document.Crop.X + localX + span) / document.Source.Width) : 0;
        var bounds = svg?.Picture.CullRect ?? new SKRect(0, 0, bitmap.Width, bitmap.Height);
        if (bounds.Width <= 0 || bounds.Height <= 0) throw new InvalidDataException("Empty source picture");
        for (int copy = first; copy <= last; copy++)
        {
            canvas.Save();
            canvas.Translate((float)(copy * document.Source.Width - document.Crop.X), (float)-document.Crop.Y);
            canvas.Scale((float)(document.Source.Width / bounds.Width), (float)(document.Source.Height / bounds.Height));
            canvas.Translate(-bounds.Left, -bounds.Top);
            if (svg != null) canvas.DrawPicture(svg.Picture); else canvas.DrawBitmap(bitmap, 0, 0);
            canvas.Restore();
        }
        using var image = surface.Snapshot(); using var png = image.Encode(SKEncodedImageFormat.Png, 90);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { using (var file = File.Create(temporary)) png.SaveTo(file); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return path;
    }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        stop.Cancel();
        // Rasterization cannot be interrupted inside Skia. Retire its resources after the
        // current tile finishes, without making scene changes wait on the caller's thread.
        _ = ReleaseResourcesAsync();
    }
    private async Task ReleaseResourcesAsync()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try { svg?.Dispose(); bitmap?.Dispose(); }
        catch (Exception ex) { Globals.Log("Background resource cleanup failed: " + ex.Message); }
        finally { gate.Release(); }
    }
}
