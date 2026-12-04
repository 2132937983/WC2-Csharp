# Map Board Editor

A browser editor for authoring map partitions. It keeps authoring guides separate
from the exported board and stores geometry in an open JSON project format.

## Run

From the repository root:

```powershell
python -m http.server 8765
```

Open `http://localhost:8765/tools/map/board-editor/`.

## C++ geometry backend

The editor keeps interaction and rendering in JavaScript, while Voronoi generation and polygon
boolean operations run as C++20 WebAssembly inside a Web Worker. The vendored Clipper2 library
performs union, intersection, difference, and batched domain clipping while retaining polygon holes.
Install the Emscripten SDK, activate it in the current PowerShell,
and build the module before starting the editor:

```powershell
git clone https://github.com/emscripten-core/emsdk.git C:\dev\emsdk
cd C:\dev\emsdk
.\emsdk install latest
.\emsdk activate latest
.\emsdk_env.ps1

cd D:\wc2\c#remake\WC2-Csharp
.\tools\map\board-editor\build-wasm.ps1
python -m http.server 8765
```

The build creates `wasm/board_geometry.wasm`. The Worker processes Voronoi cells in batches and
reports progress between batches. Typed arrays cross the Worker boundary without JSON conversion.
If the module has not been built or cannot load, the editor logs a warning and uses the existing
JavaScript implementation, preserving a directly comparable fallback.

The bundled starting project focuses on the Channel coast from southern England and Brittany to
Belgium. The editor loads the generated SVG world background, polygon-domain GeoJSON, domain-boundary
SVG, and SVG national-border guide from `WC2/assets/maps/`.

## Project data

`.board.json` stores the source image reference, selected work rectangle, authoring-guide metadata,
manual freehand paths, polygon domains, seeds, vector base cells, and merged ownership regions.
Source and guide image pixels are not embedded. Area IDs are zero-based.

Automatic partitioning reads closed polygon coverage from `world-domains.geojson`. Coverage features
are applied by priority (`ocean`, then `land`, then `water`), and connected components are extracted
inside the selected work rectangle before cells are generated. Manual freehand constraints can split
those components further. Domain kind is retained as authoring metadata; gameplay terrain properties
still belong to the later property layer.

An authoring guide can associate a `wc2-constraint-polygons` GeoJSON file with its visual SVG. When
its constraint switch is enabled, those polygons split matching domain components before area counts
are allocated. The SVG remains display-only; the companion polygon file is the topology source. The
default national-border guide uses `world-national-regions.geojson` and only splits the `land` domain.

Open SVG linework can be converted into reusable constraint polygons with Shapely:

```powershell
python tools/map/board-editor/scripts/build_constraint_polygons.py `
  --guide WC2/assets/maps/world-national-borders.svg `
  --domains WC2/assets/maps/world-domains.geojson `
  --kind land `
  --output WC2/assets/maps/world-national-regions.geojson
```

The converter is not specific to national borders. It nodes the guide linework with every connected
polygon of the selected domain kind and polygonizes the result without giving the lines artificial
width. A custom guide can load the resulting GeoJSON through its `Load constraint polygons` control.

The polygon-domain path creates Voronoi cells in each connected domain and clips those cells directly
against the domain MultiPolygon with `polygon-clipping`. Cells therefore retain the source coastline
and holes as vector rings; no ownership grid or pixel contour is used to create their boundaries.
Preview fills and SVG outlines read those rings directly. PNG and RAW are compatibility products
rasterized only at export time. The older sampled partitioner remains available only for legacy
projects that do not load polygon domains.

Vector seed placement caches each candidate's distance to its nearest selected seed, so adding one
seed requires one candidate pass rather than recomputing distances to the complete selected set.
Voronoi clipping processes bisectors in distance order within the component bounds and stops once the
remaining seeds are provably too far away to intersect the current cell. These are exact pruning
steps: seed selection and the resulting Voronoi definition retain the same rules.

Large components additionally group seed candidates into area-scaled spatial buckets. Buckets are
search indexes only: they skip groups that a newly selected seed cannot improve and never become
partition boundaries. Seed selection, Voronoi construction, domain clipping, and curve generation
yield to the browser in batches. The status panel reports each stage, and completed isolation blocks
are added to the preview without waiting for the entire work rectangle.

The spatial bucket scale is derived independently for each clipped isolation component from
`sqrt(component area / assigned area count)`. Large or sparse selections therefore begin with larger
search buckets, while dense local maps use smaller buckets. Authoring input is capped at 60,000 areas
because the compatibility RAW hit map reserves the `uint16` value `0xffff` for empty space.

After clipping, every internal edge shared by two cells in the same isolated domain is converted
once into a deterministic cubic curve and sampled back into shared vector points. Both adjacent
cell rings insert the same points in opposite order, so fill, selection, SVG export, and hit-map
rasterization cannot disagree or open a gap. The `内部边界曲度` value controls the displacement;
domain coastlines, lake outlines, holes, frame edges, and edges between isolated components remain
unchanged. Each candidate curve must also remain inside the union of its two original adjacent
cells. Curvature is reduced until that constraint holds, preventing an internal sea boundary from
bowing across a nearby coastline (and the equivalent failure in any other domain). Shared edges
touching a domain-boundary vertex remain straight, and other curves are checked along their full
sampled length at sub-unit intervals so narrow capes cannot slip between validation points.

A convex Voronoi cell can intersect a concave domain as several disconnected polygons. Generation
does not keep those polygons under one cell ID. The polygon containing the source seed is the primary
fragment; other fragments propagate ownership only through real shared edges, preferring the longest
shared boundary. The assigned polygons are unioned again, and any result that remains disconnected
is emitted as separate cells. Consequently the final cell count may exceed the requested count in a
highly fragmented domain, but one gameplay cell is always geometrically connected.

The bundled `polygon-clipping` 0.15.7 browser build and its license are stored under `vendor/`, so
the editor does not depend on a CDN. Manual freehand constraints and subdivision of an existing
vector region still need a polygon-splitting pass; until that is implemented, those two operations
remain legacy-only rather than silently converting vector cells back to a sampled grid.

After choosing a work rectangle, use `Extract isolation blocks` to clip and enumerate all closed
constraint regions before generating any areas. The editor then switches to the isolation-block
selection tool, where each block can receive an explicit area count. Explicit counts are preserved
in `blockTargets`; the remaining target count is shared between automatic blocks by vector area.

`Generate range auxiliary guide` creates a project-specific coarse constraint layer for the current
work rectangle. It first applies the domain and enabled authoring constraints, estimates how many
final areas each resulting component will carry, and subdivides components that exceed the selected
capacity. The generated layer replaces only the previous automatic range layer; it does not modify
the national-border guide. Its GeoJSON records the exact work rectangle and is automatically
downloaded. The layer is applied only while that same rectangle is active, preventing a performance
partition created for one scenario crop from changing another crop.

Selecting any part of a merged region selects the whole region. `Split selected region` performs a
new constrained subdivision inside that region rather than merely restoring its old source cells.
A region spanning more than one isolation block must be corrected before it can be subdivided.

The background and authoring guides repeat horizontally. A work rectangle may therefore be drawn
from the right-hand copy into the next left-hand copy. Such projects store `wrapX: true`; sampling,
selection, isolation constraints, and export all treat the rectangle as one continuous local scene.

The project and board manifest retain stable `isolationBlockId` membership. A later property editor
can therefore paint an entire isolated block in one action while keeping the block itself free of
terrain meaning. Merged areas retain every source isolation block ID they contain.

Small-region cleanup uses vector area and shared-edge topology. A region below the configured
fraction of the original average cell area can only merge with a direct shared-edge neighbor.
Neighbors with the same properties (currently explicit properties/terrain, then domain kind) take
priority, with longest shared boundary used as the tie breaker. A different property, including one
across a domain boundary, is eligible only when all surrounding neighbors have that one property;
this lets a small island enclosed by several ocean regions join one of them without letting an
ordinary coast jump past an adjacent land region. Manual merging remains inside an isolation block
and also rejects a selection whose region adjacency graph is disconnected.

Automatic cleanup builds vector areas and the region adjacency graph once. It then processes regions
through a versioned area heap and updates only the merged region and its immediate graph edges. This
preserves the original smallest-first and tie-breaking rules while avoiding a complete geometry and
cross-domain adjacency rebuild after every merge.

Cross-domain coastlines do not necessarily have identical segment endpoints because the Voronoi
cells on each side clip the same coastline independently. Automatic cleanup therefore measures
collinear segment overlap through a spatial bucket index instead of requiring an exact edge key.
This cross-domain topology is used only for the surrounded-property exception; ordinary and manual
merging retain the stricter shared-edge/isolation behavior.

The board export produces three files:

- `d-day-board-id-mask.png`: full-resolution ID mask rasterized from the final vector boundaries,
  with the ID encoded as
  `r + g*256 + b*65536`.
- `d-day-areamark.raw`: current WC2 hit-test format, sampled from the final ID mask. It starts with little-endian `int32` width and
  height, followed by one little-endian `uint16` area ID per pixel. One hit pixel covers 8x8 scene
units and `0xffff` means no area. This fixed sample size is legacy compatibility, not the final
format: dense maps need a configurable hit-map sample size in the runtime.
- `d-day-board.json`: source crop, local scene size, hit-map metadata, and merged area membership.
- `d-day-board-boundaries.svg`: visible partition lines. It contains the generated curved borders,
  manual barriers, the isolation layer, and guides whose `constraint` switch is enabled. Referenced
  source SVG files must remain beside the export; purely visual guides are not included.

The exported crop uses a local `(0, 0)` scene origin. At runtime the camera first converts screen
coordinates to scene coordinates and normalizes horizontal wrapping, then the hit map resolves the
area ID. Rendering and hit testing therefore share the same board export instead of maintaining
unrelated hand-authored geometry.

Pure authoring guides are never part of the exported board. A guide explicitly enabled as a
partition constraint is promoted into the boundary SVG because it is part of the authored split.
Runtime connectivity, movement cost, terrain, economy, and structures belong to a separate layer
and are intentionally outside this editor's project format.

SVG is the preferred authoring source. Raster images remain supported for imported legacy maps;
PNG and RAW are compatibility exports rather than the editor's source of truth.
