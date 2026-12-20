using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using FireStudio.App.Theming;

namespace FireStudio.App.Features.Welcome;

public partial class WelcomeView : UserControl
{
    private const double EntranceOffset = 8;
    private const double GlowDriftX = 36;
    private const double GlowDriftY = 18;

    // The drift moves about 1.5 px a second, so a low frame rate looks the same and saves rendering.
    private const int GlowFrameRate = 15;

    private static readonly IEasingFunction GlowEase = CreateGlowEase();

    private bool _entered;
    private bool _glowDrifting;

    public WelcomeView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // The page rises in when FireStudio opens, not each time its tab comes back.
        if (!_entered)
        {
            _entered = true;
            Motion.RiseIn(ContentRoot, EntranceOffset, MotionTokens.Long);
        }

        MotionSettings.Current.PropertyChanged += OnMotionChanged;
        UpdateGlow();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        MotionSettings.Current.PropertyChanged -= OnMotionChanged;
        StopGlow();
    }

    private void OnMotionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MotionSettings.EffectiveLevel))
            return;
        if (Dispatcher.CheckAccess())
            UpdateGlow();
        else
            Dispatcher.BeginInvoke(UpdateGlow);
    }

    private void UpdateGlow()
    {
        if (MotionSettings.Current.Plays(MotionTier.Expressive))
            StartGlow();
        else
            StopGlow();
    }

    private void StartGlow()
    {
        if (_glowDrifting)
            return;
        GlowDrift.BeginAnimation(TranslateTransform.XProperty, Drift(GlowDriftX));
        GlowDrift.BeginAnimation(TranslateTransform.YProperty, Drift(GlowDriftY));
        _glowDrifting = true;
    }

    private void StopGlow()
    {
        GlowDrift.BeginAnimation(TranslateTransform.XProperty, null);
        GlowDrift.BeginAnimation(TranslateTransform.YProperty, null);
        _glowDrifting = false;
    }

    private static DoubleAnimation Drift(double distance)
    {
        var animation = new DoubleAnimation(0, distance, MotionTokens.Glow)
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = GlowEase,
        };
        Timeline.SetDesiredFrameRate(animation, GlowFrameRate);
        return animation;
    }

    private static SineEase CreateGlowEase()
    {
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        ease.Freeze();
        return ease;
    }
}
