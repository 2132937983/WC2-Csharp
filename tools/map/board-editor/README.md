# Map Board Editor

[中文说明](README_CN.md) · English

A browser editor for authoring map partitions. It keeps authoring guides separate
from the exported board and stores geometry in an open JSON project format.

## Run

From the repository root:

```powershell
powershell -ExecutionPolicy Bypass -File .\tools\map\board-editor\start-editor.ps1
```

The launcher serves the repository on `127.0.0.1:8765` and opens the editor.
It reuses an editor already listening there. Keep the launcher window open;
press Ctrl+C to stop a server started by that window. No WASM rebuild is needed
for an ordinary launch. Use `-NoBrowser` to skip opening the browser or `-Port`
to choose another port. Its location, rather than the current directory,
determines the repository to serve.

## Hex editing workflow

Hex generation opens **区块修饰**. Merging, drawing a manual cut, splitting one
selected logical region into an exact count, and repartitioning selected isolation
blocks all stay in this stage. Click **提交修饰 → 进入缩点区** to create a submitted
snapshot and enable corner inset. Earlier editing snapshots remain available in
the workspace history. Inset and smoothing do not modify the editing snapshot.

For a manual split, select one region and drag a cut from outside one boundary
to outside the other. The cut partitions existing Hex graph edges; it does not
introduce partial Hex cells. It must produce exactly two connected groups.

For isolation-block repartitioning, select blocks directly or by land/sea kind
and enter their **combined** target count. Counts are distributed by area with
at least one region per block and capped by available Hex pieces. C++/WASM uses
the existing persistent adjacency graph to build exactly that many nonempty,
connected groups. It preserves atoms, underlying adjacency, and regions outside
the selection. Impossible counts are rejected without committing a partial
result; increase the initial Hex density when more pieces are required.

Automatic small-region merging applies its percentage to the total area of
selected logical regions (including those covered by selected isolation blocks).
Selections are combined without counting any region twice. With no selection,
the reference is the full work-map rectangle. The operation fixes this reference
area at its start and processes only the chosen scope; the sidebar shows the
active reference and the resulting absolute threshold.

Numbered splits balance **Hex piece counts**, with random weights; two-way
splits target ratios between 40:60 and 60:40. Spatial seeds and a bounded priority
frontier build compact regions on the persistent graph; boundary transfers then
balance their sizes, checking donor connectivity before each transfer. Transfers
cannot increase internal boundary length or introduce single-piece fingers;
size quotas remain a soft goal when they conflict with compactness. Narrow
necks can prevent reaching the exact target ratio; the completion dialog reports
the actual piece counts and such a limitation. Manual cuts follow the drawn line.
The **地块形状随机度 %** setting controls smooth, low-frequency boundary growth
variation during generation and repartitioning. All values, including zero, use
the same algorithm. For the same area, density and logical partition request,
seed placement, centroid relaxation and size quotas remain fixed; changing the
intensity does not reroll the layout. Larger values produce less regular outlines. It does not deform
the regular Hex pieces or change geographic/national hard boundaries or adjacency.

Workspace snapshots are stored as immutable JSON blobs in the browser's
IndexedDB database `wc2-board-workspaces`, and loaded only when switching to a
snapshot. Keep using the same browser origin (for example `127.0.0.1:8765`). Undo
copies only live editing data, sharing immutable archive metadata; its cache is
limited to 12 entries and an estimated 128 MiB across undo and redo. Complete
workspace files are not discarded when the undo cache expires. Project saves
stream archived snapshots back into portable `.board.json` files without loading
all historical geometry objects. If a database write fails, a temporary memory
blob remains recoverable and the history panel asks the user to save the project.
Snapshot JSON encoding runs in a dedicated Worker. Unchanged geographic/guide
source layers are sent once and reused as immutable encoded source blobs, while
each new snapshot sends only its current editing geometry and small metadata.

Use **Discard selected file** in the workspace panel to delete an unused snapshot
and its referenced local archive revisions. Switch away from the active file first.
Discard keeps current editing data and downstream files, reparents descendants,
and clears undo/redo so deleted archive references cannot be resurrected. Pending
encoding/writes finish before deletion. Previously saved disk projects remain
unchanged; save the project again to persist the shortened file list.

Refreshing does not deliberately clear IndexedDB, but the current project and
workspace file list are not automatically restored from it. Completed archived
blobs alone are not an autosave/recovery system. Save a portable project before
refreshing; memory fallback blobs and unfinished work can be lost.

Opening a project uses a dedicated streaming Worker. It scans UTF-8 byte ranges,
imports historical `data` bodies directly as encoded IndexedDB blobs, and decodes
only the live project's fields one at a time. It never calls `file.text()` and
`JSON.parse()` on the entire project. Source layers are installed without another
deep clone. History stays portable and is expanded only when switching to that
workspace. A cancellable progress dialog covers scanning, archive import and live
field loading. Failed/cancelled loads clean up partial imports and retain the
previous editor state. Successful opens clear cross-project undo/redo rather than
duplicating the previous map in memory.

Regression coverage includes real-browser import of the 1.14 GB D-Day Coast
smoothed project: 298 live regions, 27,480 persistent Hex pieces and all 13 archived
snapshots, followed by extraction of 818 topology links. Optional reproduction
(with the editor server already running):

```powershell
node tools/map/board-editor/tests/browser-project-smoke.cjs 'tools/test/d-day-coast.smoothed.board.json'
```

This test uses a separate Edge profile, does not modify the input file, and clears
its test IndexedDB after verification. Tests for UTF-8/chunk boundaries, raw archive
import, portable re-save, cancellation and failed-read cleanup run in the normal
Node test suite.

Expand **Local history cache management** to inspect snapshot payload bytes and
counts, including unreferenced disk snapshots and memory fallback bytes. Orphan
cleanup retains references from the current project and undo/redo. Clear-all
removes disk snapshots and historical files, retaining the live editing data
and one immutable snapshot in memory; it remains switchable/exportable until the
page closes. Close other editor tabs before either cleanup action: their active
references are not visible to this page. Disk projects and map packages are never
deleted by these controls. No storage scanning runs on every map repaint.

## Independent region-link workspace

After submitting Hex repairs, author two independent branches:

```text
BASE -> Hex repairs -> submitted partition -> inset -> smoothed display
                                         \-> region links
```

Inset/smoothing change display polygons only; they do not rewrite persistent Hex
fragment ownership or its authoritative neighbor table. Region links can therefore
be authored from the submitted, inset or smoothed workspace and reused across
those display variants. The links node is displayed beside the inset branch,
parented to the submitted partition.

Use **Generate/update region links workspace** after submitting repairs. Automatic
links collapse the persistent Hex neighbor table through current cell membership
to logical regions, without geometric intersections, endpoint matching or a
nearest-neighbor fallback. Internal fragment edges disappear, zero-length contacts
do not create links, and coast/country/river contacts remain links with boundary
rank metadata. Islands with no authoritative contact remain isolated. Packing
yields on the UI thread; aggregation and topology hashing run in the Worker pool.

In the link workspace, click one region to inspect its neighbors or Shift-select
two regions to add, remove or restore their link. Manual connections can join
nonadjacent regions. Graph lines are a display aid; they never determine adjacency.
By default only selected regions' incident links are drawn. Save manual edits with
**Save link edits as a new file** before switching branches. The normal workspace
history, project save and undo preserve graph state.

**Export region links independently** produces `*.links.json`:

- `format: wc2-region-links`, `version: 1`, `directed: false`.
- `regions`: explicit contiguous runtime `areaId` -> editor `sourceRegionId` table.
- `links`: unique undirected endpoint pairs using runtime area IDs; automatic
  links include source contact count, shared length and boundary-rank counts.
- `topologyId`: SHA-256 identity of fragment ownership, logical contacts/ranks,
  runtime ID mapping and work scope. Display geometry, map title and manual link
  overrides do not affect this identity.

The export ID mapping follows the existing map exporter: sort editor region IDs,
then number them `0..N-1`. Splitting/merging/repartitioning can alter that mapping
or fragment ownership and invalidate a link resource; inset/smoothing cannot.
Imports and package export check the topology identity and ID mapping instead of
silently applying an old link file to new region IDs. A graph is an unbounded
edge list, not the legacy fixed 16-neighbor adjacency binary.

From the smoothed branch, choose a saved sibling under **Link resource referenced
by the map package**. Export writes a separate named
`links.json`; `map.document.json` optionally references it and records
`topologyId`. GeoJSON records the same topology identity but does not embed links.
Choose no link resource to export only display assets. The game document loader
preserves and verifies optional link-resource references on save/load; installing
these links into gameplay movement is a subsequent runtime task.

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

cd <repository-root>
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

## New map objects and runtime preview

`conquest_11.xml` references `maps/conquest11/map.xml` directly. This XML declares
its shared SVG, crop, fixed-name geometry/mesh, independent links, attribute tables,
and render-point table. `scene-scale="8"` converts editor units into game units.
The independent `areasenable="maps/conquest11/enable.bin"` retains the original
format: little-endian int32 count followed by one switch byte per area. Another
scenario can reuse the same map XML with different switches and ownership.

The current fixture has 344 regions and 958 links. It uses the shared neutral SVG
at `maps/bases/world-neutral.svg`; the game generates disposable PNG tiles from
that SVG. Geometry and attributes are named files that can be replaced in place.
The editor likewise exports `board.geojson`, `board.mesh.bin`, `links.json`, and
separate `regionTypes.json`, `regionEconomy.json`, geography and presentation tables.
Re-export replaces those files instead of adding hash-named resource versions.
`manifest.xml` can be used directly as a game map definition; `map.document.json`
is also exported for the standalone preview and map-object saving.

Internal topology IDs and geometry revisions still associate links/points with
the right logical regions. These are not resource filenames or immutable package
versions. Game saves reference the map definition and switch file; they do not
embed a copy of the map. Historic integration packages have been moved out of
runtime assets to `tools/map/review/map-assets-before-cleanup`.

Automatic presentation defaults put troops in the most spacious interior,
flags/buildings northwest and city attribute markers southwest, with names to
the right. These defaults do not overwrite imported or manually placed points.

In-game selection uses the original sprite selection color and flash alpha,
shared through `CScene.SelectedAreaColor`: owner color for owned regions and the
original fallback for neutral ones. The selected region's ordinary ownership
fill is suppressed, so selection is not blended twice. Combat and country-picker
flashes retain their original colors and draw order. There is no editor-style
gold overlay or extra selected border in the in-game renderer.

Finite imported maps have a sand-table rim outside the actual geometry and camera
padding measured in logical screen pixels, leaving room for the upper UI at all
zoom levels. Movement, focus, zoom and inertial correction share the same padded
bounds. Legacy maps retain zero padding. The in-game camera/ownership/area state
continues through the existing save mechanism; its map-definition and switch
resource references are preserved.
At minimum zoom the finite map fits with narrow symmetric battlefield margins,
centers automatically and cannot drift into empty space. Country selection
centers in the remaining viewport beside its country list.

The game executable is `WC2/bin/Debug/net9.0/WC2.exe`. For isolated interactive
checks, `--documents PATH` selects a separate save/settings/cache directory.
`WC2/tests/conquest_11_map.txt` exercises country selection, entering battle,
selection, panning and wheel zoom. Scripted runs are titled as automated tests
and ignore concurrent desktop mouse input; ordinary launches remain interactive.

The native exporter normalizes the final even-odd fill before triangulation,
including touching rings and hole winding, at six-decimal precision. Optional
Delaunay improvement has a plain triangulation retry. These render-mesh operations
do not change Hex ownership or gameplay adjacency. A failed area is reported by
its sequential runtime area ID; empty geometry is not silently omitted.

The editor's **Export board** action now exports the active workspace into a
new independent map format. Select an output directory using Chrome/Edge:

```text
generated/
  bases/<source-name>.svg            # shared original SVG (or raster source)
  <package-id>/
    map.document.json                # saveable map object
    manifest.xml                     # board-package v2 import entry
    board.geojson                   # final display polygons, holes and IDs
    board.mesh.bin                   # pretriangulated BMSH v1 fill mesh
    links.json                      # optional, independently authored link resource
```

No per-level screenshot, background PNG or fixed-resolution RAW picker is
required. The SVG has a readable source name and can be shared by several map
XMLs. Re-export overwrites the named resources in the selected package. Keep the
`generated` directory together when moving it. Editor `.board.json` projects
remain separate from runtime map objects and game saves.

Launch the new standalone MonoGame renderer from the repository root:

```powershell
.\tools\map\preview-map.ps1 -MapFile 'D:\exports\generated\my-map\map.document.json'
# Optional explicit save destination:
.\tools\map\preview-map.ps1 -MapFile 'D:\exports\generated\my-map\map.document.json' -SaveFile 'D:\saves\my-map.json'
```

The equivalent game entry is `--map-preview PATH [--map-save PATH]`. Legacy
campaign startup remains separate. This milestone implements map display and
state only; gameplay links, units, economy and campaign conversion are later work.

Controls: drag with the left mouse button to pan, wheel to zoom at the cursor,
click to select, **C** to cycle selected-region color, **R** to fit, **S** to save,
and **Escape** to exit. Status and controls appear in the window title. The default
save is `map.saved.json` beside the imported map; open it with the same launcher.
Saving preserves map identity, resource references, crop, camera, selection
and region colors. Saving elsewhere rebases file references; generated arrays and
textures are not embedded in the save. Keep the referenced package resources.
Legacy packages with explicit checksums remain readable; new named packages do
not require resource checksums. Replacing map files updates games that reference
those paths, so changing logical region IDs also requires matching scenario data.

`WC2/Game/MapRuntime/` contains the independent data and rendering preparation:

- `MapDocument`: JSON save/load, v1/v2 manifest import, resource revision checks.
- `MapGeometry`: spatial buckets and exact final-polygon picking, including holes
  and tiny islands. No pixel color/anti-alias ID decoding. This is display picking,
  not gameplay adjacency; future links must still use persistent Hex topology.
- `MapMesh`: indexed GPU fill buffers, shared border segments, spatial draw batches
  and per-region highlight ranges. No per-frame polygon unions.
- `MapBackgroundCache`: SVG rasterization on a background task into 512px PNG tiles,
  with density levels selected by zoom. Tiles live in user data under
  `map-cache/background/<cache-key>/` and can be deleted/rebuilt. The key includes
  source hash, crop, source repetition and raster format version, so overlays with
  the same backing share it. The preview retains at most 32 GPU tiles (~32 MiB).

Crossing the source SVG's seam is distinct from repeating the board. A regional
Pacific crop is unwrapped into a finite local scene. Full-width world exports
repeat horizontally; rendering and picking use the same board period. Crop
coordinates and dimensions retain their floating-point precision. Old v1
manifests are importable, but their source SVG must still be available.

Verification:

```powershell
dotnet run --project WC2 -- --test-map-runtime
node --test tools/map/board-editor/tests/*.test.cjs
```

The C# checks exercise real SVG rasterization, seam cropping, tile clipping/cache
reuse, hole/tiny-region picking, mesh loading, save/reload and changed-resource
rejection. Pass an optional fixture directory after `--test-map-runtime` to keep
a tiny launchable sample. The JS export tests exercise the actual exporter,
named resources, finite regional wrapping, shared source reuse, overwrite behavior
and rejection of invalid meshes before publishing a map document.

### Attribute resources and workspace exports

The submitted repair result (`merged`) has parallel branches for display geometry
(`inset` → `smoothed`), gameplay links (`links` → `link-attributes`), and region
attributes (`region-attributes`). Type/economy edits do not modify Hex ownership,
land/sea domains, display geometry or connectivity. They use the same explicit
`areaId`/`sourceRegionId` mapping and topology identity as links.

The region workspace edits two independent tables:

- `wc2-region-types`: one of `normal`, `port`, `normal city`, `large city`, `capital`.
- `wc2-region-economy`: nonnegative integer `baseTax` and `baseIndustry`, default 0.

Each table has its own import/export controls and map-package resource reference.
`regionTerrain` is reserved as an optional, separate future table. The game map
document preserves and validates the external resources on save/load; gameplay
application of these new tables is a subsequent integration step. Legacy map
binary layouts and economy rules are unchanged.

`wc2-link-attributes` currently contains empty property dictionaries under
`topologyEdges` and `remoteLinks`. Classification uses authoritative Hex contacts,
not whether a link was edited manually or how display polygons touch. Its
`linksId` also guards the exact effective graph and link classes. A table for an
old graph cannot silently attach to an updated link file.

The top-level **导出全部工作区最新文件** writes an index, one compact `.board.json`
per latest stage, and the available independent link/table resources. Each stage
file can be opened on its own to continue processing. Historical snapshot blobs
are streamed directly; only the current stage's unsaved edits need encoding.
Runtime map packages are exported from repair, inset, or smoothing workspaces;
the selectors there can reference type, economy and link resources from siblings.
All resources are written before publishing `map.document.json`.

For a future dynamically colored sea and topology-driven rivers, run:

```powershell
python tools/map/board-editor/prepare-dynamic-base.py
```

This creates `WC2/assets/maps/world-gameplay-background-dynamic.svg`, a separate
transparent-ocean SVG without the existing river stroke group. Land/coasts/lakes
are preserved. Existing map documents continue to reference their original base.
The variant becomes usable in game once dynamic sea/river rendering is connected.

### Editable geography and neutral game bases

River contacts may optionally store `riverWidthScale` (0.1–8). Omitted or null
means the game's default river width; 1 means that default, 2 means twice it.
This is a relative rendering hint, not SVG units or screen pixels. It has no
effect on coasts or connectivity. The editor supports selection-based assignment
and preserves the value in workspace saves and independent geography exports.
The document-map renderer now applies the multiplier to authored river contacts.

Geography is stored separately from type, economy, future terrain and gameplay
connectivity. New region-attribute workspaces inherit a `wc2-region-geography`
table with `land`/`sea` values (lake domains count as water). Missing source
classification is explicitly `null` rather than an invented land label. New
link workspaces inherit `wc2-link-geography`, with independent `coast` and `river`
booleans for topology-edge and remote-link records. Remote links start untagged.
Each resource retains the runtime/source ID mapping and topology identity;
link geography additionally identifies the exact effective graph via `linksId`.

Repair/region workspaces and link workspaces expose **一键重置全部…地理属性**
for legacy projects. Reset recomputes only the geographic table from the source
cell domains and river layer, preserving role/economy data and authoritative Hex
links. Selected regions (including brushed regions or an isolation partition's
members) can be assigned land/water. Selected edges or a pair of region endpoints
can be tagged as coast and/or river. Snapshot saving, individual imports/exports,
map-package references and latest-workspace exports preserve these separate tables.

Coasts derive from land/water source contacts. Rivers use explicit original edge
tags or match the already-authored contact segments to the original river guide;
an ordinary national-border crossing is not a river edge. Legacy contacts without
segments may use their two original Hex centers to locate the source river.
These lookups classify existing contacts and never infer or add adjacency. A hard
boundary rank by itself does not identify a river. Retain/reload the original
river guide when recovering old untagged projects.

Map-package export defaults to a **neutral copy** of the SVG base: river strokes
and ocean backing are removed, lake interiors are cut out of the land fill, and
coast/lake outline strokes remain. The source records `appearance: "geography-neutral"`.
The editor's colored SVG and prior game-map references
are preserved. Uncheck the neutral-base option to export the original source;
raster sources cannot be reliably decolored. The generated
`world-gameplay-background-dynamic.svg` follows the same transparent-water rules.
The document-map renderer now reads the independent geography tables, paints
water on neutral bases, and draws rivers along final contour segments belonging
to the already-authored river links. This contour lookup is display-only and
never creates gameplay adjacency. Original colored bases and legacy RAW maps
retain their original appearance. Type, tax and base-industry tables initialise
new-map game areas; legacy `areatax` must not overwrite them.

Region names can now be edited in the region-attribute workspace. Optional `name`
is stored alongside the region type metadata, independently from geography and
economy, and survives workspace/project saves and type-table/package exports.
An empty name clears it; legacy tables without names remain valid. Region
names support an optional boolean `nameItalic` (absent means regular). In the
region workspace, Ctrl+I inside the name field toggles the pending style;
the style-only apply button preserves distinct names across a multi-selection.
Normal and italic glyph variants are cached separately in the shared atlas.
Optional `map-latin-italic.ttf` / `map-cjk-italic.ttf` provide dedicated italic
faces; system italic faces or a synthetic slant provide the fallback. Connection
names remain planned. Names render above/right of their region marker, with
zoom-aware sizing and a shared glyph atlas built only from the characters used.
The default typography is Chinese KaiTi/楷体 and English Times New Roman. Optional
`assets/fonts/map-cjk.ttf` and `assets/fonts/map-latin.ttf` override the system
fonts for portable distributions; no system font binaries are bundled here.
City markers use the existing `assets/map-icons/large-city.png`,
`normal-city.png` and `capital.png`, packed into a shared texture. Ports use
the original game's `RenderPort` building pass. New-map flags scale with the square root of each region's area,
with an overview readability floor; legacy-map flags keep their original size.

Runtime exports include a separate `wc2-region-presentation` resource referenced
by `regionPresentation`. Each entry stores `areaId`, `sourceRegionId` and five
map-local points: `army`, `marker`, `flag`, `label`, `building`. Defaults prefer
an interior northwest marker; that is a placement preference, not a runtime
restriction. The flag foot shares the construction-icon center (`building`),
including buildable cities, industry and ports. This is separate from the
large-city/normal-city/capital property marker. Army and building
points are separate. The resource also records `geometryRevision`, so a layout
for a different smoothed geometry cannot silently attach to the current map.
Authored positions are read directly, including southeast
markers; holes and points outside the owning region are rejected. Labels may
extend outside the owning polygon.

New-map units preserve their original relative art sizes, then scale the whole
group together: model, base, HP, movement, card/buff, level and medal. There is
no per-model size normalisation. Transport badges additionally scale relative
to the carrier sprite. New-map maximum zoom derives from the smallest positive
region area: a 48-logical-pixel target span, clamped to 1–16× and never below the
fit-to-map minimum. Legacy maps retain the 1× maximum; wheel and pinch use the
new limits only for document maps.
Ports and city/industry buildings scale with region size. Final drawing order is
units, buildings, city markers/names, then flags. Names scale further when zooming
in instead of stopping at a small 24-pixel cap; the final font scale is 90% of
the initial new sizing. Original map rendering retains its original unit scaling.

The legacy loaders keep picking and rendering positions separate:
`areamark1.raw` maps pixels to area IDs; `area1.bin` stores `ArmyPos`,
`ConstructPos` and `InstallationPos`. Legacy flags and ports share `ConstructPos`,
and sprite hot spots define the flag foot. Unit bases use `ArmyPos`, with local
stack offsets for models and HUD; the relative y coordinates determine whether
the flag is painted before or after the unit. The new presentation table makes
those positions explicit and adds dedicated city-marker and name-baseline points.

After the smoothed workspace, **地图布置** generates defaults from final polygons
in a Worker. Two point kinds are editable: blue army triangles and gold city-property
circles. Dragging a property point moves only its property marker and name baseline
(above/right), without moving constructions or flags. Generation prefers interior
northwest positions and does not restrict anchors to Hex centers. Select the point
kind before dragging overlapping handles; use the toolbar/Space to pan. Point edits
support undo, sticky top-right snapshot saving, history switching and independent
point-table import/export. Preview types/names can reference a sibling attribute
workspace or a separately imported preview table; this never overwrites gameplay
type/economy resources. The runtime export selector can use any matching placement
file or explicitly regenerate defaults. The all-workspaces export includes the
latest placement snapshot and separate point JSON. Stale geometry revisions are
rejected rather than silently replacing manual edits.

To build a runtime package from a latest-workspace folder without loading the
large snapshots into the browser:

```powershell
node tools/map/board-editor/export-workspace-package.cjs tools/test/d-day/d-day-coast.workspaces/workspace.index.json tools/map/review/d-day-integration
```

The CLI reuses the editor's exporter and WASM triangulator, validates independent
table IDs, and leaves the source snapshots unchanged. It currently accepts the
standard v24 SVG and its prepared neutral variant. Game assets use a named map
folder with a directly loadable XML manifest. Individual tables can be replaced
in place while retaining their topology/geometry association.

### Selection, defaults and boundary adjustment

The selection dropdown switches between logical regions, shared edges and
isolation partitions. Region-attribute operations expand a selected partition
into its contained logical regions; edges contribute endpoints only to link
inspection, never to region-type/economy assignments. The repair workspace uses
one total-count control for region-range repartition and partition repartition.

Configurable defaults start at `normal`, base tax 5 and base industry 0. Defaults
initialize new tables and are stored with each table/project. Editing a default
does not overwrite existing entries; an explicit button applies all defaults to
the current region/partition selection. Imported tables retain their defaults.

Edge picking uses a 10-screen-pixel tolerance and only accepts pairs in the Hex
topology; final display contours locate the click, without inferring links.
In the repair workspace, **调整所选边** submits both adjacent regions and a new
complete cut as one partition task with target count 2. The backend creates the
replacement before committing it, so an incomplete cut leaves the old geometry.
National/geographic crossings require confirmation. Escape cancels drawing.

For region selection, the toolbar also offers **点击式 / 笔刷式**. The brush
diameter is adjustable from 4 to 240 screen pixels using a slider or number
field; the preference persists locally. Each stroke adds whole logical regions
intersecting its swept footprint. Choose **擦除选择**, or hold Alt/Ctrl when
starting a stroke, to remove regions. Existing selections remain between strokes.
Edges and isolation partitions retain click selection.

The brush uses a cached spatial index, continuous swept-circle intersection and
one metrics update per animation frame. Holes do not count as filled land. Its
cursor is a DOM overlay, so hovering or adjusting diameter does not redraw map
geometry; completing a stroke retains the existing render cache. Selected IDs
feed the same attribute and repartition controls as click selection.

地图布置工作区可分别拖动兵模（蓝色三角）、城市属性（金色圆点）、旗帜（粉红菱形）和工事（绿色方块）。
点位重叠时先用类型筛选选择需要移动的点。移动旗帜或工事不改变其他点位；城市属性点仍带动地名。
旗帜记录为 `flag`（旗杆底部），工事记录为 `installation`，坐标均为 map-local，放在独立的渲染点表中。
生成时工事优先放在兵模右下；旧文件缺少 `installation` 时沿用 `building`，无需重新生成整个工程。
此扩展保持 presentation 格式版本 1，游戏读取新字段，旧文件兼容原落点。
