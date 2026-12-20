using System.Numerics;
using System.Windows;
using Aeris.Core.Models;

namespace Aeris.App.Rendering;

/// <summary>
/// Manages cinematic ListeningModeVisualizer timelines, per-model AirPods acoustic emitter geometry,
/// and strict synchronization with real AirPods hardware confirmations (no spurious startup replays,
/// no animation queuing on rapid switching, and clean rollback on failed commands).
/// </summary>
public sealed class ListeningModeSceneState
{
    private ListeningMode? _confirmedMode;
    private ListeningMode _visualMode = ListeningMode.Off;
    private float _animElapsedSec = 10f; // Starts settled (never replays animation on initial window open!)
    private float _animDurationSec = 0.01f;
    private float _animIntensity;
    private float _targetIntensity;

    private Vector3 _currentAtmosphereLin = Vector3.Zero;
    private Vector3 _targetAtmosphereLin = Vector3.Zero;
    private float _currentAmbientWeight;
    private float _targetAmbientWeight;

    private AirPodsModel _currentModel = AirPodsModel.AirPodsPro2UsbC;

    public ListeningMode CurrentVisualMode => _visualMode;

    public bool IsAnimating =>
        _animElapsedSec < _animDurationSec
        || MathF.Abs(_animIntensity - _targetIntensity) > 0.005f
        || MathF.Abs(_currentAmbientWeight - _targetAmbientWeight) > 0.004f
        || Vector3.DistanceSquared(_currentAtmosphereLin, _targetAtmosphereLin) > 0.0001f;

    public void SetModel(AirPodsModel model) => _currentModel = model;

    /// <summary>
    /// Sets initial steady-state mode on window startup or reconnect WITHOUT triggering a switch animation.
    /// </summary>
    public void SyncInitialSettledState(ListeningMode? mode)
    {
        _confirmedMode = mode;
        _visualMode = mode ?? ListeningMode.Off;
        _animElapsedSec = 10f;
        _animDurationSec = 0.01f;
        ApplyModeTargets(_visualMode, snapImmediate: true);
    }

    /// <summary>
    /// Called strictly when AirPods confirm an actual listening mode change (via app click OR AirPods stem press).
    /// Deduplicates repeated identical Bluetooth packets and smoothly interrupts any in-flight transition without queuing.
    /// </summary>
    public void OnHardwareModeConfirmed(ListeningMode? newMode, bool reduceMotion)
    {
        if (newMode is null)
        {
            if (_confirmedMode is not null)
            {
                _confirmedMode = null;
                _visualMode = ListeningMode.Off;
                ApplyModeTargets(ListeningMode.Off, snapImmediate: reduceMotion);
                _animElapsedSec = reduceMotion ? 10f : 0f;
                _animDurationSec = reduceMotion ? 0.01f : 0.55f;
            }
            return;
        }

        // First observation after opening the app: show settled state immediately (never replay animation without cause!)
        if (_confirmedMode is null)
        {
            SyncInitialSettledState(newMode);
            return;
        }

        // Deduplicate repeated identical Bluetooth status packets
        if (_confirmedMode.Value == newMode.Value)
            return;

        _confirmedMode = newMode.Value;
        _visualMode = newMode.Value;

        if (reduceMotion)
        {
            ApplyModeTargets(_visualMode, snapImmediate: true);
            _animElapsedSec = 10f;
            _animDurationSec = 0.01f;
            return;
        }

        // Smooth interruptible transition into latest mode (zero queuing on 10 rapid taps!)
        _animElapsedSec = 0f;
        _animDurationSec = _visualMode switch
        {
            ListeningMode.NoiseCancellation => 0.95f,
            ListeningMode.Transparency => 1.15f,
            ListeningMode.Adaptive => 1.42f,
            ListeningMode.Off => 0.58f,
            _ => 0.58f
        };

        ApplyModeTargets(_visualMode, snapImmediate: false);
    }

    /// <summary>
    /// Restores previous stable lighting cleanly if a user-initiated command is rejected or times out.
    /// </summary>
    public void OnCommandRejected(ListeningMode? fallbackConfirmedMode)
    {
        _visualMode = fallbackConfirmedMode ?? _confirmedMode ?? ListeningMode.Off;
        ApplyModeTargets(_visualMode, snapImmediate: false);
    }

    public void Step(double dt)
    {
        float fdt = (float)Math.Clamp(dt, 0.001, 0.05);
        if (_animElapsedSec < _animDurationSec + 0.1f)
            _animElapsedSec += fdt;

        float fadeTau = _visualMode == ListeningMode.Off ? 0.18f : 0.24f;
        float alpha = 1.0f - MathF.Exp(-fdt / fadeTau);

        _animIntensity += (_targetIntensity - _animIntensity) * alpha;
        if (_animIntensity < 0.003f && _targetIntensity == 0f) _animIntensity = 0f;

        _currentAmbientWeight += (_targetAmbientWeight - _currentAmbientWeight) * alpha;
        if (_currentAmbientWeight < 0.003f && _targetAmbientWeight == 0f) _currentAmbientWeight = 0f;

        _currentAtmosphereLin = Vector3.Lerp(_currentAtmosphereLin, _targetAtmosphereLin, alpha);
    }

    public void PopulateSceneParameters(
        ref SceneRenderParameters scene,
        Rect heroImageBoundsDip,
        bool isDark,
        GlassLightingController lighting)
    {
        var (leftDip, rightDip) = ResolveAcousticEmittersDip(_currentModel, heroImageBoundsDip);
        scene.LeftEmitterDip = leftDip;
        scene.RightEmitterDip = rightDip;

        scene.ListeningModeIndex = _visualMode switch
        {
            ListeningMode.NoiseCancellation => 1,
            ListeningMode.Transparency => 2,
            ListeningMode.Adaptive => 3,
            _ => 0
        };

        scene.ModeAnimElapsedSec = _animElapsedSec;
        scene.ModeAnimIntensity = _animIntensity;
        scene.ModeAmbientWeight = _currentAmbientWeight * (isDark ? 1.0f : 0.58f);
        scene.ModeAtmosphereRgb = new Vector3(
            GlassColorMath.LinearToSrgb(_currentAtmosphereLin.X),
            GlassColorMath.LinearToSrgb(_currentAtmosphereLin.Y),
            GlassColorMath.LinearToSrgb(_currentAtmosphereLin.Z));

        // Couple scene mode atmosphere directly into Liquid Glass specular/rim lighting!
        Vector3 glassLightLin = _visualMode switch
        {
            ListeningMode.NoiseCancellation => new Vector3(0.55f, 0.72f, 0.96f),
            ListeningMode.Transparency => new Vector3(0.88f, 0.95f, 1.00f),
            ListeningMode.Adaptive => new Vector3(0.58f, 0.88f, 0.92f),
            _ => new Vector3(0.85f, 0.89f, 0.96f)
        };
        lighting.SetTargetAmbientLinear(glassLightLin);
    }

    /// <summary>
    /// Normalized acoustic emitter coordinates calibrated per AirPods model hero artwork
    /// (accounting for PNG padding, case position below buds, Stretch="Uniform", and Max earcups).
    /// </summary>
    public static (Vector2 LeftDip, Vector2 RightDip) ResolveAcousticEmittersDip(AirPodsModel model, Rect heroRectDip)
    {
        if (heroRectDip.Width < 10 || heroRectDip.Height < 10)
            return (new Vector2(180f, 110f), new Vector2(256f, 110f));

        // Normalized (u, v) inside the rendered Stretch="Uniform" HeroImage rect:
        // - AirPods Max: large left & right over-ear aluminum cups centered vertically
        // - AirPods Pro 1/2/3: acoustic vents/drivers sit in upper-left & upper-right above the open charging case
        // - AirPods 4 / 3 / 1 / 2: bud heads sit slightly closer horizontally above the case
        (float lx, float ly, float rx, float ry) = model switch
        {
            AirPodsModel.AirPodsMax or AirPodsModel.AirPodsMaxUsbC =>
                (0.24f, 0.60f, 0.76f, 0.60f),

            AirPodsModel.AirPodsPro1 or AirPodsModel.AirPodsPro2 or AirPodsModel.AirPodsPro2UsbC or AirPodsModel.AirPodsPro3 =>
                (0.32f, 0.28f, 0.68f, 0.28f),

            AirPodsModel.AirPods4 or AirPodsModel.AirPods4Anc =>
                (0.34f, 0.27f, 0.66f, 0.27f),

            _ => (0.35f, 0.28f, 0.65f, 0.28f)
        };

        float leftX = (float)(heroRectDip.X + heroRectDip.Width * lx);
        float leftY = (float)(heroRectDip.Y + heroRectDip.Height * ly);
        float rightX = (float)(heroRectDip.X + heroRectDip.Width * rx);
        float rightY = (float)(heroRectDip.Y + heroRectDip.Height * ry);
        return (new Vector2(leftX, leftY), new Vector2(rightX, rightY));
    }

    private void ApplyModeTargets(ListeningMode mode, bool snapImmediate)
    {
        switch (mode)
        {
            case ListeningMode.NoiseCancellation:
                _targetIntensity = 1.0f;
                _targetAmbientWeight = 0.14f;
                _targetAtmosphereLin = new Vector3(0.06f, 0.16f, 0.34f); // Cool graphite-blue hush
                break;

            case ListeningMode.Transparency:
                _targetIntensity = 1.0f;
                _targetAmbientWeight = 0.16f;
                _targetAtmosphereLin = new Vector3(0.42f, 0.56f, 0.72f); // Crisp cool silver-sky openness
                break;

            case ListeningMode.Adaptive:
                _targetIntensity = 1.0f;
                _targetAmbientWeight = 0.17f;
                _targetAtmosphereLin = new Vector3(0.14f, 0.42f, 0.52f); // Ice blue + muted teal balance
                break;

            default: // Off: calm neutral return
                _targetIntensity = 0.0f;
                _targetAmbientWeight = 0.0f;
                _targetAtmosphereLin = Vector3.Zero;
                break;
        }

        if (snapImmediate)
        {
            _animIntensity = _targetIntensity;
            _currentAmbientWeight = _targetAmbientWeight;
            _currentAtmosphereLin = _targetAtmosphereLin;
        }
    }
}
