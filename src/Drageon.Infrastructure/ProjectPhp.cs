using System.Net;
using System.Net.Sockets;
using Drageon.Core;

namespace Drageon.Infrastructure;

public sealed record ProjectProfile(string? PhpVersion, Dictionary<string, string> Variables);

internal sealed record ProjectPhp(string Directory, string Version, int Port)
{
    internal static async Task<List<ProjectPhp>> ResolveAsync(IPortablePathService paths, JsonFileStore store,
        string? active, CancellationToken token)
    {
        var profiles = await store.ReadAsync<Dictionary<string, ProjectProfile>>(
            paths.Resolve("app", "config", "project-profiles.json"), token);
        List<ProjectPhp> routes = [];
        if (profiles is null) return routes;
        var ports = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var www = paths.Resolve("www");
        foreach (var (key, profile) in profiles)
        {
            if (profile.PhpVersion is not { } version || version == active) continue;
            var parts = key.Replace('\\', '/').Split('/');
            if (parts.Length != 2 || !parts[0].Equals("www", StringComparison.OrdinalIgnoreCase)
                || parts[1] is "" or "." or ".." || parts[1].IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;
            var directory = Path.Combine(www, parts[1]);
            if (!System.IO.Directory.Exists(directory)) continue;
            if (!ports.TryGetValue(version, out var port))
            {
                if (System.Version.TryParse(version, out _) && File.Exists(paths.Resolve("bin", "php", version, "php-cgi.exe")))
                {
                    do
                    {
                        using var listener = new TcpListener(IPAddress.Loopback, 0);
                        listener.Start();
                        port = ((IPEndPoint)listener.LocalEndpoint).Port;
                    } while (ports.ContainsValue(port));
                }
                ports.Add(version, port);
            }
            routes.Add(new(directory, version, port));
        }
        return routes;
    }
}
