using System;
using System.Collections.Generic;
using System.Linq;
using WolvenKit.App.Models.ProjectManagement.Project;
using WolvenKit.RED4.Archive.CR2W;
using WolvenKit.RED4.Types;

namespace WolvenKit.App.Helpers;

/// <summary>
/// Finds voiceover map entries that no dialog event in the project's scenes plays.
/// Scenes are never changed: the game finds a screenplay line by its position, so removing one would break the rest.
/// </summary>
public static class DialogueLineCleanupHelper
{
    public sealed record VoiceMapChange(
        string FilePath,
        CR2WFile File,
        locVoiceoverMap VoiceMap,
        List<locVoLineEntry> UnusedEntries);

    public sealed record Plan(
        List<VoiceMapChange> VoiceMaps,
        List<string> UnreadableScenes,
        int SceneCount)
    {
        public int UnusedEntryCount => VoiceMaps.Sum(m => m.UnusedEntries.Count);

        public bool IsEmpty => VoiceMaps.Count == 0;
    }

    /// <summary>
    /// Reads every scene and voiceover map in the project, without changing any file.
    /// </summary>
    /// <param name="cr2wTools"></param>
    /// <param name="project"></param>
    /// <param name="isGameFile">Entries that point to a base game file are kept.</param>
    public static Plan Analyze(Cr2WTools cr2wTools, Cp77Project project, Func<string, bool> isGameFile)
    {
        List<string> unreadableScenes = [];
        HashSet<ulong> usedLocstringIds = [];

        var modFiles = project.ModFiles;
        var scenePaths = modFiles.Where(f => f.EndsWith(".scene", StringComparison.OrdinalIgnoreCase)).ToList();

        foreach (var filePath in scenePaths)
        {
            if (cr2wTools.ReadCr2WNoException(project.GetAbsolutePath(filePath)) is not
                { RootChunk: scnSceneResource scene } cr2w)
            {
                unreadableScenes.Add(filePath);
                continue;
            }

            usedLocstringIds.UnionWith(GetPlayedLocstringIds(cr2w, scene));
        }

        List<VoiceMapChange> voiceMapChanges = [];

        // Without scenes, or with a scene we could not read, any entry might still be in use.
        if (scenePaths.Count > 0 && unreadableScenes.Count == 0)
        {
            foreach (var filePath in modFiles.Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
            {
                if (cr2wTools.ReadCr2WNoException(project.GetAbsolutePath(filePath)) is not
                    { RootChunk: JsonResource { Root.Chunk: locVoiceoverMap voiceMap } } cr2w)
                {
                    continue;
                }

                var unusedEntries = FindUnusedEntries(voiceMap, usedLocstringIds, isGameFile);
                if (unusedEntries.Count > 0)
                {
                    voiceMapChanges.Add(new VoiceMapChange(filePath, cr2w, voiceMap, unusedEntries));
                }
            }
        }

        return new Plan(voiceMapChanges, unreadableScenes, scenePaths.Count);
    }

    /// <summary>
    /// Writes the planned changes to disk.
    /// </summary>
    /// <returns>The relative paths of all files that were saved.</returns>
    public static List<string> Apply(Cr2WTools cr2wTools, Cp77Project project, Plan plan)
    {
        List<string> savedFilePaths = [];

        foreach (var (filePath, file, voiceMap, unusedEntries) in plan.VoiceMaps)
        {
            foreach (var entry in unusedEntries)
            {
                voiceMap.Entries.Remove(entry);
            }

            if (cr2wTools.WriteCr2W(file, project.GetAbsolutePath(filePath)))
            {
                savedFilePaths.Add(filePath);
            }
        }

        return savedFilePaths;
    }

    /// <summary>
    /// Locstring ids of the lines that a dialog event plays, plus those of all choice options.
    /// </summary>
    public static HashSet<ulong> GetPlayedLocstringIds(CR2WFile file, scnSceneResource scene)
    {
        var playedItemIds = file.FindType(typeof(scnDialogLineEvent))
            .Select(result => result.Value)
            .OfType<scnDialogLineEvent>()
            .Where(dialogEvent => dialogEvent.ScreenplayLineId is not null)
            .Select(dialogEvent => (uint)dialogEvent.ScreenplayLineId.Id)
            .ToHashSet();

        return scene.ScreenplayStore.Lines
            .Where(line => playedItemIds.Contains(line.ItemId.Id))
            .Select(line => (ulong)line.LocstringId.Ruid)
            .Concat(scene.ScreenplayStore.Options.Select(option => (ulong)option.LocstringId.Ruid))
            .ToHashSet();
    }

    /// <summary>
    /// Voiceover map entries whose string id no played line uses.
    /// </summary>
    public static List<locVoLineEntry> FindUnusedEntries(
        locVoiceoverMap voiceMap,
        HashSet<ulong> usedLocstringIds,
        Func<string, bool> isGameFile) =>
        voiceMap.Entries
            .Where(entry => !usedLocstringIds.Contains(entry.StringId))
            .Where(entry => !PointsToGameFile(entry, isGameFile))
            .ToList();

    private static bool PointsToGameFile(locVoLineEntry entry, Func<string, bool> isGameFile) =>
        new[] { entry.FemaleResPath, entry.MaleResPath }
            .Select(reference => reference.DepotPath.GetResolvedText())
            .Any(path => !string.IsNullOrEmpty(path) && isGameFile(path));
}
