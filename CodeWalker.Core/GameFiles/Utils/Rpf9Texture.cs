// RPF9 (GTA VI) ".ttpf" texture store container. Ported from SixNG's
// crates/sixng-core/src/ttpf.rs (RDS5 header / chunk table / ETPF index) and
// src/texture.rs (the Fmt DXGI table); credited there, not independent work.
//
// BCPack (the Xbox Series hardware texture codec on top of BCn blocks) is
// now decoded for BC1/BC3/BC4/BC5/BC7 -- see Rpf9BcPack.cs (Rpf9Bc1/Rpf9Bcn/
// Rpf9Bc7) for the real port and its own header note on why it goes past
// forge9's pinned bcpack-rs revision. Only BC6H remains undecoded: upstream
// bcpack-rs has no BC6H block-rebuild at all yet (not a gap in this port).
//
// The store container itself (real textures enumerated by hash/width/
// height/format/tile-mode/mip-count) and the two non-BCPack chunk kinds
// (stored, plain zlib) are self-contained, no external dependency.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace CodeWalker.GameFiles
{
    public enum Rpf9TexFmt
    {
        Bc1, Bc2, Bc3, Bc4, Bc5, Bc6u, Bc6s, Bc7,
        Rgba8, Bgra8, R8, A8, Rg8, R16f, R16, Rgba16, Rgba16f, R32f, Rg16f, Rgb10a2,
        Unknown
    }

    public static class Rpf9TexFmtHelper
    {
        public static Rpf9TexFmt FromDxgi(uint f)
        {
            if (f >= 70 && f <= 72) return Rpf9TexFmt.Bc1;
            if (f >= 73 && f <= 75) return Rpf9TexFmt.Bc2;
            if (f >= 76 && f <= 78) return Rpf9TexFmt.Bc3;
            if (f >= 79 && f <= 81) return Rpf9TexFmt.Bc4;
            if (f >= 82 && f <= 84) return Rpf9TexFmt.Bc5;
            if (f == 94 || f == 95) return Rpf9TexFmt.Bc6u;
            if (f == 96) return Rpf9TexFmt.Bc6s;
            if (f >= 97 && f <= 99) return Rpf9TexFmt.Bc7;
            if ((f >= 27 && f <= 29) || f == 30 || f == 31 || f == 32) return Rpf9TexFmt.Rgba8;
            if (f == 87 || f == 88 || f == 90 || f == 91) return Rpf9TexFmt.Bgra8;
            if (f >= 60 && f <= 64) return Rpf9TexFmt.R8;
            if (f == 65) return Rpf9TexFmt.A8;
            if (f >= 48 && f <= 52) return Rpf9TexFmt.Rg8;
            if (f == 54) return Rpf9TexFmt.R16f;
            if (f == 53 || f == 56 || f == 57) return Rpf9TexFmt.R16;
            if (f == 11) return Rpf9TexFmt.Rgba16;
            if (f == 10) return Rpf9TexFmt.Rgba16f;
            if (f >= 39 && f <= 41) return Rpf9TexFmt.R32f;
            if (f == 33 || f == 34) return Rpf9TexFmt.Rg16f;
            if (f >= 23 && f <= 25) return Rpf9TexFmt.Rgb10a2;
            return Rpf9TexFmt.Unknown;
        }

        public static uint BlockDim(this Rpf9TexFmt fmt)
        {
            switch (fmt)
            {
                case Rpf9TexFmt.Rgba8: case Rpf9TexFmt.Bgra8: case Rpf9TexFmt.R8: case Rpf9TexFmt.A8:
                case Rpf9TexFmt.Rg8: case Rpf9TexFmt.R16f: case Rpf9TexFmt.R16: case Rpf9TexFmt.Rgba16:
                case Rpf9TexFmt.Rgba16f: case Rpf9TexFmt.R32f: case Rpf9TexFmt.Rg16f: case Rpf9TexFmt.Rgb10a2:
                case Rpf9TexFmt.Unknown:
                    return 1;
                default:
                    return 4;
            }
        }

        public static uint BytesPerElem(this Rpf9TexFmt fmt)
        {
            switch (fmt)
            {
                case Rpf9TexFmt.Bc1: case Rpf9TexFmt.Bc4: return 8;
                case Rpf9TexFmt.Bc2: case Rpf9TexFmt.Bc3: case Rpf9TexFmt.Bc5:
                case Rpf9TexFmt.Bc6u: case Rpf9TexFmt.Bc6s: case Rpf9TexFmt.Bc7: return 16;
                case Rpf9TexFmt.Rgba8: case Rpf9TexFmt.Bgra8: case Rpf9TexFmt.R32f:
                case Rpf9TexFmt.Rg16f: case Rpf9TexFmt.Rgb10a2: return 4;
                case Rpf9TexFmt.Rg8: case Rpf9TexFmt.R16f: case Rpf9TexFmt.R16: return 2;
                case Rpf9TexFmt.Rgba16: case Rpf9TexFmt.Rgba16f: return 8;
                case Rpf9TexFmt.R8: case Rpf9TexFmt.A8: return 1;
                default: return 0;
            }
        }

        public static string DxgiName(uint f)
        {
            switch (f)
            {
                case 2: return "R32G32B32A32_FLOAT";
                case 10: return "R16G16B16A16_FLOAT";
                case 11: return "R16G16B16A16_UNORM";
                case 24: return "R10G10B10A2_UNORM";
                case 26: return "R11G11B10_FLOAT";
                case 28: return "R8G8B8A8_UNORM";
                case 29: return "R8G8B8A8_UNORM_SRGB";
                case 34: return "R16G16_FLOAT";
                case 41: return "R32_FLOAT";
                case 49: return "R8G8_UNORM";
                case 54: return "R16_FLOAT";
                case 56: return "R16_UNORM";
                case 61: return "R8_UNORM";
                case 65: return "A8_UNORM";
                case 71: return "BC1_UNORM";
                case 72: return "BC1_UNORM_SRGB";
                case 74: return "BC2_UNORM";
                case 75: return "BC2_UNORM_SRGB";
                case 77: return "BC3_UNORM";
                case 78: return "BC3_UNORM_SRGB";
                case 80: return "BC4_UNORM";
                case 81: return "BC4_SNORM";
                case 83: return "BC5_UNORM";
                case 84: return "BC5_SNORM";
                case 87: return "B8G8R8A8_UNORM";
                case 91: return "B8G8R8A8_UNORM_SRGB";
                case 95: return "BC6H_UF16";
                case 96: return "BC6H_SF16";
                case 98: return "BC7_UNORM";
                case 99: return "BC7_UNORM_SRGB";
                default: return "DXGI_" + f;
            }
        }
    }

    public class Rpf9TexEntry
    {
        public ulong Hash;
        public uint Width, Height;
        public uint DxgiFormat;
        public ulong Virt;
        public ulong Size;
        public uint D0, D1;
        public ulong Loc;

        public uint TileMode => (D1 >> 24) & 0xF;
        public uint Kind => (D1 >> 20) & 0xF;
        public bool Is3D => Kind == 6;
        public uint Slices => ((D1 >> 10) & 0x3FF) + 1;

        /// <summary>Mip count: d0 bits 28-31 + 1, with the cube-map and
        /// single-tile-mode-1 exceptions SixNG's TtpfTex::mips documents.
        /// Does not include the "fix_mip_counts" store-spacing correction
        /// (that needs the full sorted texture list; not ported here).</summary>
        public uint Mips()
        {
            uint field = D0 >> 28;
            uint tm = TileMode;
            if (tm >= 9 && tm <= 12)
            {
                uint full = 32u - LeadingZeroCount(Math.Max(Width, Height));
                uint m = field + tm - 9;
                return Math.Min(Math.Max(m, 1), full);
            }
            if (tm == 1 && field == 1) return 1;
            return field + 1;
        }

        public Rpf9TexFmt Fmt => Rpf9TexFmtHelper.FromDxgi(DxgiFormat);

        private static uint LeadingZeroCount(uint v)
        {
            if (v == 0) return 32;
            uint n = 0;
            while ((v & 0x8000_0000u) == 0) { v <<= 1; n++; }
            return n;
        }
    }

    /// <summary>One chunk-table entry: (file offset, virtual offset, flags, trailing pad bytes).</summary>
    public struct Rpf9TexChunk
    {
        public ulong FileOffset, VirtOffset, Pad;
        public byte Flags;
    }

    /// <summary>A real RDS5 ".ttpf" texture store container: header, chunk
    /// table, ETPF texture index. Ported from SixNG's Ttpf::open.</summary>
    public class Rpf9TtpfStore
    {
        public string Path;
        public List<Rpf9TexChunk> Chunks = new List<Rpf9TexChunk>();
        public ulong VirtSize;
        public List<Rpf9TexEntry> Textures = new List<Rpf9TexEntry>();
        private Dictionary<ulong, int> _byHash = new Dictionary<ulong, int>();

        public const byte CodecBc1 = 0x04;
        public const byte CodecBc3 = 0x0C;
        public const byte CodecBc4 = 0x10;
        public const byte CodecBc5 = 0x14;
        public const byte CodecBc6H = 0x18;
        public const byte CodecBc7 = 0x1C;

        public static bool IsBcPack(byte fl) => (fl & 0x1C) != 0;

        /// <summary>BCPack codecs this port cannot decode. BC1/BC3/BC4/BC5/
        /// BC7 are all decoded in <see cref="Read"/> now (ported from
        /// upstream bcpack-rs's current master, past the revision forge9
        /// pins, which fully solved BC3/4/5/7 -- see Rpf9BcPack.cs's header
        /// comment). Only BC6H remains undecoded; upstream has no BC6H
        /// rebuild at all yet.</summary>
        public static bool IsUndecoded(byte fl) => IsBcPack(fl) && (byte)(fl & 0x3F) == CodecBc6H;

        private static (ulong file, ulong virt, byte flags, ulong pad) ChunkEntry(uint a, uint b)
        {
            ulong file = ((ulong)(a & 0x3FF_FFFF)) << 8;
            ulong virt = 0x1000ul + (ulong)(b & 0xF_FFFF) * 0x4000ul + (ulong)(a >> 30) * 0x1000ul;
            byte flags = (byte)((a >> 24) & 0xFC);
            ulong pad = (ulong)(b >> 20);
            return (file, virt, flags, pad);
        }

        public static Rpf9TtpfStore Open(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read))
            using (var br = new BinaryReader(fs))
            {
                byte[] h = br.ReadBytes(24);
                if (h[0] != 'R' || h[1] != 'D' || h[2] != 'S' || h[3] != '5')
                    throw new Exception("not an RDS5 store");
                int n = (int)BitConverter.ToUInt32(h, 4);
                ulong virtSize = BitConverter.ToUInt32(h, 8) | ((ulong)h[12] << 32);

                int tableCount = Math.Max(0, n - 1);
                byte[] t = br.ReadBytes(8 * tableCount);
                var store = new Rpf9TtpfStore { Path = path, VirtSize = virtSize };
                for (int i = 0; i + 8 <= t.Length; i += 8)
                {
                    uint a = BitConverter.ToUInt32(t, i);
                    uint b = BitConverter.ToUInt32(t, i + 4);
                    if (a == 0 && b == 0) break;
                    var (file, virt, flags, pad) = ChunkEntry(a, b);
                    store.Chunks.Add(new Rpf9TexChunk { FileOffset = file, VirtOffset = virt, Flags = flags, Pad = pad });
                }

                long eoff = (0x10 + 8 * n + 0xFF) & ~0xFF;
                fs.Position = eoff;
                byte[] e = br.ReadBytes(16);
                if (e[0] != 'E' || e[1] != 'T' || e[2] != 'P' || e[3] != 'F')
                    throw new Exception($"no ETPF index at 0x{eoff:x}");
                int nt = (int)BitConverter.ToUInt32(e, 8);
                byte[] body = br.ReadBytes(24 * nt);
                for (int i = 0; i < nt; i++)
                {
                    uint d0 = BitConverter.ToUInt32(body, 16 * i);
                    uint d1 = BitConverter.ToUInt32(body, 16 * i + 4);
                    ulong loc = BitConverter.ToUInt64(body, 16 * i + 8);
                    ulong hash = BitConverter.ToUInt64(body, 16 * nt + 8 * i);
                    var tex = new Rpf9TexEntry
                    {
                        Hash = hash,
                        Width = (d0 & 0x3FFF) + 1,
                        Height = ((d0 >> 14) & 0x3FFF) + 1,
                        DxgiFormat = (d1 >> 3) & 0x7F,
                        Virt = (loc & 0x1F_FFFF) * 0x1000ul + 0x1000ul,
                        D0 = d0,
                        D1 = d1,
                        Loc = loc,
                    };
                    store.Textures.Add(tex);
                }
                for (int i = 0; i < store.Textures.Count; i++) store._byHash[store.Textures[i].Hash] = i;
                return store;
            }
        }

        public Rpf9TexEntry Get(ulong hash) => _byHash.TryGetValue(hash, out int i) ? Textures[i] : null;

        /// <summary>Reads [virt, virt+len) of the store's virtual space,
        /// decoding only stored and plain-zlib chunks; BCPack chunk bytes
        /// are left zero and counted in <paramref name="undecodedBytes"/>
        /// (see the file header comment for why).</summary>
        public byte[] Read(ulong virt, ulong len, out ulong undecodedBytes)
        {
            byte[] outBuf = new byte[len];
            ulong end = virt + len;
            ulong skipped = 0;
            using (var fs = new FileStream(Path, FileMode.Open, FileAccess.Read))
            {
                for (int i = 0; i + 1 < Chunks.Count; i++)
                {
                    var c0 = Chunks[i];
                    var c1 = Chunks[i + 1];
                    if (c1.VirtOffset <= virt || c0.VirtOffset >= end) continue;
                    if (IsUndecoded(c0.Flags))
                    {
                        skipped += Math.Min(end, c1.VirtOffset) - Math.Max(virt, c0.VirtOffset);
                        continue;
                    }
                    long compLen = (long)(c1.FileOffset - c0.FileOffset) - (long)c0.Pad;
                    if (compLen < 0) compLen = 0;
                    fs.Position = (long)c0.FileOffset;
                    byte[] comp = new byte[compLen];
                    int got = 0;
                    while (got < comp.Length) { int r = fs.Read(comp, got, comp.Length - got); if (r == 0) break; got += r; }

                    byte[] raw;
                    byte codec = (byte)(c0.Flags & 0x3F);
                    if (codec == 0)
                    {
                        raw = comp; // stored
                    }
                    else if (codec == CodecBc1)
                    {
                        // BCPack BC1 -- upstream's one fully-solved codec (see
                        // Rpf9BcPack.cs). Chunk's virtual span is whole BC1
                        // blocks, 8 bytes each.
                        try
                        {
                            long virtSpan = (long)(c1.VirtOffset - c0.VirtOffset);
                            int blocks = (int)(virtSpan / 8);
                            raw = Rpf9Bc1.Decode(comp, blocks).Blocks;
                        }
                        catch
                        {
                            skipped += Math.Min(end, c1.VirtOffset) - Math.Max(virt, c0.VirtOffset);
                            continue;
                        }
                    }
                    else if (codec == CodecBc4)
                    {
                        try
                        {
                            long virtSpan = (long)(c1.VirtOffset - c0.VirtOffset);
                            raw = Rpf9Bcn.Decode(Rpf9Bcn.BC4, comp, (int)virtSpan).Blocks;
                        }
                        catch
                        {
                            skipped += Math.Min(end, c1.VirtOffset) - Math.Max(virt, c0.VirtOffset);
                            continue;
                        }
                    }
                    else if (codec == CodecBc3 || codec == CodecBc5)
                    {
                        try
                        {
                            long virtSpan = (long)(c1.VirtOffset - c0.VirtOffset);
                            var layout = codec == CodecBc3 ? Rpf9Bcn.BC3 : Rpf9Bcn.BC5;
                            raw = Rpf9Bcn.Decode(layout, comp, (int)virtSpan).Blocks;
                        }
                        catch
                        {
                            skipped += Math.Min(end, c1.VirtOffset) - Math.Max(virt, c0.VirtOffset);
                            continue;
                        }
                    }
                    else if (codec == CodecBc7)
                    {
                        try
                        {
                            long virtSpan = (long)(c1.VirtOffset - c0.VirtOffset);
                            raw = Rpf9Bc7.Decode(comp, (int)virtSpan).Blocks;
                        }
                        catch
                        {
                            skipped += Math.Min(end, c1.VirtOffset) - Math.Max(virt, c0.VirtOffset);
                            continue;
                        }
                    }
                    else
                    {
                        // Plain zlib (any flags byte with a nonzero low 6 bits
                        // that isn't a recognized BCPack codec -- SixNG's
                        // "else" branch, used by 5 chunks in every store).
                        try
                        {
                            using (var ms = new MemoryStream(comp))
                            {
                                ms.Position = 2; // skip zlib header, .NET speaks raw deflate
                                using (var ds = new DeflateStream(ms, CompressionMode.Decompress))
                                using (var o = new MemoryStream())
                                {
                                    ds.CopyTo(o);
                                    raw = o.ToArray();
                                }
                            }
                        }
                        catch
                        {
                            skipped += Math.Min(end, c1.VirtOffset) - Math.Max(virt, c0.VirtOffset);
                            continue;
                        }
                    }

                    ulong s = Math.Max(virt, c0.VirtOffset);
                    ulong e2 = Math.Min(end, Math.Min(c1.VirtOffset, c0.VirtOffset + (ulong)raw.Length));
                    if (e2 > s)
                    {
                        Array.Copy(raw, (long)(s - c0.VirtOffset), outBuf, (long)(s - virt), (long)(e2 - s));
                    }
                }
            }
            undecodedBytes = skipped;
            return outBuf;
        }
    }
}
