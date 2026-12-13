using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WC2.MapRuntime;

/// <summary>Original zone surface art, clipped by the new map's own triangles.
/// No legacy area contours, names or terrain symbols are copied onto the new map.</summary>
internal sealed class MapDisabledSurface : IDisposable
{
    private readonly VertexBuffer vertices;
    private readonly Texture2D land, sea;

    public MapDisabledSurface(GraphicsDevice device, MapMesh mesh)
    {
        Texture2D Load(string name)
        {
            using var stream = File.OpenRead(GetPath("maps/surfaces/disabled-" + name + ".png"));
            return Texture2D.FromStream(device, stream);
        }

        land = Load("land");
        sea = Load("sea");
        var data = mesh.Vertices.Select(v => new VertexPositionTexture(v.Position,
            new Vector2(v.Position.X, v.Position.Y) / 8f)).ToArray();
        vertices = new(device, typeof(VertexPositionTexture), data.Length, BufferUsage.WriteOnly);
        vertices.SetData(data);
    }

    public void Draw(GraphicsDevice device, BasicEffect effect, MapGeometry geometry,
        MapMesh mesh, MapBounds view, Func<int, bool> enabled, Func<int, bool> isSea)
    {
        if (enabled == null)
            return;
        device.SetVertexBuffer(vertices);
        effect.VertexColorEnabled = false;
        effect.TextureEnabled = true;
        effect.DiffuseColor = Vector3.One;
        effect.Alpha = 1;
        device.SamplerStates[0] = SamplerState.LinearWrap;
        for (int id = 0; id < mesh.Areas.Length; id++)
        {
            if (enabled(id) || !geometry.Regions[id].Bounds.Intersects(view))
                continue;
            bool water = isSea(id);
            effect.Texture = water ? sea : land;
            // Let the base map show through water while retaining the muted legacy grain.
            // BasicEffect premultiplies the material; compensate for straight-alpha blending.
            effect.Alpha = water ? .76f : 1f;
            effect.DiffuseColor = Vector3.One / effect.Alpha;
            var range = mesh.Areas[id];
            foreach (var pass in effect.CurrentTechnique.Passes)
            {
                pass.Apply();
                device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, range.FirstIndex, range.IndexCount / 3);
            }
        }
        effect.Alpha = 1;
        effect.DiffuseColor = Vector3.One;
        effect.TextureEnabled = false;
        effect.Texture = null;
    }

    public void Dispose()
    {
        vertices.Dispose();
        land.Dispose();
        sea.Dispose();
    }
}
