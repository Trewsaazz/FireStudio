using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Commands;
using FireStudio.App.Features.ObjectEditor;
using FireStudio.App.Tests.Support;

namespace FireStudio.App.Tests.Features.Debugger;

// Two things the shortcut plan (docs/plans/procedure-trigger-debugger.md, D5) depends on and WPF does not make obvious.
public class DebuggerShortcutTests
{
    // Windows delivers F10 as a system key: Key is Key.System and the real key is kept apart.
    [Fact]
    public void F10_ArrivesAsKeySystem_AndStillMatchesTheStepOverGesture() => Sta.Run(() =>
    {
        using var source = new HwndSource(new HwndSourceParameters("test"));
        var press = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.F10) { RoutedEvent = Keyboard.KeyDownEvent };
        typeof(KeyEventArgs).GetMethod("MarkSystem", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(press, null);
        Assert.Equal(Key.System, press.Key);

        Assert.True(new KeyGesture(Key.F10).Matches(new Border(), press));
        Assert.False(new KeyGesture(Key.F11).Matches(new Border(), press));
    });

    // A KeyBinding that matches keeps the key even when its command cannot run, so the editor of a routine takes F5 and
    // Shift+F5 with a handler (ObjectEditorView.TryDebugKey) and leaves them to the window's run-script binding otherwise.
    [Fact]
    public void AKeyBindingThatCannotRun_StillKeepsTheKey_ButTheEditorHandlerDoesNot() => Sta.Run(() =>
    {
        var windowRuns = 0;
        var window = new Window { ShowActivated = false, Left = -10000, Top = -10000 };
        window.InputBindings.Add(new KeyBinding(new RelayCommand(() => windowRuns++), Key.F5, ModifierKeys.None));
        var bound = new Border();
        bound.InputBindings.Add(new KeyBinding(new RelayCommand(() => { }, () => false), Key.F5, ModifierKeys.None));
        window.Content = bound;
        window.Show();

        Press(window, bound, Key.F5);
        Assert.Equal(0, windowRuns); // why a KeyBinding is not used

        var starts = 0;
        var canStart = false;
        var commands = new CommandRegistry();
        commands.Register("debug.start", "Start", new RelayCommand(() => starts++, () => canStart));
        var editor = new Border();
        editor.PreviewKeyDown += (_, e) => e.Handled = ObjectEditorView.TryDebugKey(e, commands);
        window.Content = editor;

        Press(window, editor, Key.F5);
        Assert.Equal((0, 1), (starts, windowRuns)); // cannot start: the window gets F5

        canStart = true;
        Press(window, editor, Key.F5);
        Assert.Equal((1, 1), (starts, windowRuns)); // can start: the editor keeps it
        window.Close();
    });

    // As the input manager does: the preview event first, then the bubbling one unless the preview was handled.
    private static void Press(Window window, UIElement target, Key key)
    {
        KeyEventArgs Args(RoutedEvent routedEvent) =>
            new(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, key) { RoutedEvent = routedEvent };

        var preview = Args(Keyboard.PreviewKeyDownEvent);
        target.RaiseEvent(preview);
        if (!preview.Handled)
            target.RaiseEvent(Args(Keyboard.KeyDownEvent));
    }
}
