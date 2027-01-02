using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Aftertouch.Bench;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.DirectX.D3D11_BIND_FLAG;

namespace Aftertouch.Tests;

/// <summary>State as a game might have left it, unlike the defaults everywhere the overlay touches it.</summary>
internal sealed unsafe class GameState : IDisposable {
    private const string Code = """
        struct P { float4 At : SV_Position; };
        P VS(float4 at : POSITION) { P p; p.At = at; return p; }
        [maxvertexcount(3)] void GS(triangle P t[3], inout TriangleStream<P> o) { for(int i = 0; i < 3; i++) o.Append(t[i]); }
        struct T { float E[3] : SV_TessFactor; float I : SV_InsideTessFactor; };
        T Factors() { T t; t.E[0] = t.E[1] = t.E[2] = t.I = 1; return t; }
        [domain("tri")] [partitioning("integer")] [outputtopology("triangle_cw")] [outputcontrolpoints(3)] [patchconstantfunc("Factors")]
        P HS(InputPatch<P, 3> p, uint i : SV_OutputControlPointID) { return p[i]; }
        [domain("tri")] P DS(T t, float3 at : SV_DomainLocation, const OutputPatch<P, 3> p) { return p[0]; }
        float4 PS() : SV_Target { return 1; }
        """;

    [DllImport("d3dcompiler_47.dll")]
    private static extern int D3DCompile(byte[] source, nint size, string? name, nint defines, nint include, [MarshalAs(UnmanagedType.LPStr)] string entry,
        [MarshalAs(UnmanagedType.LPStr)] string target, uint flags, uint flags2, ID3DBlob** code, ID3DBlob** errors);

    private readonly World world;
    private readonly ID3D11DeviceContext1* c;
    private readonly List<nint> objects = [];
    private readonly ID3D11Texture2D* texture, depthTexture, imageTexture;
    private ID3D11RenderTargetView* target;
    private ID3D11DepthStencilView* depth;
    private ID3D11ShaderResourceView* view, image;
    private ID3D11Buffer* buffer, constants;
    private ID3D11VertexShader* vs;
    private ID3D11PixelShader* ps;
    private ID3D11GeometryShader* gs;
    private ID3D11HullShader* hs;
    private ID3D11DomainShader* ds;
    private ID3D11InputLayout* layout;
    private ID3D11BlendState* blend;
    private ID3D11DepthStencilState* depthState;
    private ID3D11RasterizerState* raster;
    private ID3D11SamplerState* sampler;
    private ID3D11Predicate* predicate;

    public GameState(World world) {
        this.world = world;
        var device = world.Device;
        ID3D11DeviceContext1* context;
        Check(world.Context->QueryInterface(Windows.__uuidof<ID3D11DeviceContext1>(), (void**)&context));
        c = context;
        texture = world.Texture(DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, D3D11_BIND_RENDER_TARGET);
        depthTexture = world.Texture(DXGI_FORMAT.DXGI_FORMAT_D24_UNORM_S8_UINT, D3D11_BIND_DEPTH_STENCIL);
        fixed(ID3D11RenderTargetView** p = &target) Check(device->CreateRenderTargetView((ID3D11Resource*)texture, null, p));
        fixed(ID3D11DepthStencilView** p = &depth) Check(device->CreateDepthStencilView((ID3D11Resource*)depthTexture, null, p));
        fixed(ID3D11ShaderResourceView** p = &view) Check(device->CreateShaderResourceView((ID3D11Resource*)world.Backbuffer, null, p));
        // (not of the screen: Direct3D itself takes that out of every slot once it's drawn to)
        imageTexture = world.Texture(DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, D3D11_BIND_SHADER_RESOURCE);
        fixed(ID3D11ShaderResourceView** p = &image) Check(device->CreateShaderResourceView((ID3D11Resource*)imageTexture, null, p));
        fixed(ID3D11Buffer** p = &buffer) Check(Make(new() { ByteWidth = 1024, BindFlags = (uint)(D3D11_BIND_VERTEX_BUFFER | D3D11_BIND_INDEX_BUFFER) }, p));
        fixed(ID3D11Buffer** p = &constants) Check(Make(new() { ByteWidth = 4096, BindFlags = (uint)D3D11_BIND_CONSTANT_BUFFER }, p));
        var code = Compile("VS", "vs_5_0");
        fixed(byte* b = code, position = "POSITION\0"u8) {
            var element = new D3D11_INPUT_ELEMENT_DESC { SemanticName = (sbyte*)position, Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32A32_FLOAT };
            fixed(ID3D11VertexShader** p = &vs) Check(device->CreateVertexShader(b, (nuint)code.Length, null, p));
            fixed(ID3D11InputLayout** p = &layout) Check(device->CreateInputLayout(&element, 1, b, (nuint)code.Length, p));
        }
        code = Compile("PS", "ps_5_0");
        fixed(byte* b = code) fixed(ID3D11PixelShader** p = &ps) Check(device->CreatePixelShader(b, (nuint)code.Length, null, p));
        code = Compile("GS", "gs_5_0");
        fixed(byte* b = code) fixed(ID3D11GeometryShader** p = &gs) Check(device->CreateGeometryShader(b, (nuint)code.Length, null, p));
        code = Compile("HS", "hs_5_0");
        fixed(byte* b = code) fixed(ID3D11HullShader** p = &hs) Check(device->CreateHullShader(b, (nuint)code.Length, null, p));
        code = Compile("DS", "ds_5_0");
        fixed(byte* b = code) fixed(ID3D11DomainShader** p = &ds) Check(device->CreateDomainShader(b, (nuint)code.Length, null, p));
        var blendDesc = new D3D11_BLEND_DESC { AlphaToCoverageEnable = true };
        blendDesc.RenderTarget[0] = new D3D11_RENDER_TARGET_BLEND_DESC {
            SrcBlend = D3D11_BLEND.D3D11_BLEND_ONE, DestBlend = D3D11_BLEND.D3D11_BLEND_ZERO, BlendOp = D3D11_BLEND_OP.D3D11_BLEND_OP_ADD,
            SrcBlendAlpha = D3D11_BLEND.D3D11_BLEND_ONE, DestBlendAlpha = D3D11_BLEND.D3D11_BLEND_ZERO, BlendOpAlpha = D3D11_BLEND_OP.D3D11_BLEND_OP_ADD, RenderTargetWriteMask = 7,
        };
        fixed(ID3D11BlendState** p = &blend) Check(device->CreateBlendState(&blendDesc, p));
        var keep = new D3D11_DEPTH_STENCILOP_DESC {
            StencilFailOp = D3D11_STENCIL_OP.D3D11_STENCIL_OP_KEEP, StencilDepthFailOp = D3D11_STENCIL_OP.D3D11_STENCIL_OP_KEEP,
            StencilPassOp = D3D11_STENCIL_OP.D3D11_STENCIL_OP_REPLACE, StencilFunc = D3D11_COMPARISON_FUNC.D3D11_COMPARISON_EQUAL,
        };
        var depthDesc = new D3D11_DEPTH_STENCIL_DESC { DepthFunc = D3D11_COMPARISON_FUNC.D3D11_COMPARISON_NEVER, StencilEnable = true, StencilReadMask = 1, StencilWriteMask = 2, FrontFace = keep, BackFace = keep };
        fixed(ID3D11DepthStencilState** p = &depthState) Check(device->CreateDepthStencilState(&depthDesc, p));
        var rasterDesc = new D3D11_RASTERIZER_DESC { FillMode = D3D11_FILL_MODE.D3D11_FILL_WIREFRAME, CullMode = D3D11_CULL_MODE.D3D11_CULL_FRONT, ScissorEnable = true };
        fixed(ID3D11RasterizerState** p = &raster) Check(device->CreateRasterizerState(&rasterDesc, p));
        var samplerDesc = new D3D11_SAMPLER_DESC {
            Filter = D3D11_FILTER.D3D11_FILTER_MIN_MAG_MIP_POINT, AddressU = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_WRAP,
            AddressV = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_WRAP, AddressW = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_WRAP, ComparisonFunc = D3D11_COMPARISON_FUNC.D3D11_COMPARISON_NEVER,
        };
        fixed(ID3D11SamplerState** p = &sampler) Check(device->CreateSamplerState(&samplerDesc, p));
        var predicateDesc = new D3D11_QUERY_DESC { Query = D3D11_QUERY.D3D11_QUERY_OCCLUSION_PREDICATE };
        fixed(ID3D11Predicate** p = &predicate) Check(device->CreatePredicate(&predicateDesc, p));
        c->Begin((ID3D11Asynchronous*)predicate);
        c->End((ID3D11Asynchronous*)predicate);
        foreach(var o in new[] { (nint)target, (nint)depth, (nint)view, (nint)buffer, (nint)constants, (nint)vs, (nint)ps, (nint)gs, (nint)hs, (nint)ds, (nint)layout,
            (nint)blend, (nint)depthState, (nint)raster, (nint)sampler, (nint)predicate, (nint)texture, (nint)depthTexture,
            (nint)image, (nint)imageTexture }) objects.Add(o);

        HRESULT Make(D3D11_BUFFER_DESC desc, ID3D11Buffer** made) => device->CreateBuffer(&desc, null, made);
    }

    public void Set() {
        var targets = stackalloc ID3D11RenderTargetView*[] { null, target };
        c->OMSetRenderTargets(2, targets, depth);
        var factor = stackalloc float[] { 0.1f, 0.2f, 0.3f, 0.4f };
        c->OMSetBlendState(blend, factor, 0x1234);
        c->OMSetDepthStencilState(depthState, 5);
        c->RSSetState(raster);
        var viewports = stackalloc D3D11_VIEWPORT[] { new(1, 2, 30, 40, 0.1f, 0.9f), new(5, 6, 70, 80, 0, 1) };
        c->RSSetViewports(2, viewports);
        c->IASetInputLayout(layout);
        c->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D11_PRIMITIVE_TOPOLOGY_3_CONTROL_POINT_PATCHLIST);
        ID3D11Buffer* b = buffer, k = constants;
        uint stride = 20, offset = 8, first = 16, count = 32, first2 = 48, count2 = 64;
        c->IASetVertexBuffers(0, 1, &b, &stride, &offset);
        c->IASetIndexBuffer(b, DXGI_FORMAT.DXGI_FORMAT_R16_UINT, 4);
        c->VSSetShader(vs, null, 0); c->PSSetShader(ps, null, 0); c->GSSetShader(gs, null, 0); c->HSSetShader(hs, null, 0); c->DSSetShader(ds, null, 0);
        c->VSSetConstantBuffers1(0, 1, &k, &first, &count);
        c->VSSetConstantBuffers1(1, 1, &k, &first2, &count2);
        c->PSSetConstantBuffers1(0, 1, &k, &first2, &count);
        c->VSSetConstantBuffers1(2, 1, &k, &first, &count2);
        for(var slot = 1u; slot < 4; slot++) { var from = 16 * slot; c->PSSetConstantBuffers1(slot, 1, &k, &from, &count2); }
        var views = stackalloc ID3D11ShaderResourceView*[] { view, null, image, image };
        c->PSSetShaderResources(0, 4, views);
        views[0] = image;
        c->VSSetShaderResources(0, 4, views);
        var s = sampler;
        c->PSSetSamplers(0, 1, &s);
        c->VSSetSamplers(0, 1, &s);
        c->SetPredication(predicate, false);   // (as nothing was drawn within it: draws are skipped)
    }

    /// <summary>Everything there is to compare, in words.</summary>
    public string Read() {
        var text = new StringBuilder();
        void Say(string name, nint value) { text.AppendLine($"{name} {value:X}"); if(value != 0) ((IUnknown*)value)->Release(); }
        var targets = stackalloc ID3D11RenderTargetView*[8];
        ID3D11DepthStencilView* d;
        c->OMGetRenderTargets(8, targets, &d);
        for(var i = 0; i < 8; i++) Say($"target {i}", (nint)targets[i]);
        Say("depth", (nint)d);
        ID3D11BlendState* bs; uint mask, stencil; var f = stackalloc float[4];
        c->OMGetBlendState(&bs, f, &mask);
        Say($"blend {f[0]} {f[1]} {f[2]} {f[3]} {mask:X}", (nint)bs);
        ID3D11DepthStencilState* dss;
        c->OMGetDepthStencilState(&dss, &stencil);
        Say($"depth state {stencil}", (nint)dss);
        ID3D11RasterizerState* rs;
        c->RSGetState(&rs);
        Say("raster", (nint)rs);
        uint n = 16; var viewports = stackalloc D3D11_VIEWPORT[16];
        c->RSGetViewports(&n, viewports);
        for(var i = 0; i < n; i++) text.AppendLine($"viewport {viewports[i].TopLeftX} {viewports[i].TopLeftY} {viewports[i].Width} {viewports[i].Height} {viewports[i].MinDepth} {viewports[i].MaxDepth}");
        ID3D11InputLayout* il;
        c->IAGetInputLayout(&il);
        Say("layout", (nint)il);
        D3D_PRIMITIVE_TOPOLOGY topology;
        c->IAGetPrimitiveTopology(&topology);
        text.AppendLine($"{topology}");
        ID3D11Buffer* b; uint x, y; DXGI_FORMAT format;
        c->IAGetVertexBuffers(0, 1, &b, &x, &y); Say($"vertices {x} {y}", (nint)b);
        c->IAGetIndexBuffer(&b, &format, &x); Say($"indices {format} {x}", (nint)b);
        ID3D11VertexShader* v; c->VSGetShader(&v, null, null); Say("vs", (nint)v);
        ID3D11PixelShader* p; c->PSGetShader(&p, null, null); Say("ps", (nint)p);
        ID3D11GeometryShader* g; c->GSGetShader(&g, null, null); Say("gs", (nint)g);
        ID3D11HullShader* h; c->HSGetShader(&h, null, null); Say("hs", (nint)h);
        ID3D11DomainShader* m; c->DSGetShader(&m, null, null); Say("ds", (nint)m);
        for(var slot = 0u; slot < 4; slot++) {
            c->VSGetConstantBuffers1(slot, 1, &b, &x, &y); Say($"vs constants {slot}: {x} {y}", (nint)b);
            c->PSGetConstantBuffers1(slot, 1, &b, &x, &y); Say($"ps constants {slot}: {x} {y}", (nint)b);
        }
        ID3D11ShaderResourceView* r;
        for(var slot = 0u; slot < 4; slot++) {
            c->PSGetShaderResources(slot, 1, &r); Say($"ps image {slot}", (nint)r);
            c->VSGetShaderResources(slot, 1, &r); Say($"vs image {slot}", (nint)r);
        }
        ID3D11SamplerState* s; c->PSGetSamplers(0, 1, &s); Say("ps sampler", (nint)s);
        c->VSGetSamplers(0, 1, &s); Say("vs sampler", (nint)s);
        ID3D11Predicate* q; BOOL value; c->GetPredication(&q, &value); Say($"predicate {(bool)value}", (nint)q);
        return text.ToString();
    }

    public string References() => string.Join(' ', objects.ConvertAll(o => Count((void*)o)));

    public static uint Count(void* o) {
        ((IUnknown*)o)->AddRef();
        return ((IUnknown*)o)->Release();
    }

    public static byte[] Compile(string entry, string target, string shaders = Code) {
        ID3DBlob* code, errors;
        var source = Encoding.ASCII.GetBytes(shaders);
        if(D3DCompile(source, source.Length, null, 0, 0, entry, target, 0, 0, &code, &errors) < 0)
            throw new InvalidOperationException(errors == null ? "Not compiled." : Marshal.PtrToStringAnsi((nint)errors->GetBufferPointer()));
        var bytes = new ReadOnlySpan<byte>(code->GetBufferPointer(), (int)code->GetBufferSize()).ToArray();
        code->Release();
        return bytes;
    }

    private static void Check(HRESULT result) => Marshal.ThrowExceptionForHR(result);

    public void Dispose() {
        world.Context->ClearState();
        foreach(var o in objects) ((IUnknown*)o)->Release();
        c->Release();
    }
}
