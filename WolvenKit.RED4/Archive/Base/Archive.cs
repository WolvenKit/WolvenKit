using System.IO.MemoryMappedFiles;
using WolvenKit.Common;
using WolvenKit.Core.Compression;
using WolvenKit.Core.Interfaces;

namespace WolvenKit.RED4.Archive;

public class Archive : ICyberGameArchive, IDisposable
{
    private static readonly HashSet<string> s_cookedFormats = new(Enum.GetNames<ECookedFileFormat>(), StringComparer.OrdinalIgnoreCase);

    private readonly object _mmfLock = new();
    private MemoryMappedFile? _mmf;

    private bool _disposed;

    #region constructors

    public Archive(string archiveAbsolutePath)
    {
        ArchiveAbsolutePath = archiveAbsolutePath;

        Header = new Header();
        Index = new Index();
        Files = new Dictionary<ulong, IGameFile>();
    }

    #endregion constructors

    #region properties

    public string ArchiveAbsolutePath { get; set; }

    public Header Header { get; set; }

    public Index Index { get; set; }

    public string ArchiveRelativePath { get; set; }

    public Dictionary<ulong, IGameFile> Files { get; }

    public string Name => Path.GetFileName(ArchiveAbsolutePath);

    public EArchiveSource Source { get; set; } = EArchiveSource.Unknown;

    public EArchiveType TypeName => EArchiveType.Archive;

    public int FileCount => Files?.Count ?? 0;

    #endregion properties

    #region methods

    private MemoryMappedFile GetOrCreateMemoryMappedFile()
    {
        var mmf = _mmf;
        if (mmf != null)
        {
            return mmf;
        }

        lock (_mmfLock)
        {
            _mmf ??= MemoryMappedFile.CreateFromFile(ArchiveAbsolutePath, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
            return _mmf;
        }
    }

    public MemoryMappedViewStream GetViewStream(ulong offset, uint size) =>
        GetOrCreateMemoryMappedFile().CreateViewStream((long)offset, size, MemoryMappedFileAccess.Read);

    public void ReleaseFileHandle()
    {
        lock (_mmfLock)
        {
            if (_mmf != null)
            {
                _mmf.Dispose();
                _mmf = null;
            }
        }
    }

    public void ExtractFile(IGameFile gameFile, Stream output) =>
        CopyFileToStream(output, gameFile.Key, false, GetOrCreateMemoryMappedFile());

    public Task ExtractFileAsync(IGameFile gameFile, Stream output) =>
        CopyFileToStreamAsync(output, gameFile.Key, false, GetOrCreateMemoryMappedFile());

    /// <summary>
    ///
    /// </summary>
    /// <param name="hash"></param>
    /// <returns></returns>
    public bool CanUncook(ulong hash)
    {
        if (!Files.TryGetValue(hash, out var file) || file is not FileEntry archiveItem)
        {
            return false;
        }

        var hasBuffers = (archiveItem.SegmentsEnd - archiveItem.SegmentsStart) > 1;
        return hasBuffers || (archiveItem.Extension.Length > 1 && s_cookedFormats.Contains(archiveItem.Extension[1..]));
    }

    /// <summary>
    ///
    /// </summary>
    /// <param name="stream"></param>
    /// <param name="hash"></param>
    /// <param name="decompressBuffers"></param>
    public void CopyFileToStream(Stream stream, ulong hash, bool decompressBuffers) =>
        CopyFileToStream(stream, hash, decompressBuffers, GetOrCreateMemoryMappedFile());

    /// <summary>
    ///
    /// </summary>
    /// <param name="stream"></param>
    /// <param name="hash"></param>
    /// <param name="decompressBuffers"></param>
    public void CopyFileToStream(Stream stream, ulong hash, bool decompressBuffers, MemoryMappedFile mmf)
    {
        if (!Files.TryGetValue(hash, out var file) || file is not FileEntry archiveItem)
        {
            return;
        }

        var startIndex = (int)archiveItem.SegmentsStart;
        var nextIndex = (int)archiveItem.SegmentsEnd;

        // decompress main file
        CopyFileSegmentToStream(stream, Index.FileSegments[startIndex], true, mmf);

        //var bufferSegments = new List<FileSegment>();
        for (var j = startIndex + 1; j < nextIndex; j++)
        {
            var offsetEntry = Index.FileSegments[j];
            CopyFileSegmentToStream(stream, offsetEntry, decompressBuffers, mmf);
        }
    }

    /// <summary>
    ///
    /// </summary>
    /// <param name="stream"></param>
    /// <param name="hash"></param>
    /// <param name="decompressBuffers"></param>
    public Task CopyFileToStreamAsync(Stream stream, ulong hash, bool decompressBuffers) =>
        CopyFileToStreamAsync(stream, hash, decompressBuffers, GetOrCreateMemoryMappedFile());

    /// <summary>
    ///
    /// </summary>
    /// <param name="stream"></param>
    /// <param name="hash"></param>
    /// <param name="decompressBuffers"></param>
    /// <param name="mmf"></param>
    public async Task CopyFileToStreamAsync(Stream stream, ulong hash, bool decompressBuffers, MemoryMappedFile mmf)
    {
        if (!Files.TryGetValue(hash, out var file) || file is not FileEntry archiveItem)
        {
            return;
        }

        var startIndex = (int)archiveItem.SegmentsStart;
        var nextIndex = (int)archiveItem.SegmentsEnd;

        // decompress main file
        await CopyFileSegmentToStreamAsync(stream, Index.FileSegments[startIndex], true, mmf);

        //var bufferSegments = new List<FileSegment>();
        for (var j = startIndex + 1; j < nextIndex; j++)
        {
            var offsetEntry = Index.FileSegments[j];
            await CopyFileSegmentToStreamAsync(stream, offsetEntry, decompressBuffers, mmf);
        }
    }


    /// <summary>
    /// Extracts a FileSegment from the archive to a stream
    /// </summary>
    /// <param name="outStream"></param>
    /// <param name="offsetEntry"></param>
    /// <param name="decompress"></param>
    private void CopyFileSegmentToStream(Stream outStream, FileSegment offsetEntry, bool decompress, MemoryMappedFile mmf)
    {
        var zSize = offsetEntry.ZSize;

        using var vs = mmf.CreateViewStream((long)offsetEntry.Offset, zSize, MemoryMappedFileAccess.Read);
        if (!decompress)
        {
            vs.CopyTo(outStream);
        }
        else
        {
            var size = offsetEntry.Size;
            vs.DecompressAndCopySegment(outStream, zSize, size);
        }
    }

    /// <summary>
    /// Extracts a FileSegment from the archive to a stream
    /// </summary>
    /// <param name="outStream"></param>
    /// <param name="offsetEntry"></param>
    /// <param name="decompress"></param>
    private async Task CopyFileSegmentToStreamAsync(Stream outStream, FileSegment offsetEntry, bool decompress, MemoryMappedFile mmf)
    {
        var zSize = offsetEntry.ZSize;

        await using var vs = mmf.CreateViewStream((long)offsetEntry.Offset, zSize, MemoryMappedFileAccess.Read);
        if (!decompress)
        {
            await vs.CopyToAsync(outStream);
        }
        else
        {
            var size = offsetEntry.Size;
            await vs.DecompressAndCopySegmentAsync(outStream, zSize, size);
        }
    }

    #region IDisposable

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!_disposed)
        {
            if (disposing)
            {
                _mmf?.Dispose();
            }

            _disposed = true;
        }
    }

    ~Archive()
    {
        Dispose(disposing: false);
    }

    #endregion

    #endregion methods
}