using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FireStudio.App.Features.SqlEditor;
using FireStudio.App.Tests.Support;
using FireStudio.App.Theming;
using ICSharpCode.AvalonEdit.CodeCompletion;

namespace FireStudio.App.Tests.Theming;

// Renders the control gallery, an open context menu and a tooltip in every theme. The images go
// to gallery/ next to the test binaries for review; a template that throws or has a broken
// binding fails here.
public class ControlGalleryTests
{
    private const double Scale = 1.5;

    // Default: 1 flagship dark + 1 flagship light theme for fast, thorough UI checks.
    // Set FIRESTUDIO_ALL_THEMES=1 to run view render tests against all 29 themes.
    internal static IReadOnlyList<AppTheme> SelectedThemes { get; } =
        Environment.GetEnvironmentVariable("FIRESTUDIO_ALL_THEMES") == "1"
            ? Enum.GetValues<AppTheme>()
            : [AppTheme.Forge, AppTheme.Ignition];

    public static readonly TheoryData<AppTheme> Themes = [.. SelectedThemes];

    private static readonly bool SaveGalleryImages =
        Environment.GetEnvironmentVariable("FIRESTUDIO_SAVE_GALLERY") == "1";

    public static string OutputDirectory { get; } = Path.Combine(AppContext.BaseDirectory, "gallery");

    [Theory]
    [MemberData(nameof(Themes))]
    public void Gallery_RendersWithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var gallery = new ControlGallery();
        ApplyTheme(gallery.Resources, theme);

        // Let the chevron's initial visual-state clock apply before capturing the detached gallery.
        Layout(gallery);
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
        Save(gallery, $"{theme}.png");

        var disclosure = gallery.OpenDisclosure;
        var header = Assert.IsType<ToggleButton>(disclosure.Template.FindName("HeaderSite", disclosure));
        Assert.Equal(90, Assert.IsType<RotateTransform>(header.Template.FindName("ChevronAngle", header)).Angle);
        Assert.Empty(errors.Messages);
    });

    [Theory]
    [MemberData(nameof(Themes))]
    public void Popups_RenderWithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = "Open data", InputGestureText = "Enter" });
        menu.Items.Add(new MenuItem { Header = "Refresh", InputGestureText = "F5" });
        menu.Items.Add(new MenuItem { Header = "Show system objects", IsCheckable = true, IsChecked = true });
        menu.Items.Add(new Separator());
        var export = new MenuItem { Header = "Export" };
        export.Items.Add(new MenuItem { Header = "CSV" });
        menu.Items.Add(export);
        menu.Items.Add(new MenuItem { Header = "Drop table", IsEnabled = false });

        var tip = new ToolTip { Content = "BLOB SUB_TYPE TEXT, nullable" };

        // Popups cannot have a parent, so each is laid out on its own and drawn onto a panel.
        Save($"{theme}-popups.png", theme, menu, tip);

        Assert.Empty(errors.Messages);
    });

    // The SQL editor's completion list, as its window shows it, with one row selected.
    [Theory]
    [MemberData(nameof(Themes))]
    public void CompletionList_RendersWithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var completion = new CompletionList { Width = 420 };
        SqlCompletionItem[] items =
        [
            new("EMP_NO", "EMP_NO", SqlCompletionKind.Column, "SMALLINT · E"),
            new("EMPLOYEE", "EMPLOYEE", SqlCompletionKind.Table),
            new("PHONE_LIST", "PHONE_LIST", SqlCompletionKind.View),
            new("GET_EMP_PROJ", "GET_EMP_PROJ", SqlCompletionKind.Procedure, "(EMP_NO SMALLINT) → (PROJ_ID CHAR(5))"),
            new("TWICE", "TWICE", SqlCompletionKind.Function, "(X INTEGER) → BIGINT"),
            new("TOOLS", "TOOLS", SqlCompletionKind.Package),
            new("RDB$DATABASE", "RDB$DATABASE", SqlCompletionKind.SystemTable),
            new("EXISTS", "EXISTS", SqlCompletionKind.Keyword),
        ];
        foreach (var item in items)
            completion.CompletionData.Add(new SqlCompletionEntry(item, 0));
        var canvas = new Border { Child = completion, Padding = new Thickness(24) };
        canvas.SetResourceReference(Border.BackgroundProperty, "Brush.Surface.Panel");
        ApplyTheme(canvas.Resources, theme);
        completion.ApplyTemplate();
        completion.ListBox.SelectedIndex = 1;

        Save(canvas, $"{theme}-completion.png");

        Assert.Equal("EMPLOYEE", ((SqlCompletionEntry)completion.SelectedItem).Text);
        Assert.Empty(errors.Messages);
    });

    [Theory]
    [MemberData(nameof(Themes))]
    public void Icons_RenderWithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var icons = IconTests.Icons();
        var sheet = new WrapPanel { Width = 1200, Margin = new Thickness(10) };
        foreach (var key in icons.Keys.Cast<string>().Order())
        {
            var icon = new Icon { Glyph = (Geometry)icons[key], Margin = new Thickness(0, 0, 8, 0) };
            icon.SetResourceReference(Icon.ForegroundProperty, "Brush.Text.Primary");
            var label = new TextBlock { Text = key["Icon.".Length..], VerticalAlignment = VerticalAlignment.Center };
            label.SetResourceReference(TextBlock.StyleProperty, "Text.Caption");
            var cell = new StackPanel { Orientation = Orientation.Horizontal, Width = 196, Margin = new Thickness(6) };
            cell.Children.Add(icon);
            cell.Children.Add(label);
            sheet.Children.Add(cell);
        }

        var canvas = new Border { Child = sheet };
        canvas.SetResourceReference(Border.BackgroundProperty, "Brush.Surface.Panel");
        canvas.SetResourceReference(TextElement.FontFamilyProperty, "Font.UI");
        ApplyTheme(canvas.Resources, theme);

        Save(canvas, $"{theme}-icons.png");

        Assert.Empty(errors.Messages);
    });

    [Fact]
    public void FloatingWindowTemplates_UseFireStudioFlameLogo() => Sta.Run(() =>
    {
        var host = new Border();
        ApplyTheme(host.Resources, AppTheme.Forge);
        host.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/FireStudio;component/Theming/Docking.xaml", UriKind.Relative),
        });

        foreach (var targetType in new[]
        {
            typeof(AvalonDock.Controls.LayoutDocumentFloatingWindowControl),
            typeof(AvalonDock.Controls.LayoutAnchorableFloatingWindowControl),
        })
        {
            var style = Assert.IsType<Style>(host.FindResource(targetType));
            var templateSetter = Assert.Single(style.Setters.OfType<Setter>(), s => s.Property == Control.TemplateProperty);
            var template = Assert.IsType<ControlTemplate>(templateSetter.Value);
            var content = (DependencyObject)template.LoadContent();
            var logo = FindLogo(content);
            Assert.NotNull(logo);
        }
    });

    private static System.Windows.Shapes.Rectangle? FindLogo(DependencyObject root)
    {
        if (root is System.Windows.Shapes.Rectangle rect && rect.Name == "FloatingLogo")
            return rect;
        if (root is Decorator { Child: { } child } && FindLogo(child) is { } foundInChild)
            return foundInChild;
        if (root is Panel panel)
        {
            foreach (UIElement item in panel.Children)
            {
                if (FindLogo(item) is { } foundInPanel)
                    return foundInPanel;
            }
        }
        return null;
    }

    private static ResourceDictionary? _sharedTheme;

    internal static void ApplyTheme(ResourceDictionary resources, AppTheme theme)
    {
        new ThemeService(resources).Apply(theme);
        _sharedTheme ??= new ResourceDictionary
        {
            Source = new Uri("/FireStudio;component/Theming/Theme.xaml", UriKind.Relative),
        };
        resources.MergedDictionaries.Add(_sharedTheme);
    }

    internal static void Save(FrameworkElement element, string fileName)
    {
        Layout(element);
        if (!SaveGalleryImages)
            return;

        var size = element.RenderSize;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width * Scale), (int)Math.Ceiling(size.Height * Scale),
            96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
        bitmap.Render(element);
        Write(bitmap, fileName);
    }

    // Lays out each popup element on its own (with the theme in its resources) and draws them side
    // by side on a panel-coloured background.
    private static void Save(string fileName, AppTheme theme, params FrameworkElement[] elements)
    {
        const double gap = 24;
        var palette = new ResourceDictionary();
        ApplyTheme(palette, theme);

        foreach (var element in elements)
        {
            element.Resources.MergedDictionaries.Add(palette);
            element.SetResourceReference(TextElement.FontFamilyProperty, "Font.UI");
            element.SetResourceReference(TextElement.FontSizeProperty, "FontSize.Body");
            Layout(element);
        }

        if (!SaveGalleryImages)
            return;

        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            var x = gap;
            var height = elements.Max(e => e.RenderSize.Height);
            context.DrawRectangle((Brush)palette["Brush.Surface.Panel"], null,
                new Rect(0, 0, gap + elements.Sum(e => e.RenderSize.Width + gap), height + 2 * gap));
            foreach (var element in elements)
            {
                context.DrawRectangle(new VisualBrush(element), null, new Rect(new Point(x, gap), element.RenderSize));
                x += element.RenderSize.Width + gap;
            }
        }

        var bounds = drawing.ContentBounds;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(bounds.Right * Scale), (int)Math.Ceiling(bounds.Bottom * Scale),
            96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        Write(bitmap, fileName);
    }

    private static void Layout(FrameworkElement element)
    {
        element.Measure(new Size(element.Width is > 0 ? element.Width : double.PositiveInfinity, double.PositiveInfinity));
        element.Arrange(new Rect(element.DesiredSize));
        element.UpdateLayout();
    }

    private static void Write(BitmapSource bitmap, string fileName)
    {
        Directory.CreateDirectory(OutputDirectory);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(OutputDirectory, fileName));
        encoder.Save(file);
    }
}
