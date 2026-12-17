using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireStudio.App.Features.Preferences;
using FireStudio.App.Licensing;

namespace FireStudio.App.Features.LicenseGate;

// The window that stands in front of a copy whose trial or license is over: the License page's key box,
// a way to check the server again, and Exit. It lets go (Unlocked) as soon as the standing is a trial or a license.
public sealed partial class LicenseGateViewModel : ObservableObject, IDisposable
{
    private readonly ILicenseService _license;
    private int _released;

    public LicenseGateViewModel(ILicenseService license, LicensePageViewModel page)
    {
        _license = license;
        Page = page;
        _license.Changed += OnChanged;
    }

    public LicensePageViewModel Page { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckAgainCommand))]
    public partial bool IsChecking { get; private set; }

    // Raised (possibly off the UI thread) when the standing no longer locks the app.
    public event EventHandler? Unlocked;

    // Asks the server: starts the trial on a first launch, renews a license an admin renewed, picks up a revocation.
    [RelayCommand(CanExecute = nameof(CanCheck))]
    public async Task CheckAgainAsync()
    {
        IsChecking = true;
        try
        {
            await _license.RefreshAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // RefreshAsync keeps the standing on a network failure; the page already says what that is.
            System.Diagnostics.Debug.WriteLine(ex);
        }
        finally
        {
            IsChecking = false;
            Page.Refresh();
            ReleaseIfUnlocked(_license.Current.State);
        }
    }

    private bool CanCheck() => !IsChecking;

    private void OnChanged(object? sender, LicenseStatus status)
    {
        Page.Refresh();
        ReleaseIfUnlocked(status.State);
    }

    private void ReleaseIfUnlocked(LicenseState state)
    {
        // Once: a check-in raises Changed and then finishes, and both see the same unlocked standing.
        if (!LicenseLock.IsLocked(state) && Interlocked.Exchange(ref _released, 1) == 0)
            Unlocked?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose() => _license.Changed -= OnChanged;
}
