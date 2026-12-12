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
        var id = (e.Key, Keyboard.Modifiers) switch
        {
            (Key.F5, ModifierKeys.None) => "debug.start",
            (Key.F5, ModifierKeys.Shift) => "debug.stop",
            _ => null,
        };
        if (id is null || commands.All.FirstOrDefault(c => c.Id == id) is not { } command || !command.CanExecute(null))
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
