using Android.App;
using Android.Content;
using Android.Provider;
using WC2.ScenarioEditor;

namespace WC2;

public partial class MainActivity
{
    private const int MapFolderRequest = 7315;
    private TaskCompletionSource<Android.Net.Uri> mapFolderCompletion;
    private bool mapFolderWritable;

    private Task<Android.Net.Uri> ChooseMapDirectory(bool writable)
    {
        var completion = new TaskCompletionSource<Android.Net.Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
        RunOnUiThread(() =>
        {
            if (mapFolderCompletion != null)
            {
                completion.TrySetException(new InvalidOperationException("地图目录选择器已经打开"));
                return;
            }
            mapFolderCompletion = completion;
            mapFolderWritable = writable;
            try
            {
                var intent = new Intent(Intent.ActionOpenDocumentTree);
                intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantPersistableUriPermission
                    | ActivityFlags.GrantPrefixUriPermission | (writable ? ActivityFlags.GrantWriteUriPermission : 0));
                StartActivityForResult(intent, MapFolderRequest);
            }
            catch (Exception ex)
            {
                mapFolderCompletion = null;
                completion.TrySetException(ex);
            }
        });
        return completion.Task;
    }

    private bool HandleMapStorageResult(int requestCode, Result resultCode, Intent data)
    {
        if (requestCode != MapFolderRequest)
            return false;
        var completion = mapFolderCompletion;
        mapFolderCompletion = null;
        if (completion == null)
            return true;
        if (resultCode != Result.Ok || data?.Data == null)
        {
            completion.TrySetResult(null);
            return true;
        }
        try
        {
            var flags = data.Flags & (ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission);
            if (!flags.HasFlag(ActivityFlags.GrantReadUriPermission)
                || mapFolderWritable && !flags.HasFlag(ActivityFlags.GrantWriteUriPermission))
                throw new UnauthorizedAccessException("所选地图目录未授予所需的读写权限，请重新选择。");
            ContentResolver.TakePersistableUriPermission(data.Data, flags);
            completion.TrySetResult(data.Data);
        }
        catch (Exception ex)
        {
            completion.TrySetException(ex);
        }
        return true;
    }

    private async Task<ScenarioInputFile[]> ReadMapDirectory()
    {
        var tree = await ChooseMapDirectory(false);
        if (tree == null)
            return null;
        return await Task.Run(() =>
        {
            int count = 0;
            var files = new List<ScenarioInputFile>();
            var visited = new HashSet<string>();
            void Read(string parent, string prefix, int depth)
            {
                if (depth > 16 || !visited.Add(parent))
                    throw new IOException("地图目录嵌套过深或包含循环目录");
                var children = DocumentsContract.BuildChildDocumentsUriUsingTree(tree, parent);
                using var cursor = ContentResolver.Query(children,
                    new[] { DocumentsContract.Document.ColumnDocumentId, DocumentsContract.Document.ColumnDisplayName,
                        DocumentsContract.Document.ColumnMimeType }, null, null, null);
                while (cursor != null && cursor.MoveToNext())
                {
                    if (++count > 16384)
                        throw new IOException("地图目录文件过多（上限 16384）");
                    string id = cursor.GetString(0), name = cursor.GetString(1);
                    if (string.IsNullOrEmpty(name) || name.Contains('/') || name.Contains('\\') || name is "." or "..")
                        throw new IOException("地图目录包含无效文件名");
                    if (cursor.GetString(2) == DocumentsContract.Document.MimeTypeDir)
                    {
                        Read(id, prefix + name + "/", depth + 1);
                        continue;
                    }
                    var uri = DocumentsContract.BuildDocumentUriUsingTree(tree, id);
                    // Keep the granted URI, not the image bytes. Only assets
                    // referenced by the chosen entrance will actually be opened.
                    files.Add(new(prefix + name, null)
                    {
                        OpenSource = () => ContentResolver.OpenInputStream(uri)
                            ?? throw new IOException("无法读取 " + name)
                    });
                }
            }
            Read(DocumentsContract.GetTreeDocumentId(tree), "", 0);
            return files.ToArray();
        });
    }

    private async Task<string> WriteMapTemplateDirectory(IReadOnlyDictionary<string, byte[]> files)
    {
        var tree = await ChooseMapDirectory(true);
        if (tree == null)
            return null;
        return await Task.Run(() =>
        {
            var parent = DocumentsContract.BuildDocumentUriUsingTree(tree, DocumentsContract.GetTreeDocumentId(tree));
            foreach (var file in files)
            {
                // CreateDocument lets the provider choose a unique name when an
                // older template already exists. Never overwrite user map data.
                var uri = DocumentsContract.CreateDocument(ContentResolver, parent, "text/plain", file.Key)
                    ?? throw new IOException("无法创建模板 " + file.Key);
                using var stream = ContentResolver.OpenOutputStream(uri, "wt") ?? throw new IOException("无法写入模板");
                stream.Write(file.Value, 0, file.Value.Length);
            }
            return tree.LastPathSegment;
        });
    }
}
