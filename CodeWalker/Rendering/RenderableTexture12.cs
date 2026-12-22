using System;
using System.Collections.Generic;
using CodeWalker.GameFiles;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace CodeWalker.Rendering
{
    /// <summary>
    /// D3D12 counterpart of Renderable.cs's RenderableTexture. Extends the
    /// existing (D3D11-typed) RenderableCacheItem&lt;Texture&gt; base purely to reuse
    /// its Key/IsLoaded/LoadQueued/LastUseTime/DataSize fields for
    /// RenderableCache12's async load-queue bookkeeping -- Load(Device)/Unload()
    /// are stubbed overrides never actually invoked by the D3D12 cache path,
    /// which calls Load12()/Unload12() instead.
    /// </summary>
    public class RenderableTexture12 : RenderableCacheItem<Texture>
    {
        public uint Hash { get; private set; }
        public int Width { get; private set; }
        public int Height { get; private set; }
        public ID3D12Resource Texture { get; private set; }
        public int SrvSlot { get; private set; } = -1;

        public CpuDescriptorHandle CpuHandle => D3D12Core.GetSrvCpuHandle(SrvSlot);

        public override void Init(Texture key)
        {
            Key = key;
        }

        public override void Load(SharpDX.Direct3D11.Device device)
        {
            //D3D12 cache path uses Load12() instead -- see class summary.
        }

        public override void Unload()
        {
            Unload12();
        }

        public void Load12()
        {
            var tex = Key;
            if ((tex?.Data?.FullData) == null) return;

            Hash = tex.NameHash;
            Width = tex.Width;
            Height = tex.Height;

            var format = GetDXGIFormat(tex.Format);
            if (format == Format.Unknown) return;

            int totalLength = tex.Data.FullData.Length;
            int pxSizeBits = ByteSize(tex.Format);

            //compute per-mip source layout (tightly packed, as stored in the gta data)
            var mipOffsets = new List<int>();
            var mipRowPitches = new List<int>();
            var mipSlicePitches = new List<int>();
            var mipWidths = new List<int>();
            var mipHeights = new List<int>();
            int offset = 0;
            int level = 1;
            for (int i = 0; i < tex.Levels; i++)
            {
                if (offset >= totalLength) break;
                int mipw = Math.Max(1, Width / level);
                int miph = Math.Max(1, Height / level);
                ComputePitch(format, mipw, miph, out int rowPitch, out int slicePitch);
                mipOffsets.Add(offset);
                mipRowPitches.Add(rowPitch);
                mipSlicePitches.Add(slicePitch);
                mipWidths.Add(mipw);
                mipHeights.Add(miph);
                offset += slicePitch;
                level *= 2;
            }
            int mipCount = mipOffsets.Count;
            if (mipCount == 0) return;

            var desc = ResourceDescription.Texture2D(format, (uint)Width, (uint)Height, 1, (ushort)mipCount);
            Texture = D3D12Core.Device.CreateCommittedResource(
                new HeapProperties(HeapType.Default), HeapFlags.None, desc, ResourceStates.CopyDest);

            //D3D12 upload-heap rows must be 256-byte aligned -- use GetCopyableFootprints
            //to get the correct destination layout rather than reusing the tightly
            //packed source pitches directly.
            var footprints = new PlacedSubresourceFootPrint[mipCount];
            var numRows = new uint[mipCount];
            var rowSizes = new ulong[mipCount];
            D3D12Core.Device.GetCopyableFootprints(desc, 0, (uint)mipCount, 0, footprints, numRows, rowSizes, out ulong totalBytes);

            var uploadBuffer = D3D12Utility.CreateUploadBuffer((int)totalBytes);
            unsafe
            {
                byte* mapped = uploadBuffer.Map<byte>(0);
                fixed (byte* src = tex.Data.FullData)
                {
                    for (int m = 0; m < mipCount; m++)
                    {
                        var fp = footprints[m];
                        byte* srcMip = src + mipOffsets[m];
                        byte* dstMip = mapped + fp.Offset;
                        int srcRowPitch = mipRowPitches[m];
                        uint dstRowPitch = fp.Footprint.RowPitch;
                        int rows = (int)numRows[m];
                        for (int r = 0; r < rows; r++)
                        {
                            Buffer.MemoryCopy(srcMip + r * srcRowPitch, dstMip + r * dstRowPitch, dstRowPitch, (uint)rowSizes[m]);
                        }
                    }
                }
                uploadBuffer.Unmap(0);
            }

            D3D12Core.ExecuteAndWait(cmdList =>
            {
                for (int m = 0; m < mipCount; m++)
                {
                    var dst = new TextureCopyLocation(Texture, (uint)m);
                    var src = new TextureCopyLocation(uploadBuffer, footprints[m]);
                    cmdList.CopyTextureRegion(dst, 0, 0, 0, src, null);
                }
                cmdList.ResourceBarrierTransition(Texture, ResourceStates.CopyDest, ResourceStates.PixelShaderResource);
            });

            uploadBuffer.Dispose();

            SrvSlot = D3D12Core.AllocateSrvSlot();
            var srvDesc = new ShaderResourceViewDescription
            {
                Format = format,
                ViewDimension = ShaderResourceViewDimension.Texture2D,
                Shader4ComponentMapping = 0x1688, //D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING
                Texture2D = new Texture2DShaderResourceView { MipLevels = (uint)mipCount },
            };
            D3D12Core.Device.CreateShaderResourceView(Texture, srvDesc, CpuHandle);

            DataSize = (long)totalBytes;
            IsLoaded = true;
        }

        public void Unload12()
        {
            IsLoaded = false;
            if (Texture != null)
            {
                Texture.Dispose();
                Texture = null;
            }
        }

        public static Format GetDXGIFormat(TextureFormat fmt)
        {
            switch (fmt)
            {
                case TextureFormat.D3DFMT_DXT1: return Format.BC1_UNorm;
                case TextureFormat.D3DFMT_DXT3: return Format.BC2_UNorm;
                case TextureFormat.D3DFMT_DXT5: return Format.BC3_UNorm;
                case TextureFormat.D3DFMT_ATI1: return Format.BC4_UNorm;
                case TextureFormat.D3DFMT_ATI2: return Format.BC5_UNorm;
                case TextureFormat.D3DFMT_BC7: return Format.BC7_UNorm;
                case TextureFormat.D3DFMT_A1R5G5B5: return Format.B5G5R5A1_UNorm;
                case TextureFormat.D3DFMT_A8: return Format.A8_UNorm;
                case TextureFormat.D3DFMT_A8B8G8R8: return Format.R8G8B8A8_UNorm;
                case TextureFormat.D3DFMT_L8: return Format.R8_UNorm;
                case TextureFormat.D3DFMT_A8R8G8B8: return Format.B8G8R8A8_UNorm;
                case TextureFormat.D3DFMT_X8R8G8B8: return Format.B8G8R8X8_UNorm;
                default: return Format.Unknown;
            }
        }

        public static int ByteSize(TextureFormat fmt)
        {
            switch (fmt)
            {
                case TextureFormat.D3DFMT_DXT1: return 4;
                case TextureFormat.D3DFMT_DXT3: return 8;
                case TextureFormat.D3DFMT_DXT5: return 8;
                case TextureFormat.D3DFMT_ATI1: return 4;
                case TextureFormat.D3DFMT_ATI2: return 8;
                case TextureFormat.D3DFMT_BC7: return 8;
                case TextureFormat.D3DFMT_A1R5G5B5: return 16;
                case TextureFormat.D3DFMT_A8: return 8;
                case TextureFormat.D3DFMT_A8B8G8R8: return 32;
                case TextureFormat.D3DFMT_L8: return 8;
                case TextureFormat.D3DFMT_A8R8G8B8: return 32;
                case TextureFormat.D3DFMT_X8R8G8B8: return 32;
                default: return 0;
            }
        }

        private static void ComputePitch(Format fmt, int width, int height, out int rowPitch, out int slicePitch)
        {
            switch (fmt)
            {
                case Format.BC1_UNorm:
                case Format.BC4_UNorm:
                {
                    int nbw = Math.Max(1, (width + 3) / 4);
                    int nbh = Math.Max(1, (height + 3) / 4);
                    rowPitch = nbw * 8;
                    slicePitch = rowPitch * nbh;
                    break;
                }
                case Format.BC2_UNorm:
                case Format.BC3_UNorm:
                case Format.BC5_UNorm:
                case Format.BC7_UNorm:
                {
                    int nbw = Math.Max(1, (width + 3) / 4);
                    int nbh = Math.Max(1, (height + 3) / 4);
                    rowPitch = nbw * 16;
                    slicePitch = rowPitch * nbh;
                    break;
                }
                default:
                {
                    int bppBits = BitsPerPixel(fmt);
                    rowPitch = (width * bppBits + 7) / 8;
                    slicePitch = rowPitch * height;
                    break;
                }
            }
        }

        private static int BitsPerPixel(Format fmt)
        {
            switch (fmt)
            {
                case Format.A8_UNorm:
                case Format.R8_UNorm:
                    return 8;
                case Format.B5G5R5A1_UNorm:
                    return 16;
                case Format.R8G8B8A8_UNorm:
                case Format.B8G8R8A8_UNorm:
                case Format.B8G8R8X8_UNorm:
                    return 32;
                default:
                    return 32;
            }
        }
    }
}
