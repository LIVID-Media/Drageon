using System.Reflection;
using System.IO;
using Drageon.Infrastructure;
using System.Windows.Threading;
using Drageon.App;
using Drageon.App.ViewModels;
using Drageon.Core;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var test = TestMailSelectionAsync();
        PumpUntil(test);
        test.GetAwaiter().GetResult();
        PumpUntil(TestPreviewAndLogsAsync());
        PumpUntil(TestSettingsAsync());
        TestNativeCallbacks();
        Console.WriteLine("All notification regressions passed.");
    }

    private static async Task TestMailSelectionAsync()
    {
        var older = new CapturedMailMessage { Subject = "Older", TextBody = "Requested mail" };
        var latest = new CapturedMailMessage { Subject = "Latest", TextBody = "Other mail" };
        var catcher = new TestMailCatcher([latest, older]);
        var services = new AppServices(null!, null!, null!, null!, null!, null!, null!, null!,
            null!, null!, null!, null!, [], null!, null!, catcher);
        using var mail = new MailViewModel(services);

        // Opening a notification must wait for an already-running initial refresh.
        var opening = mail.OpenMessageAsync(older.Id);
        catcher.InitialLoad.SetResult([latest, older]);
        await opening;
        Check(catcher.Loads == 1, "Overlapping requests share one scan");
        Check(mail.SelectedMessage?.Message.Id == older.Id && mail.DisplayContent == older.TextBody,
            "Mail notification selects its own message rather than the newest mail");
        await mail.RefreshAsync();
        Check(mail.SelectedMessage?.Message.Id == older.Id,
            "A subsequent refresh preserves the notification's selection");
        await mail.OpenMessageAsync(Guid.NewGuid());
        Check(mail.SelectedMessage?.Message.Id == latest.Id,
            "Deleted mail falls back to the inbox without failing");
    }

    private static async Task TestPreviewAndLogsAsync()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "preview-test.log");
        await File.WriteAllTextAsync(path, new string('ä', 150000) + "!");
        var preview = await CronJobsViewModel.ReadPreviewAsync(path);
        Check(preview.StartsWith("…\n") && preview.EndsWith("!") && !preview.Contains('�') && preview.Length < 132000,
            "Preview limits UTF-8 output and preserves complete characters");
        File.Delete(path);
        _ = new System.Windows.Application();
        using var logs = new AppLogService(new PortablePathService(AppContext.BaseDirectory));
        var services = new AppServices(null!, null!, null!, null!, null!, null!, null!, null!,
            null!, null!, null!, new WebServerRegistry([]), [], logs, null!, null!);
        using var view = new LogsViewModel(services);
        for (var i = 0; i < 10000; i++) logs.Write("Test", i.ToString(), LogSeverity.Warning);
        await Task.Delay(400);
        Check(view.Entries.Count == 1000 && view.Entries.Last().Text.EndsWith(" 9999"), "Log batch retains latest entries");
        logs.Write("Test","stale",LogSeverity.Warning);
        view.ClearCommand.Execute(null);
        await Task.Delay(200);
        Check(view.Entries.Count == 0, "Clear discards pending log entries");
    }

    private static async Task TestSettingsAsync()
    {
        System.Windows.Application.Current.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
        {
            Source = new Uri("/Drageon;component/Styles/Theme.xaml", UriKind.Relative)
        });
        var root = Path.Combine(AppContext.BaseDirectory, $"settings-{Guid.NewGuid():N}");
        var paths = new PortablePathService(root);
        paths.EnsureDirectoryLayout();
        var store = new JsonFileStore();
        var settings = new SettingsService(paths, store);
        using var logs = new AppLogService(paths);
        await using var processes = new ProcessManager(logs);
        await using var cron = new CronScheduler(paths, store, logs);
        var apache = new ApacheWebServer(paths, store, processes, new Dictionary<string, IConfigGenerator>());
        var services = new AppServices(paths, store, settings, null!, null!, null!, null!, null!, null!,
            processes, null!, new WebServerRegistry([apache]), [], logs, cron, null!);
        using var options = new SettingsViewModel(services);
        using var jobs = new CronJobsViewModel(services);
        var settingsPage = new Drageon.App.Views.SettingsView { DataContext = options };
        var cronPage = new Drageon.App.Views.CronJobsView { DataContext = jobs };
        settingsPage.Measure(new System.Windows.Size(880, 560));
        cronPage.Measure(new System.Windows.Size(880, 560));
        Check(options.Storage == "" && options.MailDays == "0", "Storage scan and retention are opt-in");
        async Task Run(AsyncRelayCommand command)
        {
            command.Execute(null);
            while (!command.CanExecute(null)) await Task.Delay(10);
        }
        options.LogSize = "0";
        await Run(options.SaveCommand);
        Check(options.Status == "maintenance.invalid", "Reject invalid rotation threshold");
        options.LogSize = "9";
        await Run(options.SaveCommand);
        await settings.LoadAsync();
        Check(settings.Current.LogSizeMiB == 9, "Persist portable log settings");
        await Run(options.ScanCommand);
        Check(options.Storage.Contains("data/snapshots"), "Storage view displays measured folders");
        options.HttpPort = options.SmtpPort;
        await Run(options.PortsCommand);
        Check(options.Ports.Contains("maintenance.duplicate"), "Port diagnostics flag duplicate settings");
        jobs.Name = "Test";
        jobs.Target = "test.php";
        jobs.TimeoutSeconds = "86401";
        await Run(jobs.SaveCommand);
        Check(jobs.Status == "cron.timeoutInvalid", "Reject excessive time limit");
        jobs.TimeoutSeconds = "20";
        await Run(jobs.SaveCommand);
        Check(jobs.Jobs.Single().Job.TimeoutSeconds == 20, "Save and reload per-job timeout");
        logs.Dispose();
        Directory.Delete(root, true);
    }

    private static void TestNativeCallbacks()
    {
        // Exercise the actual window callback without displaying test notifications.
        var type = typeof(App).Assembly.GetType("Drageon.App.NativeTrayIcon", throwOnError: true)!;
        using var tray = (IDisposable)Activator.CreateInstance(type, "Drageon notification regression")!;
        var balloonType = type.GetNestedType("BalloonNotification", BindingFlags.NonPublic)!;
        var iconType = typeof(App).Assembly.GetType("Drageon.App.NativeTrayBalloonIcon")!;
        var current = type.GetField("_currentBalloon", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var callback = type.GetMethod("WindowProc", BindingFlags.Instance | BindingFlags.NonPublic)!;
        int opened = 0;

        void SetAction()
        {
            Func<Task> action = () => { opened++; return Task.CompletedTask; };
            current.SetValue(tray, Activator.CreateInstance(balloonType,
                4000, "Test", "Test", Enum.ToObject(iconType, 1), action));
        }

        void Send(int notification)
        {
            object[] parameters = [IntPtr.Zero, 0x8001, IntPtr.Zero,
                new IntPtr((1 << 16) | notification), false];
            callback.Invoke(tray, parameters);
            Check((bool)parameters[4], $"Native callback 0x{notification:X} is handled");
            var drained = new TaskCompletionSource();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
                new Action(() => drained.SetResult()));
            PumpUntil(drained.Task);
        }

        SetAction();
        Send(0x0405);
        Check(opened == 1, "Balloon click invokes the assigned action");
        Send(0x0405);
        Check(opened == 1, "A duplicate click cannot reopen an expired notification");
        foreach (var notification in new[] { 0x0403, 0x0404 })
        {
            SetAction();
            Send(notification);
            Send(0x0405);
            Check(opened == 1, "Dismissed or timed-out balloons cannot invoke stale actions");
        }
        SetAction();
        tray.Dispose();
        Check(current.GetValue(tray) is null, "Disposing the tray releases notification actions");
    }

    private static void PumpUntil(Task task)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
        var deadline = DateTime.UtcNow.AddSeconds(10);
        timer.Tick += (_, _) =>
        {
            if (task.IsCompleted || DateTime.UtcNow >= deadline) frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
        if (!task.IsCompleted) throw new TimeoutException("Notification regression timed out.");
        task.GetAwaiter().GetResult();
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("FAIL: " + name);
        Console.WriteLine("PASS: " + name);
    }

    private sealed class TestMailCatcher(IReadOnlyList<CapturedMailMessage> messages) : ISmtpCatcher
    {
        public int Loads { get; private set; }
        public TaskCompletionSource<IReadOnlyList<CapturedMailMessage>> InitialLoad { get; } = new();
        public event EventHandler<CapturedMailMessage>? MessageReceived { add { } remove { } }
        public bool IsRunning => true;
        public int Port => 1025;
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public Task<IReadOnlyList<CapturedMailMessage>> GetMessagesAsync(CancellationToken cancellationToken = default)
            => ++Loads == 1 ? InitialLoad.Task : Task.FromResult(messages);
    }
}
