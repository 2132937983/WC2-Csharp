using System.IO.Compression;

namespace WC2.ScenarioEditor;

/// <summary>One seekable disk spool per selected ZIP. Entries stay lazy until the
/// chosen entrance needs them; disposing the source deletes the temporary spool.</summary>
internal sealed class MapArchiveSource : IDisposable
{
    private ZipArchive archive;
    internal IEnumerable<ZipArchiveEntry> Entries => archive.Entries;

    internal MapArchiveSource(ScenarioInputFile source, long maximumBytes)
    {
        string directory = GetDocumentPath("map-import-temp");
        Directory.CreateDirectory(directory);
        var spool = new FileStream(Path.Combine(directory, Guid.NewGuid().ToString("N") + ".zip"),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.DeleteOnClose);
        try
        {
            using var input = source.OpenRead();
            var buffer = new byte[65536];
            long total = 0;
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += read;
                if (total > maximumBytes)
                    throw new InvalidDataException("地图 ZIP 超过 2 GiB");
                spool.Write(buffer, 0, read);
            }
            spool.Position = 0;
            archive = new ZipArchive(spool, ZipArchiveMode.Read);
        }
        catch
        {
            spool.Dispose();
            throw;
        }
    }

    internal Stream Open(string name) => archive.GetEntry(name)?.Open()
        ?? throw new FileNotFoundException("ZIP 中缺少文件：" + name);

    public void Dispose()
    {
        Interlocked.Exchange(ref archive, null)?.Dispose();
    }
}
