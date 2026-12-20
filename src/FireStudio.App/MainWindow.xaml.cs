using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using FireStudio.App.Commands;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.App.Theming;

namespace FireStudio.App;

public partial class MainWindow : Window
{
    private const int WM_NCHITTEST = 0x0084;
    private const int WM_NCMOUSEMOVE = 0x00A0;
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int WM_NCLBUTTONUP = 0x00A2;
    private const int WM_NCMOUSELEAVE = 0x02A2;
    private const int HTMAXBUTTON = 9;

    private readonly CommandRegistry _commands;
    private readonly System.Windows.Controls.MenuItem[] _topLevelMenus;
    private bool _exitConfirmed;
    private readonly DispatcherTimer _sessionSave;

    public MainWindow(ShellViewModel shell, CommandRegistry commands, IThemeService themes)
    {
        InitializeComponent();
        DataContext = shell;
        _topLevelMenus = [FileMenuItem, QueryMenuItem, ToolsMenuItem, ViewMenuItem];
        SyncFoldedMenu(shell.FoldMenu);
        TogglePinDocumentMenuItem.Command = shell.TogglePinDocumentCommand;
        shell.DocumentPinChanged += (_, _) => ToolLayoutStrategy.OrderPinnedDocuments(Dock.Layout);
        CloseOtherDocumentsMenuItem.Command = shell.CloseOtherDocumentsCommand;
        CloseDocumentsToRightMenuItem.Command = shell.CloseDocumentsToRightCommand;

        // Start no larger than the screen's work area: centred, a taller window would put the title
        // bar, the only place to drag it from, above the top of the screen.
        var workArea = SystemParameters.WorkArea;
        Width = Math.Min(Width, workArea.Width - 32);
        Height = Math.Min(Height, workArea.Height - 32);

        // AvalonDock takes its colours from a theme object, not from DynamicResource, so it is
        // replaced whenever the palette changes.
        Dock.Theme = themes.DockTheme;
        themes.Changed += (_, _) => Dock.Theme = themes.DockTheme;

        _commands = commands;
        _commands.GesturesChanged += (_, _) => ApplyKeyBindings();
        ApplyKeyBindings();

        // The SQL tabs are saved 2 s after they last changed (and on quit), so a crash loses little.
        _sessionSave = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _sessionSave.Tick += (_, _) =>
        {
            _sessionSave.Stop();
            shell.SaveSession();
        };
        shell.SessionChanged += (_, _) =>
        {
            _sessionSave.Stop();
            _sessionSave.Start();
        };
        shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ShellViewModel.WindowProgressState) or nameof(ShellViewModel.WindowProgressValue))
                SyncTaskbarProgress(shell);
            else if (e.PropertyName == nameof(ShellViewModel.FoldMenu))
                SyncFoldedMenu(shell.FoldMenu);
        };
        shell.AttentionRequested += (_, _) => FlashIfInactive();
        Activated += (_, _) => shell.IsWindowActive = true;
        Deactivated += (_, _) => shell.IsWindowActive = false;
        SyncTaskbarProgress(shell);

        // Open transactions, uncommitted rows and unapplied object changes are not lost without
        // asking (SQL text is kept in the session). Asking may commit (asynchronously), so the first close is cancelled and the
        // window closes again once the answers are in.
        Closing += async (_, e) =>
        {
            if (_exitConfirmed)
                return;
            e.Cancel = true;
            if (await shell.ConfirmExitAsync())
            {
                _exitConfirmed = true;
                _sessionSave.Stop();
                shell.SaveSession();
                _ = Dispatcher.BeginInvoke(Close);
            }
        };

        // The title bar's window buttons.
        CommandBindings.Add(new CommandBinding(SystemCommands.MinimizeWindowCommand, (_, _) => SystemCommands.MinimizeWindow(this)));
        CommandBindings.Add(new CommandBinding(SystemCommands.MaximizeWindowCommand, (_, _) => ToggleMaximized()));
        CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand, (_, _) => SystemCommands.CloseWindow(this)));
        StateChanged += (_, _) => UpdateFrame();
        DpiChanged += (_, _) => UpdateFrame();
        SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(WndProc);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None && shell.CommandPalette.IsOpen)
            {
                shell.CommandPalette.CloseCommand.Execute(null);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.P && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
            {
                shell.Commands["shell.commandPalette"].Execute(null);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.F11 && Keyboard.Modifiers == ModifierKeys.None && !shell.Debugger.StepIntoCommand.CanExecute(null))
            {
                shell.ToggleFocusModeCommand.Execute(null);
                e.Handled = true;
            }
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None && shell.IsFocusMode)
            {
                shell.ExitFocusModeCommand.Execute(null);
                e.Handled = true;
            }
        };
        UpdateFrame();

        PreviewDragOver += (_, e) =>
        {
            if (DroppedFiles(e.Data).Any())
            {
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            }
        };
        Drop += (_, e) =>
        {
            var files = DroppedFiles(e.Data).ToList();
            if (files.Count > 0)
            {
                shell.OpenDroppedFiles(files);
                e.Handled = true;
            }
        };
    }

    private static IEnumerable<string> DroppedFiles(IDataObject data)
    {
        if (!data.GetDataPresent(DataFormats.FileDrop) || data.GetData(DataFormats.FileDrop) is not string[] paths)
            return [];

        return paths.Where(path =>
            System.IO.Path.GetExtension(path).Equals(".fdb", StringComparison.OrdinalIgnoreCase)
            || System.IO.Path.GetExtension(path).Equals(".sql", StringComparison.OrdinalIgnoreCase));
    }

    // Rebuilds the window's shortcuts from the command registry.
    private void ApplyKeyBindings()
    {
        InputBindings.Clear();

        foreach (var command in _commands.All)
        {
            if (command.Gesture is { } gesture)
                InputBindings.Add(new KeyBinding(command, gesture));
        }
    }

    private void SyncFoldedMenu(bool folded)
    {
        if (folded)
        {
            foreach (var item in _topLevelMenus)
            {
                if (MainMenu.Items.Contains(item))
                    MainMenu.Items.Remove(item);
                if (!FoldedMenuRoot.Items.Contains(item))
                    FoldedMenuRoot.Items.Add(item);
            }
            FoldedMenuRoot.Visibility = Visibility.Visible;
        }
        else
        {
            FoldedMenuRoot.Visibility = Visibility.Collapsed;
            foreach (var item in _topLevelMenus)
            {
                if (FoldedMenuRoot.Items.Contains(item))
                    FoldedMenuRoot.Items.Remove(item);
                if (!MainMenu.Items.Contains(item))
                    MainMenu.Items.Add(item);
            }
        }
    }

    private void ToggleMaximized()
    {
        if (WindowState == WindowState.Maximized)
            SystemCommands.RestoreWindow(this);
        else
            SystemCommands.MaximizeWindow(this);
    }

    // What changes between maximised and normal: the maximise button's glyph and name, and the
    // padding that keeps the content on screen (a maximised window's frame lies off screen).
    private void UpdateFrame()
    {
        var maximized = WindowState == WindowState.Maximized;
        var name = maximized ? Strings.Window_Restore : Strings.Window_Maximize;
        MaximizeButton.Content = maximized ? "" : "";
        MaximizeButton.ToolTip = name;
        AutomationProperties.SetName(MaximizeButton, name);
        Root.Margin = maximized ? OffScreenFrame() : new Thickness(0);
    }

    // The width of the resize frame Windows puts off screen around a maximised window, in DIPs.
    private Thickness OffScreenFrame()
    {
        const int SM_CXFRAME = 32, SM_CYFRAME = 33, SM_CXPADDEDBORDER = 92;
        var dpi = VisualTreeHelper.GetDpi(this);
        var dpiValue = (uint)Math.Round(dpi.PixelsPerInchX);
        var padded = GetSystemMetricsForDpi(SM_CXPADDEDBORDER, dpiValue);
        var x = (GetSystemMetricsForDpi(SM_CXFRAME, dpiValue) + padded) / dpi.DpiScaleX;
        var y = (GetSystemMetricsForDpi(SM_CYFRAME, dpiValue) + padded) / dpi.DpiScaleY;
        return new Thickness(x, y, x, y);
    }

    // Windows 11 opens Snap Layouts when the pointer rests on the maximise button, but only if the
    // window reports that spot as HTMAXBUTTON. Then the button is non-client area for Windows, so
    // its hover state and click are handled here instead of by WPF.
    private IntPtr WndProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (message)
        {
            case WM_NCHITTEST:
                var over = IsOverMaximizeButton(lParam);
                Chrome.SetIsHot(MaximizeButton, over);
                if (over)
                {
                    handled = true;
                    return HTMAXBUTTON;
                }
                break;

            case WM_NCMOUSEMOVE when wParam == HTMAXBUTTON:
                // Ask for WM_NCMOUSELEAVE, so the hover clears when the pointer leaves the window.
                var track = new TRACKMOUSEEVENT { cbSize = (uint)Marshal.SizeOf<TRACKMOUSEEVENT>(), dwFlags = TME_LEAVE | TME_NONCLIENT, hwndTrack = hwnd };
                TrackMouseEvent(ref track);
                break;

            case WM_NCMOUSELEAVE:
                Chrome.SetIsHot(MaximizeButton, false);
                break;

            case WM_NCLBUTTONDOWN when wParam == HTMAXBUTTON:
                handled = true;
                break;

            case WM_NCLBUTTONUP when wParam == HTMAXBUTTON:
                handled = true;
                ToggleMaximized();
                break;
        }

        return IntPtr.Zero;
    }

    private bool IsOverMaximizeButton(IntPtr lParam)
    {
        if (!MaximizeButton.IsVisible)
            return false;

        var x = (short)(lParam.ToInt64() & 0xFFFF);
        var y = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
        var point = MaximizeButton.PointFromScreen(new Point(x, y));
        return point.X >= 0 && point.Y >= 0 && point.X < MaximizeButton.ActualWidth && point.Y < MaximizeButton.ActualHeight;
    }

    private void SyncTaskbarProgress(ShellViewModel shell)
    {
        TaskbarProgress.ProgressState = shell.WindowProgressState switch
        {
            WindowProgressState.Indeterminate => TaskbarItemProgressState.Indeterminate,
            WindowProgressState.Normal => TaskbarItemProgressState.Normal,
            WindowProgressState.Paused => TaskbarItemProgressState.Paused,
            WindowProgressState.Error => TaskbarItemProgressState.Error,
            _ => TaskbarItemProgressState.None,
        };
        TaskbarProgress.ProgressValue = shell.WindowProgressValue;
    }

    private void FlashIfInactive()
    {
        if (IsActive)
            return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
            return;
        var info = new FLASHWINFO
        {
            cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(),
            hwnd = hwnd,
            dwFlags = FLASHW_ALL | FLASHW_TIMERNOFG,
            uCount = 3,
        };
        FlashWindowEx(ref info);
    }

    private const uint TME_LEAVE = 0x2;
    private const uint TME_NONCLIENT = 0x10;
    private const uint FLASHW_ALL = 0x00000003;
    private const uint FLASHW_TIMERNOFG = 0x0000000C;

    [StructLayout(LayoutKind.Sequential)]
    private struct FLASHWINFO
    {
        public uint cbSize;
        public IntPtr hwnd;
        public uint dwFlags;
        public uint uCount;
        public uint dwTimeout;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TRACKMOUSEEVENT
    {
        public uint cbSize;
        public uint dwFlags;
        public IntPtr hwndTrack;
        public uint dwHoverTime;
    }

    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FLASHWINFO pwfi);

    [DllImport("user32.dll")]
    private static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT eventTrack);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);
}
