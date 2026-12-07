# Scripted smoke tests

Each `*.txt` file is a script for the built-in input driver (`WC2/Host/SmokeTest.cs`): coordinates are
logical screen units (568x320 phone layout) unless the command takes window pixels. `shot NAME` saves a
screenshot next to the `--screenshot` path. Run them all with `tests\run-tests.ps1` after `dotnet build`;
results go to `tests\out`.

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
