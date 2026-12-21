using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Aeris.App.Rendering;

/// <summary>
/// Full GPU Direct3D 11 + D3D9Ex Shared Surface Liquid Glass Renderer (HLSL SM5.0).
/// Pipeline per frame (zero CPU readback, zero per-frame allocations, reused render targets):
///   Pass 1: SceneBackground.hlsl -> SceneRT (full resolution BGRA)
///   Pass 2: BlurPass.hlsl H + V  -> BlurTempRT -> BlurredSceneRT (half resolution, only when blur enabled)
///   Pass 3: CopyResource SceneRT -> OutputRT (shared zero-copy with WPF D3DImage)
///   Pass 4: LiquidGlass.hlsl     -> Renders each Liquid Glass lens over OutputRT sampling SceneRT + BlurredSceneRT
///   Sync  : ID3D11DeviceContext::Flush -> WPF D3DImage AddDirtyRect
/// </summary>
public sealed unsafe class GlassRenderer : IDisposable
{
    private IntPtr _device11;
    private IntPtr _context11;
    private IntPtr _d3d9Ex;
    private IntPtr _device9Ex;

    private IntPtr _vsScene;
    private IntPtr _psScene;
    private IntPtr _vsBlur;
    private IntPtr _psBlur;
    private IntPtr _vsGlass;
    private IntPtr _psGlass;

    private IntPtr _cbScene;
    private IntPtr _cbBlur;
    private IntPtr _cbGlass;

    private IntPtr _samplerLinearClamp;
    private IntPtr _rasterNoCull;
    private IntPtr _blendPremulOver;
    private IntPtr _blendOpaque;

    // Static optional overlay texture (e.g. crisp text rendered once in --glass-debug)
    private IntPtr _overlayTex;
    private IntPtr _overlaySrv;
    private int _overlayW;
    private int _overlayH;

    private readonly GlassRenderTarget _sceneRt = new();
    private readonly GlassRenderTarget _blurTempRt = new();
    private readonly GlassRenderTarget _blurredRt = new();
    private readonly GlassRenderTarget _compositeRt = new();
    private readonly GlassRenderTarget _outputRt = new();

    private bool _isHardwareAdapter;
    private bool _disposed;

    public GlassQualityManager Quality { get; } = new();
    public bool IsInitialized { get; private set; }
    public IntPtr SharedBackBufferSurface9 => _outputRt.Surface9;
    public int PixelWidth => _outputRt.Width;
    public int PixelHeight => _outputRt.Height;
    public double LastFrameMs { get; private set; }
    public string LastInitError { get; private set; } = string.Empty;

    public bool EnableRefraction { get; set; } = true;
    public bool EnableBlur { get; set; } = true;
    public GlassDebugViewMode DebugViewMode { get; set; } = GlassDebugViewMode.Glass;

    public bool Initialize()
    {
        if (IsInitialized) return true;
        if (_disposed) return false;

        try
        {
            uint* featureLevels = stackalloc uint[2];
            featureLevels[0] = 0xB000; // D3D_FEATURE_LEVEL_11_0
            featureLevels[1] = 0xA100; // D3D_FEATURE_LEVEL_10_1

            int hr = NativeD3D.D3D11CreateDevice(
                IntPtr.Zero,
                NativeD3D.D3D_DRIVER_TYPE_HARDWARE,
                IntPtr.Zero,
                NativeD3D.D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                featureLevels,
                2,
                NativeD3D.D3D11_SDK_VERSION,
                out _device11,
                out _,
                out _context11);

            _isHardwareAdapter = hr == 0 && _device11 != IntPtr.Zero;

            if (!_isHardwareAdapter)
            {
                hr = NativeD3D.D3D11CreateDevice(
                    IntPtr.Zero,
                    NativeD3D.D3D_DRIVER_TYPE_WARP,
                    IntPtr.Zero,
                    NativeD3D.D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                    featureLevels,
                    2,
                    NativeD3D.D3D11_SDK_VERSION,
                    out _device11,
                    out _,
                    out _context11);
            }

            if (hr != 0 || _device11 == IntPtr.Zero || _context11 == IntPtr.Zero)
            {
                LastInitError = $"D3D11CreateDevice failed (0x{hr:X8})";
                Quality.ConfigureFromHardware(false, false);
                ReleaseAll();
                return false;
            }

            // Create D3D9Ex device strictly for zero-copy shared surface interop with WPF D3DImage
            hr = NativeD3D.Direct3DCreate9Ex(NativeD3D.D3D_SDK_VERSION, out _d3d9Ex);
            if (hr != 0 || _d3d9Ex == IntPtr.Zero)
            {
                LastInitError = $"Direct3DCreate9Ex failed (0x{hr:X8})";
                Quality.ConfigureFromHardware(false, false);
                ReleaseAll();
                return false;
            }

            var pp = new NativeD3D.D3DPRESENT_PARAMETERS
            {
                Windowed = 1,
                SwapEffect = NativeD3D.D3DSWAPEFFECT_DISCARD,
                hDeviceWindow = NativeD3D.GetDesktopWindow(),
                BackBufferWidth = 1,
                BackBufferHeight = 1,
                BackBufferFormat = NativeD3D.D3DFMT_UNKNOWN,
                BackBufferCount = 1
            };

            uint flags = NativeD3D.D3DCREATE_HARDWARE_VERTEXPROCESSING
                       | NativeD3D.D3DCREATE_MULTITHREADED
                       | NativeD3D.D3DCREATE_FPU_PRESERVE;

            hr = NativeD3D.CreateDeviceEx(_d3d9Ex, 0, NativeD3D.D3DDEVTYPE_HAL, pp.hDeviceWindow, flags, ref pp, out _device9Ex);
            if (hr != 0 || _device9Ex == IntPtr.Zero)
            {
                LastInitError = $"IDirect3D9Ex::CreateDeviceEx failed (0x{hr:X8})";
                Quality.ConfigureFromHardware(false, false);
                ReleaseAll();
                return false;
            }

            if (!CreateShadersAndStates())
            {
                Quality.ConfigureFromHardware(false, false);
                ReleaseAll();
                return false;
            }

            // Initialize a 1x1 transparent dummy overlay texture so t0 in SceneBackground is always valid
            UploadOverlayBgra(1, 1, [0, 0, 0, 0]);

            IsInitialized = true;
            LastInitError = string.Empty;
            Quality.ConfigureFromHardware(true, _isHardwareAdapter);
            return true;
        }
        catch (Exception ex)
        {
            LastInitError = ex.Message;
            Quality.ConfigureFromHardware(false, false);
            ReleaseAll();
            return false;
        }
    }

    public bool EnsureTargets(int pixelWidth, int pixelHeight)
    {
        if (!IsInitialized) return false;

        pixelWidth = Math.Clamp(pixelWidth, 16, 4096);
        pixelHeight = Math.Clamp(pixelHeight, 16, 4096);

        float blurScale = Quality.BlurResolutionScale;
        int blurW = Math.Max(8, (int)MathF.Round(pixelWidth * blurScale));
        int blurH = Math.Max(8, (int)MathF.Round(pixelHeight * blurScale));

        bool ok = _sceneRt.EnsureSize(_device11, IntPtr.Zero, pixelWidth, pixelHeight, shareWithD3D9: false)
               && _blurTempRt.EnsureSize(_device11, IntPtr.Zero, blurW, blurH, shareWithD3D9: false)
               && _blurredRt.EnsureSize(_device11, IntPtr.Zero, blurW, blurH, shareWithD3D9: false)
               && _compositeRt.EnsureSize(_device11, IntPtr.Zero, pixelWidth, pixelHeight, shareWithD3D9: false)
               && _outputRt.EnsureSize(_device11, _device9Ex, pixelWidth, pixelHeight, shareWithD3D9: true);

        return ok;
    }

    public bool CheckDeviceHealthy()
    {
        if (!IsInitialized || _device11 == IntPtr.Zero) return false;
        return NativeD3D.GetDeviceRemovedReason(_device11) == 0;
    }

    public bool RecoverAfterDeviceLost()
    {
        ReleaseAll();
        IsInitialized = false;
        return Initialize();
    }

    /// <summary>
    /// Uploads a static premultiplied BGRA overlay texture (used in --glass-debug for crisp text behind the glass lens).
    /// Called ONLY on resize/theme change, NEVER per frame.
    /// </summary>
    public void UploadOverlayBgra(int width, int height, ReadOnlySpan<byte> premultipliedBgra)
    {
        if (_device11 == IntPtr.Zero || width <= 0 || height <= 0) return;
        if (premultipliedBgra.Length < width * height * 4) return;

        if (_overlayTex != IntPtr.Zero && _overlayW == width && _overlayH == height)
        {
            fixed (byte* pData = premultipliedBgra)
            {
                NativeD3D.UpdateSubresource(_context11, _overlayTex, 0, (IntPtr)pData, (uint)(width * 4), 0);
            }
            return;
        }

        NativeD3D.SafeRelease(ref _overlaySrv);
        NativeD3D.SafeRelease(ref _overlayTex);

        var desc = new NativeD3D.D3D11_TEXTURE2D_DESC
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = NativeD3D.DXGI_FORMAT_B8G8R8A8_UNORM,
            SampleDesc = new NativeD3D.DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = NativeD3D.D3D11_USAGE_DEFAULT,
            BindFlags = NativeD3D.D3D11_BIND_SHADER_RESOURCE,
            CPUAccessFlags = 0,
            MiscFlags = 0
        };

        fixed (byte* pData = premultipliedBgra)
        {
            var init = new NativeD3D.D3D11_SUBRESOURCE_DATA
            {
                pSysMem = (IntPtr)pData,
                SysMemPitch = (uint)(width * 4),
                SysMemSlicePitch = 0
            };

            if (NativeD3D.CreateTexture2D(_device11, desc, &init, out _overlayTex) == 0 && _overlayTex != IntPtr.Zero)
            {
                NativeD3D.CreateShaderResourceView(_device11, _overlayTex, out _overlaySrv);
                _overlayW = width;
                _overlayH = height;
            }
        }
    }

    /// <summary>
    /// Executes the full multi-pass GPU pipeline into OutputRT (zero allocations).
    /// </summary>
    public bool RenderFrame(
        in SceneRenderParameters scene,
        ReadOnlySpan<GlassElementDescriptor> elements,
        GlassLightingController lighting,
        bool presentImmediately = true)
    {
        if (!IsInitialized || _outputRt.Texture11 == IntPtr.Zero)
            return false;

        long startTicks = Stopwatch.GetTimestamp();

        float wDip = MathF.Max(1f, scene.WidthDip);
        float hDip = MathF.Max(1f, scene.HeightDip);
        float wPx = _outputRt.Width;
        float hPx = _outputRt.Height;

        // Shared pipeline setup
        NativeD3D.IASetInputLayout(_context11, IntPtr.Zero);
        NativeD3D.IASetPrimitiveTopology(_context11, NativeD3D.D3D11_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP);
        NativeD3D.RSSetState(_context11, _rasterNoCull);
        NativeD3D.PSSetSamplers(_context11, 0, _samplerLinearClamp);

        var fullVp = new NativeD3D.D3D11_VIEWPORT { Width = wPx, Height = hPx, MaxDepth = 1f };

        // ============================================================
        // PASS 1: Render Aeris Scene (or Debug Grid+Text) into SceneRT
        // ============================================================
        var sceneCb = new SceneCB
        {
            ViewportTime = new Vector4(wDip, hDip, scene.TimeSec, scene.IsDebugScene ? 1f : 0f),
            BaseTop = scene.BaseTop,
            BaseMid = scene.BaseMid,
            BaseBot = scene.BaseBot,
            Orb1Geom = scene.Orb1Geom,
            Orb1Color = new Vector4(scene.Orb1Color, scene.ShowAuraOrbs ? 1f : 0f),
            Orb2Geom = scene.Orb2Geom,
            Orb2Color = new Vector4(scene.Orb2Color, 0f),
            Orb3Geom = scene.Orb3Geom,
            Orb3Color = new Vector4(scene.Orb3Color, 0f),
            ModeState = new Vector4(scene.ListeningModeIndex, scene.ModeAnimElapsedSec, scene.ModeAnimIntensity, scene.ModeAmbientWeight),
            EmitterPos = new Vector4(scene.LeftEmitterDip.X, scene.LeftEmitterDip.Y, scene.RightEmitterDip.X, scene.RightEmitterDip.Y),
            ModeAtmosphere = new Vector4(scene.ModeAtmosphereRgb, scene.IsDarkTheme ? 1f : 0f),
            PatchRect0 = new Vector4(scene.Patch0.X, scene.Patch0.Y, scene.Patch0.Width, scene.Patch0.Height),
            PatchColor0 = new Vector4(scene.Patch0.ColorRgb, scene.Patch0.CornerRadius),
            PatchRect1 = new Vector4(scene.Patch1.X, scene.Patch1.Y, scene.Patch1.Width, scene.Patch1.Height),
            PatchColor1 = new Vector4(scene.Patch1.ColorRgb, scene.Patch1.CornerRadius),
            PatchRect2 = new Vector4(scene.Patch2.X, scene.Patch2.Y, scene.Patch2.Width, scene.Patch2.Height),
            PatchColor2 = new Vector4(scene.Patch2.ColorRgb, scene.Patch2.CornerRadius),
            PatchRect3 = new Vector4(scene.Patch3.X, scene.Patch3.Y, scene.Patch3.Width, scene.Patch3.Height),
            PatchColor3 = new Vector4(scene.Patch3.ColorRgb, scene.Patch3.CornerRadius)
        };
        WriteConstantBuffer(_cbScene, in sceneCb);

        IntPtr* nullSrvs = stackalloc IntPtr[2];
        nullSrvs[0] = IntPtr.Zero;
        nullSrvs[1] = IntPtr.Zero;
        NativeD3D.PSSetShaderResources(_context11, 0, 2, nullSrvs);

        NativeD3D.RSSetViewport(_context11, fullVp);
        NativeD3D.OMSetRenderTargets(_context11, _sceneRt.Rtv11);
        NativeD3D.OMSetBlendState(_context11, _blendOpaque);
        NativeD3D.VSSetShader(_context11, _vsScene);
        NativeD3D.PSSetShader(_context11, _psScene);
        NativeD3D.PSSetConstantBuffers(_context11, 0, _cbScene);

        IntPtr overlaySrv = _overlaySrv;
        NativeD3D.PSSetShaderResources(_context11, 0, 1, &overlaySrv);
        NativeD3D.Draw(_context11, 4, 0);

        // ============================================================
        // PASS 2: Separable Half-Res GPU Blur (only if Blur ON & elements exist)
        // ============================================================
        bool runBlur = EnableBlur && Quality.AllowHalfResBlur && elements.Length > 0;
        if (runBlur)
        {
            var blurVp = new NativeD3D.D3D11_VIEWPORT
            {
                Width = _blurredRt.Width,
                Height = _blurredRt.Height,
                MaxDepth = 1f
            };
            NativeD3D.RSSetViewport(_context11, blurVp);
            NativeD3D.VSSetShader(_context11, _vsBlur);
            NativeD3D.PSSetShader(_context11, _psBlur);
            NativeD3D.PSSetConstantBuffers(_context11, 0, _cbBlur);

            // Horizontal pass: SceneRT -> BlurTempRT
            var blurH = new BlurCB { DirectionAndScale = new Vector4(1.0f / _blurredRt.Width, 0f, 1.35f, 0f) };
            WriteConstantBuffer(_cbBlur, in blurH);
            NativeD3D.OMSetRenderTargets(_context11, _blurTempRt.Rtv11);
            IntPtr sceneSrv = _sceneRt.Srv11;
            NativeD3D.PSSetShaderResources(_context11, 0, 1, &sceneSrv);
            NativeD3D.Draw(_context11, 4, 0);

            // Vertical pass: BlurTempRT -> BlurredSceneRT
            NativeD3D.PSSetShaderResources(_context11, 0, 1, nullSrvs);
            var blurV = new BlurCB { DirectionAndScale = new Vector4(0f, 1.0f / _blurredRt.Height, 1.35f, 0f) };
            WriteConstantBuffer(_cbBlur, in blurV);
            NativeD3D.OMSetRenderTargets(_context11, _blurredRt.Rtv11);
            IntPtr tempSrv = _blurTempRt.Srv11;
            NativeD3D.PSSetShaderResources(_context11, 0, 1, &tempSrv);
            NativeD3D.Draw(_context11, 4, 0);

            NativeD3D.PSSetShaderResources(_context11, 0, 1, nullSrvs);
        }

        // ============================================================
        // PASS 3: Copy SceneRT -> private CompositeRT (never touch shared OutputRT mid-frame!)
        // ============================================================
        NativeD3D.OMSetRenderTargets(_context11, IntPtr.Zero);
        NativeD3D.CopyResource(_context11, _compositeRt.Texture11, _sceneRt.Texture11);

        // ============================================================
        // PASS 4: Render every Liquid Glass lens onto private CompositeRT
        // ============================================================
        if (elements.Length > 0)
        {
            NativeD3D.RSSetViewport(_context11, fullVp);
            NativeD3D.OMSetRenderTargets(_context11, _compositeRt.Rtv11);
            NativeD3D.OMSetBlendState(_context11, _blendPremulOver);
            NativeD3D.VSSetShader(_context11, _vsGlass);
            NativeD3D.PSSetShader(_context11, _psGlass);
            NativeD3D.VSSetConstantBuffers(_context11, 0, _cbGlass);
            NativeD3D.PSSetConstantBuffers(_context11, 0, _cbGlass);

            IntPtr* glassSrvs = stackalloc IntPtr[2];
            glassSrvs[0] = _sceneRt.Srv11;
            glassSrvs[1] = runBlur ? _blurredRt.Srv11 : _sceneRt.Srv11;
            NativeD3D.PSSetShaderResources(_context11, 0, 2, glassSrvs);

            Vector3 ambientSrgb = lighting.GetAmbientSrgb();
            float isDarkF = scene.IsDarkTheme ? 1f : 0f;
            float refractFlag = EnableRefraction ? 1f : 0f;
            float blurFlag = runBlur ? 1f : 0f;
            float debugModeF = (float)DebugViewMode;
            bool allowDisp = Quality.AllowDispersion;

            for (int i = 0; i < elements.Length; i++)
            {
                ref readonly var el = ref elements[i];
                if (el.Opacity <= 0.002f || el.Width < 2f || el.Height < 2f)
                    continue;

                var (cursorNorm, cursorProx) = lighting.EvaluateForElement(in el);
                var mat = el.Material;

                var cb = new GlassElementCB
                {
                    RectDip = new Vector4(el.X, el.Y, el.Width, el.Height),
                    ViewportDip = new Vector4(wDip, hDip, 1f / wDip, 1f / hDip),
                    ViewportPx = new Vector4(wPx, hPx, 1f / wPx, 1f / hPx),
                    OpticalA = new Vector4(el.CornerRadius, mat.EdgeWidthDip, mat.Ior, mat.MaxRefractionOffsetDip),
                    OpticalB = new Vector4(mat.CentralCurvatureDip, mat.Roughness, mat.RimWidthDip, allowDisp ? mat.DispersionPx : 0f),
                    OpticalC = new Vector4(mat.ReflectionStrength, refractFlag, blurFlag, debugModeF),
                    TintColor = new Vector4(el.TintRgb, mat.TintOpacity),
                    AmbientLight = new Vector4(ambientSrgb, isDarkF),
                    CursorState = new Vector4(cursorNorm.X, cursorNorm.Y, cursorProx, el.PressDepth),
                    MotionState = new Vector4(
                        el.StretchX > 0.5f ? el.StretchX : 1f,
                        el.SquashY > 0.5f ? el.SquashY : 1f,
                        el.Opacity,
                        mat.GrainStrength)
                };

                WriteConstantBuffer(_cbGlass, in cb);
                NativeD3D.Draw(_context11, 4, 0);
            }

            NativeD3D.PSSetShaderResources(_context11, 0, 2, nullSrvs);
        }

        NativeD3D.OMSetRenderTargets(_context11, IntPtr.Zero);
        if (presentImmediately)
        {
            PresentToSharedOutput();
        }

        long elapsedTicks = Stopwatch.GetTimestamp() - startTicks;
        LastFrameMs = (elapsedTicks * 1000.0) / Stopwatch.Frequency;
        return true;
    }

    /// <summary>
    /// Atomically copies the fully composited offscreen frame (Scene + all Liquid Glass lenses)
    /// into the shared D3D9Ex surface and flushes D3D11. Called inside WPF D3DImage.Lock() so the
    /// compositor can never sample a half-drawn frame (eliminating mid-frame capsule flicker at 60-240 Hz).
    /// </summary>
    public void PresentToSharedOutput()
    {
        if (!IsInitialized || _compositeRt.Texture11 == IntPtr.Zero || _outputRt.Texture11 == IntPtr.Zero)
            return;
        NativeD3D.CopyResource(_context11, _outputRt.Texture11, _compositeRt.Texture11);
        NativeD3D.Flush(_context11);
    }

    /// <summary>
    /// Diagnostic-only one-shot GPU staging capture used EXCLUSIVELY by the CLI verification harness
    /// (--glass-debug --capture-proof). Never called during normal interactive rendering.
    /// </summary>
    internal byte[]? CaptureOutputBgraForDiagnosticProof(out int width, out int height)
    {
        width = _outputRt.Width;
        height = _outputRt.Height;
        if (!IsInitialized || _outputRt.Texture11 == IntPtr.Zero || width <= 0 || height <= 0)
            return null;

        var desc = new NativeD3D.D3D11_TEXTURE2D_DESC
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = NativeD3D.DXGI_FORMAT_B8G8R8A8_UNORM,
            SampleDesc = new NativeD3D.DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = NativeD3D.D3D11_USAGE_STAGING,
            BindFlags = 0,
            CPUAccessFlags = NativeD3D.D3D11_CPU_ACCESS_READ,
            MiscFlags = 0
        };

        IntPtr staging = IntPtr.Zero;
        if (NativeD3D.CreateTexture2D(_device11, desc, null, out staging) != 0 || staging == IntPtr.Zero)
            return null;

        try
        {
            NativeD3D.CopyResource(_context11, staging, _outputRt.Texture11);
            if (NativeD3D.Map(_context11, staging, 0, NativeD3D.D3D11_MAP_READ, 0, out var mapped) != 0)
                return null;

            try
            {
                int stride = width * 4;
                byte[] pixels = new byte[stride * height];
                byte* srcBase = (byte*)mapped.pData.ToPointer();
                fixed (byte* dstBase = pixels)
                {
                    for (int y = 0; y < height; y++)
                    {
                        Unsafe.CopyBlockUnaligned(dstBase + y * stride, srcBase + y * mapped.RowPitch, (uint)stride);
                    }
                }
                return pixels;
            }
            finally
            {
                NativeD3D.Unmap(_context11, staging, 0);
            }
        }
        finally
        {
            NativeD3D.SafeRelease(ref staging);
        }
    }

    private void WriteConstantBuffer<T>(IntPtr buffer, in T data) where T : unmanaged
    {
        if (NativeD3D.Map(_context11, buffer, 0, NativeD3D.D3D11_MAP_WRITE_DISCARD, 0, out var mapped) == 0)
        {
            Unsafe.CopyBlockUnaligned(mapped.pData.ToPointer(), Unsafe.AsPointer(ref Unsafe.AsRef(in data)), (uint)sizeof(T));
            NativeD3D.Unmap(_context11, buffer, 0);
        }
    }

    private bool CreateShadersAndStates()
    {
        byte[] vsSceneBytes = LoadEmbeddedShader("SceneBackground.vs.cso");
        byte[] psSceneBytes = LoadEmbeddedShader("SceneBackground.ps.cso");
        byte[] vsBlurBytes = LoadEmbeddedShader("BlurPass.vs.cso");
        byte[] psBlurBytes = LoadEmbeddedShader("BlurPass.ps.cso");
        byte[] vsGlassBytes = LoadEmbeddedShader("LiquidGlass.vs.cso");
        byte[] psGlassBytes = LoadEmbeddedShader("LiquidGlass.ps.cso");

        if (NativeD3D.CreateVertexShader(_device11, vsSceneBytes, out _vsScene) != 0 ||
            NativeD3D.CreatePixelShader(_device11, psSceneBytes, out _psScene) != 0 ||
            NativeD3D.CreateVertexShader(_device11, vsBlurBytes, out _vsBlur) != 0 ||
            NativeD3D.CreatePixelShader(_device11, psBlurBytes, out _psBlur) != 0 ||
            NativeD3D.CreateVertexShader(_device11, vsGlassBytes, out _vsGlass) != 0 ||
            NativeD3D.CreatePixelShader(_device11, psGlassBytes, out _psGlass) != 0)
        {
            LastInitError = "Failed to create SM5.0 D3D11 shader objects.";
            return false;
        }

        if (!CreateDynamicConstantBuffer(sizeof(SceneCB), out _cbScene) ||
            !CreateDynamicConstantBuffer(sizeof(BlurCB), out _cbBlur) ||
            !CreateDynamicConstantBuffer(sizeof(GlassElementCB), out _cbGlass))
        {
            LastInitError = "Failed to create D3D11 constant buffers.";
            return false;
        }

        var sampDesc = new NativeD3D.D3D11_SAMPLER_DESC
        {
            Filter = NativeD3D.D3D11_FILTER_MIN_MAG_MIP_LINEAR,
            AddressU = NativeD3D.D3D11_TEXTURE_ADDRESS_CLAMP,
            AddressV = NativeD3D.D3D11_TEXTURE_ADDRESS_CLAMP,
            AddressW = NativeD3D.D3D11_TEXTURE_ADDRESS_CLAMP,
            MaxAnisotropy = 1,
            ComparisonFunc = NativeD3D.D3D11_COMPARISON_NEVER,
            MinLOD = 0,
            MaxLOD = float.MaxValue
        };
        if (NativeD3D.CreateSamplerState(_device11, sampDesc, out _samplerLinearClamp) != 0)
            return false;

        var rsDesc = new NativeD3D.D3D11_RASTERIZER_DESC
        {
            FillMode = NativeD3D.D3D11_FILL_SOLID,
            CullMode = NativeD3D.D3D11_CULL_NONE,
            DepthClipEnable = 1
        };
        if (NativeD3D.CreateRasterizerState(_device11, rsDesc, out _rasterNoCull) != 0)
            return false;

        var blendOver = new NativeD3D.D3D11_BLEND_DESC
        {
            RT0 = new NativeD3D.D3D11_RENDER_TARGET_BLEND_DESC
            {
                BlendEnable = 1,
                SrcBlend = NativeD3D.D3D11_BLEND_ONE,
                DestBlend = NativeD3D.D3D11_BLEND_INV_SRC_ALPHA,
                BlendOp = NativeD3D.D3D11_BLEND_OP_ADD,
                SrcBlendAlpha = NativeD3D.D3D11_BLEND_ONE,
                DestBlendAlpha = NativeD3D.D3D11_BLEND_INV_SRC_ALPHA,
                BlendOpAlpha = NativeD3D.D3D11_BLEND_OP_ADD,
                RenderTargetWriteMask = NativeD3D.D3D11_COLOR_WRITE_ENABLE_ALL
            }
        };
        var blendOpaque = new NativeD3D.D3D11_BLEND_DESC
        {
            RT0 = new NativeD3D.D3D11_RENDER_TARGET_BLEND_DESC
            {
                BlendEnable = 0,
                RenderTargetWriteMask = NativeD3D.D3D11_COLOR_WRITE_ENABLE_ALL
            }
        };

        return NativeD3D.CreateBlendState(_device11, blendOver, out _blendPremulOver) == 0
            && NativeD3D.CreateBlendState(_device11, blendOpaque, out _blendOpaque) == 0;
    }

    private bool CreateDynamicConstantBuffer(int byteSize, out IntPtr buf)
    {
        uint aligned = (uint)((byteSize + 15) & ~15);
        var desc = new NativeD3D.D3D11_BUFFER_DESC
        {
            ByteWidth = aligned,
            Usage = NativeD3D.D3D11_USAGE_DYNAMIC,
            BindFlags = NativeD3D.D3D11_BIND_CONSTANT_BUFFER,
            CPUAccessFlags = NativeD3D.D3D11_CPU_ACCESS_WRITE
        };
        return NativeD3D.CreateBuffer(_device11, desc, out buf) == 0 && buf != IntPtr.Zero;
    }

    private static byte[] LoadEmbeddedShader(string fileName)
    {
        var asm = Assembly.GetExecutingAssembly();
        string? resName = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(fileName, StringComparison.OrdinalIgnoreCase));

        if (resName is null)
            throw new FileNotFoundException($"Embedded HLSL bytecode resource not found: {fileName}");

        using var stream = asm.GetManifestResourceStream(resName)!;
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    private void ReleaseAll()
    {
        _sceneRt.Release();
        _blurTempRt.Release();
        _blurredRt.Release();
        _compositeRt.Release();
        _outputRt.Release();

        NativeD3D.SafeRelease(ref _overlaySrv);
        NativeD3D.SafeRelease(ref _overlayTex);
        NativeD3D.SafeRelease(ref _blendPremulOver);
        NativeD3D.SafeRelease(ref _blendOpaque);
        NativeD3D.SafeRelease(ref _rasterNoCull);
        NativeD3D.SafeRelease(ref _samplerLinearClamp);
        NativeD3D.SafeRelease(ref _cbGlass);
        NativeD3D.SafeRelease(ref _cbBlur);
        NativeD3D.SafeRelease(ref _cbScene);
        NativeD3D.SafeRelease(ref _psGlass);
        NativeD3D.SafeRelease(ref _vsGlass);
        NativeD3D.SafeRelease(ref _psBlur);
        NativeD3D.SafeRelease(ref _vsBlur);
        NativeD3D.SafeRelease(ref _psScene);
        NativeD3D.SafeRelease(ref _vsScene);
        NativeD3D.SafeRelease(ref _device9Ex);
        NativeD3D.SafeRelease(ref _d3d9Ex);
        NativeD3D.SafeRelease(ref _context11);
        NativeD3D.SafeRelease(ref _device11);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        IsInitialized = false;
        ReleaseAll();
    }
}
