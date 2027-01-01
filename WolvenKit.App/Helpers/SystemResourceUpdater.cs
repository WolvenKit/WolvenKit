using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace WolvenKit.App.Helpers;

internal enum ResourceUpdateResult { Failed, Current, Updated }

internal sealed class SystemResourceUpdater(HttpClient client, string root)
{
    private const string BaseUrl = "https://wolvenkit.github.io/Wolvenkit-Resources/";
    private static readonly HttpClient s_client = new() { Timeout = TimeSpan.FromSeconds(30) };
    internal static SystemResourceUpdater Scripts { get; } = new(s_client, Path.GetFullPath("Resources"));
    internal static SystemResourceUpdater Templates { get; } = new(s_client, Path.Combine(AppContext.BaseDirectory, "Resources"));

    internal async Task<ResourceUpdateResult> UpdateAsync(bool templates, Action<int, string> warn)
    {
        var name = templates ? "Templates" : "Scripts";
        var manifest = templates ? "templatehash.txt" : "hash.txt";
        var marker = Path.Combine(root, templates ? "templatehash.txt" : "scripthash.txt");
        var target = Path.Combine(root, name);
        try
        {
            var hash = (await client.GetStringAsync(BaseUrl + manifest).ConfigureAwait(false)).Trim();
            if (hash.Length != 64 || !hash.All(Uri.IsHexDigit))
            {
                throw new InvalidDataException("Invalid SHA-256 manifest.");
            }

            if (File.Exists(marker) && Directory.Exists(target) &&
                Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories).Any() &&
                string.Equals((await File.ReadAllTextAsync(marker).ConfigureAwait(false)).Trim(), hash, StringComparison.OrdinalIgnoreCase))
            {
                return ResourceUpdateResult.Current;
            }

            var bytes = await client.GetByteArrayAsync(BaseUrl + name.ToLowerInvariant() + ".zip").ConfigureAwait(false);
            if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), hash, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Archive does not match its SHA-256 manifest.");
            }

            Install(bytes, target, marker, hash, warn);
            return ResourceUpdateResult.Updated;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            var reason = ex switch
            {
                HttpRequestException { StatusCode: { } code } => $"HTTP {(int)code}",
                OperationCanceledException => "request timed out",
                _ => "connection failed"
            };
            warn(0x5003, $"{name} update skipped ({reason}). Check access to wolvenkit.github.io. Local files are unchanged.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or ArgumentException)
        {
            warn(0x5003, $"{name} update failed. {ex.Message}");
        }
        return ResourceUpdateResult.Failed;
    }

    private static void Install(byte[] bytes, string target, string marker, string hash, Action<int, string> warn)
    {
        var work = target + ".update-" + Guid.NewGuid().ToString("N");
        var staged = Path.Combine(work, "new");
        var backup = Path.Combine(work, "previous");
        var nextMarker = Path.Combine(work, "hash.txt");
        var preserveBackup = false;
        try
        {
            Directory.CreateDirectory(staged);
            using var stream = new MemoryStream(bytes, writable: false);
            ZipFile.ExtractToDirectory(stream, staged);
            if (!Directory.EnumerateFiles(staged, "*", SearchOption.AllDirectories).Any())
            {
                throw new InvalidDataException("Empty resource archive.");
            }
            File.WriteAllText(nextMarker, hash);

            // Keep the previous directory on the same volume until the marker is committed.
            if (Directory.Exists(target))
            {
                Directory.Move(target, backup);
                preserveBackup = true;
            }
            var installed = false;
            try
            {
                Directory.Move(staged, target);
                installed = true;
                File.Move(nextMarker, marker, overwrite: true);
                preserveBackup = false;
            }
            catch
            {
                if (installed) Directory.Move(target, staged);
                if (preserveBackup)
                {
                    Directory.Move(backup, target);
                    preserveBackup = false;
                }
                throw;
            }
        }
        finally
        {
            if (preserveBackup)
            {
                warn(0x5003, $"Could not restore local resources. Previous files are in {backup}.");
            }
            else if (Directory.Exists(work))
            {
                try { Directory.Delete(work, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    warn(0x5003, $"Could not remove temporary directory {work}. {ex.Message}");
                }
            }
        }
    }
}
