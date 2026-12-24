using System;
using System.Runtime.InteropServices;
using Aftertouch.Bench;
using Aftertouch.Render;
using TerraFX.Interop.DirectX;
using D3D = Aftertouch.Render.D3D;

namespace Aftertouch.Tests;

public sealed unsafe class PictureCopyTests {
    /// <summary>One size of a texture, as it is on the card.</summary>
    private static byte[] Read(World world, ID3D11Texture2D* texture, uint level) {
        D3D11_TEXTURE2D_DESC desc;
        texture->GetDesc(&desc);
        uint width = Math.Max(1, desc.Width >> (int)level), height = Math.Max(1, desc.Height >> (int)level);
        desc = new D3D11_TEXTURE2D_DESC {
            Width = width, Height = height, MipLevels = 1, ArraySize = 1, Format = desc.Format, SampleDesc = new DXGI_SAMPLE_DESC(1, 0),
            Usage = D3D11_USAGE.D3D11_USAGE_STAGING, CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ,
        };
        ID3D11Texture2D* copy;
        Marshal.ThrowExceptionForHR(world.Device->CreateTexture2D(&desc, null, &copy));
        world.Context->CopySubresourceRegion((ID3D11Resource*)copy, 0, 0, 0, 0, (ID3D11Resource*)texture, level, null);
        D3D11_MAPPED_SUBRESOURCE map;
        Marshal.ThrowExceptionForHR(world.Context->Map((ID3D11Resource*)copy, 0, D3D11_MAP.D3D11_MAP_READ, 0, &map));
        var pixels = new byte[width * height * 4];
        for(var y = 0; y < height; y++) Marshal.Copy((nint)map.pData + (nint)(y * (long)map.RowPitch), pixels, (int)(y * width * 4), (int)width * 4);
        world.Context->Unmap((ID3D11Resource*)copy, 0);
        copy->Release();
        return pixels;
    }

    private static void Scene(World world, int seed) {
        var pixels = new byte[world.Width * world.Height * 4];
        new Random(seed).NextBytes(pixels);
        fixed(byte* data = pixels) world.Context->UpdateSubresource((ID3D11Resource*)world.Backbuffer, 0, null, data, (uint)world.Width * 4, 0);
    }

    [Theory]
    [InlineData(640, 360)]
    [InlineData(641, 361)]
    [InlineData(333, 77)]
    [InlineData(2, 2)]
    [InlineData(3, 1)]
    public void Half_the_size_is_the_same_without_making_the_smaller_ones(int width, int height) {
        using var world = new World(true, 2f, width, height);
        D3D11_TEXTURE2D_DESC back;
        world.Backbuffer->GetDesc(&back);
        var picture = new PictureCopy(world.Device);
        ID3D11Texture2D* half = null;
        ID3D11ShaderResourceView* view = null;
        try {
            Assert.True(picture.Fit(back));
            Assert.True(D3D.TryPicture(world.Device, Math.Max(1, back.Width / 2), Math.Max(1, back.Height / 2), back.Format, false, out half, out view));
            Scene(world, 1);
            picture.Take(world.Context, world.Backbuffer);
            var first = Read(world, picture.Texture, 1);
            var smaller = width > 3 ? Read(world, picture.Texture, 2) : null;

            Scene(world, 2);
            picture.TakeHalf(world.Context, world.Backbuffer, half);
            var taken = Read(world, half, 0);
            if(smaller != null) Assert.Equal(smaller, Read(world, picture.Texture, 2));   // (left from before)

            picture.Take(world.Context, world.Backbuffer);
            Assert.Equal(Read(world, picture.Texture, 1), taken);
            Assert.NotEqual(first, taken);
            if(smaller != null) Assert.NotEqual(smaller, Read(world, picture.Texture, 2));
        } finally {
            D3D.Release(ref view);
            D3D.Release(ref half);
            picture.Release();
        }
    }
}
