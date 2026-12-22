// Standard BC1 (DXT1) encoder: RGBA -> block bytes, the inverse of
// Rpf9BcnToRgba's BC1 decode. Baseline bounding-box endpoint selection
// (min/max corners of the block's own color range) -- not the highest
// quality encode (no cluster-fit/PCA), but a correct, standard round-trip:
// decoding its own output reproduces the same quantized colors every real
// DXT1 encoder would also only approximate. Needed for PNG-import support
// on the texture viewer; BC3/4/5/7 encode isn't ported yet.
using System;

namespace CodeWalker.GameFiles
{
    public static class Rpf9BcnFromRgba
    {
        private static ushort ToRgb565(byte r, byte g, byte b) =>
            (ushort)(((r >> 3) << 11) | ((g >> 2) << 5) | (b >> 3));

        public static void EncodeBc1Block(byte[] rgba16px, byte[] outp, int outOff)
        {
            byte minR = 255, minG = 255, minB = 255, maxR = 0, maxG = 0, maxB = 0;
            bool anyAlphaZero = false;
            for (int i = 0; i < 16; i++)
            {
                byte r = rgba16px[i * 4 + 0], g = rgba16px[i * 4 + 1], b = rgba16px[i * 4 + 2], a = rgba16px[i * 4 + 3];
                if (a < 128) anyAlphaZero = true;
                if (r < minR) minR = r; if (g < minG) minG = g; if (b < minB) minB = b;
                if (r > maxR) maxR = r; if (g > maxG) maxG = g; if (b > maxB) maxB = b;
            }

            ushort c0 = ToRgb565(maxR, maxG, maxB);
            ushort c1 = ToRgb565(minR, minG, minB);
            if (anyAlphaZero && c0 == c1 && c0 > 0) c0--; // force c0<=c1 path (4-color w/ transparent) only when genuinely needed
            if (anyAlphaZero && c0 > c1) { var t = c0; c0 = c1; c1 = t; }
            else if (!anyAlphaZero && c0 == c1) { /* flat block: any ordering fine */ }
            else if (!anyAlphaZero && c0 < c1) { var t = c0; c0 = c1; c1 = t; }

            var e0 = From565(c0); var e1 = From565(c1);
            var pal = new (int R, int G, int B, bool transparent)[4];
            pal[0] = (e0.R, e0.G, e0.B, false);
            pal[1] = (e1.R, e1.G, e1.B, false);
            if (c0 > c1)
            {
                pal[2] = ((2 * e0.R + e1.R) / 3, (2 * e0.G + e1.G) / 3, (2 * e0.B + e1.B) / 3, false);
                pal[3] = ((e0.R + 2 * e1.R) / 3, (e0.G + 2 * e1.G) / 3, (e0.B + 2 * e1.B) / 3, false);
            }
            else
            {
                pal[2] = ((e0.R + e1.R) / 2, (e0.G + e1.G) / 2, (e0.B + e1.B) / 2, false);
                pal[3] = (0, 0, 0, true);
            }

            uint indices = 0;
            for (int i = 0; i < 16; i++)
            {
                byte r = rgba16px[i * 4 + 0], g = rgba16px[i * 4 + 1], b = rgba16px[i * 4 + 2], a = rgba16px[i * 4 + 3];
                int best = 0; long bestD = long.MaxValue;
                for (int p = 0; p < 4; p++)
                {
                    if (pal[p].transparent)
                    {
                        if (a >= 128) continue;
                        best = p; bestD = -1; break;
                    }
                    if (a < 128 && !anyAlphaZero) continue;
                    long dr = r - pal[p].R, dg = g - pal[p].G, db = b - pal[p].B;
                    long d = dr * dr + dg * dg + db * db;
                    if (d < bestD) { bestD = d; best = p; }
                }
                indices |= (uint)best << (2 * i);
            }

            outp[outOff + 0] = (byte)(c0 & 0xFF);
            outp[outOff + 1] = (byte)(c0 >> 8);
            outp[outOff + 2] = (byte)(c1 & 0xFF);
            outp[outOff + 3] = (byte)(c1 >> 8);
            outp[outOff + 4] = (byte)(indices & 0xFF);
            outp[outOff + 5] = (byte)((indices >> 8) & 0xFF);
            outp[outOff + 6] = (byte)((indices >> 16) & 0xFF);
            outp[outOff + 7] = (byte)((indices >> 24) & 0xFF);
        }

        private static (int R, int G, int B) From565(ushort c)
        {
            int r5 = (c >> 11) & 0x1F, g6 = (c >> 5) & 0x3F, b5 = c & 0x1F;
            return ((r5 << 3) | (r5 >> 2), (g6 << 2) | (g6 >> 4), (b5 << 3) | (b5 >> 2));
        }

        /// <summary>Encodes a full RGBA8888 image (row-major, width*height*4 bytes)
        /// to BC1 block bytes. Pads edge blocks by repeating the last valid pixel.</summary>
        public static byte[] EncodeFromRgba(byte[] rgba, int width, int height)
        {
            int bw = (width + 3) / 4, bh = (height + 3) / 4;
            var outp = new byte[bw * bh * 8];
            var block = new byte[16 * 4];
            int outOff = 0;
            for (int by = 0; by < bh; by++)
            {
                for (int bx = 0; bx < bw; bx++)
                {
                    for (int py = 0; py < 4; py++)
                    {
                        int sy = Math.Min(by * 4 + py, height - 1);
                        for (int px = 0; px < 4; px++)
                        {
                            int sx = Math.Min(bx * 4 + px, width - 1);
                            int srcIdx = (sy * width + sx) * 4;
                            int dstIdx = (py * 4 + px) * 4;
                            block[dstIdx + 0] = rgba[srcIdx + 0];
                            block[dstIdx + 1] = rgba[srcIdx + 1];
                            block[dstIdx + 2] = rgba[srcIdx + 2];
                            block[dstIdx + 3] = rgba[srcIdx + 3];
                        }
                    }
                    EncodeBc1Block(block, outp, outOff);
                    outOff += 8;
                }
            }
            return outp;
        }
    }
}
