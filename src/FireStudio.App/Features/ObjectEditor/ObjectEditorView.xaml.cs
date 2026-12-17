using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FireStudio.App.Commands;
using FireStudio.App.Shell;

namespace FireStudio.App.Features.ObjectEditor;

public partial class ObjectEditorView : UserControl
{
    public ObjectEditorView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => ApplyViewportMode();
        PreviewKeyDown += OnPreviewKeyDown;
    }

    // F5 and Shift+F5 are the SQL script commands in the whole window, so the editor of a routine takes them for the debug
    // run, but only while that can run. A KeyBinding cannot do this: WPF lets a binding that matches keep the key even
    // when its command cannot execute, and the window's F5 would never see it (DebuggerShortcutTests).
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Window.GetWindow(this)?.DataContext is ShellViewModel shell)
            e.Handled = TryDebugKey(e, shell.Commands);
    }

    internal static bool TryDebugKey(KeyEventArgs e, CommandRegistry commands)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        var startGesture = commands.TryGet("debug.start", out var startCmd) && startCmd.Gesture is { } sg
            ? sg
            : new KeyGesture(Key.F5, ModifierKeys.None);
        var stopGesture = commands.TryGet("debug.stop", out var stopCmd) && stopCmd.Gesture is { } tg
            ? tg
            : new KeyGesture(Key.F5, ModifierKeys.Shift);

        var id = (key == startGesture.Key && modifiers == startGesture.Modifiers) ? "debug.start"
            : (key == stopGesture.Key && modifiers == stopGesture.Modifiers) ? "debug.stop"
            : null;
        if (id is null || !commands.TryGet(id, out var command) || !command.CanExecute(null))
            return false;
        command.Execute(null);
        return true;
    }

    private void ApplyViewportMode()
    {
        var fill = DataContext is ObjectEditorViewModel { FillsViewport: true };
        FormScroller.VerticalScrollBarVisibility = fill ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        FormHost.MaxWidth = fill ? double.PositiveInfinity : 640;
        FormHost.HorizontalAlignment = fill ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
    }
}
