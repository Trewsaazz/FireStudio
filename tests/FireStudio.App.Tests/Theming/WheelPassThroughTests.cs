using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FireStudio.App.Tests.Support;
using FireStudio.App.Theming;

namespace FireStudio.App.Tests.Theming;

// Known bug #11: a control with a ScrollViewer of its own can mark the mouse wheel as handled, so a page that
// scrolls around it stops scrolling while the pointer is over it (the theme tiles in Preferences did). The forms
// of the object editor are such pages, with multi-line text boxes (a description, a check expression) among their
// fields. The themed text box and list let the wheel through when they have nothing to scroll; this keeps it so.
public sealed class WheelPassThroughTests
{
    private static Window HostInPage(FrameworkElement control, out ScrollViewer page)
    {
        var stack = new StackPanel();
        stack.Children.Add(new Border { Height = 600 });
        stack.Children.Add(control);
        stack.Children.Add(new Border { Height = 600 });
        page = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack };

        var window = new Window { Width = 500, Height = 400, ShowActivated = false, Left = -10000, Top = -10000, Content = page };
        ControlGalleryTests.ApplyTheme(window.Resources, AppTheme.Merlot);
        window.Show();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
        window.UpdateLayout();
        return window;
    }

    private static void Wheel(FrameworkElement target, int delta) =>
        target.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent,
            Source = target,
        });

    public static TheoryData<string> Controls => new() { "single-line", "multi-line", "multi-line with a scrollbar", "list" };

    private static FrameworkElement Make(string kind) => kind switch
    {
        "single-line" => new TextBox { Text = "one line" },
        "multi-line" => new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60, Text = "a\nb" },
        "multi-line with a scrollbar" => new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 60, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Text = string.Join("\n", Enumerable.Range(0, 3)),
        },
        _ => new ListBox { Height = 80, ItemsSource = new[] { "a", "b", "c" } },
    };

    [Theory]
    [MemberData(nameof(Controls))]
    public void TheWheelOverAControlThatCannotScroll_ScrollsThePageAroundIt(string kind) => Sta.Run(() =>
    {
        var window = HostInPage(Make(kind), out var page);
        try
        {
            var control = (FrameworkElement)((StackPanel)page.Content).Children[1];
            Wheel(control, -120);
            window.UpdateLayout();

            Assert.True(page.VerticalOffset > 0, $"The wheel over a {kind} control did not scroll the page around it.");
        }
        finally
        {
            window.Close();
        }
    });
}
