using System.ComponentModel;
using System.Windows;

namespace FireStudio.App.Theming;

// Tracks Windows' reduced-motion preference (SystemParameters.ClientAreaAnimation) so templates,
// MotionVisualStateManager and code-behind transitions follow it live (docs/theme.md, section 12).
public sealed class MotionSettings : INotifyPropertyChanged
{
    private bool _isEnabled;
    private bool? _override;

    public static MotionSettings Current { get; } = new();

    private MotionSettings()
    {
        _isEnabled = SystemParameters.ClientAreaAnimation;
        SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    // True when UI animations and ambient effects should play.
    public bool IsEnabled
    {
        get => _override ?? _isEnabled;
        private set
        {
            if (_isEnabled == value)
                return;
            _isEnabled = value;
            if (_override is null)
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEnabled)));
        }
    }

    // Lets tests check reduced-motion behaviour deterministically without changing OS settings.
    // Disposing the result restores the previous state.
    public IDisposable OverrideForTest(bool enabled)
    {
        var previous = _override;
        var before = IsEnabled;
        _override = enabled;
        if (before != IsEnabled)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEnabled)));
        return new RestoreScope(this, previous);
    }

    private void OnSystemParametersChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation))
            IsEnabled = SystemParameters.ClientAreaAnimation;
    }

    private sealed class RestoreScope(MotionSettings owner, bool? previous) : IDisposable
    {
        public void Dispose()
        {
            var before = owner.IsEnabled;
            owner._override = previous;
            if (before != owner.IsEnabled)
                owner.PropertyChanged?.Invoke(owner, new PropertyChangedEventArgs(nameof(IsEnabled)));
        }
    }
}
