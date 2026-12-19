using System.Windows;
using System.Windows.Media;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Features.TableData;

namespace FireStudio.App.Theming;

public enum AppInterfaceFont
{
    GoogleSansFlex,
    Geist,
    Inter,
    Manrope,
    PlusJakartaSans,
    Figtree,
    DmSans,
    IbmPlexSans,
    MonaSans,
    InstrumentSans,
    AtkinsonHyperlegibleNext,
    SegoeUiVariable,
}

public enum AppCodeFont
{
    GoogleSansCode,
    GeistMono,
    CascadiaCode,
    FiraCode,
    IbmPlexMono,
    MonaspaceNeon,
    CommitMono,
    Iosevka,
    SourceCodePro,
    IntelOneMono,
    JetBrainsMono,
    CascadiaMono,
}

public enum AppDensity { Comfortable, Compact }

// Replaces appearance resources so open views update at once.
public static class AppearanceSettings
{
    public const string CodeFontSizeKey = "FontSize.Code";
    private const string CompactMetricsUri = "pack://application:,,,/FireStudio;component/Theming/Metrics.Compact.xaml";

    // previous is what was applied before (null at startup). The theme is switched only when it
    // changed, so FIRESTUDIO_THEME's choice for this session stays while other settings change.
    public static void Apply(AppSettings settings, AppSettings? previous, IThemeService themes, ResourceDictionary resources)
    {
        if (previous is null || previous.FollowWindowsTheme != settings.FollowWindowsTheme
            || previous.Theme != settings.Theme || previous.UseCustomTheme != settings.UseCustomTheme ||
            settings.UseCustomTheme && previous.CustomTheme != settings.CustomTheme)
            ApplyPalette(settings, themes, WindowsThemeMonitor.ReadLightMode);
        if (previous is null || previous.Density != settings.Density)
            ApplyDensity(resources, settings.Density);
        MotionSettings.Current.Level = settings.MotionLevel;
        resources[CodeFontSizeKey] = (double)settings.EditorFontSize;
        resources["Editor.ShowWhitespace"] = settings.EditorShowWhitespace;
        resources["Editor.CodeLigatures"] = settings.CodeLigatures;
        resources["Editor.AutoCloseBrackets"] = settings.EditorAutoCloseBrackets;
        resources["Editor.LiveKeywordCasing"] = settings.EditorLiveKeywordCasing;
        resources["Editor.KeywordCase"] = settings.KeywordCase;
        resources["Editor.CodeFolding"] = settings.EditorCodeFolding;
        resources["Editor.TabSize"] = settings.EditorTabSize;
        resources["Editor.InsertSpaces"] = settings.EditorInsertSpaces;
        resources["Grid.AlternationCount"] = settings.ZebraRows ? 2 : 0;
        ValueFormatter.CurrentDisplayOptions = new GridDisplayOptions(settings.GridDateFormat, settings.GridUseThousandsSeparator);

        if (previous is null || previous.InterfaceFont != settings.InterfaceFont)
        {
            var (ui, display) = settings.InterfaceFont switch
            {
                AppInterfaceFont.GoogleSansFlex => ((FontFamily?)null, (FontFamily?)null),
                AppInterfaceFont.Inter => (Bundled("Inter"), Bundled("Inter Display")),
                AppInterfaceFont.SegoeUiVariable => (new FontFamily("Segoe UI Variable Text, Segoe UI"), new FontFamily("Segoe UI Variable Display, Segoe UI")),
                _ when BundledInterfaceFamily(settings.InterfaceFont) is { } family => (Bundled(family), Bundled(family)),
                _ => ((FontFamily?)null, (FontFamily?)null),
            };
            SetFont(resources, "Font.UI", ui);
            SetFont(resources, "Font.Display", display);
        }

        if (previous is null || previous.CodeFont != settings.CodeFont)
        {
            var font = settings.CodeFont switch
            {
                AppCodeFont.GoogleSansCode => null,
                AppCodeFont.CascadiaMono => IsCodeFontAvailable(AppCodeFont.CascadiaMono) ? new FontFamily("Cascadia Mono") : null,
                _ when BundledCodeFamily(settings.CodeFont) is { } family => BundledCode(family),
                _ => null,
            };
            SetFont(resources, "Font.Code", font);
        }
    }

    internal static void ApplyPalette(AppSettings settings, IThemeService themes, Func<bool> isWindowsLight)
    {
        if (settings.FollowWindowsTheme)
            themes.Apply(isWindowsLight() ? AppTheme.Ignition : AppTheme.Forge);
        else
            themes.Apply(settings.Theme, settings.UseCustomTheme ? settings.CustomTheme : null);
    }

    public static void ApplyDensity(ResourceDictionary resources, AppDensity density)
    {
        for (var i = resources.MergedDictionaries.Count - 1; i >= 0; i--)
        {
            var source = resources.MergedDictionaries[i].Source?.ToString();
            if (source is not null && source.EndsWith("Metrics.Compact.xaml", StringComparison.OrdinalIgnoreCase))
                resources.MergedDictionaries.RemoveAt(i);
        }

        if (density == AppDensity.Compact)
            resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(CompactMetricsUri) });
    }

    public static bool IsCodeFontAvailable(AppCodeFont choice) => choice != AppCodeFont.CascadiaMono
        || Fonts.SystemFontFamilies.Any(font => string.Equals(font.Source, "Cascadia Mono", StringComparison.OrdinalIgnoreCase));

    private static string? BundledInterfaceFamily(AppInterfaceFont choice) => choice switch
    {
        AppInterfaceFont.Geist => "Geist",
        AppInterfaceFont.Manrope => "Manrope",
        AppInterfaceFont.PlusJakartaSans => "Plus Jakarta Sans",
        AppInterfaceFont.Figtree => "Figtree",
        AppInterfaceFont.DmSans => "DM Sans",
        AppInterfaceFont.IbmPlexSans => "IBM Plex Sans",
        AppInterfaceFont.MonaSans => "Mona Sans",
        AppInterfaceFont.InstrumentSans => "Instrument Sans",
        AppInterfaceFont.AtkinsonHyperlegibleNext => "Atkinson Hyperlegible Next",
        _ => null,
    };

    private static string? BundledCodeFamily(AppCodeFont choice) => choice switch
    {
        AppCodeFont.GeistMono => "Geist Mono",
        AppCodeFont.CascadiaCode => "Cascadia Code",
        AppCodeFont.FiraCode => "Fira Code",
        AppCodeFont.IbmPlexMono => "IBM Plex Mono",
        AppCodeFont.MonaspaceNeon => "Monaspace Neon",
        AppCodeFont.CommitMono => "Commit Mono",
        AppCodeFont.Iosevka => "Iosevka",
        AppCodeFont.SourceCodePro => "Source Code Pro",
        AppCodeFont.IntelOneMono => "Intel One Mono",
        AppCodeFont.JetBrainsMono => "JetBrains Mono",
        _ => null,
    };

    private static FontFamily Bundled(string family) => new(new Uri("pack://application:,,,/"),
        $"/FireStudio;component/Theming/Fonts/#{family}, Segoe UI");

    private static FontFamily BundledCode(string family) => new(new Uri("pack://application:,,,/"),
        $"/FireStudio;component/Theming/Fonts/#{family}, Cascadia Mono, Consolas");

    private static void SetFont(ResourceDictionary resources, string key, FontFamily? font)
    {
        if (font is null)
            resources.Remove(key);
        else
            resources[key] = font;
    }
}
