using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace Drageon.App.Views;

public partial class ProjectsView : UserControl
{
    private Window? _window;
    private HwndSource? _source;

    public ProjectsView()
    {
        InitializeComponent();
        // After navigation the keyboard focus can still be on the sidebar.
        Loaded += (_, _) =>
        {
            _source = PresentationSource.FromVisual(this) as HwndSource;
            _source?.AddHook(OnWindowMessage);
            _window = Window.GetWindow(this);
            if (_window is not null) _window.PreviewKeyDown += OnWindowKeyDown;
        };
        Unloaded += (_, _) =>
        {
            if (_window is not null) _window.PreviewKeyDown -= OnWindowKeyDown;
            _window = null;
            _source?.RemoveHook(OnWindowMessage);
            _source = null;
        };
    }

    // Closing a modal dialog can leave the window without a WPF keyboard target.
    // In that case there is no routed PreviewKeyDown event.
    private IntPtr OnWindowMessage(IntPtr hwnd, int message, IntPtr key, IntPtr flags, ref bool handled)
    {
        const int WmKeyDown = 0x0100;
        if (message == WmKeyDown && key == KeyInterop.VirtualKeyFromKey(Key.F)
            && _window is { IsActive: true, IsKeyboardFocusWithin: false } && IsVisible
            && Keyboard.Modifiers == ModifierKeys.Control)
            handled = FocusSearch();
        return IntPtr.Zero;
    }

    private bool FocusSearch()
    {
        if (!SearchBox.Focus()) return false;
        SearchBox.SelectAll();
        return true;
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (!IsVisible) return;
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = FocusSearch();
        }
        else if (e.Key == Key.Escape && SearchBox.IsKeyboardFocused)
        {
            SearchBox.Clear();
            e.Handled = true;
        }
    }
}
