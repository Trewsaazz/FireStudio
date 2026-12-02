using System.Globalization;

namespace FireStudio.App.Tests.Support;

// Formats with the given culture until disposed, for tests that check formatted numbers
// ("1,000 rows") whatever the machine's settings are.
public sealed class CultureScope : IDisposable
{
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;

    public CultureScope(string name) => CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(name);

    public void Dispose() => CultureInfo.CurrentCulture = _culture;
}
