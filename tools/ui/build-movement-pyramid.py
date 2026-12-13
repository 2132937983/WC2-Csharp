"""Build a neutral, tintable square-pyramid sprite using the existing UI asset workflow.

The square base is a balanced diamond with soft shading on the side faces,
following materials/demo1.jpg without copying its background or game artwork. All RGB channels are equal, so runtime tint stays pure.
Artwork: top y=8, apex (64,138), visible height=130, on a 128x148 transparent canvas.
"""
from pathlib import Path
from PIL import Image, ImageFilter, ImageDraw, ImageChops
import math


def build():
    scale = 4
    size = (128 * scale, 148 * scale)
    image = Image.new("RGBA", size)

    def points(polygon):
        return [(round(x * scale), round(y * scale)) for x, y in polygon]

    def triangle(polygon, shades, shadow_edge=None):
        vertices = points(polygon)
        (ax, ay), (bx, by), (cx, cy) = vertices
        divisor = (by - cy) * (ax - cx) + (cx - bx) * (ay - cy)
        if shadow_edge is not None:
            (ex, ey), (fx, fy) = points(shadow_edge)
            edge_length = math.hypot(fx - ex, fy - ey)
        pixels = image.load()
        for y in range(max(0, min(ay, by, cy)), min(size[1], max(ay, by, cy) + 1)):
            for x in range(max(0, min(ax, bx, cx)), min(size[0], max(ax, bx, cx) + 1)):
                u = ((by - cy) * (x - cx) + (cx - bx) * (y - cy)) / divisor
                v = ((cy - ay) * (x - cx) + (ax - cx) * (y - cy)) / divisor
                w = 1 - u - v
                if min(u, v, w) < -1e-7:
                    continue
                value = u * shades[0] + v * shades[1] + w * shades[2]
                if shadow_edge is not None:
                    distance = abs((fx - ex) * (y - ey) - (fy - ey) * (x - ex)) / edge_length
                    # Soft ambient occlusion under the base, fading into the side face.
                    # No extruded rim, black band or outline around the pyramid.
                    value *= 1 - .12 * math.exp(-distance / (5 * scale))
                value = max(0, min(255, round(value)))
                pixels[x, y] = (value, value, value, 255)

    back, left, front, right, tip = (64, 8), (8, 40), (64, 72), (120, 40), (64, 138)
    triangle([left, front, tip], [212, 250, 230], [left, front])
    triangle([front, right, tip], [239, 176, 214], [front, right])
    triangle([back, left, front], [188, 205, 246])
    triangle([back, front, right], [188, 246, 218])

    # Light catches the base edges and the front ridge. A soft halo outside and
    # a narrow highlight inside give the demo's luminous bevel without a hard outline.
    edges = Image.new("L", size)
    draw = ImageDraw.Draw(edges)
    draw.line(points([left, back, right]), fill=184, width=2 * scale, joint="curve")
    draw.line(points([left, front, right]), fill=245, width=2 * scale, joint="curve")
    draw.line(points([left, tip, right]), fill=200, width=2 * scale, joint="curve")
    draw.line(points([front, tip]), fill=255, width=2 * scale)
    halo = Image.new("RGBA", size, (255, 255, 255, 0))
    halo.putalpha(edges.filter(ImageFilter.GaussianBlur(2 * scale)).point(lambda v: round(v * .9)))
    original_alpha = image.getchannel("A")
    image = Image.alpha_composite(halo, image)
    highlight = Image.new("RGBA", size, (255, 255, 255, 0))
    highlight.putalpha(ImageChops.multiply(edges.filter(ImageFilter.GaussianBlur(.45 * scale)),
                                          original_alpha).point(lambda v: round(v * .85)))
    image = Image.alpha_composite(image, highlight)

    destination = Path(__file__).resolve().parents[2] / "WC2/assets/ui/movement-pyramid.png"
    destination.parent.mkdir(parents=True, exist_ok=True)
    image.resize((128, 148), Image.Resampling.LANCZOS).filter(ImageFilter.GaussianBlur(.25)).save(destination)
    print(destination)


if __name__ == "__main__":
    build()
