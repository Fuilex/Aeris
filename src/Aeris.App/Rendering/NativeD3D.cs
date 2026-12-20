using System.Runtime.InteropServices;

namespace Aeris.App.Rendering;

/// <summary>
/// Minimal, zero-allocation unsafe Direct3D 11 + DXGI + D3D9Ex COM vtable interop
/// for real-time GPU HLSL SM5.0 rendering into WPF D3DImage without any CPU readback.
/// All vtable indices verified directly against Windows SDK 10.0.22621.0 headers.
/// </summary>
internal static unsafe class NativeD3D
{
    public const uint D3D_DRIVER_TYPE_HARDWARE = 1;
    public const uint D3D_DRIVER_TYPE_WARP = 5;
    public const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
    public const uint D3D11_SDK_VERSION = 7;

    public const uint DXGI_FORMAT_B8G8R8A8_UNORM = 87;

    public const uint D3D11_USAGE_DEFAULT = 0;
    public const uint D3D11_USAGE_DYNAMIC = 2;
    public const uint D3D11_USAGE_STAGING = 3;

    public const uint D3D11_BIND_CONSTANT_BUFFER = 0x4;
    public const uint D3D11_BIND_SHADER_RESOURCE = 0x8;
    public const uint D3D11_BIND_RENDER_TARGET = 0x20;

    public const uint D3D11_CPU_ACCESS_WRITE = 0x10000;
    public const uint D3D11_CPU_ACCESS_READ = 0x20000;
    public const uint D3D11_RESOURCE_MISC_SHARED = 0x2;

    public const uint D3D11_MAP_READ = 1;
    public const uint D3D11_MAP_WRITE_DISCARD = 4;
    public const uint D3D11_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP = 5;

    public const uint D3D11_FILTER_MIN_MAG_MIP_LINEAR = 0x15;
    public const uint D3D11_TEXTURE_ADDRESS_CLAMP = 3;
    public const uint D3D11_COMPARISON_NEVER = 1;

    public const uint D3D11_FILL_SOLID = 3;
    public const uint D3D11_CULL_NONE = 1;

    public const uint D3D11_BLEND_ONE = 2;
    public const uint D3D11_BLEND_INV_SRC_ALPHA = 6;
    public const uint D3D11_BLEND_OP_ADD = 1;
    public const byte D3D11_COLOR_WRITE_ENABLE_ALL = 0x0F;

    public const uint D3D_SDK_VERSION = 32;
    public const uint D3DDEVTYPE_HAL = 1;
    public const uint D3DCREATE_HARDWARE_VERTEXPROCESSING = 0x40;
    public const uint D3DCREATE_MULTITHREADED = 0x04;
    public const uint D3DCREATE_FPU_PRESERVE = 0x02;
    public const uint D3DUSAGE_RENDERTARGET = 0x1;
    public const int D3DFMT_A8R8G8B8 = 21;
    public const int D3DFMT_UNKNOWN = 0;
    public const int D3DPOOL_DEFAULT = 0;
    public const uint D3DSWAPEFFECT_DISCARD = 1;

    public static readonly Guid IID_IDXGIResource = new("035f3ab4-482e-4e50-b41f-8a7f8bd8960b");

    [StructLayout(LayoutKind.Sequential)]
    public struct DXGI_SAMPLE_DESC
    {
        public uint Count;
        public uint Quality;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_TEXTURE2D_DESC
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public DXGI_SAMPLE_DESC SampleDesc;
        public uint Usage;
        public uint BindFlags;
        public uint CPUAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_BUFFER_DESC
    {
        public uint ByteWidth;
        public uint Usage;
        public uint BindFlags;
        public uint CPUAccessFlags;
        public uint MiscFlags;
        public uint StructureByteStride;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_SUBRESOURCE_DATA
    {
        public IntPtr pSysMem;
        public uint SysMemPitch;
        public uint SysMemSlicePitch;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_MAPPED_SUBRESOURCE
    {
        public IntPtr pData;
        public uint RowPitch;
        public uint DepthPitch;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_VIEWPORT
    {
        public float TopLeftX;
        public float TopLeftY;
        public float Width;
        public float Height;
        public float MinDepth;
        public float MaxDepth;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_SAMPLER_DESC
    {
        public uint Filter;
        public uint AddressU;
        public uint AddressV;
        public uint AddressW;
        public float MipLODBias;
        public uint MaxAnisotropy;
        public uint ComparisonFunc;
        public fixed float BorderColor[4];
        public float MinLOD;
        public float MaxLOD;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_RASTERIZER_DESC
    {
        public uint FillMode;
        public uint CullMode;
        public int FrontCounterClockwise;
        public int DepthBias;
        public float DepthBiasClamp;
        public float SlopeScaledDepthBias;
        public int DepthClipEnable;
        public int ScissorEnable;
        public int MultisampleEnable;
        public int AntialiasedLineEnable;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_RENDER_TARGET_BLEND_DESC
    {
        public int BlendEnable;
        public uint SrcBlend;
        public uint DestBlend;
        public uint BlendOp;
        public uint SrcBlendAlpha;
        public uint DestBlendAlpha;
        public uint BlendOpAlpha;
        public byte RenderTargetWriteMask;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_BLEND_DESC
    {
        public int AlphaToCoverageEnable;
        public int IndependentBlendEnable;
        public D3D11_RENDER_TARGET_BLEND_DESC RT0;
        public D3D11_RENDER_TARGET_BLEND_DESC RT1;
        public D3D11_RENDER_TARGET_BLEND_DESC RT2;
        public D3D11_RENDER_TARGET_BLEND_DESC RT3;
        public D3D11_RENDER_TARGET_BLEND_DESC RT4;
        public D3D11_RENDER_TARGET_BLEND_DESC RT5;
        public D3D11_RENDER_TARGET_BLEND_DESC RT6;
        public D3D11_RENDER_TARGET_BLEND_DESC RT7;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3DPRESENT_PARAMETERS
    {
        public uint BackBufferWidth;
        public uint BackBufferHeight;
        public int BackBufferFormat;
        public uint BackBufferCount;
        public uint MultiSampleType;
        public uint MultiSampleQuality;
        public uint SwapEffect;
        public IntPtr hDeviceWindow;
        public int Windowed;
        public int EnableAutoDepthStencil;
        public int AutoDepthStencilFormat;
        public uint Flags;
        public uint FullScreen_RefreshRateInHz;
        public uint PresentationInterval;
    }

    [DllImport("d3d11.dll")]
    public static extern int D3D11CreateDevice(
        IntPtr pAdapter,
        uint driverType,
        IntPtr software,
        uint flags,
        uint* pFeatureLevels,
        uint featureLevels,
        uint sdkVersion,
        out IntPtr ppDevice,
        out uint pFeatureLevel,
        out IntPtr ppImmediateContext);

    [DllImport("d3d9.dll")]
    public static extern int Direct3DCreate9Ex(uint sdkVersion, out IntPtr ppD3D);

    [DllImport("user32.dll")]
    public static extern IntPtr GetDesktopWindow();

    public static void SafeRelease(ref IntPtr ptr)
    {
        if (ptr != IntPtr.Zero)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint>)GetVTable(ptr, 2);
            fn(ptr);
            ptr = IntPtr.Zero;
        }
    }

    public static int QueryInterface(IntPtr obj, in Guid iid, out IntPtr result)
    {
        fixed (Guid* pIid = &iid)
        fixed (IntPtr* pRes = &result)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)GetVTable(obj, 0);
            return fn(obj, pIid, pRes);
        }
    }

    // --- ID3D11Device ---
    public static int CreateBuffer(IntPtr dev, in D3D11_BUFFER_DESC desc, out IntPtr buf)
    {
        fixed (D3D11_BUFFER_DESC* pDesc = &desc)
        fixed (IntPtr* pBuf = &buf)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, D3D11_BUFFER_DESC*, IntPtr, IntPtr*, int>)GetVTable(dev, 3);
            return fn(dev, pDesc, IntPtr.Zero, pBuf);
        }
    }

    public static int CreateTexture2D(IntPtr dev, in D3D11_TEXTURE2D_DESC desc, D3D11_SUBRESOURCE_DATA* initData, out IntPtr tex)
    {
        fixed (D3D11_TEXTURE2D_DESC* pDesc = &desc)
        fixed (IntPtr* pTex = &tex)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, D3D11_TEXTURE2D_DESC*, D3D11_SUBRESOURCE_DATA*, IntPtr*, int>)GetVTable(dev, 5);
            return fn(dev, pDesc, initData, pTex);
        }
    }

    public static int CreateShaderResourceView(IntPtr dev, IntPtr resource, out IntPtr srv)
    {
        fixed (IntPtr* pSrv = &srv)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr*, int>)GetVTable(dev, 7);
            return fn(dev, resource, IntPtr.Zero, pSrv);
        }
    }

    public static int CreateRenderTargetView(IntPtr dev, IntPtr resource, out IntPtr rtv)
    {
        fixed (IntPtr* pRtv = &rtv)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr*, int>)GetVTable(dev, 9);
            return fn(dev, resource, IntPtr.Zero, pRtv);
        }
    }

    public static int CreateVertexShader(IntPtr dev, ReadOnlySpan<byte> bytecode, out IntPtr vs)
    {
        fixed (byte* pCode = bytecode)
        fixed (IntPtr* pVs = &vs)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, byte*, nuint, IntPtr, IntPtr*, int>)GetVTable(dev, 12);
            return fn(dev, pCode, (nuint)bytecode.Length, IntPtr.Zero, pVs);
        }
    }

    public static int CreatePixelShader(IntPtr dev, ReadOnlySpan<byte> bytecode, out IntPtr ps)
    {
        fixed (byte* pCode = bytecode)
        fixed (IntPtr* pPs = &ps)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, byte*, nuint, IntPtr, IntPtr*, int>)GetVTable(dev, 15);
            return fn(dev, pCode, (nuint)bytecode.Length, IntPtr.Zero, pPs);
        }
    }

    public static int CreateBlendState(IntPtr dev, in D3D11_BLEND_DESC desc, out IntPtr state)
    {
        fixed (D3D11_BLEND_DESC* pDesc = &desc)
        fixed (IntPtr* pState = &state)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, D3D11_BLEND_DESC*, IntPtr*, int>)GetVTable(dev, 20);
            return fn(dev, pDesc, pState);
        }
    }

    public static int CreateRasterizerState(IntPtr dev, in D3D11_RASTERIZER_DESC desc, out IntPtr state)
    {
        fixed (D3D11_RASTERIZER_DESC* pDesc = &desc)
        fixed (IntPtr* pState = &state)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, D3D11_RASTERIZER_DESC*, IntPtr*, int>)GetVTable(dev, 22);
            return fn(dev, pDesc, pState);
        }
    }

    public static int CreateSamplerState(IntPtr dev, in D3D11_SAMPLER_DESC desc, out IntPtr sampler)
    {
        fixed (D3D11_SAMPLER_DESC* pDesc = &desc)
        fixed (IntPtr* pSampler = &sampler)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, D3D11_SAMPLER_DESC*, IntPtr*, int>)GetVTable(dev, 23);
            return fn(dev, pDesc, pSampler);
        }
    }

    public static int GetDeviceRemovedReason(IntPtr dev)
    {
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, int>)GetVTable(dev, 39);
        return fn(dev);
    }

    // --- ID3D11DeviceContext ---
    public static void VSSetConstantBuffers(IntPtr ctx, uint slot, IntPtr buf)
    {
        IntPtr* p = &buf;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)GetVTable(ctx, 7);
        fn(ctx, slot, 1, p);
    }

    public static void PSSetShaderResources(IntPtr ctx, uint slot, uint count, IntPtr* srvs)
    {
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)GetVTable(ctx, 8);
        fn(ctx, slot, count, srvs);
    }

    public static void PSSetShader(IntPtr ctx, IntPtr ps)
    {
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, void>)GetVTable(ctx, 9);
        fn(ctx, ps, IntPtr.Zero, 0);
    }

    public static void PSSetSamplers(IntPtr ctx, uint slot, IntPtr sampler)
    {
        IntPtr* p = &sampler;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)GetVTable(ctx, 10);
        fn(ctx, slot, 1, p);
    }

    public static void VSSetShader(IntPtr ctx, IntPtr vs)
    {
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, void>)GetVTable(ctx, 11);
        fn(ctx, vs, IntPtr.Zero, 0);
    }

    public static void Draw(IntPtr ctx, uint vertexCount, uint startVertex)
    {
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, void>)GetVTable(ctx, 13);
        fn(ctx, vertexCount, startVertex);
    }

    public static int Map(IntPtr ctx, IntPtr res, uint subresource, uint mapType, uint mapFlags, out D3D11_MAPPED_SUBRESOURCE mapped)
    {
        fixed (D3D11_MAPPED_SUBRESOURCE* pMap = &mapped)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, D3D11_MAPPED_SUBRESOURCE*, int>)GetVTable(ctx, 14);
            return fn(ctx, res, subresource, mapType, mapFlags, pMap);
        }
    }

    public static void Unmap(IntPtr ctx, IntPtr res, uint subresource)
    {
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)GetVTable(ctx, 15);
        fn(ctx, res, subresource);
    }

    public static void PSSetConstantBuffers(IntPtr ctx, uint slot, IntPtr buf)
    {
        IntPtr* p = &buf;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)GetVTable(ctx, 16);
        fn(ctx, slot, 1, p);
    }

    public static void IASetInputLayout(IntPtr ctx, IntPtr layout)
    {
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)GetVTable(ctx, 17);
        fn(ctx, layout);
    }

    public static void IASetPrimitiveTopology(IntPtr ctx, uint topology)
    {
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, void>)GetVTable(ctx, 24);
        fn(ctx, topology);
    }

    public static void OMSetRenderTargets(IntPtr ctx, IntPtr rtv)
    {
        IntPtr* p = &rtv;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, IntPtr, void>)GetVTable(ctx, 33);
        fn(ctx, 1, p, IntPtr.Zero);
    }

    public static void OMSetBlendState(IntPtr ctx, IntPtr blendState)
    {
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, float*, uint, void>)GetVTable(ctx, 35);
        fn(ctx, blendState, null, 0xFFFFFFFF);
    }

    public static void RSSetState(IntPtr ctx, IntPtr rs)
    {
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)GetVTable(ctx, 43);
        fn(ctx, rs);
    }

    public static void RSSetViewport(IntPtr ctx, in D3D11_VIEWPORT vp)
    {
        fixed (D3D11_VIEWPORT* pVp = &vp)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, D3D11_VIEWPORT*, void>)GetVTable(ctx, 44);
            fn(ctx, 1, pVp);
        }
    }

    public static void CopyResource(IntPtr ctx, IntPtr dst, IntPtr src)
    {
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)GetVTable(ctx, 47);
        fn(ctx, dst, src);
    }

    public static void UpdateSubresource(IntPtr ctx, IntPtr dst, uint subres, IntPtr srcData, uint rowPitch, uint depthPitch)
    {
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, IntPtr, IntPtr, uint, uint, void>)GetVTable(ctx, 48);
        fn(ctx, dst, subres, IntPtr.Zero, srcData, rowPitch, depthPitch);
    }

    public static void ClearRenderTargetView(IntPtr ctx, IntPtr rtv, float r, float g, float b, float a)
    {
        float* rgba = stackalloc float[4];
        rgba[0] = r; rgba[1] = g; rgba[2] = b; rgba[3] = a;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, float*, void>)GetVTable(ctx, 50);
        fn(ctx, rtv, rgba);
    }

    public static void Flush(IntPtr ctx)
    {
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, void>)GetVTable(ctx, 111);
        fn(ctx);
    }

    // --- IDXGIResource ---
    public static int GetSharedHandle(IntPtr dxgiRes, out IntPtr sharedHandle)
    {
        fixed (IntPtr* pHandle = &sharedHandle)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)GetVTable(dxgiRes, 8);
            return fn(dxgiRes, pHandle);
        }
    }

    // --- IDirect3D9Ex / IDirect3DDevice9Ex / IDirect3DTexture9 ---
    public static int CreateDeviceEx(
        IntPtr d3d9Ex,
        uint adapter,
        uint devType,
        IntPtr focusHwnd,
        uint behaviorFlags,
        ref D3DPRESENT_PARAMETERS pp,
        out IntPtr deviceEx)
    {
        fixed (D3DPRESENT_PARAMETERS* pPp = &pp)
        fixed (IntPtr* pDev = &deviceEx)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr, uint, D3DPRESENT_PARAMETERS*, IntPtr, IntPtr*, int>)GetVTable(d3d9Ex, 20);
            return fn(d3d9Ex, adapter, devType, focusHwnd, behaviorFlags, pPp, IntPtr.Zero, pDev);
        }
    }

    public static int CreateSharedTexture9(
        IntPtr d3d9Device,
        uint width,
        uint height,
        IntPtr sharedHandle,
        out IntPtr tex9)
    {
        IntPtr handleCopy = sharedHandle;
        fixed (IntPtr* pTex = &tex9)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, uint, int, int, IntPtr*, IntPtr*, int>)GetVTable(d3d9Device, 23);
            return fn(d3d9Device, width, height, 1, D3DUSAGE_RENDERTARGET, D3DFMT_A8R8G8B8, D3DPOOL_DEFAULT, pTex, &handleCopy);
        }
    }

    public static int GetSurfaceLevel9(IntPtr tex9, uint level, out IntPtr surface9)
    {
        fixed (IntPtr* pSurf = &surface9)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)GetVTable(tex9, 18);
            return fn(tex9, level, pSurf);
        }
    }

    private static IntPtr GetVTable(IntPtr comPtr, int index)
    {
        IntPtr* vtable = *(IntPtr**)comPtr;
        return vtable[index];
    }
}
