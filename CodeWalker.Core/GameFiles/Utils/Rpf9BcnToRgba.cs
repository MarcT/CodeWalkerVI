// Standard (not BCPack-specific) BC1/BC3/BC4/BC5 block decode to RGBA8888.
// Rpf9BcPack's job is reconstructing standard-compliant BC block bytes from
// the game's custom BCPack compression; this decodes THAT standard output
// the same way any DDS/DXT loader would, using the public BC1-5 formulas
// (no game-specific knowledge needed here at all). BC7 needs the large
// partition-shape tables (64 region patterns per subset count) which
// aren't ported yet -- not handled here.
using System;

namespace CodeWalker.GameFiles
{
    public static class Rpf9BcnToRgba
    {
        private static (byte R, byte G, byte B) Rgb565(ushort c)
        {
            int r5 = (c >> 11) & 0x1F, g6 = (c >> 5) & 0x3F, b5 = c & 0x1F;
            byte r = (byte)((r5 << 3) | (r5 >> 2));
            byte g = (byte)((g6 << 2) | (g6 >> 4));
            byte b = (byte)((b5 << 3) | (b5 >> 2));
            return (r, g, b);
        }

        /// <summary>Decodes one BC1 (DXT1) 8-byte block to 16 RGBA pixels (row-major, 4x4).</summary>
        public static byte[] DecodeBc1Block(byte[] block, int off)
        {
            ushort c0 = (ushort)(block[off] | (block[off + 1] << 8));
            ushort c1 = (ushort)(block[off + 2] | (block[off + 3] << 8));
            var e0 = Rgb565(c0);
            var e1 = Rgb565(c1);
            var pal = new (byte R, byte G, byte B, byte A)[4];
            pal[0] = (e0.R, e0.G, e0.B, 255);
            pal[1] = (e1.R, e1.G, e1.B, 255);
            if (c0 > c1)
            {
                pal[2] = ((byte)((2 * e0.R + e1.R) / 3), (byte)((2 * e0.G + e1.G) / 3), (byte)((2 * e0.B + e1.B) / 3), 255);
                pal[3] = ((byte)((e0.R + 2 * e1.R) / 3), (byte)((e0.G + 2 * e1.G) / 3), (byte)((e0.B + 2 * e1.B) / 3), 255);
            }
            else
            {
                pal[2] = ((byte)((e0.R + e1.R) / 2), (byte)((e0.G + e1.G) / 2), (byte)((e0.B + e1.B) / 2), 255);
                pal[3] = (0, 0, 0, 0);
            }
            uint idx = (uint)(block[off + 4] | (block[off + 5] << 8) | (block[off + 6] << 16) | (block[off + 7] << 24));
            var outp = new byte[16 * 4];
            for (int i = 0; i < 16; i++)
            {
                int sel = (int)((idx >> (2 * i)) & 3);
                outp[i * 4 + 0] = pal[sel].R;
                outp[i * 4 + 1] = pal[sel].G;
                outp[i * 4 + 2] = pal[sel].B;
                outp[i * 4 + 3] = pal[sel].A;
            }
            return outp;
        }

        /// <summary>Decodes one BC4 (ATI1) 8-byte alpha-only block to 16 single-channel bytes.</summary>
        public static byte[] DecodeBc4Block(byte[] block, int off)
        {
            byte a0 = block[off], a1 = block[off + 1];
            var pal = new byte[8];
            pal[0] = a0; pal[1] = a1;
            if (a0 > a1)
            {
                for (int i = 1; i <= 6; i++) pal[1 + i] = (byte)(((7 - i) * a0 + i * a1) / 7);
            }
            else
            {
                for (int i = 1; i <= 4; i++) pal[1 + i] = (byte)(((5 - i) * a0 + i * a1) / 5);
                pal[6] = 0; pal[7] = 255;
            }
            ulong bits = 0;
            for (int i = 0; i < 6; i++) bits |= (ulong)block[off + 2 + i] << (8 * i);
            var outp = new byte[16];
            for (int i = 0; i < 16; i++) outp[i] = pal[(int)((bits >> (3 * i)) & 7)];
            return outp;
        }

        /// <summary>Decodes one BC3 (DXT5) 16-byte block (8 alpha + 8 color) to 16 RGBA pixels.</summary>
        public static byte[] DecodeBc3Block(byte[] block, int off)
        {
            var alpha = DecodeBc4Block(block, off); // alpha sub-block uses the same ramp logic as BC4
            var rgb = DecodeBc1Block(block, off + 8);
            var outp = new byte[16 * 4];
            for (int i = 0; i < 16; i++)
            {
                outp[i * 4 + 0] = rgb[i * 4 + 0];
                outp[i * 4 + 1] = rgb[i * 4 + 1];
                outp[i * 4 + 2] = rgb[i * 4 + 2];
                outp[i * 4 + 3] = alpha[i];
            }
            return outp;
        }

        /// <summary>Decodes one BC5 (ATI2) 16-byte two-channel block (R + G, each BC4-coded) to 16 RGBA pixels (B=0, A=255).</summary>
        public static byte[] DecodeBc5Block(byte[] block, int off)
        {
            var r = DecodeBc4Block(block, off);
            var g = DecodeBc4Block(block, off + 8);
            var outp = new byte[16 * 4];
            for (int i = 0; i < 16; i++)
            {
                outp[i * 4 + 0] = r[i];
                outp[i * 4 + 1] = g[i];
                outp[i * 4 + 2] = 0;
                outp[i * 4 + 3] = 255;
            }
            return outp;
        }

        private static int BlockBytes(Rpf9TexFmt fmt)
        {
            switch (fmt)
            {
                case Rpf9TexFmt.Bc1: return 8;
                case Rpf9TexFmt.Bc3: return 16;
                case Rpf9TexFmt.Bc4: return 8;
                case Rpf9TexFmt.Bc5: return 16;
                default: throw new NotSupportedException($"{fmt}: no standard RGBA decode ported (BC7 needs partition-shape tables not yet ported; BC6H is undecoded entirely)");
            }
        }

        /// <summary>Decodes a full mip's standard BC-block bytes (as Rpf9BcPack/Read
        /// produces) to a flat RGBA8888 buffer, row-major, width*height*4 bytes.
        /// width/height need not be block-aligned; partial edge blocks are cropped.</summary>
        public static byte[] DecodeToRgba(byte[] blockData, uint width, uint height, Rpf9TexFmt fmt)
        {
            int bw = (int)((width + 3) / 4), bh = (int)((height + 3) / 4);
            int stepBytes = BlockBytes(fmt);
            var outp = new byte[width * height * 4];
            int off = 0;
            for (int by = 0; by < bh; by++)
            {
                for (int bx = 0; bx < bw; bx++)
                {
                    if (off + stepBytes > blockData.Length) return outp; // truncated input -- return what we have
                    byte[] px = fmt == Rpf9TexFmt.Bc1 ? DecodeBc1Block(blockData, off)
                        : fmt == Rpf9TexFmt.Bc3 ? DecodeBc3Block(blockData, off)
                        : fmt == Rpf9TexFmt.Bc4 ? Expand1ChannelToRgba(DecodeBc4Block(blockData, off))
                        : DecodeBc5Block(blockData, off);
                    off += stepBytes;
                    for (int py = 0; py < 4; py++)
                    {
                        int dy = by * 4 + py;
                        if (dy >= height) continue;
                        for (int px2 = 0; px2 < 4; px2++)
                        {
                            int dx = bx * 4 + px2;
                            if (dx >= width) continue;
                            int srcIdx = (py * 4 + px2) * 4;
                            int dstIdx = (int)((dy * width + dx) * 4);
                            outp[dstIdx + 0] = px[srcIdx + 0];
                            outp[dstIdx + 1] = px[srcIdx + 1];
                            outp[dstIdx + 2] = px[srcIdx + 2];
                            outp[dstIdx + 3] = px[srcIdx + 3];
                        }
                    }
                }
            }
            return outp;
        }

        private static byte[] Expand1ChannelToRgba(byte[] gray16)
        {
            var outp = new byte[16 * 4];
            for (int i = 0; i < 16; i++)
            {
                outp[i * 4 + 0] = gray16[i];
                outp[i * 4 + 1] = gray16[i];
                outp[i * 4 + 2] = gray16[i];
                outp[i * 4 + 3] = 255;
            }
            return outp;
        }

        public static bool CanDecode(Rpf9TexFmt fmt) => fmt == Rpf9TexFmt.Bc1 || fmt == Rpf9TexFmt.Bc3 || fmt == Rpf9TexFmt.Bc4 || fmt == Rpf9TexFmt.Bc5;
    }
}
