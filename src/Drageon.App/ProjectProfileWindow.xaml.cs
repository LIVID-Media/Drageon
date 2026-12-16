using System.Windows;
using System.Windows.Controls;
using Drageon.Infrastructure;

namespace Drageon.App;

public partial class ProjectProfileWindow : Window
{
    private readonly AppServices _services;
    private readonly string _path;
    private bool _busy;
    private readonly string? _database;
    private readonly string _name;
    private sealed record Choice(string? Value, string Label)
    {
        public override string ToString() => Label;
    }
    private static string T(string key) => Localization.Get(key);

    public ProjectProfileWindow(AppServices services, string name, string path, string? database = null)
    {
        InitializeComponent();
        _services = services;
        _path = path;
        _database = database;
        ProjectPath.Text = path;
        ProjectName.Text = _name = name;
        Closing += (_, args) => args.Cancel = _busy;
        Loaded += async (_, _) => await RunAsync(async () =>
        {
            var profile = await services.Profiles.GetAsync(path);
            var installed = await services.Packages.GetInstalledAsync();
            var active = await services.Store.ReadAsync<Dictionary<string, string>>(
                services.Paths.Resolve("app", "config", "packages.active.json")) ?? [];
            var server = services.Settings.Current.WebServer;
            var suffix = $" ({T("packages.phpDefault")})";
            Server.Text = $"{(server == "apache" ? "Apache" : "Nginx")} {active.GetValueOrDefault(server) ?? T("profile.none")}";
            var current = active.GetValueOrDefault("php");
            var versions = installed.Where(p => p.Id == "php").Select(p => p.Version).Distinct().OrderDescending();
            var choices = new List<Choice> { new(null, (current is null ? T("profile.none") : $"PHP {current}") + suffix) };
            choices.AddRange(versions.Where(v => v != current || v == profile?.PhpVersion).Select(v => new Choice(v, $"PHP {v}")));
            if (profile?.PhpVersion is { } saved && !choices.Any(c => c.Value == saved))
                choices.Add(new(saved, string.Format(T("profile.missing"), $"PHP {saved}")));
            Php.ItemsSource = choices;
            Php.SelectedItem = choices.First(c => c.Value == profile?.PhpVersion);
            var databases = new List<Choice> { new(null, T("projects.database.none")) };
            try
            {
                databases.AddRange((await services.DatabaseBackups.GetDatabasesAsync()).Select(db => new Choice(db, db)));
            }
            catch (Exception ex)
            {
                services.Logs.Write("Database", ex.Message, Drageon.Core.LogSeverity.Warning);
                Status.Text = T("profile.offline");
            }
            if (database is not null && !databases.Any(c => c.Value == database)) databases.Add(new(database, database));
            Database.ItemsSource = databases;
            Database.SelectedItem = databases.First(c => c.Value == database);
            Variables.Text = profile is null ? "" : string.Join(Environment.NewLine, profile.Variables.Select(p => $"{p.Key}={p.Value}"));
            return false;
        }, true);
    }

    private async void SaveProfile(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        var name = ProjectName.Text.Trim();
        var folder = System.IO.Path.GetFileName(_path);
        if (name.Length == 0) name = folder;
        var version = ((Choice)Php.SelectedItem).Value;
        var database = ((Choice)Database.SelectedItem).Value;
        var variables = ProjectProfiles.Parse(Variables.Text);
        var previous = await _services.Profiles.GetAsync(_path);
        ProjectProfile? next = version is null && variables.Count == 0 ? null : new(version, variables);
        if (previous is not null || next is not null) await _services.Profiles.SaveAsync(_path, next);
        try
        {
            if (name != _name || database != _database)
                await _services.Projects.SetDetailsAsync(_path, name == folder ? null : name, database);
        }
        catch
        {
            await _services.Profiles.SaveAsync(_path, previous);
            throw;
        }
        return true;
    });

    private async Task RunAsync(Func<Task<bool>> action, bool loading = false)
    {
        if (_busy) return;
        _busy = true;
        Editor.IsEnabled = Actions.IsEnabled = false;
        Status.Text = "";
        bool close = false;
        try { close = await action(); }
        catch (Exception ex)
        {
            Status.Text = ex.Message;
            Status.ToolTip = ex.Message;
            if (loading) { _busy = false; return; }
        }
        _busy = false;
        Editor.IsEnabled = Actions.IsEnabled = true;
        if (close) DialogResult = true;
    }
}
