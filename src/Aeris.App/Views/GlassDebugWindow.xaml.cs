using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Aeris.App.Rendering;

namespace Aeris.App.Views;

public partial class GlassDebugWindow : Window
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly GlassElementDescriptor[] _elements = new GlassElementDescriptor[2];
    private TimeSpan _lastRenderTime = TimeSpan.MinValue;
    private double _simTimeSec;
    private double _smoothedFps = 60.0;
    private double _smoothedFrameMs = 0.5;
    private int _hudUpdateCounter;

    private Point _capsuleCenterDip = new(330, 300);
    private bool _isDraggingCapsule;
    private System.Windows.Vector _dragOffset;
    private bool _overlayDirty = true;

    public GlassDebugWindow()
    {
        InitializeComponent();

        Loaded += (_, _) =>
        {
            GlassViewport.EnsureInitialized();
            TxtBackend.Text = $"Backend: {GlassViewport.Renderer.Quality.BackendDescription}";
            _capsuleCenterDip = new Point(Math.Max(160, StageHost.ActualWidth * 0.5), Math.Max(140, StageHost.ActualHeight * 0.5));
            _overlayDirty = true;
            CompositionTarget.Rendering += OnRenderFrame;
        };

        StageHost.SizeChanged += (_, _) => _overlayDirty = true;

        Closed += (_, _) =>
        {
            CompositionTarget.Rendering -= OnRenderFrame;
            GlassViewport.Dispose();
        };
    }

    private void OnRenderFrame(object? sender, EventArgs e)
    {
        if (!IsVisible) return;

        double dt = 0.016;
        if (e is RenderingEventArgs rea)
        {
            if (rea.RenderingTime == _lastRenderTime) return;
            if (_lastRenderTime != TimeSpan.MinValue)
                dt = Math.Clamp((rea.RenderingTime - _lastRenderTime).TotalSeconds, 0.001, 0.05);
            _lastRenderTime = rea.RenderingTime;
        }

        if (ChkAnimateGrid.IsChecked == true)
            _simTimeSec += dt;

        double stageW = StageHost.ActualWidth;
        double stageH = StageHost.ActualHeight;
        if (stageW < 40 || stageH < 40) return;

        if (_overlayDirty)
        {
            _overlayDirty = false;
            UploadCrispTextOverlay(stageW, stageH, ChkDarkTheme.IsChecked == true);
        }

        GlassViewport.Lighting.Step(dt);

        var mat = new GlassMaterialParameters(
            Ior: (float)SliderIor.Value,
            EdgeWidthDip: (float)SliderEdgeWidth.Value,
            MaxRefractionOffsetDip: (float)SliderMaxOffset.Value,
            CentralCurvatureDip: 1.15f,
            Roughness: (float)SliderRoughness.Value,
            RimWidthDip: 1.15f,
            DispersionPx: 0.45f,
            ReflectionStrength: (float)SliderReflection.Value,
            TintOpacity: ChkDarkTheme.IsChecked == true ? 0.14f : 0.16f,
            GrainStrength: 0.006f);

        float capW = (float)SliderCapsuleW.Value;
        float capH = 92f;
        float capX = Math.Clamp((float)_capsuleCenterDip.X - capW * 0.5f, 16f, (float)stageW - capW - 16f);
        float capY = Math.Clamp((float)_capsuleCenterDip.Y - capH * 0.5f, 16f, (float)stageH - capH - 16f);

        var tint = ChkDarkTheme.IsChecked == true
            ? new Vector3(0.16f, 0.22f, 0.34f)
            : new Vector3(0.95f, 0.97f, 1.00f);

        // Primary movable capsule lens
        _elements[0] = new GlassElementDescriptor
        {
            X = capX,
            Y = capY,
            Width = capW,
            Height = capH,
            CornerRadius = capH * 0.5f,
            StretchX = _isDraggingCapsule ? 1.03f : 1.0f,
            SquashY = _isDraggingCapsule ? 0.97f : 1.0f,
            Opacity = 1.0f,
            PressDepth = _isDraggingCapsule ? 0.65f : 0.0f,
            TintRgb = tint,
            Material = mat
        };

        // Secondary circular optical button lens (verifies circular SDF + smaller-element scaling)
        _elements[1] = new GlassElementDescriptor
        {
            X = capX + capW + 24f,
            Y = capY + (capH - 56f) * 0.5f,
            Width = 56f,
            Height = 56f,
            CornerRadius = 28f,
            StretchX = 1.0f,
            SquashY = 1.0f,
            Opacity = (capX + capW + 84f < stageW) ? 1.0f : 0.0f,
            PressDepth = 0.0f,
            TintRgb = tint,
            Material = mat with
            {
                EdgeWidthDip = MathF.Min(mat.EdgeWidthDip, 9.5f),
                MaxRefractionOffsetDip = MathF.Min(mat.MaxRefractionOffsetDip, 6.5f)
            }
        };

        var scene = new SceneRenderParameters
        {
            WidthDip = (float)stageW,
            HeightDip = (float)stageH,
            TimeSec = (float)_simTimeSec,
            IsDebugScene = true,
            IsDarkTheme = ChkDarkTheme.IsChecked == true,
            Patch0 = new SceneBackingPatch { CornerRadius = -1f },
            Patch1 = new SceneBackingPatch { CornerRadius = -1f },
            Patch2 = new SceneBackingPatch { CornerRadius = -1f },
            Patch3 = new SceneBackingPatch { CornerRadius = -1f }
        };

        GlassViewport.RenderFrame(in scene, _elements);

        double instFps = 1.0 / Math.Max(0.001, dt);
        _smoothedFps = _smoothedFps * 0.90 + instFps * 0.10;
        _smoothedFrameMs = _smoothedFrameMs * 0.85 + GlassViewport.Renderer.LastFrameMs * 0.15;

        if (++_hudUpdateCounter >= 8)
        {
            _hudUpdateCounter = 0;
            var dpi = VisualTreeHelper.GetDpi(this);
            TxtBackend.Text = $"Backend: {GlassViewport.Renderer.Quality.BackendDescription}";
            TxtTelemetry.Text = $"GPU Submit: {_smoothedFrameMs:F2} ms • {_smoothedFps:F0} FPS • DPI: {(int)Math.Round(dpi.DpiScaleX * 100)}%";
        }
    }

    /// <summary>
    /// Renders crisp reference typography ONCE (on resize or theme change — never per frame) into a
    /// premultiplied BGRA texture uploaded to the GPU scene so the Liquid Glass lens refracts real text!
    /// </summary>
    private void UploadCrispTextOverlay(double widthDip, double heightDip, bool isDark)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        int pxW = Math.Clamp((int)Math.Round(widthDip * dpi.DpiScaleX), 64, 2048);
        int pxH = Math.Clamp((int)Math.Round(heightDip * dpi.DpiScaleY), 64, 2048);

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var tf = new Typeface(new FontFamily("SF Pro Display, Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            var textBrush = new SolidColorBrush(isDark ? Color.FromArgb(0xE0, 0xF5, 0xF7, 0xFA) : Color.FromArgb(0xE0, 0x16, 0x18, 0x20));

            string[] lines =
            [
                "AERIS LIQUID GLASS • REAL SNELL REFRACTION",
                "ABCDEFGHIJKLMNOPQRSTUVWXYZ  0123456789",
                "STRAIGHT LINES BEND ALONG SDF GLASS BEVEL",
                "DISABLE BLUR TO VERIFY TRUE OPTICAL LENS",
                "AIRPODS PRO • NOISE CANCELLATION • ADAPTIVE"
            ];

            double startY = heightDip * 0.28;
            for (int i = 0; i < lines.Length; i++)
            {
                var ft = new FormattedText(
                    lines[i],
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    tf,
                    i == 0 ? 20.0 : 15.5,
                    textBrush,
                    dpi.PixelsPerDip);

                double x = (widthDip - ft.Width) * 0.5;
                dc.DrawText(ft, new Point(x, startY + i * 54.0));
            }
        }

        var rtb = new RenderTargetBitmap(pxW, pxH, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        rtb.Render(dv);

        byte[] bgra = new byte[pxW * pxH * 4];
        rtb.CopyPixels(bgra, pxW * 4, 0);
        GlassViewport.Renderer.UploadOverlayBgra(pxW, pxH, bgra);
    }

    /// <summary>
    /// Saves quantitative & visual verification PNGs for Blur OFF + Refraction ON, Refraction OFF + Blur ON,
    /// Surface Normals, and UV Displacement modes, plus measures pixel displacement of the vertical test bar.
    /// </summary>
    public static string RunAutomatedVerificationSuite(string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        var win = new GlassDebugWindow
        {
            ShowInTaskbar = false,
            Left = -2000,
            Top = 100
        };
        win.Show();
        win.UpdateLayout();
        win.GlassViewport.EnsureInitialized();

        // Freeze animated grid at t=0 so straight vertical bars are at exact deterministic X coordinates
        win.ChkAnimateGrid.IsChecked = false;
        win._simTimeSec = 0.0;
        double stageW = win.StageHost.ActualWidth > 40 ? win.StageHost.ActualWidth : 660.0;
        double stageH = win.StageHost.ActualHeight > 40 ? win.StageHost.ActualHeight : 560.0;
        win._capsuleCenterDip = new Point(stageW * 0.5, stageH * 0.5);
        win.UploadCrispTextOverlay(stageW, stageH, true);

        byte[]? RenderAndCapture(string fileName, bool refract, bool blur, GlassDebugViewMode mode, out int capW, out int capH)
        {
            win.ChkRefraction.IsChecked = refract;
            win.ChkBlur.IsChecked = blur;
            win.GlassViewport.Renderer.EnableRefraction = refract;
            win.GlassViewport.Renderer.EnableBlur = blur;
            win.GlassViewport.Renderer.DebugViewMode = mode;
            win.OnRenderFrame(win, EventArgs.Empty);

            byte[]? pixels = win.GlassViewport.Renderer.CaptureOutputBgraForDiagnosticProof(out capW, out capH);
            if (pixels is not null && capW > 0 && capH > 0)
            {
                var bmp = BitmapSource.Create(capW, capH, 96, 96, PixelFormats.Pbgra32, null, pixels, capW * 4);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(bmp));
                using var fs = File.Create(Path.Combine(outputDir, fileName));
                enc.Save(fs);
            }
            return pixels;
        }

        // Warm-up frames for accurate steady-state GPU submit timing
        for (int w = 0; w < 5; w++)
            win.OnRenderFrame(win, EventArgs.Empty);

        var pBlurOff = RenderAndCapture("debug_01_blur_off_refraction_on.png", refract: true, blur: false, GlassDebugViewMode.Glass, out int pxW, out int pxH);
        var pRefractOff = RenderAndCapture("debug_02_refraction_off_blur_on.png", refract: false, blur: true, GlassDebugViewMode.Glass, out _, out _);
        var pFull = RenderAndCapture("debug_03_full_liquid_glass.png", refract: true, blur: true, GlassDebugViewMode.Glass, out _, out _);
        RenderAndCapture("debug_04_surface_normals.png", refract: true, blur: false, GlassDebugViewMode.Normals, out _, out _);
        var pDisp = RenderAndCapture("debug_05_uv_displacement.png", refract: true, blur: false, GlassDebugViewMode.Displacement, out _, out _);

        // Baseline with BOTH Refraction OFF and Blur OFF (identical lighting/reflections, zero UV bending)
        win.GlassViewport.Renderer.EnableRefraction = false;
        win.GlassViewport.Renderer.EnableBlur = false;
        win.GlassViewport.Renderer.DebugViewMode = GlassDebugViewMode.Glass;
        win.OnRenderFrame(win, EventArgs.Empty);
        var pBaselineNoRefractNoBlur = win.GlassViewport.Renderer.CaptureOutputBgraForDiagnosticProof(out _, out _);

        // Quantitative proof of real optical pixel bending when Blur is OFF:
        // 1) Pure refraction delta: Blur OFF + Refraction ON vs Blur OFF + Refraction OFF (identical specular/rim)
        // 2) Blur-OFF/Refract-ON vs Refract-OFF/Blur-ON visual divergence
        // 3) Peak horizontal pixel shift of the vertical Apple Green stripe (x = cx - 56 DIP) inside the capsule bevel
        double meanDiffBlurOffVsRefractOff = 0.0;
        double meanPureRefractionDelta = 0.0;
        double maxBevelStripeBendPx = 0.0;
        double maxDispVectorSignal = 0.0;
        if (pBlurOff is not null && pRefractOff is not null && pBaselineNoRefractNoBlur is not null && pDisp is not null && pxW > 100 && pxH > 100)
        {
            var dpi = VisualTreeHelper.GetDpi(win.StageHost);
            double scaleX = pxW / Math.Max(1.0, stageW);
            int cx = pxW / 2;
            int cy = pxH / 2;
            int halfW = (int)Math.Round(110.0 * scaleX);
            int halfH = (int)Math.Round(46.0 * scaleX);
            long diffBlurVsRefract = 0;
            long diffPureRefract = 0;
            long count = 0;

            for (int y = cy - halfH; y <= cy + halfH; y++)
            {
                for (int x = cx - halfW; x <= cx + halfW; x++)
                {
                    int idx = (y * pxW + x) * 4;
                    diffBlurVsRefract += Math.Abs(pBlurOff[idx] - pRefractOff[idx])
                                       + Math.Abs(pBlurOff[idx + 1] - pRefractOff[idx + 1])
                                       + Math.Abs(pBlurOff[idx + 2] - pRefractOff[idx + 2]);
                    diffPureRefract += Math.Abs(pBlurOff[idx] - pBaselineNoRefractNoBlur[idx])
                                     + Math.Abs(pBlurOff[idx + 1] - pBaselineNoRefractNoBlur[idx + 1])
                                     + Math.Abs(pBlurOff[idx + 2] - pBaselineNoRefractNoBlur[idx + 2]);
                    count += 3;

                    double dxSig = Math.Abs(pDisp[idx + 2] - 128.0) / 127.0;
                    double dySig = Math.Abs(pDisp[idx + 1] - 128.0) / 127.0;
                    double mag = Math.Sqrt(dxSig * dxSig + dySig * dySig);
                    if (mag > maxDispVectorSignal) maxDispVectorSignal = mag;
                }
            }
            meanDiffBlurOffVsRefractOff = count > 0 ? (double)diffBlurVsRefract / count : 0.0;
            meanPureRefractionDelta = count > 0 ? (double)diffPureRefract / count : 0.0;

            // Measure horizontal centroid of the Apple Green vertical stripe (x = cx - 56 DIP)
            // directly comparing Blur-OFF/Refract-ON vs Blur-OFF/Refract-OFF at every row inside the capsule!
            int greenApproxX = cx - (int)Math.Round(56.0 * scaleX);
            double FindGreenCentroidX(byte[] buf, int rowY)
            {
                double wSum = 0, xSum = 0;
                int x0 = Math.Max(0, greenApproxX - (int)Math.Round(22.0 * scaleX));
                int x1 = Math.Min(pxW - 1, greenApproxX + (int)Math.Round(22.0 * scaleX));
                for (int x = x0; x <= x1; x++)
                {
                    int idx = (rowY * pxW + x) * 4;
                    int b = buf[idx], g = buf[idx + 1], r = buf[idx + 2];
                    int excess = g - Math.Max(r, b);
                    if (excess > 40)
                    {
                        wSum += excess;
                        xSum += x * excess;
                    }
                }
                return wSum > 0 ? xSum / wSum : greenApproxX;
            }

            for (int y = cy - halfH + 3; y <= cy + halfH - 3; y++)
            {
                double refractedX = FindGreenCentroidX(pBlurOff, y);
                double unrefractedX = FindGreenCentroidX(pBaselineNoRefractNoBlur, y);
                double shift = Math.Abs(refractedX - unrefractedX);
                if (shift > maxBevelStripeBendPx) maxBevelStripeBendPx = shift;
            }
            _ = dpi;
        }

        // Benchmark 30 steady-state frames in --glass-debug
        win.GlassViewport.Renderer.EnableRefraction = true;
        win.GlassViewport.Renderer.EnableBlur = true;
        win.GlassViewport.Renderer.DebugViewMode = GlassDebugViewMode.Glass;
        double totalMs = 0;
        const int benchFrames = 30;
        for (int i = 0; i < benchFrames; i++)
        {
            win.OnRenderFrame(win, EventArgs.Empty);
            totalMs += win.GlassViewport.Renderer.LastFrameMs;
        }
        double avgMs = totalMs / benchFrames;

        // Also capture & benchmark real MainWindow with all Liquid Glass elements + 4 ListeningModeVisualizer modes!
        double mainAvgMs = 0;
        int mainPxW = 0, mainPxH = 0;
        try
        {
            using var demoMgr = new Aeris.Windows.Services.AirPodsManager(isDemoMode: true);
            demoMgr.Settings.BackgroundStyle = "aurora-blue"; // Sapphire theme so refraction & aura are rich
            demoMgr.Settings.EnableTransparency = false;
            var mainWin = new MainWindow(demoMgr, () => null, () => { })
            {
                ShowInTaskbar = false,
                Left = -2000,
                Top = 100
            };
            mainWin.SetAllowRealClose();
            mainWin.HideDemoChromeForPreview();
            mainWin.Show();
            (mainAvgMs, mainPxW, mainPxH) = mainWin.CaptureMainWindowLiquidGlassProof(outputDir);
            mainWin.Close();
        }
        catch { }

        string summary =
            $"Backend={win.GlassViewport.Renderer.Quality.BackendDescription}\n" +
            $"DebugStage={stageW:F0}x{stageH:F0} DIP ({pxW}x{pxH} px) | DebugAvgGpuSubmitMs={avgMs:F3} ms\n" +
            $"MainWindow={mainPxW}x{mainPxH} px | MainWindowAvgGpuSubmitMs={mainAvgMs:F3} ms\n" +
            $"BlurOFF_PureRefractionPixelDelta={meanPureRefractionDelta:F2}/255 | BlurOFF_MaxVerticalStripeBendPx={maxBevelStripeBendPx:F2} px\n" +
            $"BlurOFF_vs_RefractOFF_PixelDelta={meanDiffBlurOffVsRefractOff:F2}/255 | PeakUvDispSignal={maxDispVectorSignal:F2} | FullCaptured={(pFull is not null)}";
        win.Close();
        return summary;
    }

    private void OnStageMouseMove(object sender, MouseEventArgs e)
    {
        Point pos = e.GetPosition(StageHost);
        GlassViewport.Lighting.OnPointerMove(pos);
        if (_isDraggingCapsule)
        {
            _capsuleCenterDip = pos - _dragOffset;
        }
    }

    private void OnStageMouseLeave(object sender, MouseEventArgs e)
    {
        GlassViewport.Lighting.OnPointerLeave();
    }

    private void OnStageMouseDown(object sender, MouseButtonEventArgs e)
    {
        Point pos = e.GetPosition(StageHost);
        _isDraggingCapsule = true;
        _dragOffset = pos - _capsuleCenterDip;
        StageHost.CaptureMouse();
    }

    private void OnStageMouseUp(object sender, MouseButtonEventArgs e)
    {
        _isDraggingCapsule = false;
        if (StageHost.IsMouseCaptured) StageHost.ReleaseMouseCapture();
    }

    private void OnStageMouseWheel(object sender, MouseWheelEventArgs e)
    {
        SliderCapsuleW.Value = Math.Clamp(SliderCapsuleW.Value + (e.Delta > 0 ? 14 : -14), SliderCapsuleW.Minimum, SliderCapsuleW.Maximum);
    }

    private void OnToggleChanged(object sender, RoutedEventArgs e)
    {
        if (GlassViewport is null || ChkRefraction is null || ChkBlur is null) return;
        GlassViewport.Renderer.EnableRefraction = ChkRefraction.IsChecked == true;
        GlassViewport.Renderer.EnableBlur = ChkBlur.IsChecked == true;
    }

    private void OnThemeChanged(object sender, RoutedEventArgs e) => _overlayDirty = true;

    private void OnQuickBlurOffClick(object sender, RoutedEventArgs e)
    {
        ChkBlur.IsChecked = false;
        ChkRefraction.IsChecked = true;
        ComboViewMode.SelectedIndex = 0;
    }

    private void OnQuickRefractOffClick(object sender, RoutedEventArgs e)
    {
        ChkBlur.IsChecked = true;
        ChkRefraction.IsChecked = false;
        ComboViewMode.SelectedIndex = 0;
    }

    private void OnViewModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (GlassViewport is null || ComboViewMode is null) return;
        GlassViewport.Renderer.DebugViewMode = ComboViewMode.SelectedIndex switch
        {
            1 => GlassDebugViewMode.Normals,
            2 => GlassDebugViewMode.Displacement,
            _ => GlassDebugViewMode.Glass
        };
    }

    private void OnParamChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (LblIor is null || LblEdgeWidth is null || LblMaxOffset is null || LblReflection is null || LblRoughness is null || LblCapsuleW is null) return;
        if (SliderIor is null || SliderEdgeWidth is null || SliderMaxOffset is null || SliderReflection is null || SliderRoughness is null || SliderCapsuleW is null) return;
        LblIor.Text = $"IOR: {SliderIor.Value:F2}";
        LblEdgeWidth.Text = $"Edge Thickness: {SliderEdgeWidth.Value:F1} DIP";
        LblMaxOffset.Text = $"Max Refraction Offset: {SliderMaxOffset.Value:F1} DIP";
        LblReflection.Text = $"Reflection Strength: {SliderReflection.Value:F2}";
        LblRoughness.Text = $"Surface Roughness: {SliderRoughness.Value:F2}";
        LblCapsuleW.Text = $"Capsule Width: {SliderCapsuleW.Value:F0} DIP";
    }

    private void OnResetClick(object sender, RoutedEventArgs e)
    {
        ChkRefraction.IsChecked = true;
        ChkBlur.IsChecked = true;
        ComboViewMode.SelectedIndex = 0;
        SliderIor.Value = 1.46;
        SliderEdgeWidth.Value = 13.0;
        SliderMaxOffset.Value = 9.0;
        SliderReflection.Value = 1.0;
        SliderRoughness.Value = 0.14;
        SliderCapsuleW.Value = 220;
    }
}
