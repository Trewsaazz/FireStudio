using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FireStudio.App.Shell;
using FireStudio.App.Tests.Support;

namespace FireStudio.App.Tests.Shell;

// Shows the real choice dialog and answers it the way a click or Esc does.
public class ChoiceDialogTests
{
    private static int? Answer(DialogChoice[] choices, Action<ChoiceDialog> answer) => Sta.Run(() =>
    {
        var dialog = new ChoiceDialog("Open transaction", "Commit it?", choices) { ShowActivated = false, Left = -10000, Top = -10000 };
        dialog.Loaded += (_, _) => dialog.Dispatcher.BeginInvoke(() => answer(dialog), DispatcherPriority.Background);

        // Fail rather than hang if the dialog never closes.
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        timeout.Tick += (_, _) => { timeout.Stop(); dialog.Close(); };
        timeout.Start();
        dialog.ShowDialog();
        timeout.Stop();
        return dialog.Chosen;
    });

    private static Button ButtonFor(ChoiceDialog dialog, string label) =>
        dialog.Buttons.Children.OfType<Button>().Single(button => Equals(button.Content, label));

    [Fact]
    public void ClickingAChoice_ReturnsItsIndex()
    {
        DialogChoice[] choices = [new("Commit", DialogChoiceKind.Primary), new("Roll back", DialogChoiceKind.Danger)];

        var chosen = Answer(choices, dialog => ButtonFor(dialog, "Roll back").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));

        Assert.Equal(1, chosen);
    }

    [Fact]
    public void Cancel_ReturnsNull()
    {
        var chosen = Answer([new("Commit", DialogChoiceKind.Primary)], dialog => ButtonFor(dialog, dialog.CancelLabel).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));

        Assert.Null(chosen);
    }

    [Fact]
    public void ThePrimaryChoiceIsTheDefault_ADangerousOneNeverIs() => Sta.Run(() =>
    {
        var dialog = new ChoiceDialog("Production", "Commit?", [new("Commit", DialogChoiceKind.Danger), new("Keep", DialogChoiceKind.Primary)]);

        Assert.False(ButtonFor(dialog, "Commit").IsDefault);
        Assert.True(ButtonFor(dialog, "Keep").IsDefault);
        Assert.True(ButtonFor(dialog, dialog.CancelLabel).IsCancel);
        dialog.Close();
    });

    [Fact]
    public void CustomCancelLabel_ReplacesCancelButtonText_AndReturnsNullWhenClicked() => Sta.Run(() =>
    {
        var dialog = new ChoiceDialog("Delete?", "Really delete?",
            [new("Yes", DialogChoiceKind.Danger)], cancelLabel: "No")
        {
            ShowActivated = false,
            Left = -10000,
            Top = -10000,
        };
        dialog.Loaded += (_, _) => dialog.Dispatcher.BeginInvoke(
            () => ButtonFor(dialog, "No").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)),
            DispatcherPriority.Background);

        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        timeout.Tick += (_, _) => { timeout.Stop(); dialog.Close(); };
        timeout.Start();
        dialog.ShowDialog();
        timeout.Stop();

        Assert.Equal("No", dialog.CancelLabel);
        Assert.Null(dialog.Chosen);
    });

    [Fact]
    public void TypedConfirmation_ButtonIsDisabledUntilTextMatches_AndEnterDoesNothingWhileDisabled() => Sta.Run(() =>
    {
        var dialog = new ChoiceDialog(
            "Drop Database",
            "Type employee to confirm.",
            [new("Drop Database", DialogChoiceKind.Danger)],
            expectedToType: "employee")
        {
            ShowActivated = false,
            Left = -10000,
            Top = -10000,
        };

        var dropButton = ButtonFor(dialog, "Drop Database");
        Assert.Equal(Visibility.Visible, dialog.TypedInput.Visibility);
        Assert.False(dropButton.IsEnabled);
        Assert.False(dropButton.IsDefault);

        dialog.Loaded += (_, _) => dialog.Dispatcher.BeginInvoke(() =>
        {
            dialog.TypedInput.Text = "empl";
            Assert.False(dropButton.IsEnabled);

            dialog.TypedInput.RaiseEvent(new KeyEventArgs(
                Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(dialog.TypedInput)!,
                0,
                Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
            Assert.True(dialog.IsLoaded);
            Assert.Null(dialog.Chosen);

            dialog.TypedInput.Text = "employee";
            Assert.True(dropButton.IsEnabled);
            dropButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }, DispatcherPriority.Background);

        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        timeout.Tick += (_, _) => { timeout.Stop(); dialog.Close(); };
        timeout.Start();
        dialog.ShowDialog();
        timeout.Stop();

        Assert.Equal(0, dialog.Chosen);
    });
}
