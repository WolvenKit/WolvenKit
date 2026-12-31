using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using WolvenKit.Core.Interfaces;

namespace CP77Tools.Tasks;

public partial class ConsoleFunctions
{
    public record class Conflicts(
        List<ConflictEntry> Winning,
        List<ConflictEntry> Losing
    );

    // Winning: ModIndex is the archive this one beats. Losing: ModIndex is the archive that wins.
    public record class ConflictEntry(ulong Hash, int ModIndex);

    public record class ResolvedConflicts(
        List<ResolvedConflictEntry> Winning,
        List<ResolvedConflictEntry> Losing
    );

    public record class ResolvedConflictEntry(string Hash, string? FileName, string ModName);

    public int ConflictsTask(DirectoryInfo path, bool structured)
    {
        #region checks

        path ??= new DirectoryInfo(Path.GetFullPath(Environment.CurrentDirectory));

        if (!path.Exists)
        {
            _loggerService.Error("Incorrect input path");
            return ERROR_BAD_ARGUMENTS;
        }

        // check if game dir
        if (!path.Name.Equals("Cyberpunk 2077"))
        {
            _loggerService.Error("Incorrect input path: Not game folder");
            return ERROR_BAD_ARGUMENTS;
        }
        var gameExe = new FileInfo(Path.Combine(path.FullName, "bin", "x64", "Cyberpunk2077.exe"));
        if (!gameExe.Exists)
        {
            _loggerService.Error("Incorrect input path: Not game folder");
            return ERROR_BAD_ARGUMENTS;
        }

        var legacyModsDir = new DirectoryInfo(Path.Combine(path.FullName, "archive", "pc", "mod"));
        var redModsDir = new DirectoryInfo(Path.Combine(path.FullName, "mods"));
        if (!legacyModsDir.Exists && !redModsDir.Exists)
        {
            _loggerService.Info("No mods loaded");
            return 0;
        }

        #endregion

        _archiveManager.LoadModArchives(gameExe, false);
        var mods = GetArchiveLoadOrder(legacyModsDir, redModsDir, _archiveManager.GetModArchives().ToList());

        string NameOf(IGameArchive archive) =>
            archive.ArchiveRelativePath ?? Path.GetRelativePath(path.FullName, archive.ArchiveAbsolutePath);

        // The game uses the FIRST archive in load order that contains a file; every later copy is ignored.
        var owners = new Dictionary<ulong, List<int>>();
        for (var i = 0; i < mods.Count; i++)
        {
            foreach (var hash in mods[i].Files.Keys)
            {
                if (!owners.TryGetValue(hash, out var list))
                {
                    list = new List<int>();
                    owners.Add(hash, list);
                }
                list.Add(i);
            }
        }

        var conflicts = mods.Select(_ => new Conflicts(new(), new())).ToList();
        var conflictingFiles = 0;
        foreach (var (hash, indices) in owners)
        {
            if (indices.Count < 2)
            {
                continue;
            }

            conflictingFiles++;
            var winner = indices[0];
            foreach (var loser in indices.Skip(1))
            {
                conflicts[winner].Winning.Add(new(hash, loser));
                conflicts[loser].Losing.Add(new(hash, winner));
            }
        }

        var resolved = new List<(IGameArchive Archive, ResolvedConflicts Conflicts)>();
        for (var i = 0; i < mods.Count; i++)
        {
            if (conflicts[i].Winning.Count + conflicts[i].Losing.Count == 0)
            {
                continue;
            }

            ResolvedConflictEntry Resolve(ConflictEntry entry) =>
                new($"0x{entry.Hash:x16}", _hashService.Get(entry.Hash), NameOf(mods[entry.ModIndex]));

            var winning = conflicts[i].Winning.Select(Resolve)
                .OrderBy(x => x.FileName ?? x.Hash, StringComparer.Ordinal).ThenBy(x => x.ModName, StringComparer.Ordinal).ToList();
            var losing = conflicts[i].Losing.Select(Resolve)
                .OrderBy(x => x.FileName ?? x.Hash, StringComparer.Ordinal).ToList();
            resolved.Add((mods[i], new ResolvedConflicts(winning, losing)));
        }

        // print
        if (structured)
        {
            // json, archives in load order
            var outDict = new Dictionary<string, ResolvedConflicts>();
            foreach (var (archive, archiveConflicts) in resolved)
            {
                outDict.Add(NameOf(archive), archiveConflicts);
            }

            Console.WriteLine(JsonSerializer.Serialize(outDict, new JsonSerializerOptions()
            {
                WriteIndented = true,
                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault
            }));
        }
        else
        {
            // pretty print, archives in load order
            Console.WriteLine($"Found {conflictingFiles} conflicting files across {resolved.Count} archives (first archive in load order wins)\n");

            foreach (var (archive, archiveConflicts) in resolved)
            {
                var title = $"{NameOf(archive)}  (w: {archiveConflicts.Winning.Count}, l: {archiveConflicts.Losing.Count})";
                Console.WriteLine(title);
                Console.WriteLine(new string('-', title.Length));
                Console.WriteLine();

                PrintEntries("Losing Conflicts (file, winning archive):", archiveConflicts.Losing, ConsoleColor.Red);
                PrintEntries("Winning Conflicts (file, archive it beats):", archiveConflicts.Winning, ConsoleColor.Green);
            }
        }

        return 0;
    }

    private static void PrintEntries(string header, List<ResolvedConflictEntry> entries, ConsoleColor color)
    {
        if (entries.Count == 0)
        {
            return;
        }

        Console.WriteLine($"\t{header}");

        var max1 = entries.Max(x => (x.FileName ?? x.Hash).Length);
        var max2 = entries.Max(x => x.ModName.Length);

        Console.ForegroundColor = color;
        foreach (var entry in entries)
        {
            var formatted = string.Format($"\t{{0,-{max1}}}\t{{1,-{max2}}}", entry.FileName ?? entry.Hash, entry.ModName);
            Console.WriteLine(formatted);
        }
        Console.ResetColor();
        Console.WriteLine("\n");
    }

    /// <summary>
    /// Archives in the order the game loads them, first one winning a file: archive/pc/mod first (names listed in
    /// archive/pc/mod/modlist.txt in that order, the others by ordinal file name), then REDmod archives by mod folder
    /// name and file path (ordinal). A custom REDmod load order (redMod deploy -mod=...) is not applied.
    /// </summary>
    private static List<IGameArchive> GetArchiveLoadOrder(DirectoryInfo legacyModsDir, DirectoryInfo redModsDir, List<IGameArchive> modArchives)
    {
        var legacyDir = Path.GetFullPath(legacyModsDir.FullName);
        var legacy = modArchives
            .Where(x => string.Equals(Path.GetDirectoryName(Path.GetFullPath(x.ArchiveAbsolutePath)), legacyDir, StringComparison.Ordinal))
            .ToList();
        var others = modArchives.Except(legacy).ToList();

        var ordered = new List<IGameArchive>();
        var modlistTxt = Path.Combine(legacyDir, "modlist.txt");
        if (File.Exists(modlistTxt))
        {
            var byName = legacy.GroupBy(x => Path.GetFileName(x.ArchiveAbsolutePath)).ToDictionary(g => g.Key, g => g.First());
            foreach (var line in File.ReadAllLines(modlistTxt))
            {
                if (byName.TryGetValue(line.Trim(), out var archive) && !ordered.Contains(archive))
                {
                    ordered.Add(archive);
                }
            }
        }

        ordered.AddRange(legacy
            .Where(x => !ordered.Contains(x))
            .OrderBy(x => Path.GetFileName(x.ArchiveAbsolutePath), StringComparer.Ordinal));

        var redModRoot = Path.GetFullPath(redModsDir.FullName);
        ordered.AddRange(others.OrderBy(x => Path.GetRelativePath(redModRoot, Path.GetFullPath(x.ArchiveAbsolutePath)).Replace('\\', '/'), StringComparer.Ordinal));

        return ordered;
    }
}
