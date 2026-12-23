using System;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.DirectX.D3D11_BIND_FLAG;

namespace Aftertouch.Bench;

/// <summary>A device with a screen and a scene's depth, and a stand-in for the game that uses the context round us.</summary>
internal sealed unsafe class World : IDisposable {
    public readonly int Width, Height;
    public readonly ID3D11Device* Device;
    public readonly ID3D11DeviceContext* Context;
    public readonly ID3D11Texture2D* Backbuffer, Depth;
    private readonly ID3D11RenderTargetView* screen;
    private readonly ID3D11DepthStencilView* depthView;
    private readonly ID3D11Query* query;
    public readonly string About;
    public readonly Vector3 Anchor = new(101.2f, 1.1f, -57.4f), Camera;
    public readonly Vector4 Tint = new(0.4f, 0.8f, 1f, 0.66f);
    public readonly Matrix4x4 ViewProjection;

    public World(bool warp, float distance = 2.3f, int width = 2560, int height = 1440) {
        (Width, Height) = (width, height);
        Camera = Anchor + Vector3.Normalize(new Vector3(0.4f, 0.5f, 2.2f)) * distance;
        ID3D11Device* device;
        ID3D11DeviceContext* context;
        var level = D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_11_1;
        Check(DirectX.D3D11CreateDevice(null, warp ? D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_WARP : D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_HARDWARE, HMODULE.NULL, 0, &level, 1,
            D3D11.D3D11_SDK_VERSION, &device, null, &context));
        Device = device;
        Context = context;
        IDXGIDevice* dxgi;
        IDXGIAdapter* adapter;
        DXGI_ADAPTER_DESC about;
        Check(device->QueryInterface(Windows.__uuidof<IDXGIDevice>(), (void**)&dxgi));
        Check(dxgi->GetAdapter(&adapter));
        Check(adapter->GetDesc(&about));
        adapter->Release();
        dxgi->Release();
        D3D11_FEATURE_DATA_THREADING threading;
        Check(device->CheckFeatureSupport(D3D11_FEATURE.D3D11_FEATURE_THREADING, &threading, (uint)sizeof(D3D11_FEATURE_DATA_THREADING)));
        About = $"{new string(&about.Description.e0)}; driver: creates on several threads {(bool)threading.DriverConcurrentCreates}, command lists {(bool)threading.DriverCommandLists}";

        Backbuffer = Texture(DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE);
        Depth = Texture(DXGI_FORMAT.DXGI_FORMAT_R24G8_TYPELESS, D3D11_BIND_DEPTH_STENCIL | D3D11_BIND_SHADER_RESOURCE);
        ID3D11RenderTargetView* target;
        Check(device->CreateRenderTargetView((ID3D11Resource*)Backbuffer, null, &target));
        screen = target;
        var desc = new D3D11_DEPTH_STENCIL_VIEW_DESC { Format = DXGI_FORMAT.DXGI_FORMAT_D24_UNORM_S8_UINT, ViewDimension = D3D11_DSV_DIMENSION.D3D11_DSV_DIMENSION_TEXTURE2D };
        ID3D11DepthStencilView* view;
        Check(device->CreateDepthStencilView((ID3D11Resource*)Depth, &desc, &view));
        depthView = view;
        var queryDesc = new D3D11_QUERY_DESC { Query = D3D11_QUERY.D3D11_QUERY_EVENT };
        ID3D11Query* made;
        Check(device->CreateQuery(&queryDesc, &made));
        query = made;
        // (reversed depth, as the game's)
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(0.8f, Width / (float)Height, 0.1f, 1000f);
        projection.M33 = 0.1f / (1000f - 0.1f);
        projection.M43 = 1000f * 0.1f / (1000f - 0.1f);
        ViewProjection = Matrix4x4.CreateLookAt(Camera, Anchor, Vector3.UnitY) * projection;
    }

    public ID3D11Texture2D* Texture(DXGI_FORMAT format, D3D11_BIND_FLAG binding, bool read = false) {
        var desc = new D3D11_TEXTURE2D_DESC {
            Width = (uint)Width, Height = (uint)Height, MipLevels = 1, ArraySize = 1, Format = format, SampleDesc = new DXGI_SAMPLE_DESC(1, 0),
            Usage = read ? D3D11_USAGE.D3D11_USAGE_STAGING : D3D11_USAGE.D3D11_USAGE_DEFAULT, BindFlags = (uint)binding,
            CPUAccessFlags = read ? (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ : 0,
        };
        ID3D11Texture2D* texture;
        Check(Device->CreateTexture2D(&desc, null, &texture));
        return texture;
    }

    /// <summary>The depth of a wall facing the camera, this far behind the anchor (in front of it: below 0).</summary>
    public float DepthAt(float behind) {
        var away = Vector3.Normalize(Anchor - Camera);
        var clip = Vector4.Transform(new Vector4(Anchor + away * behind, 1), ViewProjection);
        return clip.Z / clip.W;
    }

    public void GameBefore(float depth = 0f) {
        var target = screen;
        var black = stackalloc float[] { 0.1f, 0.1f, 0.1f, 1f };
        Context->OMSetRenderTargets(1, &target, depthView);
        Context->ClearRenderTargetView(screen, black);
        Context->ClearDepthStencilView(depthView, (uint)D3D11_CLEAR_FLAG.D3D11_CLEAR_DEPTH, depth, 0);
        Context->OMSetRenderTargets(1, &target, null);
    }

    public void GameAfter() {
        // (the card kept up with, so the times are ours and not a full queue's)
        Context->End((ID3D11Asynchronous*)query);
        BOOL done = false;
        while(Context->GetData((ID3D11Asynchronous*)query, &done, (uint)sizeof(BOOL), 0) != S.S_OK) Thread.SpinWait(50);
    }

    public byte[] Pixels() {
        var copy = Texture(DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, 0, read: true);
        Context->CopyResource((ID3D11Resource*)copy, (ID3D11Resource*)Backbuffer);
        D3D11_MAPPED_SUBRESOURCE map;
        Check(Context->Map((ID3D11Resource*)copy, 0, D3D11_MAP.D3D11_MAP_READ, 0, &map));
        var pixels = new byte[Width * Height * 4];
        for(var y = 0; y < Height; y++) Marshal.Copy((nint)map.pData + (nint)(y * (long)map.RowPitch), pixels, y * Width * 4, Width * 4);
        Context->Unmap((ID3D11Resource*)copy, 0);
        copy->Release();
        return pixels;
    }

    private static void Check(HRESULT result) => Marshal.ThrowExceptionForHR(result);

    public void Dispose() {
        query->Release(); depthView->Release(); screen->Release(); Depth->Release(); Backbuffer->Release(); Context->Release(); Device->Release();
    }
}
