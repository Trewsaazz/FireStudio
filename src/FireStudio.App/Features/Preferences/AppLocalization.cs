using System.Globalization;
using FireStudio.App.Resources;

namespace FireStudio.App.Features.Preferences;

// Applies the selected UI language to .NET culture settings and the Strings ResourceManager.
public static class AppLocalization
{
    public static CultureInfo UiCultureFor(AppLanguage language) => language switch
    {
        AppLanguage.Spanish => CultureInfo.GetCultureInfo("es"),
        _ => CultureInfo.GetCultureInfo("en"),
    };

    public static void Apply(AppLanguage language)
    {
        var uiCulture = UiCultureFor(language);
        var formatCulture = CultureInfo.CreateSpecificCulture(uiCulture.Name);
        CultureInfo.CurrentCulture = formatCulture;
        CultureInfo.CurrentUICulture = uiCulture;
        CultureInfo.DefaultThreadCurrentCulture = formatCulture;
        CultureInfo.DefaultThreadCurrentUICulture = uiCulture;
        Strings.Culture = uiCulture;
    }
}
