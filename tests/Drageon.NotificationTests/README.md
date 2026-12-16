# Notification regressions

Run on Windows in an interactive desktop session:

```powershell
dotnet run --project tests/Drageon.NotificationTests -c Release
```

The tests check mail selection during overlapping refreshes, deleted-mail fallback, and native tray click, dismissal, timeout, and disposal callbacks. They briefly create a tray icon and simulate Windows callback messages without displaying notification balloons. Actual Windows rendering, mouse input, and notification-center behavior require a manual smoke test.
