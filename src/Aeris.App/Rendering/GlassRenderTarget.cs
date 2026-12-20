using System;

namespace Aeris.App.Rendering;

/// <summary>
/// Reusable GPU-resident D3D11 RenderTarget + ShaderResourceView, with optional
/// zero-copy D3D9Ex shared surface for direct presentation into WPF D3DImage.
/// Reallocated ONLY on viewport resize or device-lost recovery — never per frame.
/// </summary>
internal sealed unsafe class GlassRenderTarget : IDisposable
{
    public IntPtr Texture11;
    public IntPtr Rtv11;
    public IntPtr Srv11;
    public IntPtr Texture9;
    public IntPtr Surface9;
    public int Width { get; private set; }
    public int Height { get; private set; }
    public bool IsSharedWithD3D9 { get; private set; }

    public bool EnsureSize(
        IntPtr device11,
        IntPtr device9Ex,
        int width,
        int height,
        bool shareWithD3D9)
    {
        width = Math.Max(4, width);
        height = Math.Max(4, height);

        if (Texture11 != IntPtr.Zero &&
            Width == width &&
            Height == height &&
            IsSharedWithD3D9 == shareWithD3D9)
        {
            return true;
        }

        Release();

        var desc = new NativeD3D.D3D11_TEXTURE2D_DESC
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = NativeD3D.DXGI_FORMAT_B8G8R8A8_UNORM,
            SampleDesc = new NativeD3D.DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = NativeD3D.D3D11_USAGE_DEFAULT,
            BindFlags = NativeD3D.D3D11_BIND_RENDER_TARGET | NativeD3D.D3D11_BIND_SHADER_RESOURCE,
            CPUAccessFlags = 0,
            MiscFlags = shareWithD3D9 ? NativeD3D.D3D11_RESOURCE_MISC_SHARED : 0u
        };

        if (NativeD3D.CreateTexture2D(device11, desc, null, out Texture11) != 0 || Texture11 == IntPtr.Zero)
        {
            Release();
            return false;
        }

        if (NativeD3D.CreateRenderTargetView(device11, Texture11, out Rtv11) != 0 ||
            NativeD3D.CreateShaderResourceView(device11, Texture11, out Srv11) != 0)
        {
            Release();
            return false;
        }

        if (shareWithD3D9)
        {
            if (device9Ex == IntPtr.Zero)
            {
                Release();
                return false;
            }

            if (NativeD3D.QueryInterface(Texture11, NativeD3D.IID_IDXGIResource, out IntPtr dxgiRes) != 0 || dxgiRes == IntPtr.Zero)
            {
                Release();
                return false;
            }

            IntPtr sharedHandle;
            int hrHandle = NativeD3D.GetSharedHandle(dxgiRes, out sharedHandle);
            NativeD3D.SafeRelease(ref dxgiRes);
            if (hrHandle != 0 || sharedHandle == IntPtr.Zero)
            {
                Release();
                return false;
            }

            if (NativeD3D.CreateSharedTexture9(device9Ex, (uint)width, (uint)height, sharedHandle, out Texture9) != 0 || Texture9 == IntPtr.Zero)
            {
                Release();
                return false;
            }

            if (NativeD3D.GetSurfaceLevel9(Texture9, 0, out Surface9) != 0 || Surface9 == IntPtr.Zero)
            {
                Release();
                return false;
            }
        }

        Width = width;
        Height = height;
        IsSharedWithD3D9 = shareWithD3D9;
        return true;
    }

    public void Release()
    {
        NativeD3D.SafeRelease(ref Surface9);
        NativeD3D.SafeRelease(ref Texture9);
        NativeD3D.SafeRelease(ref Srv11);
        NativeD3D.SafeRelease(ref Rtv11);
        NativeD3D.SafeRelease(ref Texture11);
        Width = 0;
        Height = 0;
        IsSharedWithD3D9 = false;
    }

    public void Dispose() => Release();
}
