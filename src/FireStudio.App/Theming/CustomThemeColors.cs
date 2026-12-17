using System.IO;
using System.Windows;
using System.Windows.Media;
using FireStudio.DesignTokens;

namespace FireStudio.App.Theming;

// The editable seeds in settings.json. Keep the saved format independent of WPF brushes.
public sealed record CustomThemeColors(bool IsDark, string Canvas, string Panel, string Elevated, string Border,
    string Text, string Muted, string Accent)
{
    private static readonly Lazy<TokenFile> BuiltIn = new(() =>
    {
        using var source = typeof(CustomThemeColors).Assembly.GetManifestResourceStream("FireStudio.DesignTokens.json")!;
        using var reader = new StreamReader(source);
        return TokenFile.Parse(reader.ReadToEnd());
    });

    internal static CustomThemeColors Starter(bool isDark)
    {
        var name = isDark ? "Graphite" : "Champagne";
        var seeds = BuiltIn.Value.Themes.Single(theme => theme.Name == name).Seeds;
        return new CustomThemeColors(isDark, seeds.Canvas.ToString(), seeds.Panel.ToString(), seeds.Elevated.ToString(),
            seeds.Border.ToString(), seeds.Text.ToString(), seeds.Muted.ToString(), seeds.Accent.ToString());
    }

    internal Palette? Derive()
    {
        try
        {
            var seeds = new ThemeSeeds(Parse(Canvas), Parse(Panel), Parse(Elevated), Parse(Border),
                Parse(Text), Parse(Muted), Parse(Accent));
            return PaletteDeriver.Derive(new ThemeDefinition("Custom", IsDark, "", seeds, new Dictionary<string, TokenValue>()));
        }
        catch (FormatException)
        {
            return null;
        }

        static Rgba Parse(string? text)
        {
            var hex = text?.Trim().TrimStart('#');
            if (hex?.Length != 6)
                throw new FormatException();
            return Rgba.Parse(hex);
        }
    }
}

internal static class PaletteResources
{
    internal static ResourceDictionary Create(Palette palette)
    {
        var resources = new ResourceDictionary();
        foreach (var key in palette.Keys)
        {
            var value = palette[key];
            var resource = value.Kind switch
            {
                TokenKind.Brush => (object)Brush(value.Colour),
                TokenKind.Colour => ColorOf(value.Colour),
                TokenKind.Number => value.Number,
                TokenKind.Flag => value.Flag,
                _ => Glow(value.Stops!),
            };
            resources.Add(key, resource);
        }
        return resources;
    }

    internal static SolidColorBrush Brush(Rgba value)
    {
        var brush = new SolidColorBrush(ColorOf(value));
        brush.Freeze();
        return brush;
    }

    private static Color ColorOf(Rgba value) => Color.FromArgb(value.A, value.R, value.G, value.B);

    private static RadialGradientBrush Glow(IReadOnlyList<Rgba> stops)
    {
        var brush = new RadialGradientBrush(new GradientStopCollection
        {
            new(ColorOf(stops[0]), 0),
            new(ColorOf(stops[1]), 0.55),
            new(ColorOf(stops[2]), 1),
        });
        brush.Freeze();
        return brush;
    }
}
