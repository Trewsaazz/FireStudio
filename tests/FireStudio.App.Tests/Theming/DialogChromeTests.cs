using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using FireStudio.App.Features.BlobEditor;
using FireStudio.App.Features.Connect;
using FireStudio.App.Features.Debugger;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Shell;
using FireStudio.App.Tests.Support;
using FireStudio.App.Theming;
using FireStudio.Bridge;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Theming;

// Known-bugs #9: Windows' standard title bar stays light in a dark theme, so every dialog draws its
// own (Window.Dialog) from the palette. These show each real dialog off screen, in both themes.
[Collection(nameof(MotionSettings))]
public sealed class DialogChromeTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"firestudio-tests-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    public static TheoryData<string, AppTheme> Dialogs
    {
        get
        {
            var data = new TheoryData<string, AppTheme>();
            foreach (var name in new[] { "Choice", "ChoiceTyped", "Preferences", "Connect", "BlobEditor", "Breakpoint", "SetValue", "GeneratedSql" })
                foreach (var theme in ControlGalleryTests.SelectedThemes)
                    data.Add(name, theme);
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Dialogs))]
    public void TitleBar_IsDrawnInThePalette_WithTheDialogsTitleAndAClose(string name, AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        Show(name, theme, dialog =>
        {
            var window = Part<Border>(dialog, "Frame");
            var color = Assert.IsType<SolidColorBrush>(window.Background).Color;
            Assert.Equal(((SolidColorBrush)dialog.FindResource("Brush.Surface.Window")).Color, color);
            var brightness = (color.R + color.G + color.B) / 765.0;
            Assert.True(AppThemes.IsDark(theme) ? brightness < 0.2 : brightness > 0.8, $"{theme} title bar colour {color} is the wrong brightness.");

            var title = Part<TextBlock>(dialog, "TitleText");
            Assert.False(string.IsNullOrWhiteSpace(dialog.Title));
            Assert.Equal(dialog.Title, title.Text);
            // Like Windows' own, the title dims while the dialog is not the active window (these are shown unactivated).
            var expected = dialog.IsActive ? "Brush.Text.Primary" : "Brush.Text.Muted";
            Assert.Equal(((SolidColorBrush)dialog.FindResource(expected)).Color, ((SolidColorBrush)title.Foreground).Color);

            var close = Part<Button>(dialog, "CloseButton");
            Assert.Equal(36, Part<FrameworkElement>(dialog, "TitleBar").ActualHeight);
            Assert.Equal(36, close.ActualHeight);
            Assert.False(string.IsNullOrWhiteSpace((string?)close.ToolTip));
            Assert.Equal((string?)close.ToolTip, System.Windows.Automation.AutomationProperties.GetName(close));
            Assert.Same(SystemCommands.CloseWindowCommand, close.Command);
        });
        Assert.Empty(errors.Messages);
    });

    [Theory]
    [MemberData(nameof(Dialogs))]
    public void Chrome_HasResizeBordersOnlyWhenTheDialogResizes(string name, AppTheme theme) => Sta.Run(() => Show(name, theme, dialog =>
    {
        var chrome = WindowChrome.GetWindowChrome(dialog);
        Assert.NotNull(chrome);
        Assert.Equal(36, chrome.CaptionHeight);

        var resizable = dialog.ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip;
        Assert.Equal(name is "Preferences" or "BlobEditor" or "GeneratedSql", resizable);
        Assert.Equal(resizable, chrome.ResizeBorderThickness.Left > 0);
    }));

    [Theory]
    [MemberData(nameof(Dialogs))]
    public void SizedDialogs_ShowAllTheirContent(string name, AppTheme theme) => Sta.Run(() => Show(name, theme, dialog =>
    {
        var content = (FrameworkElement)dialog.Content;
        var bounds = content.TransformToAncestor(dialog).TransformBounds(new Rect(content.RenderSize));
        var wanted = content.DesiredSize.Height - content.Margin.Top - content.Margin.Bottom;

        Assert.True(content.ActualHeight >= wanted - 0.5, $"{name}: the content is squeezed to {content.ActualHeight} of {wanted} px.");
        Assert.True(bounds.Top >= 36 - 0.5, $"{name}: the content starts inside the title bar at {bounds.Top}.");
        Assert.True(bounds.Bottom <= dialog.ActualHeight + 0.5, $"{name}: the content runs past the window ({bounds.Bottom} of {dialog.ActualHeight}).");

        // No empty strip below the dialog: the window is as tall as what the template draws, which
        // is what WPF got wrong for windows that size themselves to their content.
        var root = (FrameworkElement)VisualTreeHelper.GetChild(dialog, 0);
        Assert.True(Math.Abs(dialog.ActualHeight - root.ActualHeight) < 0.5, $"{name}: the window is {dialog.ActualHeight} px tall but the dialog draws {root.ActualHeight} px.");
        Assert.True(Math.Abs(dialog.ActualWidth - root.ActualWidth) < 0.5, $"{name}: the window is {dialog.ActualWidth} px wide but the dialog draws {root.ActualWidth} px.");
    }));

    [Theory]
    [InlineData("Choice")]
    [InlineData("Preferences")]
    public void TitleBar_FollowsALivePaletteSwap(string name) => Sta.Run(() => Show(name, AppTheme.Merlot, dialog =>
    {
        var window = Part<Border>(dialog, "Frame");
        var dark = ((SolidColorBrush)window.Background).Color;

        new ThemeService(dialog.Resources).Apply(AppTheme.Linen);
        dialog.UpdateLayout();

        var light = ((SolidColorBrush)window.Background).Color;
        Assert.NotEqual(dark, light);
        Assert.Equal(((SolidColorBrush)dialog.FindResource("Brush.Surface.Window")).Color, light);
    }));

    [Theory]
    [InlineData("Choice")]
    [InlineData("Preferences")]
    [InlineData("Connect")]
    [InlineData("BlobEditor")]
    public void CloseButton_ClosesTheDialog(string name) => Sta.Run(() => Show(name, AppTheme.Merlot, dialog =>
    {
        var closed = false;
        dialog.Closed += (_, _) => closed = true;

        SystemCommands.CloseWindowCommand.Execute(null, Part<Button>(dialog, "CloseButton"));
        PumpUntil(() => closed);

        Assert.True(closed, "The close button did not close the dialog.");
    }));

    [Fact]
    public void DialogChrome_CanBeSwitchedOff()
    {
        Sta.Run(() =>
        {
            var window = new Window();
            DialogChrome.SetIsEnabled(window, true);
            Assert.Single(window.CommandBindings.Cast<CommandBinding>(), binding => binding.Command == SystemCommands.CloseWindowCommand);

            DialogChrome.SetIsEnabled(window, true);
            Assert.Single(window.CommandBindings.Cast<CommandBinding>(), binding => binding.Command == SystemCommands.CloseWindowCommand);

            DialogChrome.SetIsEnabled(window, false);
            Assert.DoesNotContain(window.CommandBindings.Cast<CommandBinding>(), binding => binding.Command == SystemCommands.CloseWindowCommand);
        });
    }

    private Window Create(string name) => name switch
    {
        "Choice" => new ChoiceDialog("Open transaction", "Commit it, or roll it back?", [new("Commit", DialogChoiceKind.Primary), new("Roll back", DialogChoiceKind.Danger)]),
        "ChoiceTyped" => new ChoiceDialog("Drop database", "Type employee to confirm.", [new("Drop Database", DialogChoiceKind.Danger)], expectedToType: "employee"),
        "Preferences" => new PreferencesDialog(new PreferencesViewModel(
            new SettingsStore(Path.Combine(_directory, "settings.json"), NullLogger<SettingsStore>.Instance),
            new FireStudio.App.Features.Preferences.LicensePageViewModel(
                new FireStudio.App.Tests.Licensing.FakeLicense(new FireStudio.App.Licensing.LicenseStatus(FireStudio.App.Licensing.LicenseState.Trial)), TimeProvider.System))),
        "Connect" => new ConnectDialog(new ConnectDialogViewModel(new FakeConnector(), new FakeProtector())),
        "BlobEditor" => new BlobEditorDialog(new BlobEditorViewModel(new FakeDialogService(),
            new ResultColumn { Name = "PHOTO", TypeName = "BLOB SUB_TYPE BINARY", Kind = ResultColumnKind.Binary, IsNullable = true },
            new byte[] { 1, 2, 3 }, canEdit: false)),
        "Breakpoint" => new BreakpointDialog(new Breakpoint(12, Enabled: true, Condition: "x > 5"), 12),
        "SetValue" => new SetValueDialog("X", "INTEGER", "42", 2, 10),
        "GeneratedSql" => new GeneratedSqlDialog("Generated SQL", "execute block as begin end"),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    // Shows the real dialog off screen in the theme, with motion off so nothing is mid-animation.
    private void Show(string name, AppTheme theme, Action<Window> check)
    {
        using var motion = MotionSettings.Current.OverrideForTest(false);
        var dialog = Create(name);
        dialog.ShowActivated = false;
        dialog.Left = -10000;
        dialog.Top = -10000;
        ControlGalleryTests.ApplyTheme(dialog.Resources, theme);
        try
        {
            dialog.Show();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            dialog.UpdateLayout();
            check(dialog);
        }
        finally
        {
            dialog.Close();
        }
    }

    private static T Part<T>(Window dialog, string name) where T : class =>
        Assert.IsAssignableFrom<T>(dialog.Template.FindName(name, dialog));

    // Runs the dispatcher (and so the window messages posted to it) until the condition holds.
    private static void PumpUntil(Func<bool> condition)
    {
        var frame = new DispatcherFrame();
        var poll = new DispatcherTimer(TimeSpan.FromMilliseconds(20), DispatcherPriority.Normal,
            (_, _) => frame.Continue = !condition(), Dispatcher.CurrentDispatcher);
        var timeout = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Normal,
            (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        try
        {
            Dispatcher.PushFrame(frame);
        }
        finally
        {
            poll.Stop();
            timeout.Stop();
        }
    }
}
