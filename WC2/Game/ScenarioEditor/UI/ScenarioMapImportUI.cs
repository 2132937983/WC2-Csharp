using Myra.Graphics2D.UI;
using Myra.Graphics2D.UI.File;
using WC2.MyraXml;
using Button = Myra.Graphics2D.UI.Button;

namespace WC2.ScenarioEditor;

/// <summary>System file access and background validation for reusable map imports.
/// Import only adds catalog options; applying the map remains an explicit action.</summary>
public sealed partial class ScenarioEditorShellUI
{
    private Task<ScenarioInputFile[]> mapFilesRequest;
    private Task<EditorMapEntry> mapImportRequest;
    private Task<string> mapTemplateRequest;
    private Task<(ScenarioInputFile[] Files, string[] Entrances)> mapScanRequest;
    private ScenarioInputFile[] pendingMapFiles;
    private string[] mapEntrances = [];
    private bool choosingMapEntrance;

    private void ConfigureMapImport()
    {
        Click("importMap", ChooseMapImport);
        Click("mapTemplates", ExportMapTemplates);
    }

    private void MapImportMessage(string message)
    {
        ShowStatus(message);
        // The map HUD is hidden while configuring. Keep errors and instructions
        // legible in the existing modal instead of hiding them behind that screen.
        ConfirmDiscard(() => { }, message, true);
    }

    private void ChooseMapImport()
    {
        if (mapFilesRequest != null || mapImportRequest != null || mapTemplateRequest != null || mapScanRequest != null)
            return;
#if ANDROID
        mapFilesRequest = ScenarioStorage.ChooseMapFolder?.Invoke();
        if (mapFilesRequest == null)
            MapImportMessage("系统目录选择器尚未就绪。");
        else
            MapImportButtons(false);
#else
        var dialog = new FileDialog(FileDialogMode.OpenFile)
        {
            Title = "Import map TXT / JSON / ZIP",
            FilePath = DocumentFilePath
        };
        dialog.Closed += (_, _) => actions.Enqueue(() =>
        {
            if (dialog.Result != true)
                return;
            ImportMapPath(dialog.FilePath);
        });
        dialog.ShowModal(Desktop);
#endif
    }

    internal void ImportMapPath(string path)
    {
        if (mapImportRequest != null || mapFilesRequest != null || mapTemplateRequest != null || mapScanRequest != null)
            return;
        if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            mapFilesRequest = Task.Run(() =>
            {
                return new[] { new ScenarioInputFile(Path.GetFileName(path), null)
                {
                    OpenSource = () => File.OpenRead(path)
                } };
            });
            MapImportButtons(false);
            return;
        }
        mapImportRequest = Task.Run(() => EditorMapImport.ImportPath(path));
        MapImportButtons(false);
    }

    internal void ChooseMapEntrance(ScenarioInputFile[] files)
    {
        mapScanRequest = Task.Run(() =>
        {
            var expanded = EditorMapImport.ExpandFiles(files);
            try { return (expanded, EditorMapImport.EntranceNames(expanded)); }
            catch
            {
                EditorMapImport.ReleaseFiles(expanded);
                throw;
            }
        });
        MapImportButtons(false);
    }

    private void ImportChosenEntrance(string entrance)
    {
        var files = pendingMapFiles;
        // Transfer ownership to the import task before closing the picker.
        pendingMapFiles = null;
        CloseLibrary();
        mapImportRequest = Task.Run(() =>
        {
            try { return EditorMapImport.Import(files, entrance); }
            finally { EditorMapImport.ReleaseFiles(files); }
        });
        MapImportButtons(false);
    }

    private void ExportMapTemplates()
    {
        if (mapTemplateRequest != null || mapFilesRequest != null || mapImportRequest != null || mapScanRequest != null)
            return;
#if ANDROID
        mapTemplateRequest = ScenarioStorage.WriteMapTemplates?.Invoke(EditorMapImport.Templates());
        if (mapTemplateRequest == null)
            MapImportMessage("系统目录选择器尚未就绪。");
        else
            MapImportButtons(false);
#else
        var dialog = new FileDialog(FileDialogMode.ChooseFolder)
        {
            Title = "Choose map template folder",
            FilePath = DocumentFilePath
        };
        dialog.Closed += (_, _) => actions.Enqueue(() =>
        {
            if (dialog.Result != true)
                return;
            string path = dialog.FilePath;
            mapTemplateRequest = Task.Run(() =>
            {
                foreach (var file in EditorMapImport.Templates())
                {
                    string destination = Path.Combine(path, file.Key);
                    int number = 2;
                    while (File.Exists(destination))
                        destination = Path.Combine(path, Path.GetFileNameWithoutExtension(file.Key) + "-" + number++ + Path.GetExtension(file.Key));
                    using var output = new FileStream(destination, FileMode.CreateNew);
                    output.Write(file.Value);
                }
                return path;
            });
            MapImportButtons(false);
        });
        dialog.ShowModal(Desktop);
#endif
    }

    private void MapImportButtons(bool enabled)
    {
        Find<Button>("importMap").Enabled = enabled;
        Find<Button>("mapTemplates").Enabled = enabled;
        Find<RoutedLegacyButton>("importMap").Original.SetText(enabled ? "导入地图" : "处理中…");
    }

    private void UpdateMapImport()
    {
        if (mapFilesRequest?.IsCompleted == true)
        {
            var task = mapFilesRequest;
            mapFilesRequest = null;
            MapImportButtons(true);
            if (task.IsFaulted)
                MapImportMessage("地图文件授权或读取失败：" + task.Exception.GetBaseException().Message);
            else if (task.IsCompletedSuccessfully && task.Result != null)
            {
                ChooseMapEntrance(task.Result);
            }
        }
        if (mapScanRequest?.IsCompleted == true)
        {
            var task = mapScanRequest;
            mapScanRequest = null;
            MapImportButtons(true);
            if (task.IsFaulted)
                MapImportMessage("读取地图入口失败：" + task.Exception.GetBaseException().Message);
            else if (task.IsCompletedSuccessfully)
            {
                if (task.Result.Entrances.Length == 0)
                {
                    EditorMapImport.ReleaseFiles(task.Result.Files);
                    MapImportMessage("所选目录没有 TXT 地图入口，也没有兼容的 JSON 入口。");
                }
                else
                {
                    pendingMapFiles = task.Result.Files;
                    mapEntrances = task.Result.Entrances;
                    OpenLibrary(mapEntrances: true);
                }
            }
        }
        if (mapImportRequest?.IsCompleted == true)
        {
            var task = mapImportRequest;
            mapImportRequest = null;
            MapImportButtons(true);
            if (task.IsFaulted)
                MapImportMessage("地图导入失败：" + task.Exception.GetBaseException().Message);
            else if (task.IsCompletedSuccessfully && task.Result is { } entry)
            {
                catalog.Reload();
                legacyMaps = entry.Legacy;
                query = "";
                mapPage = 0;
                browsingPart = null;
                if (entry.Legacy)
                    selectedLegacy = catalog.Entries.Single(e => e.Id == entry.Id);
                else
                {
                    assembly = new(catalog, MapRuntime.MapDocument.Load(entry.Definition));
                    assembly.Select(assembly.Options(MapPart.Geometry).Single(s => s.Package == entry.Id));
                }
                RefreshMaps();
                layoutDirty = true;
                MapImportMessage("已导入“" + entry.Name + "”。\n点击右下角勾选后应用；当前关卡尚未改变。");
            }
        }
        if (mapTemplateRequest?.IsCompleted == true)
        {
            var task = mapTemplateRequest;
            mapTemplateRequest = null;
            MapImportButtons(true);
            if (task.IsFaulted)
                MapImportMessage("模板导出失败：" + task.Exception.GetBaseException().Message);
            else if (task.IsCompletedSuccessfully && task.Result != null)
                MapImportMessage("已导出新旧版 TXT 模板，每项一行 key=value。\n导入时可以明确选择要使用的入口文件。");
        }
    }

    private void ReleaseMapImportSelection()
    {
        EditorMapImport.ReleaseFiles(pendingMapFiles);
        pendingMapFiles = null;
        var scan = mapScanRequest;
        mapScanRequest = null;
        if (scan != null)
            _ = scan.ContinueWith(task =>
            {
                if (task.IsCompletedSuccessfully)
                    EditorMapImport.ReleaseFiles(task.Result.Files);
            }, TaskScheduler.Default);
    }
}
