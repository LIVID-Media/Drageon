using System.Text.Json;
using Drageon.Core;

namespace Drageon.Infrastructure;

public sealed record StorageUsage(string Folder, long Bytes, int Skipped);

public sealed class PortableMaintenance(IPortablePathService paths, JsonFileStore store)
{
    private static readonly string[] Folders = ["bin", "app/var/tmp/downloads", "app/var/tmp/extract",
        "app/var/logs", "data/mail", "data/backups", "data/snapshots"];
    private static bool Unavailable(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException;

    public IReadOnlyList<StorageUsage> Measure(CancellationToken token = default)
    {
        var result = new List<StorageUsage>();
        foreach (var folder in Folders)
        {
            long bytes = 0;
            int skipped = 0;
            var root = paths.Resolve(folder.Split('/'));
            try
            {
                OperationSafety.NoLinks(root);
                if (Directory.Exists(root))
                {
                    var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint };
                    foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", options))
                    {
                        token.ThrowIfCancellationRequested();
                        bytes += file.Length;
                    }
                }
            }
            catch (Exception ex) when (Unavailable(ex)) { skipped++; }
            result.Add(new(folder, bytes, skipped));
        }
        return result;
    }

    // Only abandoned PackageManager artifacts qualify. Projects, databases and recovery data never do.
    public (int Removed, int Skipped) CleanPackages()
    {
        var cutoff = DateTime.UtcNow.AddDays(-1);
        int removed = 0, skipped = 0;
        foreach (var kind in new[] { "downloads", "extract" })
        {
            var root = paths.Resolve("app", "var", "tmp", kind);
            OperationSafety.NoLinks(root);
            if (!Directory.Exists(root)) continue;
            foreach (var entry in new DirectoryInfo(root).EnumerateFileSystemInfos())
            {
                try
                {
                    if (entry.LastWriteTimeUtc >= cutoff) continue;
                    OperationSafety.NoLinks(entry.FullName);
                    if (kind == "downloads" && entry is FileInfo file && file.Name.Contains('-')
                        && file.Extension == ".download")
                    {
                        file.Delete();
                        removed++;
                    }
                    else if (kind == "extract" && entry is DirectoryInfo dir && dir.Name.Length > 34
                        && dir.Name[^33] == '-' && Guid.TryParseExact(dir.Name[^32..], "N", out _)
                        && IsStale(dir, cutoff))
                    {
                        dir.Delete(true);
                        removed++;
                    }
                }
                catch (Exception ex) when (Unavailable(ex)) { skipped++; }
            }
        }
        return (removed, skipped);
    }

    private static bool IsStale(DirectoryInfo directory, DateTime cutoff)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(directory);
        while (pending.TryPop(out var dir))
        {
            foreach (var item in dir.EnumerateFileSystemInfos())
            {
                if ((item.Attributes & FileAttributes.ReparsePoint) != 0 || item.LastWriteTimeUtc >= cutoff) return false;
                if (item is DirectoryInfo child) pending.Push(child);
            }
        }
        return true;
    }

    private sealed record Envelope(Guid Id, DateTimeOffset ReceivedAt, string[]? Attachments);

    public async Task<(int Removed, int Skipped)> PruneMailAsync(int days, CancellationToken token = default)
    {
        if (days is < 1 or > 3650) return (0, 0);
        var cutoff = DateTimeOffset.UtcNow.AddDays(-days);
        var root = paths.Resolve("data", "mail");
        OperationSafety.NoLinks(root);
        if (!Directory.Exists(root)) return (0, 0);
        int removed = 0, skipped = 0;
        foreach (var dir in new DirectoryInfo(root).EnumerateDirectories())
        {
            token.ThrowIfCancellationRequested();
            if (!Guid.TryParseExact(dir.Name, "N", out var id) || id == Guid.Empty) continue;
            try
            {
                var file = Path.Combine(dir.FullName, "message.json");
                OperationSafety.NoLinks(file);
                var mail = await store.ReadAsync<Envelope>(file, token).ConfigureAwait(false);
                if (mail is null || mail.Id != id || mail.ReceivedAt == default) { skipped++; continue; }
                if (mail.ReceivedAt >= cutoff) continue;
                if (!OnlyMailFiles(dir, mail.Attachments ?? [])) { skipped++; continue; }
                token.ThrowIfCancellationRequested();
                dir.Delete(true);
                removed++;
            }
            catch (Exception ex) when (Unavailable(ex)) { skipped++; }
        }
        return (removed, skipped);
    }

    private static bool OnlyMailFiles(DirectoryInfo directory, string[] attachments)
    {
        foreach (var item in directory.EnumerateFileSystemInfos())
        {
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            if (item is FileInfo && item.Name is "raw.eml" or "message.json") continue;
            if (item is not DirectoryInfo folder || item.Name != "attachments") return false;
            foreach (var child in folder.EnumerateFileSystemInfos())
                if (child is not FileInfo || (child.Attributes & FileAttributes.ReparsePoint) != 0
                    || !attachments.Contains(child.Name, StringComparer.OrdinalIgnoreCase)) return false;
        }
        return true;
    }
}
