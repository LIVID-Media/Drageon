using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Drageon.App;

internal static class PortableRuntime
{
    // WPF resolves native imports before App.OnStartup. Load dependencies by absolute
    // path first so the working directory and the process DLL search path stay untouched.
    [ModuleInitializer]
    internal static void Initialize()
    {
        var runtime = Path.Combine(AppContext.BaseDirectory, "app", "runtime");
        if (!Directory.Exists(runtime)) return; // Normal SDK builds keep DLLs beside the app.
        foreach (var name in new[] { "vcruntime140", "D3DCompiler_47", "wpfgfx", "PresentationNative", "PenImc" })
            NativeLibrary.Load(Path.Combine(runtime, name + "_cor3.dll"));
    }
}
