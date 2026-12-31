using System.Linq;
using WolvenKit.RED4.Archive.Buffer;
using WolvenKit.RED4.Types;
using WolvenKit.RED4.Types.Exceptions;

namespace WolvenKit.RED4.Archive.IO;

public class CR2WListReader : IBufferReader, IDataCollector, IErrorHandler
{
    private MemoryStream _ms;

    public bool CollectData { get; set; } = false;
    public DataCollection DataCollection { get; } = new();

    public CR2WListReader(MemoryStream ms)
    {
        _ms = ms;
    }

    public EFileReadErrorCodes ReadBuffer(RedBuffer buffer)
    {
        var list = new CR2WList();
        var fileStarts = new List<long>();
        long consumed = 0;
        
        while (_ms.Position < _ms.Length)
        {
            fileStarts.Add(consumed);
            var reader = new CR2WReader(_ms);
            reader.ParsingError += HandleParsingError;

            reader.CollectData = CollectData;

            if (reader.ReadFile(out var cr2wFile, false) != EFileReadErrorCodes.NoError)
            {
                throw new TodoException("Unexpected error while reading CR2W list!");
            }

            list.Files.Add(cr2wFile);

            if (reader.CollectData)
            {
                DataCollection.Buffers ??= [];
                DataCollection.Buffers.Add(reader.DataCollection);
            }

            consumed += reader.Position;
            _ms = new MemoryStream(_ms.ToArray()[reader.Position..]);
        }

        buffer.Data = list;

        if (buffer.Parent is meshMeshMaterialBuffer mmmb)
        {
            mmmb.Materials = new();

            // several headers may point at the same stored material (same offset).
            // materialEntries index the headers, so keep one material per header; the writer then
            // stores one copy per header and every index stays valid.
            var headers = mmmb.RawDataHeaders;
            var byStart = new Dictionary<long, int>();
            for (var i = 0; i < fileStarts.Count; i++)
            {
                byStart[fileStarts[i]] = i;
            }
            var perHeader = headers != null && headers.Count > list.Files.Count &&
                            headers.All(h => byStart.ContainsKey((uint)h.Offset));
            if (perHeader)
            {
                foreach (var h in headers)
                {
                    mmmb.Materials.Add(list.Files[byStart[(uint)h.Offset]].RootChunk);
                }
            }
            else
            {
                foreach (var material in list.Files)
                {
                    mmmb.Materials.Add(material.RootChunk);
                }
            }
        }

        return EFileReadErrorCodes.NoError;
    }

    #region ErrorHandler

    public event ParsingErrorEventHandler ParsingError;
    protected virtual bool HandleParsingError(ParsingErrorEventArgs e) => ParsingError != null && ParsingError.Invoke(e);

    #endregion
}
