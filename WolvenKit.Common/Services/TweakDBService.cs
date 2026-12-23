using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Threading.Tasks;
using WolvenKit.Common.Model;
using WolvenKit.RED4.TweakDB;
using WolvenKit.RED4.Types;
using WolvenKit.RED4.Types.Pools;

namespace WolvenKit.Common.Services
{
    public class TweakDBService : ITweakDBService
    {
        private static TweakDB s_tweakDb = new();

        private IHashService _hashService;
        private readonly object _loadLock = new();
        private Task? _loadTask;

        public bool IsLoaded { get; set; }
        public event EventHandler? Loaded;

        public TweakDBService(IHashService hashService)
        {
            _hashService = hashService;
        }

        private void OnLoadDB() => Loaded?.Invoke(this, EventArgs.Empty);

        public Task LoadDB(string path)
        {
            lock (_loadLock)
            {
                if (IsLoaded)
                {
                    return Task.CompletedTask;
                }

                if (_loadTask is null || _loadTask.IsCompleted)
                {
                    _loadTask = LoadDBCore(path);
                }

                return _loadTask;
            }
        }

        private async Task LoadDBCore(string path)
        {
            await _hashService.Loaded;

            await Task.Run(() =>
            {
                using var fh = File.OpenRead(path);
                using var reader = new TweakDBReader(fh);

                if (reader.ReadFile(out var tweakDb) == WolvenKit.RED4.TweakDB.EFileReadErrorCodes.NoError)
                {
                    s_tweakDb = tweakDb!;
                    IsLoaded = true;
                    OnLoadDB();
                }
            });
        }

        public static bool Exists(TweakDBID key) => s_tweakDb.Flats.Exists(key) || s_tweakDb.Records.Exists(key);

        public string? GetString(ulong key) => TweakDBIDPool.ResolveHash(key);
        public static string? GetStringFromKey(ulong key) => TweakDBIDPool.ResolveHash(key);

        public static IRedType? GetFlat(TweakDBID tdb) => s_tweakDb.Flats.GetValue((ulong)tdb);
        public static List<TweakDBID>? GetQuery(TweakDBID tdb) => s_tweakDb.Queries.GetQuery((ulong)tdb);
        public static byte? GetGroupTag(TweakDBID tdb) => s_tweakDb.GroupTags.GetGroupTag((ulong)tdb);
        public static InternalEnums.EGroupTag GetGroupTagAsFlag(TweakDBID tdb)
        {
            if (GetGroupTag(tdb) is { } val)
            {
                return (InternalEnums.EGroupTag)val;
            }
            
            return InternalEnums.EGroupTag.None;
        }

        public static bool TryGetType(TweakDBID tweakDBID, [NotNullWhen(true)] out Type? type)
        {
            var hash = (ulong)tweakDBID;

            var recordType = s_tweakDb.Records.GetRecord(hash);
            if (recordType != null)
            {
                type = recordType;
                return true;
            }

            var flatValue = s_tweakDb.Flats.GetValue(hash);
            if (flatValue != null)
            {
                type = flatValue.GetType();
                return true;
            }

            type = null;
            return false;
        }

        //public Type GetType(TweakDBID tdb)
        //{
        //    var hash = (ulong)tdb;

        //    var recordType = s_tweakDb.Records.GetRecord(hash);
        //    if (recordType != null)
        //    {
        //        return recordType;
        //    }

        //    var flatValue = s_tweakDb.Flats.GetValue(hash);
        //    if (flatValue != null)
        //    {
        //        return flatValue.GetType();
        //    }

        //    throw new NotImplementedException();
        //}

        public static List<TweakDBID> GetRecords() => s_tweakDb.GetRecords();
        public static List<TweakDBID> GetFlats() => s_tweakDb.GetFlats();
        public static List<TweakDBID> GetQueries() => s_tweakDb.GetQueries();
        public static List<TweakDBID> GetGroupTags() => s_tweakDb.GetGroupTags();

        public static gamedataTweakDBRecord? GetRecord(TweakDBID tdb) => s_tweakDb.GetFullRecord(tdb);
        public static gamedataTweakDBRecord? GetRecord(SAsciiString path) => s_tweakDb.GetFullRecord(path.ToString());

        public static IRedType? GetFlat(SAsciiString path) => s_tweakDb.GetFlatValue(path.ToString());
    }
}
