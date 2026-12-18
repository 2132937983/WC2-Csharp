# Scripted smoke tests

Each `*.txt` file is a script for the built-in input driver (`WC2/Host/SmokeTest.cs`): coordinates are
logical screen units (568x320 phone layout) unless the command takes window pixels. `shot NAME` saves a
screenshot next to the `--screenshot` path. Run them all with `tests\run-tests.ps1` after `dotnet build`;
results go to `tests\out`.

The current conquest11 uses the detailed Normandy workspace export: 1195 regions,
3445 authored links, 34 optional names and 143 river contacts. Its scenario factions
are `de` and `am`. Independent geometry, geography, economy, links and presentation
tables use the `assets/maps/d-day-detailed.*` prefix; ownership was transferred from the
previous map by overlapping area within the same land/sea domain.

`assets/maps/d-day.*` retains the previous 344-region Normandy map. The editor map
catalog is `assets/maps/catalog.xml`, independent of scenario ownership and armies.
`editor_map_selection.txt` checks the modal configuration panel, search, independent
resource composition, preservation of scenario data when editing resource layers,
and legacy selection highlighting. Geometry carries its mesh and crop; topology
tables are filtered against that geometry. Combinations save external JSON/XML
descriptors under user `maps/editor-map-N.*` and reference the original assets.
Additional individual resource variants can be registered in `maps/catalog.xml`.
Resource and legacy-map choices remain drafts until the bottom-right check button
is pressed. Editor entry and map application render the original loading screen
before work starts, and keep it visible until the initial map view is ready.
Map options show five rows per page. `editor_style_layout.txt` captures both list
pages, long/short HUD hints, the parchment confirmation frame and the main menu
caption. `tools/ui/build-editor-caption-and-frame.py` regenerates the caption
and frame textures; the caption matches the commander's canvas and glyph centers.
Editor body captions use size 14, HUD hints 13 and headings 16 in phone layout
units, doubled in tablet layout. HUD plates follow the actual glyph bounds;
the configuration and confirmation panels are 460x280 and 320x150 respectively.
`editor-widget ID`
also accepts `down` / `up` for held-button screenshots. On desktop the search field
accepts keyboard text; Android opens its native text-entry dialog.

Detailed-map presentation sizes now use local region dimensions. Recruitment
arrows, shadows and their bobbing offsets scale together; legacy-map arrows retain
their original path. Names have no pixel-size floor: cached glyph bounds fit at
the authored baseline inside the display polygon, including hole/concavity checks.
An explicitly outside label point retains that placement. Text below four pixels
is hidden until zoomed in, and collision bounds use the actual glyph rectangle.
River strokes cache a triangle mesh with limited miter joins and bevels at sharp
turns. Their small overview pixel floor is applied after the authored width factor.
`--test-map-runtime` covers long names, tiny islands, enclosed holes, three-times
wide right-angle joins, spike limits and all 34 production labels.
`conquest_11_detail_scaling.txt` captures recruitment targets, the long Normandy
name, Loire/Seine bends and the overview through the actual game renderer.

The active scenario editor is now `ScenarioEditorShellUI`, with layout in
`assets/ui/scenario-editor-shell.xmmp`: three original cloth ribbons, full-map
preview and the original back button. `CScene.RenderPreview` is shared with
conquest country selection. Mouse drag, cursor-centered wheel zoom, two-finger
pan/zoom, cancellation and map picking remain independent of the selected ribbon.
The preceding complete `ScenarioEditorUI` tool panels and a Depr snapshot remain
available as references while detailed category interfaces are designed.
`scenario_editor.txt` tests the shell and its map gestures; its preceding tool-panel
script is archived under `Depr/scenario_editor_tools.txt`.
`--test-scenario-editor` still exercises real scenario edits and save/reload.

Editor category glyphs match original WC2 artwork. The map glyph is locally
rasterized by `tools/ui/build-editor-map-icon.py`. The country glyph is
rebuilt by `tools/ui/build-editor-country-icon.py`: neutral ivory flag pixels are
separated from the green-tinted circular base, retaining the whole pole and flag.
The unit glyph reuses the original infantry transport indicator. API generation
attempts were rejected for exhausted credits; these assets instead use local
algorithms and original artwork, and are not claimed as successful API outputs.

The control-backend migration has been reverted. Original `GUIButton` and
`GUIScrollBar` behavior is intact; the separate committed Myra scenario editor
is unchanged. Reference implementations remain in `Engine/GUI/Depr`.

`--test-legacy-myra-xml` verifies the alternative: native Myra
`Project.LoadFromXml`, with `LegacyButton` registered through
`Project.ExtraWidgetAssembliesAndNamespaces`. Myra parses the public properties
and computes stack/alignment/spacing layouts; `LegacyXmlView` transfers those
rectangles to ordinary original `GUIButton` instances. Rendering, pressed state,
sounds and input routing remain in the original GUI tree, without a Myra Desktop.
The adapter contains no separate XML parser. `assets/ui/legacy-xml-demo.xmmp`
is the editable sample; `legacy_myra_xml.txt` shows it in-game and tests clicks
and leave-out cancellation. Example from the repository root:

```powershell
dotnet run --project WC2 -- --test-legacy-myra-xml
dotnet run --project WC2 -- --width 1136 --height 640 --script WC2/tests/legacy_myra_xml.txt
```

This is a layout-adapter prototype, not a converted main menu. It supports
layout containers and original button leaves. Scroll/clipping, rotation/scale,
ZIndex overrides and other native Myra controls need additional adapters.
Call `Arrange` when the viewport/layout changes; C# binds actions using the XML
Ids through `Clicked`. Images/text are applied when the XML view is constructed.

`native_containers.txt` is a second, GPU-backed experiment with a real Myra
Desktop. `RoutedLegacyButton` uses native input and calls the original
`GUIButton.OnRender` within Myra's scissor and ordering boundaries; it is not
attached to the old touch tree. The suite tests nested clicks, scrolling and
pixel clipping, page visibility, disabled parents, modal blocking, and exact
normal/pressed pixel parity with original drawing. Screenshots are written to
`tools/map/review/myra-containers`.

The baseline exposed two limitations of Myra 1.6.8: an unclipped overflowing
child can render outside its parent but cannot receive clicks there, and
ScrollViewer supports wheel/scrollbar dragging but not dragging content from a
row button. Opt-in `OverflowPanel` plus the custom leaf's `ProcessInput` bridge
fix the first; `ContentDragScroll` observes native Desktop gestures, cancels row
clicks after a six-unit drag, and keeps them suppressed through release dispatch.
Call its `AfterRender()` after `Desktop.Render()` and dispose it with the view.
Both adapters respect clipping ancestors and native modal blocking. The native
input experiment does not replace any production menus/lists yet. The immediate
renderer bridge flushes both renderers per leaf; batching/performance and mobile
device testing are still required before using it across the whole UI.

Notes:

Settings now use native `options-phone.xmmp` / `options-tablet.xmmp`. The previous
implementation is `Game/GUI/Depr/GUIOptionsDepr.cs`; its old XML is preserved too.
`LegacyVolumeSlider` and `LegacySpeedSlider` use actual native Myra slider input
and original WC2 knob/fill rendering. `LegacyCheckBox` uses native CheckButton
state, but defers its user toggle until a valid release; gesture cancellation
never clears the checked value (Myra aliases IsChecked to IsPressed). Decorations
and bitmap captions are also native XML nodes. All controls share HostPointerInput.
The original guioptions.xml remains available for reference comparisons only.

The view edits a draft; only OK applies volume/gameplay settings and writes
settings.cfg. Back/system Back leaves the live values and file unchanged. Page
changes cancel gestures while preserving values. `options_myra.txt`, `ipad_` and
`wide_` variants compare both pages against the original renderer, exercise
track clicks, captured drag outside, checkbox cancellation, speed, paging and
actual file save/reload in a unique directory under tools/map/review/options-myra.
Personal settings are restored in memory and are never written by the fixture.
`game_options_myra.txt` checks the entry/return path through the in-game pause UI.

Campaign chapter selection, load and back buttons use `campaign-phone.xmmp`
and `campaign-tablet.xmmp`. `NativeCampaignView` maps XML column positions onto
the existing slide animation while preserving detached game button identities.
The original menu remains in `Game/GUI/Depr/GUIMainMenuDepr.cs`; the immediately
preceding version is archived as `GUIMainMenu.before-native-campaign.cs.txt`.
Chapter lock marks render through the original visual subtree; the game's
existing all-chapters-unlocked policy is unchanged. `campaign_myra.txt`, its
`ipad_` counterpart and `wide_campaign_myra.txt` compare original paint variants
(including a separate lock-mark variant), host taps and locked-warning input
blocking. Navigation checks cover chapter selection, opening its battle-selection
page and the load panel, and returning. They do not load a real campaign save
or claim that a saved battle was restored.

Commander, campaign battle selection and conquest country selection use
`commander-*`, `battle-selection-*` and `country-selection-*` native Myra XML.
`NativeBoundView` owns detached game button visuals, animation updates and
their original event identities. The medal purchase button routes through
GUIMedal so its OTHER/13 notification is preserved. Portraits, previews, bitmap
text, effects and game rules retain their original renderers. Compilable Depr
copies of the three pages, both lists and the three introduction panels preserve
the preceding implementations for reference and GPU comparisons.

`selection-list-*` defines row height, spacing and selected expansion. The native
row widgets use original battle/country artwork and stable scenario identities.
The list keeps the old inertia/bounce and map-driven ensure-visible policy;
native hit testing and clipping own row selection. Crossing the drag threshold
cancels a pending tap, including when release is outside. The viewport admits
the selected row's left expansion while clipping rows vertically. Introduction
panels use `selection-intro-*` and block input to the controls and lists beneath.
`LegacyOrderPanel` explicitly preserves atlas-shadow paint order, which differs
from a stock Panel's insertion order.

`menu_panels_myra.txt`, its `ipad_` counterpart and `wide_menu_panels_myra.txt`
check original normal/selected GPU output, cancellation, scrolling, locked rows,
intro blocking/closing, stable country IDs, medal event routing and actual rank
and medal upgrades. The commander fixture uses a unique document directory,
checks the production NewSave/Load serializer and restores changed profile
fields; Save() itself remains the existing deferred no-op. Reference lists are
painted through the same intended viewport for the comparison: vertical clipping
is an intentional difference from the old lists. `menu_panels_navigation_myra.txt`
additionally enters the real commander and battle pages from the main menu,
opens/closes descriptions, checks original-map and document-map country selection
and starts conquest11. Physical Android touch behavior still needs device testing.

The save/load page now uses `save-phone.xmmp` / `save-tablet.xmmp`, with seven
native Myra buttons bound to the original `GUISaveItem` visuals. Save formats
and production SaveGame/LoadGame calls are unchanged. The old page is preserved
as `Game/GUI/Depr/GUISaveDepr.cs`. `save_ui_myra.txt`,
`campaign_save_ui_myra.txt` and `ipad_save_ui_myra.txt` run `save-ui-check` in
actual conquest or campaign games. Each fixture uses an isolated document
directory, writes real manual and automatic saves, and restores turn, money
and army state through the full loading path. It also checks disabled slots,
selection, cancellation and six original/selected/flashing GPU paint variants.
`save_ui_navigation_myra.txt` separately saves through the pause menu and opens
the load page to restore that save. These checks supplement the earlier
campaign navigation checks, which only opened an empty load panel.

`GUISaveItem` lays out names in separate bounded areas for the narrow autosave
card and manual cards. It wraps, reduces font scale only as needed, and adds an
ellipsis at its minimum scale; the full source name remains available separately.
Wrapped names extend the original dark text backing for readability. Names
missing from the localization table use a conquest-number fallback. The old slot
is preserved as `Game/GUI/Depr/GUISaveItemDepr.cs`. `save-name-check` checks long
English/Chinese names, a very long unbroken word, missing names, and renders a
preview without writing or altering real saves.

The conquest list now uses `conquest-list-phone.xmmp` / `conquest-list-tablet.xmmp`:
eight native slots bind to stable, detached original GUIButton identities. Page
changes cancel pending gestures and queued clicks before rebinding. Empty last-page
slots are hidden in the native tree; scenario IDs are data, not XML slot numbers.
`NativeXmlSurface` is the shared host-pointer surface for this list and the main
menu; both use the Android input fix. The old list is preserved as
`Game/GUI/Depr/GUIConquestListDepr.cs`, and the original list primitives are also
archived beside it. Production `GUIPagedList` remains available to other old pages.
The migrated list's container includes the fourth row (the old phone list's height
was too short). Load/back buttons, transition animation and scenario entry logic
remain in the original menu. `conquest_list_myra.txt` and its `ipad_` counterpart
check original GPU output, stable IDs, cancellation across page changes, empty
slots, actual arrows, conquest11 entry, back navigation and the load panel.

The right-hand main menu entry strip is now in `assets/ui/main-menu-phone.xmmp`
and `main-menu-tablet.xmmp`. Six entries use native Myra layout and interaction;
original atlas rendering, localized caption images, sounds and game actions are
retained. `NativeMenuView` is the single input surface admitted by the old tree,
so existing fades and modal overlays can block it. Fast mouse down/up pairs are
replayed individually. Native clicks are delivered to the menu during the next
update, avoiding resource destruction during rendering. Host touch cancellation
also resets the native surface. `HostPointerInput` feeds admitted host samples
to Myra's native input traversal and event queue on both platforms. This avoids
Android's raw TouchPanel polling in Desktop.Render, which ignores the old
MouseInfoGetter bridge. It resolves a small set of Myra 1.6.8 non-public methods
to cached delegates; recheck this bridge when upgrading Myra. Physical Android
touch behavior still needs a device check (compilation is covered).

The untouched menu is saved as `Game/GUI/Depr/GUIMainMenuDepr.cs`. C# still owns
background/title drawing, slide transitions, left utility/editor buttons and
the campaign/conquest subpages. `LegacyMenuStack` preserves the old reverse paint
order, including shadows that overlap adjacent rows. `main_menu_myra.txt` and
`ipad_main_menu_myra.txt` compare seven normal/pressed GPU variants against the
original entry-strip layout, then exercise navigation and modal blocking.
`wide_main_menu_myra.txt` checks the same rendering and settings navigation with
letterbox margins. The Desktop viewport origin uses physical pixels, while its
child layout uses logical units; dividing the origin by Scale would shift the
menu into the margin. These assets are copied to the executable's assets folder
by the regular build, so editing source XML and rebuilding updates the layout.

* `editor_runtime_sidebar.txt` checks live CArmy bindings, the original army sidebar visuals,
  explicit up/down ordering, direct upgrades/buffs, toolbar folding/dragging, free movement/cancellation,
  full-garrison copies, XML/BIN save/reload, invalid names and overwrite confirmation cancellation.
  It also covers dragging the selected unit with a single undo/redo, direct sidebar buff search/toggles,
  and reopening saved and built-in asset scenarios through the library.
  Run it with a fresh isolated `--documents` directory because it writes a test scenario there.
* `editor_export.txt` opens the desktop file picker and confirms writing a ZIP through it;
  use its specified phone window size and a fresh isolated `--documents` directory.
  `--test-scenario-editor` also tests shared XML writers and the original SaveAreaEnable BIN hook.
* `editor_deployment.txt` checks territory tools, the unit/category/search picker, explicit stack-slot
  levels and buffs, building upgrades, brush deduplication and whole-stroke undo/redo. All scenario
  changes remain in memory. Run at phone or tablet sizes to validate both layouts.
* `editor_factions.txt` checks in-memory faction addition, editing, selection, definition pickers,
  bounded technology/alliance controls, RGBA/HEX and palette input, duplicate rejection, and shared
  faction selection in the deployment workspace. It never saves the scenario. `editor-type` and
  `editor-key` exercise the same text/keyboard handlers as interactive desktop editing.
* Lines starting with `#` are comments. Commands: `wait S`, `click X Y`, `press X Y`, `move X Y`,
  `release X Y`, `drag X1 Y1 X2 Y2 [S]`, `back`, `wheel DELTA`, `shot NAME`, `log TEXT`, `exit`.
* Touch screen commands take window pixels and go through the touch router, as Android touches do:
  `tap PX PY`, `swipe PX1 PY1 PX2 PY2 [S]` (a swipe from a side edge is back), `touch down|move|up|cancel
  ID PX PY`. `insets L T R B` sets the display cutout the Android activity would report.
* Checks (they log "... failed", which fails the script): `layout LABEL` (logical screen centred, clear of
  the cutout, touches and drawing use one transform), `bars LABEL` (nothing drawn outside the logical
  screen), `hittest LABEL` (off-screen and hidden buttons do not react to touches), `ghost on|off` (white
  test buttons straddling every edge, for bars and hittest), `expectback N`, `mark` + `expectlog TEXT` /
  `expectnolog TEXT`, `camera mark|moved|still` (the map camera).
* A first line `#! ARGS` adds command line options for that script: window size (`--width`, `--height`),
  `--density PX_PER_DP` (touch screen density for the edge swipe) and `--insets L,T,R,B` (display cutout).
* `back` is the Android back key (`CallNativeExit`): a panel or state that handles it closes, otherwise
  the exit box appears on top of whatever is shown.
* Scripts named `ipad_*.txt` are started with `--ipad` by the runner, so their coordinates are in the
  1024x768 tablet layout.
* The runner first runs `--test-input` (layouts of phones, tablets and letterboxed windows with and without
  a notch, and the touch router; "FAIL" lines are problems) and the audio self-test (`--test-audio`, every
  music file decoded and every effect ok), then flags `failed`/`xception` lines in a script log and a
  missing "Music playing" line.

`editor_faction_delete.txt` checks cancellation, deleting selected factions down to an empty roster,
and preview bindings. Model tests also cover undo/redo, retained buildings/switches and export/reload.
`editor_playground_all_players.txt` makes every Europe 1955 faction human, checks two full rounds,
save/load, and conquest-mode retry followed by two more rounds. Ordinary conquest selection remains single-player.
