using System.Diagnostics;
using System.Text.Json;
using Drageon.Core;
using Drageon.Infrastructure;

if (args is ["wait"])
{
    Console.Write(new string('w', 65536));
    Console.Out.Flush();
    await Task.Delay(TimeSpan.FromSeconds(15));
    return;
}
if (args is ["emit" or "fail"])
{
    var chunk = new string('x', 8192);
    for (int i = 0; i < 12800; i++) Console.Out.Write(chunk);
    if (args[0] == "fail") { Console.Error.Write(new string('e', 65536)); Environment.ExitCode = 1; }
    return;
}

var root = Path.Combine(AppContext.BaseDirectory, "performance-fixture");
Directory.CreateDirectory(root);
foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory, "Drageon.*"))
    File.Copy(file, Path.Combine(root, Path.GetFileName(file)), true);
var paths = new PortablePathService(root);
paths.EnsureDirectoryLayout();
var store = new JsonFileStore();
#if BASELINE
var logs = new AppLogService(paths);
#else
using var logs = new AppLogService(paths);
#endif
static void Check(bool ok, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(ok))] string? check = null)
{
    if (!ok) throw new InvalidOperationException("Regression: " + check);
}
async Task Measure(string name, Func<Task> action)
{
    GC.Collect();
    var start = GC.GetTotalAllocatedBytes(true);
    var sw = Stopwatch.StartNew();
    await action();
    Console.WriteLine($"{name}: {sw.Elapsed.TotalMilliseconds:F1} ms, {(GC.GetTotalAllocatedBytes(true)-start)/1048576d:F2} MiB allocated");
}
var folder = paths.Resolve("data", "mail");
var body = new string('a', 16384);
for (var i = 0; i < 1000; i++)
{
    var id = new Guid(i + 1, 0, 0, new byte[8]);
    var dir = Directory.CreateDirectory(Path.Combine(folder, id.ToString("N")));
    File.WriteAllText(Path.Combine(dir.FullName, "message.json"), JsonSerializer.Serialize(
        new CapturedMailMessage { Id = id, TextBody = body, Subject = "Test" }));
}
await using var mail = new SmtpCatcher(paths, store, new SettingsService(paths, store), logs);
IReadOnlyList<CapturedMailMessage> messages = [];
await Measure("cold mail", async () => messages = await mail.GetMessagesAsync());
Check(messages.Count == 1000);
for (var trial = 0; trial < 3; trial++)
{
    await Measure("warm mail", async () => messages = await mail.GetMessagesAsync());
    logs.Clear();
    await Measure("log", () =>
    {
        for (int i = 0; i < 10000; i++) logs.Write("Test", $"Line {i}");
#if !BASELINE
        logs.Flush();
#endif
        return Task.CompletedTask;
    });
    Check(File.ReadLines(paths.Resolve("app","var","logs","app","runtime.log")).Count() == 10000);
    Check(logs.GetRecent().Count == 1000 && logs.GetRecent()[0].Message == "Line 9000");
}
await using var scheduler = new CronScheduler(paths, store, logs);
var job = new ScheduledJob { Name = "Output", Expression = "* * * * *", Type = ScheduledJobType.Command,
    Target = "Drageon.PerformanceTests.exe", Arguments = "emit" };
var jobs = paths.Resolve("app","config","cronjobs.json");
await store.WriteAsync(jobs, new[] { job });
var output = paths.Resolve("app","var","logs","cron", $"{job.Id:N}.log");
CronJobRunResult? result = null;
scheduler.JobFinished += (_, value) => result = value;
for (int trial = 0; trial < 3; trial++)
{
    await Measure("cron", () => scheduler.RunNowAsync(job.Id));
    Check(result is { Success: true } && new FileInfo(output).Length is > 104857600 and < 104858000);
}
#if !BASELINE
await store.WriteAsync(jobs, new[] { job with { Arguments = "fail" } });
await scheduler.ReloadAsync();
await scheduler.RunNowAsync(job.Id);
Check(result is { Success: false } && File.ReadAllText(output).EndsWith(new string('e', 65536)));
Check(!Directory.EnumerateFiles(Path.GetDirectoryName(output)!).Any(f => f.StartsWith(output + ".", StringComparison.Ordinal)));
var read = typeof(CronScheduler).GetMethod("ReadJobsAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
Task<IReadOnlyList<ScheduledJob>> ReadJobs() => (Task<IReadOnlyList<ScheduledJob>>)read.Invoke(scheduler, [CancellationToken.None])!;
var schedule = await ReadJobs();
Check(ReferenceEquals(schedule, await ReadJobs()));
await scheduler.ReloadAsync();
Check(!ReferenceEquals(schedule, await ReadJobs()));
await store.WriteAsync(jobs, Array.Empty<ScheduledJob>());
Check((await ReadJobs()).Count == 0);

await store.WriteAsync(jobs, new[] { job with { Arguments = "wait", Enabled = false } });
await scheduler.StartAsync();
var running = scheduler.RunNowAsync(job.Id);
bool HasTemp() => Directory.EnumerateFiles(Path.GetDirectoryName(output)!).Any(f => f.StartsWith(output + ".", StringComparison.Ordinal));
for (int i = 0; i < 100 && !HasTemp(); i++) await Task.Delay(50);
Check(HasTemp());
await scheduler.DisposeAsync();
try { await running; throw new InvalidOperationException("Expected cancellation"); }
catch (OperationCanceledException) { }
Check(!HasTemp());
var first = messages[0];
Check(first.TextBody.Length == 0 && (await mail.LoadMessageAsync(first))?.TextBody == body);
var filePath = Path.Combine(folder, first.Id.ToString("N"), "message.json");
await store.WriteAsync(filePath, first with { Subject = "Changed" });
Check((await mail.GetMessagesAsync()).Single(m => m.Id == first.Id).Subject == "Changed");
File.Delete(filePath);
Check((await mail.GetMessagesAsync()).Count == 999);
var runtime = paths.Resolve("app","var","logs","app","runtime.log");
logs.Write("Test","discard");
logs.Clear();
logs.Write("Test","timer");
await Task.Delay(600);
Check(File.ReadAllLines(runtime).Single().EndsWith("timer"));
logs.Write("Test","immediate",LogSeverity.Error);
Check(File.ReadAllLines(runtime).Last().EndsWith("immediate"));
logs.Write("Test","last");
logs.Dispose();
Check(File.ReadAllLines(runtime).Last().EndsWith("last"));
#endif
File.Delete(output);
Console.WriteLine("PASS");
