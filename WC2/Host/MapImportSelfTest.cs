using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using SkiaSharp;
using WC2.MapRuntime;
using WC2.ScenarioEditor;

namespace WC2;

internal static class MapImportSelfTest
{
    internal static void Run(string fixture, Action<bool, string> check)
    {
        string previousDocuments = DocumentFilePath;
        string store = Path.Combine(fixture, "map-import-user");
        SetDocumentPath(store);
        try
        {
            foreach (var template in EditorMapImport.Templates())
            {
                using var json = EditorMapImport.ParseEntrance(template.Key, Encoding.UTF8.GetString(template.Value));
                check(json.RootElement.GetProperty("format").GetString() == "wc2-editor-map",
                    "commented import template parses: " + template.Key);
            }

            string source = Path.Combine(fixture, "external-source");
            Directory.CreateDirectory(Path.Combine(source, "content"));
            foreach (string name in new[] { "map.document.json", "board.geojson", "board.mesh.bin", "source.svg" })
                File.Copy(Path.Combine(fixture, name), Path.Combine(source, "content", name), true);
            AreaEnableFile.Write(Path.Combine(source, "switches.bin"), new[] { true, false, true });
            string entrance = Path.Combine(source, "entrance.json");
            File.WriteAllText(entrance, """
                {
                  // The entire folder is portable; a nested resource directory is allowed.
                  "format":"wc2-editor-map", "version":1, "kind":"document",
                  "id":"fixture", "name":"External fixture", "document":"content/map.document.json",
                  "sceneScale":8, "areasEnable":"switches.bin",
                }
                """);
            var modern = EditorMapImport.ImportPath(entrance);
            check(!modern.Legacy && modern.Regions == 3 && File.Exists(modern.Switches),
                "desktop entrance JSON imports nested new-map resources and independent switches");
            using (var map = new SceneMap(modern.Definition, false))
                check(map.Geometry.Regions.Length == 3 && map.Scale == 8 && map.HitTest(5 * 8, 5 * 8) == 0,
                    "imported new-map wrapper loads through the real scene adapter with its scale");
            check(!modern.Definition.StartsWith(source, StringComparison.OrdinalIgnoreCase)
                && File.ReadAllText(Path.Combine(source, "content", "map.document.json")) == File.ReadAllText(Path.Combine(fixture, "map.document.json")),
                "import keeps its own copy without editing the selected directory");
            var catalog = new EditorMapCatalog();
            check(catalog.Entries.Any(e => e.Id == modern.Id), "imported maps survive catalog reconstruction");
            var assembly = new EditorMapAssembly(catalog, MapDocument.Load(modern.Definition));
            check(assembly[MapPart.Geometry].Package == modern.Id
                && assembly[MapPart.Background].Uri.StartsWith(store, StringComparison.OrdinalIgnoreCase)
                && assembly.DefaultSwitches == modern.Switches,
                "imported new map exposes its own components and default switches");
            assembly.Select(assembly[MapPart.Geometry]);
            check(assembly.Validate().Geometry.Regions.Length == 3, "imported components validate in the existing assembly workflow");
            var doc = ScenarioDocument.New(modern.Definition, 3);
            byte[] exported = ScenarioExport.Build(doc, "imported-new");
            string restored = ScenarioStorage.Import([new("scenario.zip", exported)]);
            var restoredDoc = ScenarioDocument.Load(restored, 3);
            using (var map = new SceneMap(restoredDoc.Resolve(restoredDoc.MapDefinition), false))
                check(map.Geometry.Regions.Length == 3, "new-map scenario export includes all private imported resources");

            File.WriteAllText(Path.Combine(source, "content", "board-package.xml"), """
                <board-package id="manifest-fixture" version="2" revision="fixture-1">
                  <scene width="50" height="40" wrap-x="false"/>
                  <source image="source.svg" width="100" height="80" crop-x="75" crop-y="10" crop-width="50" crop-height="40"/>
                  <areas count="3" geometry="board.geojson" mesh="board.mesh.bin"/>
                </board-package>
                """);
            File.WriteAllText(entrance, File.ReadAllText(entrance).Replace("content/map.document.json", "content/board-package.xml"));
            var manifestEntry = EditorMapImport.ImportPath(entrance);
            using (var map = new SceneMap(manifestEntry.Definition, false))
                check(map.Geometry.Regions.Length == 3, "new-map import also accepts the editor's board-package XML entrance");

            var legacyFiles = LegacyFixture();
            var old = EditorMapImport.Import(legacyFiles);
            check(old.Legacy && old.Regions == 2 && LegacyMapResources.Load(old.Definition).Validate() == 2,
                "authorized legacy directory imports coordinate, picking, adjacency, tax, tiles and atlas resources");
            var resources = LegacyMapResources.Load(old.Definition);
            var alternateArt = legacyFiles.Select(f => f.Name == "zones.png" ? f with { Name = "zones.webp" } : f).ToArray();
            var alternateMap = EditorMapImport.Import(alternateArt);
            check(LegacyMapResources.Load(alternateMap.Definition).Validate() == 2
                && File.Exists(Path.Combine(Path.GetDirectoryName(alternateMap.Definition), "zones.webp")),
                "legacy import follows the engine's same-name texture extension fallback");
            Directory.Delete(Path.GetDirectoryName(alternateMap.Definition), true);
            var spareFiles = legacyFiles.Select(file =>
            {
                if (file.Name is "area.bin" or "adj.bin")
                {
                    int recordSize = file.Name == "area.bin" ? 44 : 68;
                    var bytes = new byte[4 + 3 * recordSize];
                    file.Bytes.CopyTo(bytes, 0);
                    BitConverter.GetBytes(3).CopyTo(bytes, 0);
                    return file with { Bytes = bytes };
                }
                if (file.Name == "tax.xml")
                    return file with { Bytes = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(file.Bytes)
                        .Replace("</areas>", "<area id=\"2\" type=\"normal\" tax=\"0\"/></areas>")) };
                return file;
            }).Append(new ScenarioInputFile("atlas-obsolete.xml", Encoding.UTF8.GetBytes(
                "<Texture name=\"deleted-original.webp\"/><Images><Image name=\"0000.png\" w=\"96\" h=\"100\"/></Images>"))).ToArray();
            var spareMap = EditorMapImport.Import(spareFiles);
            var spareResources = LegacyMapResources.Load(spareMap.Definition);
            check(spareResources.Validate() == 3 && spareResources.InactiveAreaIds.SetEquals(new[] { 2 })
                && spareResources.ZoneAtlases.Length == 1,
                "legacy spare slots and obsolete missing atlases preserve IDs without requiring nonexistent images");
            Directory.Delete(Path.GetDirectoryName(spareMap.Definition), true);
            var marks = new CAreaMark();
            marks.Init(1, resources.AreaMark);
            check(marks.GetMark(48, 48) == 0 && marks.GetMark(144, 48) == 1,
                "legacy picking reads the imported RAW rather than built-in map1");
            var legacyDoc = ScenarioDocument.New(old.Definition, 2, 1, MAP_RENDER_MODE.LEGACY);
            byte[] oldExport = ScenarioExport.Build(legacyDoc, "imported-old");
            string oldRestored = ScenarioStorage.Import([new("old.zip", oldExport)]);
            var oldRestoredDoc = ScenarioDocument.Load(oldRestored, 2);
            using (var zip = new ZipArchive(new MemoryStream(oldExport)))
                check(zip.Entries.All(e => !e.FullName.EndsWith(".png") && !e.FullName.EndsWith("area.bin")),
                    "ordinary legacy scenario export contains descriptors and switches without bundling map art");
            // A provider deploys the map package beside its exported descriptor.
            string providerDirectory = Path.GetDirectoryName(oldRestoredDoc.Resolve(oldRestoredDoc.MapDefinition));
            foreach (var file in legacyFiles.Where(f => f.Name != "entrance.json"))
                File.WriteAllBytes(Path.Combine(providerDirectory, file.Name), file.Bytes);
            check(LegacyMapResources.Load(oldRestoredDoc.Resolve(oldRestoredDoc.MapDefinition)).Validate() == 2,
                "legacy scenario export resolves a separately deployed provider map package");

            legacyDoc.PutFaction(null, new FactionSettings("de", "de", "", false, "land", 1, 300, 100, 1, 'a', Microsoft.Xna.Framework.Color.Gray), new FactionCatalog());
            legacyDoc.SetOwner(0, "de");
            string playground = PlaygroundSession.Create(legacyDoc);
            var playDocument = ScenarioDocument.Load(playground, 2);
            string playMap = playDocument.Resolve(playDocument.MapDefinition);
            var playResources = LegacyMapResources.Load(playMap);
            check(playground.Length < 32 && playDocument.MapDefinition.Length < 32
                && playResources.Validate() == 2 && playResources.AreaData == resources.AreaData,
                "legacy Playground uses a short session descriptor referencing persistent installed map assets");
            check(Directory.GetFiles(Path.GetDirectoryName(GetPath(playground)), "*", SearchOption.AllDirectories)
                .All(p => Path.GetExtension(p) != ".png" && Path.GetFileName(p) != "area.bin"),
                "legacy Playground snapshots never duplicate shared tiles or map binaries");
            var manager = new CGameManager();
            manager.NewPlayground(playground);
            manager.mapRenderMode = MAP_RENDER_MODE.LEGACY;
            manager.mapDefinition = playDocument.MapDefinition;
            manager.areasEnable = (string)playDocument.Xml.Root.Attribute("areasenable");
            manager.SaveGame("game0.sav");
            var reopenedManager = new CGameManager();
            reopenedManager.LoadGame("playground/game0.sav");
            check(reopenedManager.IsPlayground && reopenedManager.battleFileName == playground
                && reopenedManager.mapDefinition == playDocument.MapDefinition
                && LegacyMapResources.Load(GetPath(reopenedManager.mapDefinition)).Validate() == 2,
                "a fresh Playground manager reloads save-header map references without truncation or editor state");
            string txtEntrance = Path.Combine(source, "new-map.txt");
            File.WriteAllText(txtEntrance, """
                # No quotes, commas or braces are needed.
                [map]
                kind=document
                id=phone-modern
                name=手机新版入口
                document=content/map.document.json
                sceneScale=8
                areasEnable=
                """, new UTF8Encoding(true));
            var phoneModern = EditorMapImport.ImportPath(txtEntrance);
            check(!phoneModern.Legacy && phoneModern.Regions == 3 && phoneModern.Switches == "",
                "new-map TXT imports UTF-8 BOM, comments and a blank optional mask");
            var textLegacy = Encoding.UTF8.GetBytes("""
                ; A second TXT can coexist; the caller chooses the exact entrance.
                [map]
                kind=legacy
                id=phone-legacy
                name=手机旧版入口
                [legacy]
                areaData=area.bin
                areaMark=mark.raw
                adjacency=adj.bin
                areaTax=tax.xml
                backgroundTile=tile1.png
                zoneAtlas=atlas.xml
                """);
            var phoneFiles = legacyFiles.Where(f => f.Name != "entrance.json")
                .Append(new ScenarioInputFile("first.txt", Encoding.UTF8.GetBytes("kind=legacy\nid=first\nname=未选择的入口")))
                .Append(new ScenarioInputFile("chosen.TXT", textLegacy)).ToArray();
            check(EditorMapImport.EntranceNames(phoneFiles).SequenceEqual(new[] { "chosen.TXT", "first.txt" }),
                "directory scan exposes multiple TXT entrances for explicit selection");
            var phoneLegacy = EditorMapImport.Import(phoneFiles, "chosen.TXT");
            check(phoneLegacy.Legacy && phoneLegacy.Name == "手机旧版入口" && phoneLegacy.Regions == 2,
                "explicit TXT selection ignores another incomplete entrance in the same directory");
            int unusedOpens = 0;
            var lazyFiles = phoneFiles.Select(f => new ScenarioInputFile(f.Name, null)
            {
                OpenSource = () => new MemoryStream(f.Bytes, false)
            }).Append(new ScenarioInputFile("unrelated-backup.png", null)
            {
                OpenSource = () =>
                {
                    unusedOpens++;
                    throw new InvalidOperationException("Unreferenced images must never be opened");
                }
            }).ToArray();
            var indexed = EditorMapImport.ExpandFiles(lazyFiles);
            _ = EditorMapImport.EntranceNames(indexed);
            check(unusedOpens == 0, "directory and entrance indexing never read unreferenced image bodies");
            string largeSource = Path.Combine(source, "large-tile.png");
            const long largeLength = 257L * 1024 * 1024;
            using (var stream = File.Create(largeSource))
            {
                stream.Write(legacyFiles.Single(f => f.Name == "tile1.png").Bytes);
                stream.SetLength(largeLength);
            }
            var largeFiles = indexed.Select(f => f.Name == "tile1.png" ? f with { OpenSource = () => File.OpenRead(largeSource) } : f).ToArray();
            long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            var largeMap = EditorMapImport.Import(largeFiles, "chosen.TXT");
            long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
            var largeResources = LegacyMapResources.Load(largeMap.Definition);
            check(new FileInfo(largeResources.BackgroundTiles[0]).Length == largeLength && unusedOpens == 0,
                "selected map resources above 256 MiB import successfully while unrelated files remain untouched");
            check(allocated < 32L * 1024 * 1024,
                "257 MiB map resource streams through bounded buffers without retaining an image-sized array");
            Directory.Delete(Path.GetDirectoryName(largeMap.Definition), true);
            File.Delete(largeSource);
            using (var unpacked = new MemoryStream())
            {
                using (var zip = new ZipArchive(unpacked, ZipArchiveMode.Create, true))
                    foreach (var file in phoneFiles)
                    {
                        using var output = zip.CreateEntry("nested/" + file.Name).Open();
                        output.Write(file.Bytes);
                    }
                var expanded = EditorMapImport.ExpandFiles([new("maps.zip", unpacked.ToArray())]);
                try
                {
                    check(EditorMapImport.EntranceNames(expanded).SequenceEqual(new[] { "nested/chosen.TXT", "nested/first.txt" })
                        && expanded.All(f => f.Bytes == null),
                        "ZIP entries expose lazy relative TXT names without materializing image arrays");
                }
                finally { EditorMapImport.ReleaseFiles(expanded); }
                check(Directory.GetFiles(GetDocumentPath("map-import-temp")).Length == 0,
                    "releasing a ZIP selection deletes its temporary compressed spool");
            }
            check(new EditorMapCatalog().Entries.Count(e => e.Id.StartsWith("external-")) == 5,
                "new and legacy map registrations coexist without replacing built-ins");

            string originalWrapper = Path.Combine(fixture, "legacy-original-files.xml");
            new XDocument(new XElement("legacy-map",
                new XAttribute("area-data", GetPath("area1.bin")), new XAttribute("area-mark", GetPath("areamark1.raw")),
                new XAttribute("adjacency", GetPath("adjion1.bin")), new XAttribute("area-tax", GetPath("areatax1.xml")),
                new XElement("backgrounds", Enumerable.Range(1, 112).Select(i => new XElement("file", new XAttribute("path", GetPath($"map1_{i}@2x.pkm"))))),
                new XElement("zones", Directory.GetFiles(AssetsRoot, "m1_zone*_1.xml").Concat(Directory.GetFiles(AssetsRoot, "m1_zone*_2.xml"))
                    .Select(p => new XElement("file", new XAttribute("path", p)))))).Save(originalWrapper);
            check(LegacyMapResources.Load(originalWrapper).Validate() == 1947,
                "the complete original world map satisfies external legacy resource validation");

            int installed = Directory.GetDirectories(Path.Combine(store, "maps", "imports")).Length;
            void Reject(ScenarioInputFile[] files, string message)
            {
                bool rejected = false;
                try { EditorMapImport.Import(files); }
                catch (Exception error) when (error is InvalidDataException or FileNotFoundException or EndOfStreamException or JsonException)
                { rejected = true; }
                check(rejected && Directory.GetDirectories(Path.Combine(store, "maps", "imports")).Length == installed, message);
            }
            Reject(legacyFiles.Where(f => f.Name != "zones.png").ToArray(), "missing legacy atlas art is rejected without publishing a partial map");
            Reject(legacyFiles.Select(f => f.Name == "atlas.xml" ? f with { Bytes = Encoding.UTF8.GetBytes(
                "<Texture name=\"zones.png\"/><Images><Image name=\"0000.png\" x=\"0\" y=\"0\" w=\"96\" h=\"100\"/></Images>") } : f).ToArray(),
                "incomplete legacy region coverage is rejected before map loading");
            Reject(legacyFiles.Append(legacyFiles[0]).ToArray(), "duplicate package paths are rejected atomically");
            Reject(legacyFiles.Append(legacyFiles[0] with { Name = "another.json" }).ToArray(), "ambiguous entrance JSONs are rejected atomically");
            Reject(phoneFiles, "multiple TXT entrances require an explicit choice rather than guessing");
            bool badText = false;
            try { using var _ = EditorMapText.Parse("name=first\nname=second"); }
            catch (InvalidDataException ex) { badText = ex.Message.Contains("2"); }
            check(badText, "duplicate TXT scalar fields report the exact line instead of silently overwriting");
            Reject(legacyFiles.Select(f => f.Name == "entrance.json" ? f with { Bytes = Encoding.UTF8.GetBytes(
                Encoding.UTF8.GetString(f.Bytes).Replace("area.bin", "../area.bin")) } : f).ToArray(),
                "manifest traversal cannot borrow files outside the authorized directory");
            using var attack = new MemoryStream();
            using (var zip = new ZipArchive(attack, ZipArchiveMode.Create, true))
            {
                using var writer = new StreamWriter(zip.CreateEntry("../escape.txt").Open());
                writer.Write("invalid");
            }
            Reject([new("attack.zip", attack.ToArray())], "ZIP traversal is rejected without leaving an installed map");
            check(new EditorMapCatalog().Entries.Count(e => e.Id.StartsWith("external-")) == 5,
                "failed imports leave the persistent catalog unchanged");
        }
        finally
        {
            SetDocumentPath(previousDocuments);
        }
    }

    internal static ScenarioInputFile[] LegacyFixture()
    {
        byte[] Binary(Action<BinaryWriter> write)
        {
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
                write(writer);
            return stream.ToArray();
        }
        byte[] Image(int width, int height)
        {
            using var bitmap = new SKBitmap(width, height);
            bitmap.Erase(new SKColor(150, 170, 190));
            using var image = SKImage.FromBitmap(bitmap);
            using var png = image.Encode(SKEncodedImageFormat.Png, 100);
            return png.ToArray();
        }
        return
        [
            new("entrance.json", Encoding.UTF8.GetBytes("""
                {
                  "format":"wc2-editor-map", "version":1, "kind":"legacy", "id":"legacy-fixture", "name":"Legacy fixture",
                  "legacy":{"areaData":"area.bin","areaMark":"mark.raw","adjacency":"adj.bin","areaTax":"tax.xml",
                    "backgroundPattern":"tile{index}.png","zoneAtlases":["atlas*.xml"]}
                }
                """)),
            new("area.bin", Binary(w =>
            {
                w.Write(2);
                foreach (int x in new[] { 0, 96 })
                    foreach (int n in new[] { x, 0, x == 0 ? 96 : 104, 100, x + 48, 48, x + 24, 24, x + 60, 60, x == 0 ? 0 : 1 })
                        w.Write(n);
            })),
            new("mark.raw", Binary(w =>
            {
                w.Write(25); w.Write(13);
                for (int y = 0; y < 13; y++)
                    for (int x = 0; x < 25; x++)
                        w.Write((ushort)(x < 12 ? 0 : 1));
            })),
            new("adj.bin", Binary(w =>
            {
                w.Write(2);
                for (int id = 0; id < 2; id++)
                {
                    w.Write(1); w.Write(1 - id);
                    for (int i = 1; i < 16; i++) w.Write(0);
                }
            })),
            new("tax.xml", Encoding.UTF8.GetBytes("<areas><area id=\"0\" type=\"normal\" tax=\"42\"/><area id=\"1\" type=\"port\" tax=\"12\"/></areas>")),
            new("tile1.png", Image(512, 512)),
            new("atlas.xml", Encoding.UTF8.GetBytes("<Texture name=\"zones.png\"/><Images>"
                + "<Image name=\"0000.png\" x=\"0\" y=\"0\" w=\"96\" h=\"100\" refx=\"0\" refy=\"0\"/>"
                + "<Image name=\"0001.png\" x=\"96\" y=\"0\" w=\"104\" h=\"100\" refx=\"0\" refy=\"0\"/></Images>")),
            new("zones.png", Image(200, 100))
        ];
    }

    internal static void RunLegacyDirectory(string source, string output)
    {
        ecGame.ConfigurePaths(null, null);
        SetDocumentPath(Path.GetFullPath(output));
        source = Path.GetFullPath(source);
        var files = Directory.GetFiles(source, "*", SearchOption.AllDirectories).Select(path => new ScenarioInputFile(
            Path.GetRelativePath(source, path).Replace('\\', '/'), null) { OpenSource = () => File.OpenRead(path) })
            .Append(new ScenarioInputFile("map-import-test.txt", Encoding.UTF8.GetBytes("""
                [map]
                kind=legacy
                id=external-validation
                name=External legacy validation
                [legacy]
                areaData=area1.bin
                areaMark=areamark1.raw
                adjacency=adjion1.bin
                areaTax=areatax1.xml
                backgroundPattern=map1_{index}@2x.png
                zoneAtlas=m1_zone*_1.xml
                zoneAtlas=m1_zone*_2.xml
                """))).ToArray();
        var map = EditorMapImport.Import(files, "map-import-test.txt");
        var resources = LegacyMapResources.Load(map.Definition);
        int count = resources.Validate();
        long bytes = Directory.GetFiles(Path.GetDirectoryName(map.Definition), "*", SearchOption.AllDirectories).Sum(p => new FileInfo(p).Length);
        Console.WriteLine($"PASS external legacy directory: {count} slots, {count - resources.InactiveAreaIds.Count} active areas, {resources.ZoneAtlases.Length} atlases, {bytes / 1048576.0:0.0} MiB copied");
        Console.WriteLine("Map: " + map.Definition);
    }
}
