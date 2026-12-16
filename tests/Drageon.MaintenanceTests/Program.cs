using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Drageon.Core;
using Drageon.Infrastructure;

if (args is ["slow"])
{
    File.WriteAllText("started", Environment.ProcessId.ToString());
    Console.Write(new string('x', 50000));
    await Task.Delay(15000);
    return;
}

int checks = 0;
void Check(bool ok, string description)
{
    if (!ok) throw new InvalidOperationException(description);
    Console.WriteLine("PASS " + description);
    checks++;
}

var root = Path.Combine(AppContext.BaseDirectory, $"fixture-{Guid.NewGuid():N}");
var paths = new PortablePathService(root);
paths.EnsureDirectoryLayout();
string P(string path) => paths.Resolve(path.Split('/'));
var store = new JsonFileStore();
var settings = new SettingsService(paths, store);
File.WriteAllText(P("app/config/settings.json"), "{}");
await settings.LoadAsync();
Check(settings.Current is { LogSizeMiB: 5, LogFileCount: 3, MailRetentionDays: 0 }, "Legacy defaults");
await settings.SaveAsync(settings.Current with { LogSizeMiB = 1, LogFileCount = 3 });
await settings.LoadAsync();
using var logs = new AppLogService(paths, settings);
var runtime = P("app/var/logs/app/runtime.log");
for (int i = 0; i < 5; i++) logs.Write("test", $"{i}" + new string('a', 600000));
Check(File.Exists(runtime + ".2") && !File.Exists(runtime + ".3"), "Log retention includes active file");
Check(File.ReadAllText(runtime + ".1").Contains("] 3aaa") && File.ReadAllText(runtime).Contains("] 4aaa"), "Newest archive first");
await settings.SaveAsync(settings.Current with { LogFileCount = 1 });
logs.Write("test", new string('b', 600000));
Check(!File.Exists(runtime + ".1") && !File.Exists(runtime + ".2") && File.ReadAllText(runtime).Contains("bbbb"), "Single file mode");

using var listener = new TcpListener(IPAddress.Loopback, 0);
listener.Start();
var port = ((IPEndPoint)listener.LocalEndpoint).Port;
Check(!PortDiagnostics.Available(port, true), "Occupied loopback port");
Check(PortDiagnostics.Owner(port, true).Contains($"PID {Environment.ProcessId}"), "TCP listener PID");
await settings.SaveAsync(settings.Current with { SmtpPort = port });
await using var smtp = new SmtpCatcher(paths, store, settings, logs);
try { await smtp.StartAsync(); throw new Exception("Conflict expected"); }
catch (InvalidOperationException ex) { Check(ex.Message.Contains($"PID {Environment.ProcessId}") && !smtp.IsRunning, "SMTP conflict and state"); }
var alternative = PortDiagnostics.Suggest(true, new HashSet<int> { port });
Check(alternative > 0 && alternative != port && PortDiagnostics.Available(alternative, true), "Alternative port released after probe");
listener.Stop();
Check(PortDiagnostics.Available(port, true), "Released port");
await smtp.StartAsync();
Check(smtp.IsRunning, "SMTP retry");
await smtp.StopAsync();

var maintenance = new PortableMaintenance(paths, store);
var old = DateTime.UtcNow.AddDays(-10);
string MakeFile(string name, bool stale = true)
{
    var file = P(name);
    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
    File.WriteAllText(file, "test");
    if (stale) File.SetLastWriteTimeUtc(file, old);
    return file;
}
var partial = MakeFile("app/var/tmp/downloads/php-1.download");
var fresh = MakeFile("app/var/tmp/downloads/php-2.download", false);
var custom = MakeFile("app/var/tmp/downloads/user.txt");
var extract = MakeFile($"app/var/tmp/extract/php-1-{Guid.NewGuid():N}/file");
Directory.SetLastWriteTimeUtc(Path.GetDirectoryName(extract)!, old);
var active = MakeFile($"app/var/tmp/extract/php-2-{Guid.NewGuid():N}/file", false);
Directory.SetLastWriteTimeUtc(Path.GetDirectoryName(active)!, old);
var protectedFiles = new[] { "www/project/file", "data/backups/db", "data/snapshots/project/file", "data/mysql/data", "bin/test/file" }
    .Select(path => MakeFile(path)).ToArray();
var linked = P($"app/var/tmp/extract/php-3-{Guid.NewGuid():N}");
var createJunction = typeof(PortableMaintenance).Assembly.GetType("Drageon.Infrastructure.SafeFileTree")!
    .GetMethod("CreateJunction", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
createJunction.Invoke(null, [linked, P("www/project")]);
var usage = maintenance.Measure();
Check(usage.Single(u => u.Folder == "app/var/tmp/extract").Bytes == 8, "Usage ignores junctions");
Check(usage.Single(u => u.Folder == "app/var/tmp/downloads").Bytes == 12 && File.Exists(partial), "Read-only size calculation");
Check(maintenance.CleanPackages().Removed == 2 && !File.Exists(partial) && !File.Exists(extract), "Expired download and extraction");
Check(new[] { fresh, active, custom }.Concat(protectedFiles).All(File.Exists), "Recent, custom and protected files remain");

async Task<string> MakeMail(int age)
{
    var id = Guid.NewGuid();
    var folder = $"data/mail/{id:N}";
    await store.WriteAsync(P(folder + "/message.json"), new CapturedMailMessage
    {
        Id = id, ReceivedAt = DateTimeOffset.UtcNow.AddDays(-age), Attachments = ["file"]
    });
    MakeFile(folder + "/attachments/file");
    MakeFile(folder + "/raw.eml");
    return P(folder);
}
Check(Directory.Exists(linked) && File.Exists(protectedFiles[0]), "Cleanup preserves linked folder");
Directory.Delete(linked);
var expired = await MakeMail(40);
var recent = await MakeMail(1);
var extra = await MakeMail(40);
File.WriteAllText(Path.Combine(extra, "custom.txt"), "keep");
var linkedMail = await MakeMail(40);
createJunction.Invoke(null, [Path.Combine(linkedMail, "attachments", "link"), P("www/project")]);
var corrupt = MakeFile($"data/mail/{Guid.NewGuid():N}/message.json");
Check((await maintenance.PruneMailAsync(0)).Removed == 0 && Directory.Exists(expired), "Retention disabled");
Check((await maintenance.PruneMailAsync(30)) == (1, 3) && !Directory.Exists(expired), "Expired mail including attachments");
Check(Directory.Exists(recent) && Directory.Exists(extra) && File.Exists(corrupt), "Malformed, recent and modified mail preserved");

Check(Directory.Exists(linkedMail) && File.Exists(protectedFiles[0]), "Mail with linked attachments preserved");
Directory.Delete(Path.Combine(linkedMail, "attachments", "link"));
foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory, "Drageon.*"))
    File.Copy(file, Path.Combine(root, Path.GetFileName(file)));
await using var cron = new CronScheduler(paths, store, logs);
var job = new ScheduledJob { Name = "deadline", Target = "Drageon.MaintenanceTests.exe", Arguments = "slow",
    Expression = "* * * * *", Type = ScheduledJobType.Command, TimeoutSeconds = 1 };
var jobs = P("app/config/cronjobs.json");
await store.WriteAsync(jobs, new[] { job });
var results = new List<CronJobRunResult>();
cron.JobFinished += (_, result) => results.Add(result);
var timer = Stopwatch.StartNew();
await Task.WhenAll(cron.RunNowAsync(job.Id), cron.RunNowAsync(job.Id));
Check(results.Count == 1 && !results[0].Success && results[0].Message.Contains("1 s") && timer.Elapsed.TotalSeconds < 6,
    "Timeout reported once and overlapping run suppressed");
var pid = int.Parse(File.ReadAllText(P("started")));
bool exited;
try { using var child = Process.GetProcessById(pid); exited = child.HasExited; }
catch (ArgumentException) { exited = true; }
Check(exited, "Timed out child terminated");
Check((await store.ReadAsync<ScheduledJob[]>(jobs))![0].LastRunAt != null, "Timeout records last execution");
Check(Directory.GetFiles(P("app/var/logs/cron")).Length == 1, "No temporary output after timeout");
await store.WriteAsync(jobs, new[] { job with { TimeoutSeconds = -1 } });
await cron.ReloadAsync();
await cron.RunNowAsync(job.Id);
Check(results[^1].Message.Contains("86400"), "Invalid timeout rejected");
logs.Dispose();
Directory.Delete(root, true);
Console.WriteLine($"{checks} maintenance checks passed");
