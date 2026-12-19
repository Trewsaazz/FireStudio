using System.Globalization;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Resources;
using FireStudio.App.Theming;
using FireStudio.DesignTokens;

namespace FireStudio.App.Features.Preferences;

public sealed partial class ThemeColorInput(string label, string hex, Action onChanged) : ObservableObject
{
    public string Label { get; } = label;

    [ObservableProperty]
    public partial string Hex { get; set; } = hex;

    partial void OnHexChanged(string value) => onChanged();
}

public sealed record CustomThemePreview(Brush Canvas, Brush Panel, Brush Text, Brush Accent, Brush Keyword);

public sealed partial class CustomThemeViewModel : ObservableObject
{
    private readonly SettingsStore _store;
    private CustomThemeColors? _validDraft;

    public CustomThemeViewModel(SettingsStore store)
    {
        _store = store;
        var saved = store.Current.CustomTheme;
        var dark = saved?.IsDark ?? AppThemes.IsDark(store.Current.Theme);
        Starter = Starters.First(starter => starter.Value == dark);
        if (saved is not null)
            SetColors(saved);
        IsActive = store.Current.UseCustomTheme && !store.Current.FollowWindowsTheme && _validDraft is not null;
    }

    public IReadOnlyList<Choice<bool>> Starters { get; } =
    [
        new(true, Strings.Preferences_ThemeGraphite),
        new(false, Strings.Preferences_ThemeChampagne),
    ];

    [ObservableProperty]
    public partial Choice<bool> Starter { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<ThemeColorInput> Colors { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreview))]
    public partial CustomThemePreview? Preview { get; private set; }

    public bool HasPreview => Preview is not null;

    [ObservableProperty]
    public partial string? Error { get; private set; }

    [ObservableProperty]
    public partial bool IsActive { get; private set; }

    partial void OnStarterChanged(Choice<bool> value)
    {
        if (value is not null)
            ResetColors();
    }

    [RelayCommand]
    private void ResetColors() => SetColors(CustomThemeColors.Starter(Starter.Value));

    private void SetColors(CustomThemeColors colors)
    {
        Colors =
        [
            new(Strings.CustomTheme_Canvas, colors.Canvas, Update),
            new(Strings.CustomTheme_Panel, colors.Panel, Update),
            new(Strings.CustomTheme_Elevated, colors.Elevated, Update),
            new(Strings.CustomTheme_Border, colors.Border, Update),
            new(Strings.CustomTheme_Text, colors.Text, Update),
            new(Strings.CustomTheme_Muted, colors.Muted, Update),
            new(Strings.CustomTheme_Accent, colors.Accent, Update),
        ];
        Update();
    }

    private void Update()
    {
        var (canvas, panel, elevated, border, text, muted, accent) =
            (Colors[0].Hex, Colors[1].Hex, Colors[2].Hex, Colors[3].Hex, Colors[4].Hex, Colors[5].Hex, Colors[6].Hex);
        var draft = new CustomThemeColors(Starter.Value, canvas, panel, elevated, border, text, muted, accent);
        var palette = draft.Derive();
        _validDraft = null;
        if (palette is null)
        {
            Error = Strings.CustomTheme_InvalidColor;
            Preview = null;
        }
        else
        {
            var failure = ContrastRules.Check("Custom", palette).FirstOrDefault();
            Error = failure is null ? null : string.Format(CultureInfo.CurrentCulture, Strings.CustomTheme_ContrastError,
                failure.Foreground, failure.Background, failure.Ratio, failure.Required);
            _validDraft = failure is null ? draft : null;
            Brush BrushOf(string key) => PaletteResources.Brush(palette.Colour(key));
            Preview = new CustomThemePreview(BrushOf("Brush.Surface.Window"), BrushOf("Brush.Surface.Panel"),
                BrushOf("Brush.Text.Primary"), BrushOf("Brush.Accent"), BrushOf("Brush.Syntax.Keyword"));
        }
        ApplyCommand.NotifyCanExecuteChanged();
    }

    internal void UpdateActive()
    {
        IsActive = _store.Current.UseCustomTheme && !_store.Current.FollowWindowsTheme;
        ApplyCommand.NotifyCanExecuteChanged();
        UseBuiltInThemeCommand.NotifyCanExecuteChanged();
    }

    private bool CanApply() => !_store.Current.FollowWindowsTheme && _validDraft is not null
        && (!IsActive || _validDraft != _store.Current.CustomTheme);

    [RelayCommand(CanExecute = nameof(CanApply))]
    private void Apply()
    {
        if (!CanApply())
            return;
        _store.Update(settings => settings with { UseCustomTheme = true, CustomTheme = _validDraft });
        UpdateActive();
    }

    private bool CanUseBuiltInTheme() => IsActive;

    [RelayCommand(CanExecute = nameof(CanUseBuiltInTheme))]
    private void UseBuiltInTheme()
    {
        _store.Update(settings => settings with { UseCustomTheme = false });
        UpdateActive();
    }
}
