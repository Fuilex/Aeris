using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Aeris.App.Rendering;
using Aeris.Core.Models;

namespace Aeris.App.Controls;

/// <summary>
/// Cinematic acoustic listening-mode visualizer bound to Aeris's HeroImage and real AirPods hardware events.
/// Renders GPU-accelerated Noise Cancellation, Transparency, Adaptive Audio, and Off effects in the unified
/// SceneBackground shader so passing acoustic light waves physically refract through Liquid Glass controls.
/// </summary>
public sealed class ListeningModeVisualizer
{
    private readonly ListeningModeSceneState _sceneState = new();
    private bool _hasObservedInitialState;
    private ListeningMode? _lastPendingMode;

    public ListeningMode CurrentVisualMode => _sceneState.CurrentVisualMode;
    public bool IsAnimating => _sceneState.IsAnimating;

    public event EventHandler? VisualStateChanged;

    /// <summary>
    /// Synchronizes visual state strictly with real AirPods hardware confirmations.
    /// - First observation settles immediately without playing a startup switch animation.
    /// - Confirmed mode changes (from UI click OR physical AirPods stem press) trigger the acoustic wave.
    /// - Duplicate identical Bluetooth packets are ignored.
    /// - Command rejection / timeout smoothly restores the previous stable lighting without triggering a false animation.
    /// </summary>
    public void SyncDeviceState(AirPodsDeviceState state, bool reduceMotion, out bool wasRejectedRollback)
    {
        wasRejectedRollback = false;
        _sceneState.SetModel(state.ResolvedModel);

        if (!state.IsConnected || !state.IsBluetoothEnabled)
        {
            _lastPendingMode = null;
            if (_hasObservedInitialState)
            {
                _sceneState.OnHardwareModeConfirmed(null, reduceMotion);
                VisualStateChanged?.Invoke(this, EventArgs.Empty);
            }
            return;
        }

        if (!_hasObservedInitialState)
        {
            _hasObservedInitialState = true;
            _lastPendingMode = state.PendingListeningMode;
            _sceneState.SyncInitialSettledState(state.EffectiveListeningMode);
            VisualStateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        // Detect command rejection / timeout: pending cleared while confirmed stayed at previous mode
        if (_lastPendingMode.HasValue &&
            !state.PendingListeningMode.HasValue &&
            state.ConfirmedListeningMode != _lastPendingMode)
        {
            wasRejectedRollback = true;
            _sceneState.OnCommandRejected(state.ConfirmedListeningMode);
            VisualStateChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (state.ConfirmedListeningMode.HasValue)
        {
            ListeningMode prevVisual = _sceneState.CurrentVisualMode;
            bool wasAnim = _sceneState.IsAnimating;
            _sceneState.OnHardwareModeConfirmed(state.ConfirmedListeningMode, reduceMotion);
            if (_sceneState.CurrentVisualMode != prevVisual || _sceneState.IsAnimating != wasAnim)
                VisualStateChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (state.PendingListeningMode.HasValue && _sceneState.CurrentVisualMode == ListeningMode.Off)
        {
            // Keep background atmosphere responsive even if initial confirmed packet hasn't arrived yet
            _sceneState.OnHardwareModeConfirmed(state.PendingListeningMode, reduceMotion);
            VisualStateChanged?.Invoke(this, EventArgs.Empty);
        }

        _lastPendingMode = state.PendingListeningMode;
    }

    public void Step(double dt)
    {
        _sceneState.Step(dt);
    }

    public void PopulateScene(
        ref SceneRenderParameters scene,
        Image heroImage,
        Visual viewportRoot,
        bool isDark,
        GlassLightingController lighting)
    {
        Rect fittedHeroRect = ComputeRenderedImageBoundsDip(heroImage, viewportRoot);
        _sceneState.PopulateSceneParameters(ref scene, fittedHeroRect, isDark, lighting);
    }

    /// <summary>
    /// Computes the exact rendered bounds of <paramref name="image"/> inside <paramref name="viewportRoot"/>,
    /// accounting for Stretch="Uniform" aspect fitting and current layout dimensions.
    /// </summary>
    private static Rect ComputeRenderedImageBoundsDip(Image image, Visual viewportRoot)
    {
        if (!image.IsVisible || image.ActualWidth < 8 || image.ActualHeight < 8)
            return new Rect(148, 48, 140, 138);

        try
        {
            Point origin = image.TransformToAncestor(viewportRoot).Transform(new Point(0, 0));
            double boxW = image.ActualWidth;
            double boxH = image.ActualHeight;

            if (image.Source is BitmapSource bmp && bmp.PixelWidth > 0 && bmp.PixelHeight > 0)
            {
                double imgAspect = (double)bmp.PixelWidth / bmp.PixelHeight;
                double boxAspect = boxW / boxH;
                double drawW, drawH;
                if (imgAspect > boxAspect)
                {
                    drawW = boxW;
                    drawH = boxW / imgAspect;
                }
                else
                {
                    drawH = boxH;
                    drawW = boxH * imgAspect;
                }
                return new Rect(
                    origin.X + (boxW - drawW) * 0.5,
                    origin.Y + (boxH - drawH) * 0.5,
                    drawW,
                    drawH);
            }

            return new Rect(origin.X, origin.Y, boxW, boxH);
        }
        catch
        {
            return new Rect(148, 48, 140, 138);
        }
    }
}
