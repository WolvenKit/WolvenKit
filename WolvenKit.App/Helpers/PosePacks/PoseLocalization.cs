using System.Collections.Generic;
using System.IO;
using System.Linq;
using WolvenKit.RED4.Archive.CR2W;
using WolvenKit.RED4.Archive.IO;
using WolvenKit.RED4.Types;

namespace WolvenKit.App.Helpers.PosePacks;

public sealed class PoseLocalization(bool includePoseNames)
{
    private readonly Dictionary<string, string> _labels = new();

    public string Register(string key, string label, bool pose = false)
    {
        if (pose && !includePoseNames)
        {
            return label;
        }
        if (string.IsNullOrWhiteSpace(label) || label.Any(char.IsControl))
        {
            throw new InvalidDataException($"Missing or invalid text for {key}.");
        }
        _labels[key] = label;
        return key;
    }

    public byte[] Merge(byte[]? original, out List<string> changed)
    {
        changed = [];
        CR2WFile? file;
        if (original is null)
        {
            file = new CR2WFile
            {
                RootChunk = new JsonResource
                {
                    Root = new CHandle<ISerializable> { Chunk = new localizationPersistenceOnScreenEntries() }
                }
            };
        }
        else
        {
            using var reader = new CR2WReader(new MemoryStream(original));
            if (reader.ReadFile(out file) != EFileReadErrorCodes.NoError)
            {
                throw new InvalidDataException("Cannot read the existing localization resource.");
            }
        }

        if (file?.RootChunk is not JsonResource { Root.Chunk: localizationPersistenceOnScreenEntries data })
        {
            throw new InvalidDataException("Expected a binary onscreen localization resource.");
        }

        var index = data.Entries.ToLookup(e => e.SecondaryKey.ToString());
        foreach (var (key, label) in _labels)
        {
            var matches = index[key];
            if (matches.Skip(1).Any())
            {
                throw new InvalidDataException($"Duplicate localization key {key}.");
            }
            if (matches.FirstOrDefault() is { } entry)
            {
                if (entry.FemaleVariant != label)
                {
                    changed.Add(key);
                    entry.FemaleVariant = label;
                }
            }
            else
            {
                data.Entries.Add(new localizationPersistenceOnScreenEntry { SecondaryKey = key, FemaleVariant = label });
            }
        }
        using var stream = new MemoryStream();
        using (var writer = new CR2WWriter(stream))
        {
            writer.WriteFile(file);
        }
        return stream.ToArray();
    }
}
