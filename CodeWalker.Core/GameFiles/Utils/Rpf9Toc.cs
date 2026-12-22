// RPF9 (GTA VI) table of contents: a small column store behind the 0x40-byte
// header, read through an Rpf9Crypto. Ported from SixNG's
// crates/sixng-core/src/rpf9toc.rs (credited there; not independent work) --
// see that file's own doc comment for the full byte-level layout. Summary:
//
//   0x00 header, plain: 0x04 toc_end, 0x08 idx_end, 0x1a u16 nsec,
//        0x1c u32 bsz, 0x20 u16 ncol, 0x22 u16 n22, 0x24 u32 rows, 0x2c u8 w,
//        0x2e u8 crypto selector, 0x30 u32 tail
//   A = 0x40            section table: nsec x { u16 id, u16, u32 offset from B }
//   B = A + align16(nsec*8)  block of bsz bytes holding the sections
//                       [A, B) and [B, B+bsz-tail): block cipher, built-in key
//                       picked by the selector, one chained run.
//                       Section 1 = { u32 key id, u16 type, 16-byte IV at +6 }:
//                       with that key, [B+bsz-tail, B+bsz) and then
//                       [B+bsz, idx_end), chained (IV reset for types 3..5).
//   C = align16(B + bsz)  column table: ncol x { u64 name hash, u32 count,
//                       u32 offset, u16 element size, u16 flags }
//   D = C + ncol*24     row index: for each row, one w-byte element index per
//                       flag-0 column, in column order; all ones = no value
//   T = align8(D + ..)  column data; a flag-0 column's elements start at
//                       T + offset. A flag-1 column has one element per row,
//                       starting at idx_end.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CodeWalker.GameFiles
{
    public class Rpf9Column
    {
        public ulong Hash;
        public uint Count;
        public uint Offset;
        public ushort ElemSize;
        public ushort Flags;
    }

    public class Rpf9CryptoRecord
    {
        public uint KeyId;
        public ushort Kind;
        public byte[] Iv; // 16 bytes
        /// <summary>first, on, off, tail, and one value not understood yet.</summary>
        public ulong[] Pattern; // 5
    }

    public class Rpf9FileEntry
    {
        public uint Row;
        /// <summary>Offset from the start of the archive.</summary>
        public ulong Offset;
        public uint Flags;
        public ulong Stored;
        public ulong Unpacked;
        public Rpf9CryptoRecord Crypto;
        /// <summary>Set for a resource entry: (q, resource type). Flags is 0 then and Unpacked is the size of the first part.</summary>
        public (ulong Q, uint ResourceType)? Resource;
        /// <summary>joaat of the entry's real name; null if this archive has no name-hash column, or none for this row.</summary>
        public uint? NameHash;

        /// <summary>Where the data starts in the stored bytes.</summary>
        public int DataStart => Resource.HasValue ? Rpf9Toc.ResourcePrefix : 0;
    }

    public class Rpf9TocException : Exception
    {
        public Rpf9TocException(string message) : base(message) { }
    }

    public class Rpf9Toc
    {
        public const ulong ColEntry = 0x33f70dfaf2c50989;
        public const ulong ColCrypto = 0x286030a358a789fb;
        public const ulong ColResource = 0xba180afb232d1b4b;
        public const ulong ColFileId = 0x73bcb72dce74f11f;
        /// <summary>joaat of the entry's real (lowercase) name, one u32 per
        /// row. Credited to forge9 (src/rpf9/entry.rs's NAME_HASHES); the
        /// name string itself is never stored, only this hash -- see
        /// Rpf9Hashes.cs for recovering it.</summary>
        public const ulong ColNameHash = 0xb7076b6245d35fb5;
        /// <summary>A resource's data starts after this many zero bytes.</summary>
        public const int ResourcePrefix = 16;
        /// <summary>Entry flag: the stored bytes are one raw deflate stream.</summary>
        public const uint FlagRawDeflate = 0x100;
        private const uint MaxToc = 1 << 28;

        public byte[] Raw;
        public byte Selector;
        public uint Rows;
        public byte IndexWidth;
        public List<Rpf9Column> Columns;
        /// <summary>Section id -> offset in Raw.</summary>
        public List<(ushort Id, int Offset)> Sections;
        private List<int> _indexed;
        private int _d, _t, _idxEnd;

        private static int R16(int x) => (x + 15) & ~15;
        private static ushort U16(byte[] b, int o) => BitConverter.ToUInt16(b, o);
        private static uint U32(byte[] b, int o) => BitConverter.ToUInt32(b, o);
        private static ulong U64(byte[] b, int o) => BitConverter.ToUInt64(b, o);

        /// <summary>Read and decrypt the table of contents of the archive that
        /// starts at <paramref name="basePos"/> (0 for a file on disk, the
        /// entry offset for a nested archive).</summary>
        public static Rpf9Toc Open(Rpf9Crypto crypto, Stream f, long basePos)
        {
            byte[] h = new byte[0x40];
            f.Seek(basePos, SeekOrigin.Begin);
            ReadExact(f, h, 0x40);
            if (h[0] != (byte)'9' || h[1] != (byte)'F' || h[2] != (byte)'P' || h[3] != (byte)'R')
                throw new Rpf9TocException($"not an RPF9 archive at {basePos:x}");
            uint tocEnd = U32(h, 4);
            int idxEnd = (int)U32(h, 8);
            if (tocEnd < 0x40 || tocEnd > MaxToc)
                throw new Rpf9TocException($"table of contents size {tocEnd:x} is not plausible");
            Array.Resize(ref h, (int)tocEnd);
            ReadExact(f, h, (int)tocEnd - 0x40, 0x40);

            int nsec = U16(h, 0x1a);
            int bsz = (int)U32(h, 0x1c);
            int tail = (int)U32(h, 0x30);
            byte selector = h[0x2e];
            int a = 0x40;
            int b = a + R16(nsec * 8);
            if (tail > bsz || b + bsz > h.Length || idxEnd > h.Length)
                throw new Rpf9TocException("table of contents header does not add up");

            if (selector != 0)
            {
                int mode = (selector & 1) + 1;
                if (mode != 2)
                    throw new Rpf9TocException($"header crypto mode {mode} is not supported");
                var ctx = crypto.HeaderKey((byte)(selector >> 1));
                BlockDecryptSpan(crypto, ctx, h, a, b);
                BlockDecryptSpan(crypto, ctx, h, b, b + bsz - tail);
            }

            var sections = new List<(ushort Id, int Offset)>();
            for (int i = 0; i < nsec; i++)
            {
                int o = a + i * 8;
                sections.Add((U16(h, o), b + (int)U32(h, o + 4)));
            }
            var keyDesc = sections.FirstOrDefault(s => s.Id == 1);
            if (sections.Any(s => s.Id == 1))
            {
                int d = keyDesc.Offset;
                if (d + 22 > h.Length)
                    throw new Rpf9TocException("key descriptor is outside the table");
                uint keyId = U32(h, d);
                ushort kind = U16(h, d + 4);
                byte[] iv = new byte[16];
                Array.Copy(h, d + 6, iv, 0, 16);
                var ctx = crypto.BlockKey(keyId, iv);
                int s0 = b + bsz - tail;
                if (tail != 0)
                {
                    BlockDecryptSpan(crypto, ctx, h, s0, s0 + tail);
                    if (kind >= 3 && kind <= 5)
                        crypto.BlockReset(ctx, iv);
                }
                BlockDecryptSpan(crypto, ctx, h, b + bsz, idxEnd);
            }
            return Parse(h, sections);
        }

        private static void BlockDecryptSpan(Rpf9Crypto crypto, IntPtr ctx, byte[] h, int from, int to)
        {
            if (from < 0 || to > h.Length || from > to)
                throw new Rpf9TocException($"table of contents: span {from:x}..{to:x} is outside the table");
            byte[] span = new byte[to - from];
            Array.Copy(h, from, span, 0, span.Length);
            crypto.BlockDecrypt(ctx, span);
            Array.Copy(span, 0, h, from, span.Length);
        }

        private static void ReadExact(Stream f, byte[] buf, int count, int offset = 0)
        {
            int got = 0;
            while (got < count)
            {
                int n = f.Read(buf, offset + got, count - got);
                if (n == 0) throw new Rpf9TocException("table of contents is cut short");
                got += n;
            }
        }

        private static Rpf9Toc Parse(byte[] raw, List<(ushort Id, int Offset)> sections)
        {
            byte[] h = raw;
            int nsec = U16(h, 0x1a);
            int bsz = (int)U32(h, 0x1c);
            int ncol = U16(h, 0x20);
            int n22 = U16(h, 0x22);
            uint rows = U32(h, 0x24);
            byte w = h[0x2c];
            int idxEnd = (int)U32(h, 8);
            int c = R16(0x40 + R16(nsec * 8) + bsz);
            int d = c + ncol * 24;
            if (d > h.Length)
                throw new Rpf9TocException("column table is outside the table of contents");
            var columns = new List<Rpf9Column>(ncol);
            for (int i = 0; i < ncol; i++)
            {
                int o = c + i * 24;
                columns.Add(new Rpf9Column { Hash = U64(h, o), Count = U32(h, o + 8), Offset = U32(h, o + 12), ElemSize = U16(h, o + 16), Flags = U16(h, o + 18) });
            }
            var indexed = Enumerable.Range(0, ncol).Where(i => columns[i].Flags == 0).ToList();
            if (ncol != 0 && (w < 1 || w > 4))
                throw new Rpf9TocException($"row index width {w} is not supported");
            if (indexed.Count + n22 != ncol)
                throw new Rpf9TocException($"column flags do not match the header ({indexed.Count} indexed of {ncol}, header says {n22} direct): wrong key or unknown layout");
            int t = (d + indexed.Count * (int)rows * w + 7) & ~7;
            if (t > h.Length)
                throw new Rpf9TocException("row index is outside the table of contents");
            return new Rpf9Toc { Raw = raw, Selector = h[0x2e], Rows = rows, IndexWidth = w, Columns = columns, Sections = sections, _indexed = indexed, _d = d, _t = t, _idxEnd = idxEnd };
        }

        public int? Column(ulong hash)
        {
            int i = Columns.FindIndex(cc => cc.Hash == hash);
            return i < 0 ? (int?)null : i;
        }

        /// <summary>Element index of row in column col; null when the row has no value.</summary>
        public uint? Index(int col, uint row)
        {
            if (row >= Rows) return null;
            if (col >= Columns.Count) return null;
            if (Columns[col].Flags != 0) return row;
            int j = _indexed.IndexOf(col);
            if (j < 0) return null;
            int w = IndexWidth;
            int o = _d + ((int)row * _indexed.Count + j) * w;
            if (o + w > Raw.Length) return null;
            uint v = 0;
            for (int k = 0; k < w; k++) v |= (uint)Raw[o + k] << (8 * k);
            uint none = w == 4 ? uint.MaxValue : (1u << (8 * w)) - 1;
            return v == none ? (uint?)null : v;
        }

        /// <summary>The bytes of element i of column col.</summary>
        public byte[] Cell(int col, uint i)
        {
            if (col >= Columns.Count) return null;
            var cc = Columns[col];
            int sz = cc.ElemSize;
            int bse = cc.Flags != 0 ? _idxEnd : _t + (int)cc.Offset;
            int o = bse + (int)i * sz;
            if (o + sz > Raw.Length) return null;
            byte[] outb = new byte[sz];
            Array.Copy(Raw, o, outb, 0, sz);
            return outb;
        }

        public bool HasEntries() => Column(ColEntry).HasValue || Column(ColResource).HasValue;

        /// <summary>Every row that has a file entry or a resource entry.</summary>
        public List<Rpf9FileEntry> Files()
        {
            int? ce = Column(ColEntry);
            int? cr = Column(ColResource);
            if (!ce.HasValue && !cr.HasValue)
                throw new Rpf9TocException("this archive has no entry column of a known kind");
            if (ce.HasValue && Columns[ce.Value].ElemSize != 24)
                throw new Rpf9TocException($"file entry size {Columns[ce.Value].ElemSize} is not 24");
            if (cr.HasValue && Columns[cr.Value].ElemSize != 20)
                throw new Rpf9TocException($"resource entry size {Columns[cr.Value].ElemSize} is not 20");
            int? cc = Column(ColCrypto);
            if (cc.HasValue && Columns[cc.Value].ElemSize != 64) cc = null;
            int? ch = Column(ColNameHash);
            if (ch.HasValue && Columns[ch.Value].ElemSize != 4) ch = null;

            var outList = new List<Rpf9FileEntry>();
            for (uint row = 0; row < Rows; row++)
            {
                (int Col, uint I)? file = null, res = null;
                if (ce.HasValue) { var i = Index(ce.Value, row); if (i.HasValue) file = (ce.Value, i.Value); }
                if (cr.HasValue) { var i = Index(cr.Value, row); if (i.HasValue) res = (cr.Value, i.Value); }
                var picked = file ?? res;
                if (!picked.HasValue) continue;
                byte[] e = Cell(picked.Value.Col, picked.Value.I) ?? throw new Rpf9TocException($"row {row}: entry {picked.Value.I} is outside the table");
                ulong q = U64(e, 0);

                Rpf9CryptoRecord crypto = null;
                if (cc.HasValue)
                {
                    var ci = Index(cc.Value, row);
                    if (ci.HasValue)
                    {
                        byte[] d = Cell(cc.Value, ci.Value) ?? throw new Rpf9TocException($"row {row}: crypto record {ci.Value} is outside the table");
                        var pattern = new ulong[5];
                        for (int k = 0; k < 5; k++) pattern[k] = U64(d, 0x18 + k * 8);
                        byte[] iv = new byte[16];
                        Array.Copy(d, 6, iv, 0, 16);
                        crypto = new Rpf9CryptoRecord { KeyId = U32(d, 0), Kind = U16(d, 4), Iv = iv, Pattern = pattern };
                    }
                }

                uint? nameHash = null;
                if (ch.HasValue)
                {
                    var hi = Index(ch.Value, row);
                    if (hi.HasValue)
                    {
                        byte[] hb = Cell(ch.Value, hi.Value);
                        if (hb != null) nameHash = U32(hb, 0);
                    }
                }

                if (file.HasValue)
                {
                    outList.Add(new Rpf9FileEntry
                    {
                        Row = row,
                        Offset = (q & 0xff_ffff_ffffUL) << 4,
                        Flags = (uint)(q >> 40),
                        Stored = checked(U64(e, 8) * 16),
                        Unpacked = U64(e, 16),
                        Crypto = crypto,
                        Resource = null,
                        NameHash = nameHash,
                    });
                }
                else
                {
                    outList.Add(new Rpf9FileEntry
                    {
                        Row = row,
                        Offset = (ulong)U32(e, 12) << 4,
                        Flags = 0,
                        Stored = (ulong)U32(e, 8) << 4,
                        Unpacked = q & 0xffff_fff0UL,
                        Crypto = crypto,
                        Resource = (q, U32(e, 16)),
                        NameHash = nameHash,
                    });
                }
            }
            return outList;
        }
    }
}
