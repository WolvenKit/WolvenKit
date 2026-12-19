using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using WolvenKit.Common.Model.Database;
using ArchiveManagerScope = WolvenKit.Common.ArchiveManagerScope;
using Types = WolvenKit.RED4.Types;

namespace WolvenKit.App.ViewModels.Documents;

/// <summary>
/// A rig's bodies from the entities that use it, found in the Wolvenkit Resources database (the "Find files using this"
/// one): no guess from folders. An animation knows only its rig, not its entity, so they are ranked: first the entities
/// that also use this .anims file, then the ones whose path is closest to it (a quest's own vehicle). A rig many entities
/// use (a body type's) has its own bodies instead. Without the database, the bodies are found from the folders.
/// </summary>
public partial class RDTAnimationPreviewViewModel
{
    /// <summary>More entities than that use the rig (and none of them this animation): a shared rig, not looked at.</summary>
    private const int MaxRigEntities = 40;

    /// <summary>Entities read at most.</summary>
    private const int MaxEntities = 8;

    /// <summary>Bodies listed at most from them.</summary>
    private const int MaxEntityBodies = 40;

    /// <summary>A head's, a vehicle's or a prop's bodies: from the entities that use the rig, else from the folders.</summary>
    private async Task SetEntityBodyAsync(string rigPath)
    {
        BodyStatus = "Looking for the entities that use this rig...";
        List<string>? entities = null;
        try
        {
            var animsPath = Parent.RelativePath;
            entities = await Task.Run(() => RigEntityPaths(rigPath, animsPath));
        }
        catch (Exception ex)
        {
            // an old or missing database: the folders then
            _loggerService.Warning($"Animation preview: the resources database could not be searched ({ex.Message})");
        }

        if (_disposed || _rigPath != rigPath || _body is not null)
        {
            return;
        }

        BodyPreset[] presets = [];
        if (entities is { Count: > 0 })
        {
            try
            {
                presets = EntityPresets(entities, rigPath);
            }
            catch (Exception ex)
            {
                _loggerService.Error(ex);
            }
        }

        if (IsHeadRig(rigPath))
        {
            // a head: its own folder's head first (with its eyes, teeth and brows), then the entities' appearances
            var own = PresetsFor(rigPath);
            ApplyPresets([.. own, .. presets.Where(p => own.All(o => o.Paths != p.Paths))]);
        }
        else if (presets.Length > 0)
        {
            ApplyPresets(presets);
        }
        else
        {
            await SetVehicleBodyAsync(rigPath);
        }
    }

    /// <summary>
    /// The .ent files that use the rig, best first; null without the database or for a shared rig.
    /// </summary>
    private List<string>? RigEntityPaths(string rigPath, string animsPath)
    {
        using var db = new RedDBContext();
        if (!File.Exists(db.DbPath) || db.Files is null)
        {
            return null;
        }

        ulong rigHash = (Types.ResourcePath)rigPath;
        ulong animsHash = (Types.ResourcePath)animsPath;

        var rigUsers = db.Files.Include("Uses")
            .Where(f => f.Uses != null && f.Uses.Any(u => u.Hash == rigHash))
            .Select(f => f.Hash)
            .Distinct()
            .ToList();
        if (rigUsers.Count == 0)
        {
            return [];
        }

        var animsUsers = db.Files.Include("Uses")
            .Where(f => f.Uses != null && f.Uses.Any(u => u.Hash == animsHash))
            .Select(f => f.Hash)
            .ToHashSet();

        var entities = rigUsers
            .Select(hash => (Hash: hash, File: _archiveManager.Lookup(hash, ArchiveManagerScope.Everywhere)))
            .Where(e => e.File.HasValue && e.File.Value.FileName.EndsWith(".ent", StringComparison.OrdinalIgnoreCase))
            .Select(e => (e.Hash, Path: e.File.Value.FileName))
            .ToList();

        var usesAnimation = entities.Where(e => animsUsers.Contains(e.Hash)).ToList();
        if (entities.Count > MaxRigEntities && usesAnimation.Count == 0)
        {
            return null;
        }

        var animsFolders = Folders(animsPath);
        return entities
            .OrderBy(e => animsUsers.Contains(e.Hash) ? 0 : 1)
            .ThenByDescending(e => Folders(e.Path).Zip(animsFolders).TakeWhile(p => string.Equals(p.First, p.Second, StringComparison.OrdinalIgnoreCase)).Count())
            .ThenBy(e => e.Path, StringComparer.OrdinalIgnoreCase)
            .Select(e => e.Path)
            .Take(MaxEntities)
            .ToList();

        static string[] Folders(string path) => (Path.GetDirectoryName(path) ?? "").Split('\\', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>
    /// The entities' bodies, in their order: each one's own mesh components and the appearances it names. An entity
    /// whose animated component has another rig (it uses this one elsewhere) is left out.
    /// </summary>
    private BodyPreset[] EntityPresets(IReadOnlyList<string> entityPaths, string rigPath)
    {
        var presets = new List<BodyPreset>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entityPath in entityPaths)
        {
            if (ReadEntity(entityPath) is not { } entity ||
                !EntityComponents(entity).OfType<Types.entAnimatedComponent>()
                    .Any(a => string.Equals(a.Rig.DepotPath.GetResolvedText(), rigPath, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var prefix = entityPaths.Count > 1 ? Path.GetFileNameWithoutExtension(entityPath) : null;
            foreach (var preset in VehiclePresets([], entityPath, prefix, onlyEntityAppearances: true))
            {
                // appearances left for removal (remove_me, ..._old, to_delete): not a body to show
                if (IsLeftover(preset.Name))
                {
                    continue;
                }

                if (seen.Add(preset.Paths))
                {
                    presets.Add(preset);
                }
            }

            if (presets.Count >= MaxEntityBodies)
            {
                break;
            }
        }

        return [.. presets.Take(MaxEntityBodies)];
    }

    private static bool IsLeftover(string name) =>
        name.Contains("remove", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("delete", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith("_old", StringComparison.OrdinalIgnoreCase);
}
