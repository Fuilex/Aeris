using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Aeris.App.Controls;

public partial class AppleVolumeSlider : UserControl
{
    private double _level = 0.5;
    private bool _isMuted;
    private bool _isDragging;
    private bool _isAvailable = true;
    private bool _hardwareGlassActive;

    public event EventHandler<float>? VolumeChangedByUser;
    public event EventHandler? MuteToggleRequested;
    public event EventHandler? VisualStateChanged;

    public bool IsDragging => _isDragging;

    public AppleVolumeSlider()
    {
        InitializeComponent();
        SizeChanged += (_, _) => UpdateVisuals();
        Loaded += (_, _) => UpdateVisuals();
    }

    public void SetHardwareGlassActive(bool active)
    {
        if (_hardwareGlassActive == active) return;
        _hardwareGlassActive = active;
        if (active)
        {
            TrackBorder.Background = Brushes.Transparent;
            TrackBorder.BorderBrush = Brushes.Transparent;
            FillBar.Opacity = 0.0;
        }
        else
        {
            TrackBorder.SetResourceReference(Border.BackgroundProperty, "VolumeTrackBrush");
            TrackBorder.SetResourceReference(Border.BorderBrushProperty, "GlassRimBrush");
            FillBar.Opacity = 1.0;
        }
        VisualStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool TryGetGlassState(Visual viewportRoot, out Rect trackRect, out double fillWidthDip, out bool isDragging, out float opacity)
    {
        trackRect = Rect.Empty;
        fillWidthDip = 0;
        isDragging = _isDragging;
        opacity = _isAvailable ? 1.0f : 0.45f;
        if (!IsVisible || TrackBorder.ActualWidth < 10) return false;
        try
        {
            Point origin = TrackBorder.TransformToAncestor(viewportRoot).Transform(new Point(0, 0));
            trackRect = new Rect(origin.X, origin.Y, TrackBorder.ActualWidth, TrackBorder.ActualHeight);
            double effective = _isMuted ? 0.0 : _level;
            fillWidthDip = effective <= 0.005 ? 0 : Math.Max(38.0, trackRect.Width * effective);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void SetState(float level01, bool isMuted, bool isAvailable)
    {
        _isAvailable = isAvailable;
        _isMuted = isMuted;
        if (!_isDragging)
        {
            _level = Math.Clamp(level01, 0f, 1f);
        }
        TrackBorder.Opacity = isAvailable ? 1.0 : 0.45;
        TrackBorder.IsEnabled = isAvailable;
        UpdateVisuals();
    }

    public void RefreshTheme() => UpdateVisuals();

    private void UpdateVisuals()
    {
        double trackW = TrackBorder.ActualWidth;
        if (trackW < 10) return;

        double effective = _isMuted ? 0.0 : _level;
        // Minimum visible capsule so the speaker glyph always sits cleanly on a pill
        double fillW = effective <= 0.005 ? 0 : Math.Max(38, trackW * effective);
        FillBar.Width = fillW;

        bool iconOnWhiteFill = fillW >= 34;
        Brush iconBrush = iconOnWhiteFill
            ? (Brush)Application.Current.Resources["VolumeIconBrush"]
            : (Brush)Application.Current.Resources["VolumeIconEmptyBrush"];

        SpeakerBase.Fill = iconBrush;
        Wave1.Stroke = iconBrush;
        Wave2.Stroke = iconBrush;
        MuteX.Stroke = iconBrush;

        if (_isMuted || _level <= 0.005)
        {
            Wave1.Visibility = Visibility.Collapsed;
            Wave2.Visibility = Visibility.Collapsed;
            MuteX.Visibility = Visibility.Visible;
        }
        else if (_level < 0.45)
        {
            Wave1.Visibility = Visibility.Visible;
            Wave2.Visibility = Visibility.Collapsed;
            MuteX.Visibility = Visibility.Collapsed;
        }
        else
        {
            Wave1.Visibility = Visibility.Visible;
            Wave2.Visibility = Visibility.Visible;
            MuteX.Visibility = Visibility.Collapsed;
        }

        PercentLabel.Text = _isMuted ? "0%" : $"{(int)Math.Round(_level * 100)}%";
        // Keep readout legible against white fill when volume > 86%
        PercentLabel.Foreground = effective > 0.86
            ? (Brush)Application.Current.Resources["VolumeIconBrush"]
            : (Brush)Application.Current.Resources["SecondaryTextBrush"];
        VisualStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnMuteMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isAvailable) return;
        e.Handled = true;
        MuteToggleRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnTrackMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isAvailable) return;
        _isDragging = true;
        TrackBorder.CaptureMouse();
        ApplyPointerPosition(e.GetPosition(TrackBorder).X);
        e.Handled = true;
    }

    private void OnTrackMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDragging) return;
        ApplyPointerPosition(e.GetPosition(TrackBorder).X);
    }

    private void OnTrackMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        TrackBorder.ReleaseMouseCapture();
        VisualStateChanged?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
    }

    private void OnLostCapture(object sender, MouseEventArgs e)
    {
        _isDragging = false;
        VisualStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_isAvailable) return;
        double delta = e.Delta > 0 ? 0.04 : -0.04;
        _level = Math.Clamp(_level + delta, 0.0, 1.0);
        UpdateVisuals();
        VolumeChangedByUser?.Invoke(this, (float)_level);
        e.Handled = true;
    }

    private void ApplyPointerPosition(double x)
    {
        double w = TrackBorder.ActualWidth;
        if (w <= 1) return;
        // 1:1 immediate pointer tracking with zero animation lag!
        double next = Math.Clamp(x / w, 0.0, 1.0);
        _level = next;
        if (_isMuted && next > 0.01) _isMuted = false;
        UpdateVisuals();
        VolumeChangedByUser?.Invoke(this, (float)next);
    }
}
