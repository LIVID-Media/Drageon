using System.Windows;
using Drageon.Infrastructure;

namespace Drageon.App.ViewModels;

public sealed partial class SettingsViewModel
{
    private readonly CancellationTokenSource _lifetime = new();
    private string _storage = "", _ports = "";
    public string LogSize { get; set; }
    public string LogCount { get; set; }
    public string MailDays { get; set; }
    public string Storage { get => _storage; private set => Set(ref _storage, value); }
    public string Ports { get => _ports; private set => Set(ref _ports, value); }
    public AsyncRelayCommand ScanCommand { get; }
    public AsyncRelayCommand CleanCommand { get; }
    public AsyncRelayCommand PortsCommand { get; }

    private static bool Confirm(string message) => MessageBox.Show(message, T("maintenance.title"),
        MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    private async Task ScanAsync()
    {
        var token = _lifetime.Token;
        Storage = "…";
        try
        {
            var usage = await Task.Run(() => new PortableMaintenance(_services.Paths, _services.Store).Measure(token), token);
            Storage = string.Join(Environment.NewLine, usage.Select(item =>
                $"{item.Folder}   ·   {item.Bytes / 1048576d:N2} MiB{(item.Skipped > 0 ? " *" : "")}"));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { Storage = ex.Message; }
    }

    private async Task CleanAsync()
    {
        if (!Confirm(T("maintenance.cleanConfirm"))) return;
        try
        {
            var result = await Task.Run(() => new PortableMaintenance(_services.Paths, _services.Store).CleanPackages());
            Status = TF("maintenance.result", result.Removed, result.Skipped);
            if (!_lifetime.IsCancellationRequested) await ScanAsync();
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    private async Task CheckPortsAsync()
    {
        var list = new List<(string Label, string Value, bool Local)>
        {
            ("HTTP", HttpPort, false), ("HTTPS", HttpsPort, false), ("SMTP", SmtpPort, true)
        };
        if (ShowFastCgiSettings) list.Add(("FastCGI", FastCgiPort, true));
        if (list.Any(p => !TryPort(p.Value, out _))) { Ports = T("settings.error.ports"); return; }
        try
        {
            var free = T("maintenance.free");
            var busy = T("maintenance.busy");
            var duplicate = T("maintenance.duplicate");
            var suggestion = T("maintenance.suggest");
            var reserved = list.Select(p => int.Parse(p.Value)).ToHashSet();
            Ports = await Task.Run(() => string.Join(Environment.NewLine, list.Select(item =>
            {
                var port = int.Parse(item.Value);
                var available = PortDiagnostics.Available(port, item.Local);
                var state = available ? free : busy + PortDiagnostics.Owner(port, item.Local);
                var repeated = list.Count(p => int.Parse(p.Value) == port) > 1;
                if (repeated) state += " · " + duplicate;
                if (!available || repeated)
                {
                    var alternative = PortDiagnostics.Suggest(item.Local, reserved);
                    if (alternative > 0) state += $" · {suggestion} {alternative}";
                }
                return $"{item.Label}   {port}   ·   {state}";
            })));
        }
        catch (Exception ex) { Ports = ex.Message; }
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
