using System;
using System.IO;
using System.Threading.Tasks;
using Moq;
using WolvenKit.Common.Services;
using WolvenKit.RED4.Archive;
using WolvenKit.RED4.Archive.IO;
using Xunit;

namespace WolvenKit.UnitTests;

public sealed class ArchiveReaderTests : IDisposable
{
    private const ulong FileHash = 0x1111;
    private const ulong EmptyHash = 0x2222;

    private static readonly byte[] s_data = [1, 2, 3, 4, 5, 6, 7, 8];
    private static readonly DateTime s_time = new(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc);

    private readonly string _path = Path.GetTempFileName();

    public void Dispose() => File.Delete(_path);

    [Fact]
    public void ReadArchive_KeepsAValidTimestamp()
    {
        using var archive = Read((FileHash, s_time.ToFileTimeUtc(), 0, 1));

        Assert.Equal(s_time, Entry(archive, FileHash).Timestamp.ToUniversalTime());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(long.MinValue)]
    [InlineData(long.MaxValue)]
    public void ReadArchive_ReadsAnEntryWithAnOutOfRangeTimestamp(long timestamp)
    {
        using var archive = Read((FileHash, timestamp, 0, 1));

        var entry = Entry(archive, FileHash);
        Assert.Equal(s_data, Extract(archive, FileHash));
        // the fallback has to be a time that can be written to an archive again
        Assert.Equal(0, entry.Timestamp.ToFileTime());
    }

    [Theory]
    [InlineData(0u)] // the segment there belongs to the other file
    [InlineData(1u)] // there is no such segment
    public async Task ReadArchive_ReadsAnEntryWithoutSegmentsAsAnEmptyFile(uint segment)
    {
        using var archive = Read((FileHash, s_time.ToFileTimeUtc(), 0, 1), (EmptyHash, s_time.ToFileTimeUtc(), segment, segment));

        var empty = Entry(archive, EmptyHash);
        Assert.Equal(0u, empty.Size);
        Assert.Equal(0u, empty.ZSize);
        Assert.Empty(Extract(archive, EmptyHash));

        using var stream = new MemoryStream();
        await empty.ExtractAsync(stream);
        Assert.Empty(stream.ToArray());

        // the other file is not affected
        Assert.Equal((uint)s_data.Length, Entry(archive, FileHash).Size);
        Assert.Equal(s_data, Extract(archive, FileHash));
    }

    private static FileEntry Entry(Archive archive, ulong hash) => Assert.IsType<FileEntry>(archive.Files[hash]);

    private static byte[] Extract(Archive archive, ulong hash)
    {
        using var stream = new MemoryStream();
        Entry(archive, hash).Extract(stream);
        return stream.ToArray();
    }

    /// <summary>Writes an archive with one uncompressed segment and the given entries, and reads it.</summary>
    private Archive Read(params (ulong Hash, long Timestamp, uint SegmentsStart, uint SegmentsEnd)[] entries)
    {
        using (var bw = new BinaryWriter(File.Create(_path)))
        {
            const int indexHeaderSize = 28, entrySize = 56, segmentSize = 16;
            var indexPosition = Header.EXTENDED_SIZE + s_data.Length;
            var indexSize = indexHeaderSize + (entries.Length * entrySize) + segmentSize;

            // header
            bw.Write(Header.MAGIC);
            bw.Write(12u);
            bw.Write((ulong)indexPosition);
            bw.Write((uint)indexSize);
            bw.Write(0ul);
            bw.Write(0u);
            bw.Write((ulong)(indexPosition + indexSize));
            bw.Write(new byte[Header.EXTENDED_SIZE - Header.SIZE]);

            bw.Write(s_data);

            // index
            bw.Write(8u);
            bw.Write((uint)(indexSize - 8));
            bw.Write(0ul);
            bw.Write((uint)entries.Length);
            bw.Write(1u);
            bw.Write(0u);

            foreach (var entry in entries)
            {
                bw.Write(entry.Hash);
                bw.Write(entry.Timestamp);
                bw.Write(0u);
                bw.Write(entry.SegmentsStart);
                bw.Write(entry.SegmentsEnd);
                bw.Write(0u);
                bw.Write(0u);
                bw.Write(new byte[20]);
            }

            bw.Write((ulong)Header.EXTENDED_SIZE);
            bw.Write((uint)s_data.Length);
            bw.Write((uint)s_data.Length);
        }

        new ArchiveReader().ReadArchive(_path, Mock.Of<IHashService>(), out var archive);
        return archive;
    }
}
