using System.Net.Http;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Drageon.App;
using Drageon.App.ViewModels;
using Drageon.Core;
using Drageon.Infrastructure;

internal static class Program
{
    private static int _checks;

    [STAThread]
    private static int Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Drageon;component/Styles/Theme.xaml", UriKind.Relative) });
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var task = RunAsync(args.Single());
        var frame = new DispatcherFrame();
        task.GetAwaiter().OnCompleted(() => frame.Continue = false);
        Dispatcher.PushFrame(frame);
        try { task.GetAwaiter().GetResult(); Console.WriteLine($"{_checks} checks passed"); return 0; }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    [DllImport("user32.dll")]
    private static extern bool GetKeyboardState([Out] byte[] state);

    [DllImport("user32.dll")]
    private static extern bool SetKeyboardState(byte[] state);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr key, IntPtr flags);

    private static bool Press(Key key, bool control = false, Window? target = null)
    {
        var focused = (UIElement)Keyboard.FocusedElement;
        var original = new byte[256];
        if (!GetKeyboardState(original)) throw new InvalidOperationException("Keyboard state unavailable");
        var state = new byte[256];
        if (control) state[0x11] = state[0xA2] = 0x80;
        // Limit simulated modifiers to this test thread. Never send input to other applications.
        try
        {
            if (!SetKeyboardState(state)) throw new InvalidOperationException("Keyboard state unavailable");
            if (target is not null)
            {
                SendMessage(new System.Windows.Interop.WindowInteropHelper(target).Handle, 0x0100,
                    KeyInterop.VirtualKeyFromKey(key), 1);
                return target.IsKeyboardFocusWithin;
            }
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(focused), Environment.TickCount, key)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            focused.RaiseEvent(args);
            return args.Handled;
        }
        finally { SetKeyboardState(original); }
    }

    private static IEnumerable<T> Children<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); ++i)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var nested in Children<T>(child)) yield return nested;
        }
    }

    private static int Port()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static void Check(bool test, string label)
    {
        if (!test) throw new InvalidOperationException(label);
        Console.WriteLine("PASS " + label);
        _checks++;
    }

    private static void Render(Window window, string output, int width, int height, double scale = 1)
    {
        var element = (FrameworkElement)window.Content;
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            context.DrawRectangle(window.Background, null, new Rect(0, 0, width, height));
            context.DrawRectangle(new VisualBrush(element), null, new Rect(element.Margin.Left, element.Margin.Top, element.ActualWidth, element.ActualHeight));
        }
        var bitmap = new RenderTargetBitmap((int)(width * scale), (int)(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(output);
        encoder.Save(file);
    }

    private static async Task RunAsync(string directory)
    {
        var paths = new PortablePathService(directory);
        if (!File.Exists(paths.Resolve(".isolated-profile-test"))) throw new InvalidOperationException("Isolated fixture required.");
        paths.EnsureDirectoryLayout();
        var store = new JsonFileStore();
        var settings = new SettingsService(paths, store);
        await settings.SaveAsync(new AppSettings { HttpPort = Port(), FastCgiPort = Port(), SmtpPort = Port() });
        var language = new LanguageService(paths);
        await language.LoadAsync("de");
        Drageon.App.Localization.Current = language;
        using var logs = new AppLogService(paths);
        await using var processes = new ProcessManager(logs);
        IConfigGenerator[] generators = [new ApacheConfigGenerator(paths, store), new NginxConfigGenerator(paths, store),
            new MariaDbConfigGenerator(paths, store), new PhpConfigGenerator(paths, store), new PhpMyAdminConfigGenerator(paths, store)];
        var byId = generators.ToDictionary(g => g.ComponentId);
        var servers = new WebServerRegistry([new ApacheWebServer(paths, store, processes, byId, logs),
            new NginxWebServer(paths, store, processes, byId, logs)]);
        var runtime = new RuntimeController(paths, store, processes, generators, servers, logs);
        var packages = new PackageManager(paths, store, language);
        var projects = new ProjectDiscoveryService(paths, store, settings);
        var backups = new DatabaseBackupService(paths, store, logs);
        var snapshots = new ProjectSnapshotService(paths, store, projects, backups, logs);
        var staging = new StagingService(paths, store, projects, backups, snapshots, logs);
        await using var cron = new CronScheduler(paths, store, logs);
        await using var smtp = new SmtpCatcher(paths, store, settings, logs);
        var services = new AppServices(paths, store, settings, language, packages, projects, backups,
            snapshots, staging, processes, runtime, servers, generators, logs, cron, smtp);
        var profiles = services.Profiles;
        var active = paths.Resolve("app", "config", "packages.active.json");
        await store.WriteAsync(active, new Dictionary<string, string> { ["mariadb"] = "12.3.3", ["apache"] = "2.4.68", ["nginx"] = "1.31.5", ["php"] = "8.5.10" });
        var original = File.ReadAllText(active);
        await store.WriteAsync(paths.Resolve("app", "config", "vhosts", "studio.json"),
            new VirtualHostDefinition("studio.localhost", "www/Studio/public"));
        var project = paths.Resolve("www", "Studio");
        Directory.CreateDirectory(project);
        Directory.CreateDirectory(paths.Resolve("www", "Shop"));
        Directory.CreateDirectory(Path.Combine(project, "public"));
        foreach (var folder in new[] { project, Path.Combine(project, "public"), paths.Resolve("www", "Shop") })
            await File.WriteAllTextAsync(Path.Combine(folder, "index.php"), "<?php echo PHP_VERSION;");
        await projects.SetFavoriteAsync("Studio", true);
        var variables = ProjectProfiles.Parse("# project\nAPP_ENV=local\nFEATURE_X=a=b");
        var profile = new ProjectProfile("8.4.27", variables);
        await profiles.SaveAsync("www/Studio", profile);
        Check((await profiles.GetAsync("www/studio"))?.Variables["FEATURE_X"] == "a=b", "Portable profile round trip");
        var child = new Dictionary<string, string?>();
        Check(await profiles.ApplyShellAsync(project, child) == "8.4.27", "Shell PHP override");
        Check(child["APP_ENV"] == "local" && !File.ReadAllText(active).Contains("FEATURE_X"), "Shell variables stay separate");
        child.Clear();
        await profiles.ApplyShellAsync(paths.Resolve("www", "Shop"), child);
        Check(child.Count == 0, "Other projects isolated");
        foreach (var invalid in new[] { "KEY", "A=x\na=y", "Path=x", "DRAGEON_ROOT=x", "1A=b" })
        {
            try { ProjectProfiles.Parse(invalid); throw new Exception("Variable accepted"); }
            catch (InvalidDataException) { Check(true, "Invalid variable rejected"); }
        }

        bool Running(string id) => processes.GetStatuses().Any(p => p.Id == id && p.State == ComponentState.Running);
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(6) };
        string url = $"http://127.0.0.1:{settings.Current.HttpPort}/Studio/";
        try
        {
            foreach (var server in new[] { "apache", "nginx" })
            {
                await settings.SaveAsync(settings.Current with { WebServer = server });
                await runtime.StartAsync(server);
                Check(await http.GetStringAsync(url) == "8.4.27", server + " PHP override");
                Check(await http.GetStringAsync(url.Replace("Studio", "Shop")) == "8.5.10", server + " simultaneous default");
                var home = new Uri(new Uri(url), "/");
                var page = await http.GetStringAsync(home);
                Check(page.Split("<span class=\"tag\">PHP 8.4.27</span>").Length == 2 &&
                    !page.Contains("FEATURE_X") && !page.Contains("<span class=\"tag\">PHP 8.5.10</span>"), server + " PHP override badge only");
                using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(url), "/"));
                request.Headers.Host = "studio.localhost";
                using var response = await http.SendAsync(request);
                Check(await response.Content.ReadAsStringAsync() == "8.4.27", server + " nested virtual host");
                await profiles.SaveAsync("www/Studio", null);
                Check(!(await http.GetStringAsync(home)).Contains("<span class=\"tag\">PHP 8.4.27</span>"), "No badge after reset");
                Check(File.ReadAllText(active) == original && Running(server) && !smtp.IsRunning, "No shared changes");
                try { await profiles.SaveAsync("www/Studio", profile with { PhpVersion = "missing" }); throw new Exception("Missing PHP accepted"); }
                catch (InvalidOperationException) { Check(Running(server), "Missing PHP rejected"); }
                await runtime.StopAsync(server);
                Check(!Running($"{server}-php-8.4.27"), "Worker stopped");
                await runtime.StartAsync(server);
                Check(await http.GetStringAsync(url) == "8.5.10", "Default restored");
                await runtime.StopAsync(server);
                await profiles.SaveAsync("www/Studio", profile);
            }
            var dbPort = Port();
            await store.WriteAsync(VersionedComponentConfiguration.GetSettingsPath(paths, "mariadb", "12.3.3"),
                new MariaDbSettings { Port = dbPort, CustomConfiguration = "bind-address=127.0.0.1" });
            await runtime.StartAsync("mariadb");
            for (var i = 0; i < 80; i++)
            {
                try { await backups.GetDatabasesAsync(); break; }
                catch when (i < 79) { await Task.Delay(100); }
            }
            using var client = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                paths.Resolve("bin", "mariadb", "12.3.3", "bin", "mariadb.exe"),
                $"--no-defaults --host=127.0.0.1 --port={dbPort} --user=root --execute=\"CREATE DATABASE IF NOT EXISTS studio_db\"")
                { UseShellExecute = false, CreateNoWindow = true })!;
            await client.WaitForExitAsync();
            Check(client.ExitCode == 0 && (await backups.GetDatabasesAsync()).Contains("studio_db"), "MariaDB list");
            await projects.SetDatabaseAsync("www/Studio", null);
            await projects.SetNameAsync("www/Studio", null);
            var baseline = (await projects.GetProjectsAsync()).Single(p => p.Id == "Studio");
            Check(baseline.Name == "Studio", "Folder name by default");
            void EditName(string current, string input)
            {
                var editor = new ProjectProfileWindow(services, current, "www/Studio") { Opacity = 0 };
                editor.ContentRendered += async (_, _) =>
                {
                    var db = (System.Windows.Controls.ComboBox)editor.FindName("Database");
                    for (int i = 0; db.SelectedItem == null && i < 100; ++i) await Task.Delay(40);
                    var field = (System.Windows.Controls.TextBox)editor.FindName("ProjectName");
                    if (field.Text != current || field.ActualHeight > 40) { editor.Close(); return; }
                    field.Text = input;
                    db.SelectedItem = db.Items.Cast<object>().FirstOrDefault(c => c.ToString() == "studio_db");
                    if (db.SelectedItem == null) { editor.Close(); return; }
                    ((System.Windows.Controls.Button)editor.FindName("SaveSettings")).RaiseEvent(
                        new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    await Task.Delay(4000);
                    if (editor.IsVisible) editor.Close();
                };
                Check(editor.ShowDialog() == true, "Settings dialog saves");
            }
            EditName(baseline.Name, "  Atelier  ");
            var renamed = (await projects.GetProjectsAsync()).Single(p => p.Id == "Studio");
            Check(renamed.Name == "Atelier" && renamed.Url == baseline.Url && renamed.DirectoryPath == project
                && renamed.IsFavorite && renamed.DatabaseName == "studio_db", "Internal display name only");
            EditName(renamed.Name, " ");
            Check((await projects.GetMetadataAsync("www/Studio"))?.Name == null, "Blank name restores folder default");
            Check((await projects.GetProjectsAsync()).Single(p => p.Name == "Studio").DatabaseName == "studio_db"
                && (await projects.GetProjectsAsync()).Single(p => p.Name == "Shop").DatabaseName == null, "Isolated database assignment");
            Check(File.ReadAllText(active) == original && Running("mariadb"), "Database service unchanged");
            var php = new PhpViewModel(services);
            for (int i = 0; !php.Ready && i < 250; i++) await Task.Delay(40);
            Check(php.Ready, "PHP settings loaded");
            php.MemoryLimit = "wrong";
            php.SaveCommand.Execute(null);
            Check(php.Status == language.Get("profile.phpInvalid"), "Invalid memory limit rejected");
            php.CustomIni = "date.timezone=Europe/Berlin";
            php.PresetCommand.Execute("development");
            Check(php.MemoryLimit == "512M" && !php.OpcacheEnabled && php.CustomIni.Contains("Berlin"), "Development preset preserves custom INI");
            php.SaveCommand.Execute(null);
            while (!php.SaveCommand.CanExecute(null)) await Task.Delay(30);
            var ini = File.ReadAllText(PhpVersionConfiguration.GetIniPath(paths, "8.5.10"));
            Check(ini.Contains("E_ALL") && ini.Contains("512M") && ini.Contains("Europe/Berlin"), "INI generated");
            php.PresetCommand.Execute("import");
            Check(php.PostMaxSize == "272M" && php.MaxExecutionTime == "600", "Import preset");
            php.PresetCommand.Execute("defaults");
            Check(php.MemoryLimit == "256M" && php.CustomIni.Contains("Berlin"), "Reset quick fields only");

            using var main = new MainViewModel(services);
            var window = new MainWindow { DataContext = main, AllowClose = true };
            foreach (var item in main.Navigation)
            {
                main.NavigateTo(item.Id);
                await Task.Delay(220);
                Render(window, paths.Resolve(item.Id + ".png"), 960, 600);
                Check(File.Exists(paths.Resolve(item.Id + ".png")), "Layout " + item.Id);
                Render(window, paths.Resolve(item.Id + "-normal.png"), 1160, 750);
                if (main.CurrentPage is PackagesViewModel components)
                {
                    var phpPackage = components.Components.Single(c => c.Manifest.Id == "php");
                    Check(phpPackage.ActiveVersion?.DisplayText == "8.5.10  ·  Standard", "PHP default label");
                    phpPackage.SelectedVersion = phpPackage.Versions.Single(v => v.Version == "8.4.27");
                    Check(phpPackage.SelectedVersion.DisplayText == "8.4.27  ·  installiert" &&
                        phpPackage.VersionActionText == "Als Standard setzen", "Installed PHP action");
                    var db = components.Components.Single(c => c.Manifest.Id == "mariadb");
                    Check(db.ActiveVersion?.DisplayText == "12.3.3  ·  aktiv", "Other packages retain active label");
                    db.SelectedVersion = new PackageVersionOption("12.0", null, true, false, false);
                    Check(db.SelectedVersion.DisplayText == "12.0  ·  installiert" &&
                        db.VersionActionText == language.Get("action.activate"), "Other packages retain activation action");
                }
                if (main.CurrentPage is ProjectsViewModel list)
                {
                    list.Search = "contao";
                    Render(window, paths.Resolve("search.png"), 1160, 750);
                    list.Search = new string('x', 55);
                    Render(window, paths.Resolve("search-long.png"), 1160, 750, 1.5);
                    Check(list.EmptyVisibility == Visibility.Visible, "Empty search hint");
                    list.Search = "stud";
                    Check(list.FilteredProjects.Cast<ProjectItemViewModel>().Single().HasProfile, "Saved profile marked");
                    Check(list.FilteredProjects.Cast<ProjectItemViewModel>().Single().Name == "Studio", "Project search");
                }
            }
            window.Opacity = 0;
            window.ShowInTaskbar = false;
            Application.Current.MainWindow = window;
            window.Show();
            window.Activate();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var projectItem = main.Navigation.Single(item => item.Id == "projects");
            var nav = Children<Button>(window).Single(b => ReferenceEquals(b.CommandParameter, projectItem));
            for (var pass = 0; pass < 2; pass++)
            {
                nav.Focus();
                nav.Command.Execute(projectItem);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var search = Children<TextBox>(window).Single(t => t.Name == "SearchBox");
                ((ProjectsViewModel)main.CurrentPage).Search = "Studio";
                nav.Focus();
                Check(nav.IsKeyboardFocused && !Press(Key.F), "Plain F stays in navigation");
                Check(Press(Key.F, true) && search.IsKeyboardFocused && search.SelectedText == "Studio",
                    "Ctrl+F from project navigation focuses and selects search");
                Check(Press(Key.Escape) && search.Text == "", "Escape clears search");
                var projectsPage = (ProjectsViewModel)main.CurrentPage;
                for (int i = 0; i < 120 && projectsPage.Projects.Count == 0; ++i) await Task.Delay(30);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var gear = Children<Button>(window).First(b => b.Command == projectsPage.ProfileCommand);
                gear.Focus();
                var save = pass == 1;
                bool? result = null;
                _ = window.Dispatcher.InvokeAsync(async () =>
                {
                    var dialog = Application.Current.Windows.OfType<ProjectProfileWindow>().Single();
                    dialog.Closed += (_, _) => result = dialog.DialogResult;
                    dialog.Opacity = 0;
                    var button = (Button)dialog.FindName("SaveSettings");
                    for (int i = 0; i < 120 && !button.IsEnabled; ++i) await Task.Delay(30);
                    if (save && button.IsEnabled) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    else dialog.Close();
                    await Task.Delay(3000);
                    if (dialog.IsVisible) dialog.Close();
                }, DispatcherPriority.ApplicationIdle);
                var parameter = gear.CommandParameter;
                projectsPage.ProfileCommand.Execute(parameter);
                for (int i = 0; i < 120 && !projectsPage.ProfileCommand.CanExecute(parameter); ++i) await Task.Delay(30);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var closed = !Application.Current.Windows.OfType<ProjectProfileWindow>().Any();
                Check(closed && result == save, "Settings dialog completed as requested");
                // Saving can remove the focused gear when the list is rebuilt.
                var hasTarget = window.IsKeyboardFocusWithin;
                Console.WriteLine($"Dialog saved={save}, WPF focus={hasTarget}");
                Check(Press(Key.F, true, hasTarget ? null : window) && search.IsKeyboardFocused,
                    save ? "Ctrl+F after saving project settings" : "Ctrl+F after closing project settings");
                Keyboard.ClearFocus();
                Check(Press(Key.F, true, window) && search.IsKeyboardFocused, "Ctrl+F without a WPF focus target after dialog");
                main.NavigateTo("dashboard");
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                nav.Focus();
                Check(!Press(Key.F, true), "Other modules do not intercept Ctrl+F");
            }
            window.Close();
            var standard = new ProjectProfileWindow(services, "Shop", "www/Shop");
            standard.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            for (int i = 0; i < 80 && ((System.Windows.Controls.ComboBox)standard.FindName("Php")).SelectedIndex < 0; i++)
                await Task.Delay(30);
            Check(((System.Windows.Controls.ComboBox)standard.FindName("Php")).SelectedItem?.ToString() == "PHP 8.5.10 (Standard)", "Default PHP shown");
            var dialog = new ProjectProfileWindow(services, "Studio", "www/Studio", "studio_db");
            dialog.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            await Task.Delay(200);
            Check(((System.Windows.Controls.ComboBox)dialog.FindName("Php")).SelectedItem?.ToString() == "PHP 8.4.27"
                && ((System.Windows.Controls.ComboBox)dialog.FindName("Database")).SelectedItem?.ToString() == "studio_db", "Settings reload");
            Check(((System.Windows.Controls.TextBlock)dialog.FindName("Server")).Text == "Nginx 1.31.5", "Server without suffix");
            Render(dialog, paths.Resolve("profile.png"), 604, 630);
            Render(new PhpSettingsWindow { DataContext = php }, paths.Resolve("php.png"), 780, 670);
            await projects.SetDatabaseAsync("www/Studio", null);
            Check((await backups.GetDatabasesAsync()).Contains("studio_db"), "Unassign preserves database");
            await profiles.SaveAsync("www/Studio", null);
            Check(await profiles.GetAsync("www/Studio") is null && Directory.Exists(project), "Remove only profile");
        }
        finally { await runtime.StopAllAsync(); }
    }
}
