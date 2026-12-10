using WolvenKit.RED4.Archive.Buffer;
using WolvenKit.RED4.Archive.IO;
using WolvenKit.RED4.IO;
using WolvenKit.RED4.Types;
using WolvenKit.RED4.Types.Legacy.V2310;
using worldInstancedMeshNode = WolvenKit.RED4.Types.Legacy.V2310.worldInstancedMeshNode;
using worldInstancedDestructibleMeshNode = WolvenKit.RED4.Types.Legacy.V2310.worldInstancedDestructibleMeshNode;
using WorldTransformsBuffer = WolvenKit.RED4.Types.Legacy.V2310.WorldTransformsBuffer;

namespace WolvenKit.RED4.Archive.IO.Legacy.V2310;

public class WorldSharedDataBufferReader : Red4Reader, IBufferReader
{
    public WorldSharedDataBufferReader(MemoryStream ms) : base(ms)
    {

    }

    public EFileReadErrorCodes ReadBuffer(RedBuffer buffer)
    {
        if (buffer.RootChunk is not worldStreamingSector sec)
        {
            return EFileReadErrorCodes.UnsupportedVersion;
        }

        foreach (var handle in sec.Nodes)
        {
            var value = handle.GetValue();
            switch (value)
            {
                case worldInstancedMeshNode node1
                    when node1.WorldTransformsBuffer.SharedDataBuffer.GetValue() is worldSharedDataBuffer sdb1
                         && ReferenceEquals(sdb1.Buffer.Buffer, buffer):
                    return ReadWorldTransformsBuffer(buffer);
                case worldInstancedDestructibleMeshNode node2
                    when (node2.CookedInstanceTransforms.SharedDataBuffer?.GetValue() is worldSharedDataBuffer sdb2
                          && ReferenceEquals(sdb2.Buffer.Buffer, buffer)):
                    return ReadCookedInstanceTransformsBuffer(buffer);
            }
        }

        return EFileReadErrorCodes.UnsupportedVersion;
    }

    public EFileReadErrorCodes ReadWorldTransformsBuffer(RedBuffer buffer)
    {
        var data = new WorldTransformsBuffer();
        while (_reader.BaseStream.Position < _reader.BaseStream.Length)
        {
            var t = new worldNodeTransform();

            t.Translation.X = _reader.ReadInt32() * 0.0000076293945F;
            t.Translation.Y = _reader.ReadInt32() * 0.0000076293945F;
            t.Translation.Z = _reader.ReadInt32() * 0.0000076293945F;

            _reader.ReadInt32();

            t.Rotation.I = _reader.ReadSingle();
            t.Rotation.J = _reader.ReadSingle();
            t.Rotation.K = _reader.ReadSingle();
            t.Rotation.R = _reader.ReadSingle();

            t.Scale.X = _reader.ReadSingle();
            t.Scale.Y = _reader.ReadSingle();
            t.Scale.Z = _reader.ReadSingle();

            _reader.ReadInt32();

            data.Transforms.Add(t);
        }

        buffer.Data = data;

        return EFileReadErrorCodes.NoError;
    }
    
    public EFileReadErrorCodes ReadCookedInstanceTransformsBuffer(RedBuffer buffer)
    {
        var data = new CookedInstanceTransformsBuffer();
        while (_reader.BaseStream.Position < _reader.BaseStream.Length)
        {
            var t = new Transform();

            t.Position.X = _reader.ReadSingle();
            t.Position.Y = _reader.ReadSingle();
            t.Position.Z = _reader.ReadSingle();
            t.Position.W = _reader.ReadSingle();

            t.Orientation.I = _reader.ReadSingle();
            t.Orientation.J = _reader.ReadSingle();
            t.Orientation.K = _reader.ReadSingle();
            t.Orientation.R = _reader.ReadSingle();

            data.Transforms.Add(t);
        }
        buffer.Data = data;

        return EFileReadErrorCodes.NoError;
    }
}
