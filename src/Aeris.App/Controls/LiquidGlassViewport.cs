using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Aeris.App.Rendering;

namespace Aeris.App.Controls;

/// <summary>
/// WPF GPU viewport hosting our Direct3D 11 + D3D9Ex shared-surface GlassRenderer inside a D3DImage.
/// Handles DPI changes (100/125/150/200%), viewport resizes, and automatic device-lost recovery
/// without ever reallocating textures per frame or touching CPU readbacks.
/// </summary>
public sealed class LiquidGlassViewport : Image, IDisposable
{
    private readonly D3DImage _d3dImage = new();
    private readonly GlassRenderer _renderer = new();
    private IntPtr _boundSurface9;
    private bool _isAttached;
    private bool _disposed;

    public GlassRenderer Renderer => _renderer;
    public GlassLightingController Lighting { get; } = new();
    public bool IsHardwareActive => _renderer.IsInitialized && _renderer.Quality.ActiveQuality != GlassQualityLevel.Fallback;
    public event EventHandler? FrontBufferRestored;

    public LiquidGlassViewport()
    {
        Stretch = Stretch.Fill;
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;
        Source = _d3dImage;

        _d3dImage.IsFrontBufferAvailableChanged += OnFrontBufferAvailableChanged;
        Loaded += (_, _) => EnsureInitialized();
        Unloaded += (_, _) => DetachBackBuffer();
    }

    public bool EnsureInitialized()
    {
        if (_disposed) return false;
        if (!_renderer.IsInitialized)
        {
            _renderer.Initialize();
        }
        return _renderer.IsInitialized;
    }

    /// <summary>
    /// Renders one GPU frame into the shared D3D11/D3D9Ex surface and notifies WPF D3DImage.
    /// Returns false if running in Fallback mode or front buffer is unavailable.
    /// </summary>
    public bool RenderFrame(in SceneRenderParameters scene, ReadOnlySpan<GlassElementDescriptor> elements)
    {
        if (_disposed || !IsVisible) return false;
        if (!_d3dImage.IsFrontBufferAvailable) return false;
        if (!EnsureInitialized()) return false;

        if (!_renderer.CheckDeviceHealthy())
        {
            DetachBackBuffer();
            if (!_renderer.RecoverAfterDeviceLost())
                return false;
        }

        double widthDip = ActualWidth > 4 ? ActualWidth : scene.WidthDip;
        double heightDip = ActualHeight > 4 ? ActualHeight : scene.HeightDip;
        if (widthDip < 4 || heightDip < 4) return false;

        var dpi = VisualTreeHelper.GetDpi(this);
        int pxW = Math.Clamp((int)Math.Round(widthDip * dpi.DpiScaleX), 16, 4096);
        int pxH = Math.Clamp((int)Math.Round(heightDip * dpi.DpiScaleY), 16, 4096);

        if (!_renderer.EnsureTargets(pxW, pxH))
            return false;

        bool rendered = _renderer.RenderFrame(in scene, elements, Lighting, presentImmediately: false);
        if (!rendered) return false;

        IntPtr surf = _renderer.SharedBackBufferSurface9;
        if (surf == IntPtr.Zero) return false;

        _d3dImage.Lock();
        try
        {
            // Atomically blit the finished offscreen frame into the shared D3D9Ex surface while D3DImage is locked
            _renderer.PresentToSharedOutput();
            if (!_isAttached || _boundSurface9 != surf || _d3dImage.PixelWidth != pxW || _d3dImage.PixelHeight != pxH)
            {
                _d3dImage.SetBackBuffer(D3DResourceType.IDirect3DSurface9, surf, enableSoftwareFallback: true);
                _boundSurface9 = surf;
                _isAttached = true;
            }
            if (_d3dImage.PixelWidth > 0 && _d3dImage.PixelHeight > 0)
            {
                _d3dImage.AddDirtyRect(new Int32Rect(0, 0, _d3dImage.PixelWidth, _d3dImage.PixelHeight));
            }
            else
            {
                _isAttached = false;
                return false;
            }
        }
        finally
        {
            _d3dImage.Unlock();
        }

        return true;
    }

    public void ForceRebindBackBuffer()
    {
        _isAttached = false;
        _boundSurface9 = IntPtr.Zero;
    }

    /// <summary>
    /// Renders directly into the D3D11 offscreen OutputRT for headless/offscreen docs capture,
    /// bypassing the D3D9Ex front-buffer check that returns false when a window is offscreen.
    /// </summary>
    internal bool RenderOffscreenForDocs(in SceneRenderParameters scene, ReadOnlySpan<GlassElementDescriptor> elements)
    {
        if (_disposed) return false;
        if (!EnsureInitialized()) return false;

        double widthDip = ActualWidth > 4 ? ActualWidth : scene.WidthDip;
        double heightDip = ActualHeight > 4 ? ActualHeight : scene.HeightDip;
        if (widthDip < 4 || heightDip < 4) return false;

        var dpi = VisualTreeHelper.GetDpi(this);
        int pxW = Math.Clamp((int)Math.Round(widthDip * dpi.DpiScaleX), 16, 4096);
        int pxH = Math.Clamp((int)Math.Round(heightDip * dpi.DpiScaleY), 16, 4096);

        if (!_renderer.EnsureTargets(pxW, pxH))
            return false;

        return _renderer.RenderFrame(in scene, elements, Lighting, presentImmediately: true);
    }

    private void OnFrontBufferAvailableChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!_d3dImage.IsFrontBufferAvailable)
        {
            DetachBackBuffer();
        }
        else
        {
            ForceRebindBackBuffer();
            FrontBufferRestored?.Invoke(this, EventArgs.Empty);
        }
    }

    private void DetachBackBuffer()
    {
        if (!_isAttached) return;
        _d3dImage.Lock();
        try
        {
            _d3dImage.SetBackBuffer(D3DResourceType.IDirect3DSurface9, IntPtr.Zero);
            _boundSurface9 = IntPtr.Zero;
            _isAttached = false;
        }
        finally
        {
            _d3dImage.Unlock();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _d3dImage.IsFrontBufferAvailableChanged -= OnFrontBufferAvailableChanged;
        DetachBackBuffer();
        _renderer.Dispose();
    }
}
