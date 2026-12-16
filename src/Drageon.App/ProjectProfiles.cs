using System.IO;
using Drageon.Infrastructure;

namespace Drageon.App;

public sealed class ProjectProfiles(AppServices services)
{
    private string FilePath => services.Paths.Resolve("app", "config", "project-profiles.json");
    private readonly SemaphoreSlim _gate = new(1, 1);

    private async Task<Dictionary<string, ProjectProfile>> ReadAsync() =>
        new(await services.Store.ReadAsync<Dictionary<string, ProjectProfile>>(FilePath) ?? [], StringComparer.OrdinalIgnoreCase);

    public async Task<Dictionary<string, string>> LabelsAsync()
    {
        var profiles = await ReadAsync();
        return profiles.Where(p => p.Value.PhpVersion != null || p.Value.Variables.Count > 0).ToDictionary(entry => entry.Key, entry =>
            entry.Value.PhpVersion is { } version ? $"PHP {version}" : Localization.Get("profile.variables"),
            StringComparer.OrdinalIgnoreCase);
    }

    public async Task<ProjectProfile?> GetAsync(string relativePath) =>
        (await ReadAsync()).GetValueOrDefault(relativePath.Replace('\\', '/'));

    public async Task SaveAsync(string relativePath, ProjectProfile? profile)
    {
        await _gate.WaitAsync();
        try
        {
            var profiles = await ReadAsync();
            var key = relativePath.Replace('\\', '/');
            if (profile is null) profiles.Remove(key);
            else
            {
                if (profile.PhpVersion is { } version) ValidatePhp(version);
                profiles[key] = profile;
            }
            await services.Store.WriteAsync(FilePath, profiles);
        }
        finally { _gate.Release(); }
    }

    public static Dictionary<string, string> Parse(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int number = 0;
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            number++;
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#')) continue;
            var pos = line.IndexOf('=');
            var key = pos < 1 ? "" : line[..pos].Trim();
            if (key.Length == 0 || char.IsAsciiDigit(key[0]) || key.Any(c => c != '_' && !char.IsAsciiLetterOrDigit(c))
                || key.ToUpperInvariant() is "PATH" or "PHPRC" or "SYSTEMROOT" or "COMSPEC" or "PSMODULEPATH" or "PHP_INI_SCAN_DIR"
                || key.StartsWith("DRAGEON_", StringComparison.OrdinalIgnoreCase)
                || line.Contains('\0') || line.Contains('\r') || !result.TryAdd(key, line[(pos + 1)..]))
                throw new InvalidDataException(string.Format(Localization.Get("profile.invalid"), number));
        }
        return result;
    }

    private void ValidatePhp(string version)
    {
        if (!Version.TryParse(version, out _) ||
            !File.Exists(services.Paths.Resolve("bin", "php", version, "php-cgi.exe")))
            throw new InvalidOperationException(string.Format(Localization.Get("profile.missing"), $"PHP {version}"));
    }

    public async Task<string?> ApplyShellAsync(string directory, IDictionary<string, string?> environment)
    {
        var path = Path.GetRelativePath(services.Paths.AppRoot, directory).Replace('\\', '/');
        if (!path.StartsWith("www/", StringComparison.OrdinalIgnoreCase)) return null;
        var profile = await GetAsync(path);
        if (profile is null) return null;
        if (profile.PhpVersion is { } version) ValidatePhp(version);
        // Validate the saved file again in case it was edited outside the app.
        foreach (var (key, value) in profile.Variables)
            if (key.Contains('=') || key.Contains('\n') || value.Contains('\n')) throw new InvalidDataException(key);
        var variables = Parse(string.Join("\n", profile.Variables.Select(p => $"{p.Key}={p.Value}")));
        foreach (var (key, value) in variables) environment[key] = value;
        return profile.PhpVersion;
    }
}
