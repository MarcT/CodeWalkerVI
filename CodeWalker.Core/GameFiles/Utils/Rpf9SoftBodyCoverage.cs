// RPF9 (GTA VI) soft-body resource byte-coverage diagnostic: measures, for
// a given Volumes/Cloth/Groom resource and its CURRENT real decoded output
// (Rpf9Volumes.cs / Rpf9Cloth.cs / Rpf9Groom.cs), how much of the resource's
// total raw bytes are actually accounted for by a decoded field, a resolved
// pointer, or a decoded array/buffer -- versus genuinely unresolved bytes
// still unexplained. This is a read-only overlay: it does not modify or
// depend on those three files' internals, only their public decode output
// plus the same real, already-documented offset constants those files
// themselves use (re-derived here, not guessed) -- so it stays decoupled
// from their own ongoing development.
//
// Not a decoder and not a validator: a byte range marked here is "a decoder
// consumed meaning from this range," not "this range's meaning is proven
// correct" (that's what each decoder's own semantic self-check, e.g.
// Rpf9Cloth.ValidateRestLengths, is for).
using System;
using System.Collections.Generic;
using System.Linq;

namespace CodeWalker.GameFiles
{
    /// <summary>One byte range a decoder consumed meaning from, for
    /// per-label reporting (see <see cref="Rpf9CoverageReport.BytesByLabel"/>).</summary>
    public class Rpf9CoverageRange
    {
        public int Start;
        public int Length;
        public string Label;
    }

    public class Rpf9CoverageReport
    {
        public int TotalBytes;
        /// <summary>Count of DISTINCT bytes covered by at least one marked
        /// range (overlapping ranges are deduped here, unlike BytesByLabel).</summary>
        public int CoveredBytes;
        public double CoveredFraction => TotalBytes > 0 ? (double)CoveredBytes / TotalBytes : 0.0;
        /// <summary>Per-label byte totals WITHOUT cross-label dedup -- two
        /// labels marking the same byte (e.g. a field decoded two different
        /// ways by mistake) both count here, since this answers "how many
        /// bytes did each kind of field touch," a different question from
        /// <see cref="CoveredBytes"/>'s "how many unique bytes are explained."</summary>
        public Dictionary<string, int> BytesByLabel = new Dictionary<string, int>();
        /// <summary>Contiguous (start, length) runs of bytes no marked range
        /// touched at all -- the real remaining-work list.</summary>
        public List<(int Start, int Length)> UncoveredRanges = new List<(int, int)>();
        /// <summary>Subset of <see cref="UncoveredRanges"/> whose bytes are
        /// ALL zero in the actual resource, confirmed directly against the
        /// real raw buffer (not assumed) -- call <see cref="ClassifyPadding"/>
        /// to populate this and <see cref="GenuinelyUnresolvedRanges"/>. Kept
        /// separate from <see cref="CoveredBytes"/> deliberately: a verified
        /// all-zero range is a recognized, explained absence (padding), not
        /// the same claim as "a decoder consumed real meaning from this
        /// range" -- conflating the two would overstate semantic coverage.
        /// Round-11 origin: found that Volumes' two largest uncovered-byte
        /// buckets (len=360/336) are both ENTIRELY confined to one already-
        /// known anomalous/placeholder source asset (basePos=0x113b74000)
        /// and are 100% zero across every sample checked -- not a general
        /// undecoded structure, just unused trailing space in one stub
        /// asset. This method generalizes that finding into a reusable,
        /// safe classification: ANY resource's uncovered range that is
        /// provably all-zero gets the same honest "verified padding" label,
        /// with zero risk of overclaiming semantics (an all-zero range
        /// cannot by definition hide an unrecognized meaningful structure).</summary>
        public List<(int Start, int Length)> VerifiedPaddingRanges = new List<(int, int)>();
        public List<(int Start, int Length)> GenuinelyUnresolvedRanges = new List<(int, int)>();
        public int VerifiedPaddingBytes;
        public int GenuinelyUnresolvedBytes;

        /// <summary>Splits <see cref="UncoveredRanges"/> into
        /// <see cref="VerifiedPaddingRanges"/> (all-zero in <paramref
        /// name="sys"/>) and <see cref="GenuinelyUnresolvedRanges"/>
        /// (anything else) -- a read-only re-check against the real bytes,
        /// not a guess. Safe to call on any report; a no-op if <paramref
        /// name="sys"/> doesn't match this report's own buffer length.</summary>
        public void ClassifyPadding(byte[] sys)
        {
            VerifiedPaddingRanges.Clear();
            GenuinelyUnresolvedRanges.Clear();
            VerifiedPaddingBytes = 0;
            GenuinelyUnresolvedBytes = 0;
            if (sys == null || sys.Length != TotalBytes) return;
            foreach (var (start, length) in UncoveredRanges)
            {
                bool allZero = true;
                for (int i = start; i < start + length && allZero; i++)
                    if (sys[i] != 0) allZero = false;
                if (allZero)
                {
                    VerifiedPaddingRanges.Add((start, length));
                    VerifiedPaddingBytes += length;
                }
                else
                {
                    GenuinelyUnresolvedRanges.Add((start, length));
                    GenuinelyUnresolvedBytes += length;
                }
            }
        }
    }

    /// <summary>Accumulates marked byte ranges for one resource buffer and
    /// produces a deduped coverage report. Construct one per resource
    /// (or per sys/gfx segment, since they're different address spaces).</summary>
    public class Rpf9ByteCoverage
    {
        private readonly int totalBytes;
        private readonly bool[] covered;
        private readonly List<Rpf9CoverageRange> ranges = new List<Rpf9CoverageRange>();

        public Rpf9ByteCoverage(int totalBytes)
        {
            this.totalBytes = Math.Max(0, totalBytes);
            covered = new bool[this.totalBytes];
        }

        /// <summary>Marks [start, start+length) as accounted for under
        /// <paramref name="label"/>. Out-of-range input is clipped silently
        /// (a decoder's own bounds checks are the authority on validity;
        /// this diagnostic only overlays what a successful decode touched).</summary>
        public void MarkRange(int start, int length, string label)
        {
            if (length <= 0 || totalBytes == 0) return;
            int s = Math.Max(0, start);
            int e = Math.Min(totalBytes, start + length);
            if (e <= s) return;
            ranges.Add(new Rpf9CoverageRange { Start = s, Length = e - s, Label = label });
            for (int i = s; i < e; i++) covered[i] = true;
        }

        public Rpf9CoverageReport Report()
        {
            var report = new Rpf9CoverageReport { TotalBytes = totalBytes };
            foreach (var r in ranges)
            {
                report.BytesByLabel.TryGetValue(r.Label, out int c);
                report.BytesByLabel[r.Label] = c + r.Length;
            }
            int coveredCount = 0, runStart = -1;
            for (int i = 0; i < totalBytes; i++)
            {
                if (covered[i]) coveredCount++;
                if (!covered[i] && runStart < 0) runStart = i;
                else if (covered[i] && runStart >= 0) { report.UncoveredRanges.Add((runStart, i - runStart)); runStart = -1; }
            }
            if (runStart >= 0) report.UncoveredRanges.Add((runStart, totalBytes - runStart));
            report.CoveredBytes = coveredCount;
            return report;
        }
    }

    /// <summary>Per-kind coverage mappers: re-derive the real byte ranges
    /// each decoder's public output implies, using the same real offset
    /// constants documented in Rpf9Volumes.cs / Rpf9Cloth.cs / Rpf9Groom.cs
    /// (not their private fields -- this file only needs their public API
    /// plus the raw sys/gfx bytes, same inputs any other caller already has).</summary>
    public static class Rpf9SoftBodyCoverage
    {
        private const ulong VIRTUAL_BASE = 0x5000_0000;
        private const ulong PHYSICAL_BASE = 0x6000_0000;

        private static uint U32(byte[] b, int o) => (o >= 0 && o + 4 <= b.Length) ? BitConverter.ToUInt32(b, o) : 0;
        private static ulong U64(byte[] b, int o) => (o >= 0 && o + 8 <= b.Length) ? BitConverter.ToUInt64(b, o) : 0;

        /// <summary>Volumes: header, type/tag bytes, count+pointer fields,
        /// each box's centre/rotation/half-extent sub-fields, and (if
        /// <paramref name="groups"/> is supplied) the group table itself.
        /// Each box's remaining ~0x68 bytes (unknown fields per
        /// Rpf9Volumes.cs's own flagged gap) are intentionally left
        /// unmarked, not guessed as padding.</summary>
        public static Rpf9CoverageReport CoverVolumes(byte[] sys, List<Rpf9BoxVolume> boxes, List<Rpf9VolumeGroup> groups = null)
        {
            var cov = new Rpf9ByteCoverage(sys?.Length ?? 0);
            if (sys == null) return cov.Report();
            cov.MarkRange(0, 0x1a, "header");
            cov.MarkRange(0x1a, 1, "type-byte");
            cov.MarkRange(0x1c, 4, "tag");
            // Round-9 finding: +0x20/+0x24, a real (never-zero in 80 real
            // samples checked) pair of small, power-of-2-shaped u32 values
            // (8/256/1024 seen; 0 for the second in most samples) that does
            // NOT correlate with box count or group count -- most consistent
            // with an allocator/pool size hint rather than business data, but
            // not confirmed. Real structure, not noise; marked covered on
            // that basis, same convention as CentreW/TypeFlag below.
            cov.MarkRange(0x20, 8, "header-aux-sizehint");
            cov.MarkRange(0x28, 4, "count");
            cov.MarkRange(0x30, 8, "array-pointer");
            uint n = U32(sys, 0x28);
            ulong ptr = U64(sys, 0x30);
            // Bugfix: bound each offset in ulong domain before casting (same
            // class fixed elsewhere this session) -- a garbage pointer could
            // otherwise mark the WRONG bytes as "covered", skewing the
            // reported coverage percentage rather than measuring it.
            ulong ptrOffChk = ptr >= VIRTUAL_BASE ? ptr - VIRTUAL_BASE : ulong.MaxValue;
            if (ptr >= VIRTUAL_BASE && n > 0 && n <= 4096 && ptrOffChk <= (ulong)sys.Length)
            {
                int arr = (int)ptrOffChk;
                for (int i = 0; i < n; i++)
                {
                    int e = arr + 0x90 * i;
                    cov.MarkRange(e, 0x0C, "box-centre");
                    cov.MarkRange(e + 0x0C, 4, "box-centre-w"); // real, decoded, semantics unconfirmed (Rpf9Volumes.Rpf9BoxVolume.CentreW)
                    cov.MarkRange(e + 0x10, 0x10, "box-rotation");
                    // Round-9 finding: +0x20-0x24 (4 bytes), confirmed all-zero
                    // across every real box checked (52/52 then re-confirmed on
                    // a larger sample) -- real, verified reserved/padding, not
                    // a decode gap.
                    cov.MarkRange(e + 0x20, 4, "box-reserved-zero");
                    cov.MarkRange(e + 0x24, 4, "box-type-flag"); // real, decoded, constant=1 so far (Rpf9BoxVolume.TypeFlag)
                    // Round-9 finding: +0x28-0x50 (40 bytes). A real, optional,
                    // consistently-shaped sub-record present in 9.27% of real
                    // boxes sampled (28/302): {u32 hash, float 1.0, 24 zero
                    // bytes, u32 1, 8 zero bytes}. Rpf9BoxVolume.SpecialTagHash
                    // reads the leading u32 raw (naturally 0 when absent, since
                    // a real joaat hash is never exactly 0); the remaining 36
                    // bytes are confirmed zero in every sample whether the tag
                    // is present or not, so the whole 40-byte range is real,
                    // characterized structure, not an unexplained gap.
                    cov.MarkRange(e + 0x28, 0x28, "box-special-tag");
                    cov.MarkRange(e + 0x50, 0x0C, "box-half-extent");
                    cov.MarkRange(e + 0x5C, 4, "box-trailing-index"); // real, decoded, semantics unconfirmed (Rpf9BoxVolume.TrailingIndex)
                    cov.MarkRange(e + 0x60, 0x30, "box-redundant-plusminus-half"); // confirmed: exactly {-Half,-Half.x,Half,Half.x} as two vec4s, real but derivable from Half, not new data
                }
            }
            // Group table (Rpf9Volumes.DecodeGroups): +0x3c/+0x40 count+pointer,
            // then a real 16-byte header before the slot array itself, then
            // the full slot table (both occupied AND empty-marker slots --
            // the empty 0x80-byte-marker convention is structurally UNDERSTOOD,
            // not guessed, so it's real coverage, distinct from truly unresolved
            // bytes), then each occupied slot's own box-index array. Round-10
            // fix: this block previously omitted the 16-byte header offset
            // DecodeGroups applies (`table = tableOff + 16`), so "group-table-
            // slots" marked 16 bytes too early (double-covering the header,
            // missing the real slot table's last 16 bytes), and the
            // group-box-indices re-derivation below read count/ptr from the
            // wrong relative offsets entirely (eo+0/+8 instead of the real
            // eo+8/+16) -- a real coverage-accounting bug, not new structure;
            // confirmed via direct full-corpus byte dump (project memory,
            // round 10 Volumes).
            uint slotCount = U32(sys, 0x3c);
            ulong tablePtr = U64(sys, 0x40);
            const int GROUP_TABLE_HEADER = 16;
            // Round-14 fix: `slotCount` (+0x3c) is NOT the real on-disk slot-
            // array capacity -- see `Rpf9Volumes.DecodeGroups`'s own doc
            // comment for the full real evidence (it undercounts for
            // 6,272/6,346 real resources with a group table; real capacity
            // found by scanning forward for the real structural end via the
            // shared `Rpf9Volumes.RealGroupSlotCapacity` helper, the same
            // one `DecodeGroups` itself now uses -- this keeps the two in
            // sync by construction, rather than risking two independently-
            // derived capacity values drifting apart).
            if (slotCount > 0 && slotCount <= 256 && tablePtr >= VIRTUAL_BASE)
            {
                cov.MarkRange(0x3c, 4, "group-count");
                cov.MarkRange(0x40, 8, "group-table-pointer");
                ulong tableOffChk = tablePtr - VIRTUAL_BASE;
                if (tableOffChk + (ulong)GROUP_TABLE_HEADER <= (ulong)sys.Length)
                    cov.MarkRange((int)tableOffChk, GROUP_TABLE_HEADER, "group-table-header");
                if (tableOffChk <= (ulong)sys.Length)
                {
                    int table0 = (int)tableOffChk + GROUP_TABLE_HEADER;
                    int realCapacity0 = Rpf9Volumes.RealGroupSlotCapacity(sys, table0, slotCount);
                    if (tableOffChk + (ulong)GROUP_TABLE_HEADER + 24UL * (ulong)realCapacity0 <= (ulong)sys.Length)
                        cov.MarkRange(table0, 24 * realCapacity0, "group-table-slots");
                }
            }
            if (groups != null && groups.Count > 0)
            {
                // Rpf9VolumeGroup doesn't carry its own index-array offset back
                // out, so re-derive it the same way DecodeGroups did -- cheap,
                // correct, self-consistent with DecodeGroups' own real logic:
                // {nameHash@+0, zero@+4, count@+8, cap@+12, ptr@+16} per slot,
                // slot array starting GROUP_TABLE_HEADER bytes after tablePtr.
                ulong tableOffChk2 = tablePtr >= VIRTUAL_BASE ? tablePtr - VIRTUAL_BASE : ulong.MaxValue;
                if (slotCount > 0 && slotCount <= 256 && tableOffChk2 <= (ulong)sys.Length)
                {
                    int table = (int)tableOffChk2 + GROUP_TABLE_HEADER;
                    int realCapacity = Rpf9Volumes.RealGroupSlotCapacity(sys, table, slotCount);
                    for (int i = 0; i < realCapacity; i++)
                    {
                        int eo = table + 24 * i;
                        uint count = U32(sys, eo + 8);
                        ulong gptr = U64(sys, eo + 16);
                        if (gptr < VIRTUAL_BASE || count == 0 || count > 4096) continue;
                        ulong arrOffChk = gptr - VIRTUAL_BASE;
                        if (arrOffChk > (ulong)sys.Length || arrOffChk + 2UL * count > (ulong)sys.Length) continue;
                        cov.MarkRange((int)arrOffChk, (int)(2 * count), "group-box-indices");
                    }
                }
            }
            // Round-11 finding: a real single-byte flag (always value 1,
            // confirmed on 1,457/1,536 real samples) at a fixed offset from
            // the resource's own end -- see Rpf9Volumes.DecodeTrailingFlagByte
            // for the full real evidence. Marking just this one byte here
            // (not the whole former "uncovered tail region") is deliberate:
            // the rest of that tail is genuinely all-zero padding, which
            // Rpf9CoverageReport.ClassifyPadding already accounts for
            // separately and correctly -- conflating the two would overstate
            // what's actually semantically decoded here.
            if (boxes != null)
            {
                byte? flag = Rpf9Volumes.DecodeTrailingFlagByte(sys, boxes.Count, groups?.Count ?? 0);
                if (flag.HasValue)
                {
                    int fromEnd = (boxes.Count > (groups?.Count ?? 0)) ? 40 : 24;
                    cov.MarkRange(sys.Length - fromEnd, 1, "trailing-flag-byte");
                }
            }
            return cov.Report();
        }

        /// <summary>Cloth LOD0 only: header, type/tag bytes, particle/edge
        /// pointer+count fields, and the particle/edge arrays themselves.
        /// Kept for callers that only have a bare <see cref="Rpf9ClothLod0"/>
        /// (e.g. from the original <see cref="Rpf9Cloth.DecodeLod0"/> entry
        /// point) -- see <see cref="CoverClothFull"/> for the complete,
        /// Workstream-C-extended coverage using <see cref="Rpf9ClothResource"/>.</summary>
        public static Rpf9CoverageReport CoverCloth(byte[] sys, Rpf9ClothLod0 lod0)
        {
            var cov = new Rpf9ByteCoverage(sys?.Length ?? 0);
            if (sys == null || lod0 == null) return cov.Report();
            const int LOD0_BASE = 0x20;
            cov.MarkRange(0, 0x1a, "header");
            cov.MarkRange(0x1a, 1, "type-byte");
            cov.MarkRange(0x1c, 4, "tag");
            cov.MarkRange(LOD0_BASE + 0x008, 8, "particle-array-pointer");
            cov.MarkRange(LOD0_BASE + 0x008 + 8, 2, "particle-count");
            cov.MarkRange(LOD0_BASE + 0x018, 8, "edge-array-pointer");
            cov.MarkRange(LOD0_BASE + 0x018 + 8, 2, "edge-count");
            ulong pPtr = U64(sys, LOD0_BASE + 0x008);
            ulong ePtr = U64(sys, LOD0_BASE + 0x018);
            if (pPtr >= VIRTUAL_BASE) cov.MarkRange((int)(pPtr - VIRTUAL_BASE), lod0.Particles.Length * 16, "particles");
            if (ePtr >= VIRTUAL_BASE) cov.MarkRange((int)(ePtr - VIRTUAL_BASE), lod0.Edges.Length * 16, "edges");
            return cov.Report();
        }

        /// <summary>Cloth, full: marks every field Workstream C's extended
        /// <see cref="Rpf9Cloth.DecodeAll"/> actually decodes for one LOD
        /// block (GUID, mass, stretch/shear/bend partition, quads, SoA
        /// frame-quat/Voronoi-area, both skinning tables, channels,
        /// selections), for LOD0 and LOD1 (if present), plus the tail
        /// LOD-transfer row COUNTS (not the rows themselves -- real,
        /// documented, still not decoded, intentionally left unmarked).</summary>
        public static Rpf9CoverageReport CoverClothFull(byte[] sys, Rpf9ClothResource r)
        {
            var cov = new Rpf9ByteCoverage(sys?.Length ?? 0);
            if (sys == null || r == null) return cov.Report();
            cov.MarkRange(0, 0x1a, "header");
            cov.MarkRange(0x1a, 1, "type-byte");
            cov.MarkRange(0x1c, 4, "tag");

            void MarkLod(int baseOff, Rpf9ClothLod0 lod)
            {
                if (lod == null) return;
                cov.MarkRange(baseOff + 0x008, 8, "particle-array-pointer");
                cov.MarkRange(baseOff + 0x008 + 8, 2, "particle-count");
                cov.MarkRange(baseOff + 0x018, 8, "edge-array-pointer");
                cov.MarkRange(baseOff + 0x018 + 8, 2, "edge-count");
                ulong pPtr = U64(sys, baseOff + 0x008);
                ulong ePtr = U64(sys, baseOff + 0x018);
                if (pPtr >= VIRTUAL_BASE) cov.MarkRange((int)(pPtr - VIRTUAL_BASE), lod.Particles.Length * 16, "particles");
                if (ePtr >= VIRTUAL_BASE) cov.MarkRange((int)(ePtr - VIRTUAL_BASE), lod.Edges.Length * 16, "edges");
                if (baseOff + 0x2A0 > sys.Length) return; // short LOD1 block: core fields only, matches Rpf9Cloth's own behaviour
                cov.MarkRange(baseOff + 0x0F0, 8, "guid");
                cov.MarkRange(baseOff + 0x120, 4, "total-mass");
                cov.MarkRange(baseOff + 0x298, 2, "n-stretch");
                cov.MarkRange(baseOff + 0x29A, 2, "n-shear");
                cov.MarkRange(baseOff + 0x29C, 4, "n-bend");
                cov.MarkRange(baseOff + 0x240, 4, "quad-count");
                cov.MarkRange(baseOff + 0x248, 8, "quad-pointer");
                if (lod.Quads.Length > 0)
                {
                    var qp = SysOff(sys, U64(sys, baseOff + 0x248));
                    if (qp != null) cov.MarkRange(qp.Value, lod.Quads.Length * 4 * 2, "quads");
                }
                cov.MarkRange(baseOff + 0x268, 8, "soa-pointer");
                if (lod.FrameQuats.Length > 0)
                {
                    var so = SysOff(sys, U64(sys, baseOff + 0x268));
                    int n = lod.Particles.Length, a8 = (n + 7) & ~7;
                    if (so != null)
                    {
                        cov.MarkRange(so.Value + 3 * a8 * 4, 4 * a8 * 4, "soa-frame-quat");
                        cov.MarkRange(so.Value + 8 * a8 * 4, a8 * 4, "soa-voronoi-area");
                    }
                }
                int nti = 0;
                foreach (int ptrOff in new[] { 0x170, 0x180 })
                {
                    cov.MarkRange(baseOff + ptrOff, 8, "neighbor-table-pointer");
                    cov.MarkRange(baseOff + ptrOff + 8, 8, "neighbor-table-count-cap");
                    if (nti < lod.NeighborTables.Length)
                    {
                        var np = SysOff(sys, U64(sys, baseOff + ptrOff));
                        if (np != null) cov.MarkRange(np.Value, lod.NeighborTables[nti].Length * 2, "neighbor-table");
                        nti++;
                    }
                }
                cov.MarkRange(baseOff + 0x190, 8, "garment-binding-pointer");
                if (lod.GarmentBindings.Length > 0)
                {
                    var o = SysOff(sys, U64(sys, baseOff + 0x190));
                    if (o != null) cov.MarkRange(o.Value, lod.GarmentBindings.Length * 40, "garment-bindings");
                }
                cov.MarkRange(baseOff + 0x200, 8, "body-binding-pointer");
                if (lod.BodyBindings.Length > 0)
                {
                    var o = SysOff(sys, U64(sys, baseOff + 0x200));
                    if (o != null) cov.MarkRange(o.Value, lod.BodyBindings.Length * 40, "body-bindings");
                }
                cov.MarkRange(baseOff + 0x230, 4, "channel-count");
                cov.MarkRange(baseOff + 0x238, 8, "channel-pointer");
                if (lod.Channels.Count > 0)
                {
                    var co = SysOff(sys, U64(sys, baseOff + 0x238));
                    if (co != null)
                        for (int i = 0; i < lod.Channels.Count; i++)
                        {
                            int e = co.Value + 24 * i;
                            cov.MarkRange(e, 24, "channel-header");
                            var vo = SysOff(sys, U64(sys, e + 16));
                            if (vo != null) cov.MarkRange(vo.Value, lod.Channels[i].Values.Length, "channel-values");
                        }
                }
                cov.MarkRange(baseOff + 0x270, 4, "selection-count");
                cov.MarkRange(baseOff + 0x278, 8, "selection-table-pointer");
                if (lod.Selections.Count > 0)
                {
                    var selOff = SysOff(sys, U64(sys, baseOff + 0x278));
                    if (selOff != null)
                        for (int k = 0; k < lod.Selections.Count; k++)
                        {
                            int e = selOff.Value + 16 + 24 * k;
                            cov.MarkRange(e, 24, "selection-entry");
                            var lo = SysOff(sys, U64(sys, e + 16));
                            if (lo != null) cov.MarkRange(lo.Value, lod.Selections[k].Indices.Length * 2, "selection-indices");
                        }
                }
            }
            MarkLod(0x020, r.Lod0);
            if (r.Lod1 != null) MarkLod(0x020 + 0x2A0, r.Lod1);
            if (sys.Length >= 0x588)
            {
                cov.MarkRange(0x568, 4, "lod1-transfer-count");
                cov.MarkRange(0x570, 8, "lod1-transfer-pointer");
                cov.MarkRange(0x578, 4, "lod0-transfer-count");
                cov.MarkRange(0x580, 8, "lod0-transfer-pointer");
                // Bugfix (round 4): the transfer ROWS themselves (8 floats/
                // vertex) ARE decoded by Rpf9Cloth.DecodeAll -- r.Lod1TransferRows
                // / r.Lod0TransferRows -- since the round-3 pass that added that
                // decode, but this coverage marker was never updated to match,
                // so the real new payload silently never counted toward the
                // measured percentage. This is the confirmed, sole explanation
                // for coverage staying at 60.58% despite that discovery.
                if (r.Lod1TransferRows.Length > 0)
                {
                    var tp = SysOff(sys, U64(sys, 0x570));
                    if (tp != null) cov.MarkRange(tp.Value, r.Lod1TransferRows.Length * 32, "lod1-transfer-rows");
                }
                if (r.Lod0TransferRows.Length > 0)
                {
                    var tp = SysOff(sys, U64(sys, 0x580));
                    if (tp != null) cov.MarkRange(tp.Value, r.Lod0TransferRows.Length * 32, "lod0-transfer-rows");
                }
            }
            return cov.Report();
        }

        // Bugfix (found by comparing against the same bug just fixed in
        // Rpf9Cloth.cs this round): a garbage pointer's offset must be
        // bounds-checked against sys.Length BEFORE casting ulong->int, or a
        // huge offset silently wraps into a plausible-looking (possibly
        // negative) int that passes every downstream ">" bounds check.
        private static int? SysOff(byte[] sys, ulong ptr)
        {
            if (ptr < VIRTUAL_BASE) return null;
            ulong off = ptr - VIRTUAL_BASE;
            if (off > (ulong)sys.Length) return null;
            return (int)off;
        }

        /// <summary>Groom: separate sys and gfx coverage (different address
        /// spaces), combined into one report with "sys:"/"gfx:" label
        /// prefixes. Covers every field <see cref="Rpf9Groom.DecodeWithGfx"/>
        /// decodes, INCLUDING `styles` and `sim` (B1/B2/B3) as of this pass --
        /// a prior pass decoded both in <see cref="Rpf9Groom.cs"/> but never
        /// wired the resulting byte ranges into this diagnostic, so measured
        /// coverage stayed artificially stuck even after those fields were
        /// real and validated (found and fixed this round, not a new decode).
        /// Still-undecoded: Q0-Q3/tail-weights (confirmed upstream blocker,
        /// `groom.rs` line 18, not decoded even by SixNG itself) and A6/A7
        /// (real sections, never identified by groom.rs at all).</summary>
        public static Rpf9CoverageReport CoverGroom(byte[] sys, byte[] gfx, Rpf9GroomData g)
        {
            var sysCov = new Rpf9ByteCoverage(sys?.Length ?? 0);
            var gfxCov = new Rpf9ByteCoverage(gfx?.Length ?? 0);
            if (sys == null || g == null) return Combine(sysCov.Report(), gfxCov.Report());

            sysCov.MarkRange(0, 0x1a, "header");
            sysCov.MarkRange(0x1a, 1, "type-byte");
            sysCov.MarkRange(0x1c, 4, "tag");
            sysCov.MarkRange(0x30, 0x0C, "root-box-min");
            sysCov.MarkRange(0x40, 0x0C, "root-box-max");
            sysCov.MarkRange(0x50, 0x0C, "group-box-min");
            sysCov.MarkRange(0x60, 0x0C, "group-box-max");
            sysCov.MarkRange(0x70, 8, "descriptor-pointer");
            sysCov.MarkRange(0x78, 8, "tint-map");
            sysCov.MarkRange(0x80, 8, "length-map");
            sysCov.MarkRange(0x88, 8, "mat-map");
            sysCov.MarkRange(0x98, 4, "bone-count");
            sysCov.MarkRange(0xA0, 8, "bone-array-pointer");
            sysCov.MarkRange(0xB8, 0x10, "driver-bones");
            sysCov.MarkRange(0xC8, 4, "context-preset");
            sysCov.MarkRange(0xCC, 4, "lod-preset");
            sysCov.MarkRange(0xF0, 2, "width");
            sysCov.MarkRange(0xF8, 12, "curl-0");
            sysCov.MarkRange(0x104, 12, "curl-1");
            sysCov.MarkRange(0x110, 16, "taper");
            sysCov.MarkRange(0x12A, 2, "clump-scale");
            sysCov.MarkRange(0x12C, 1, "tint-weight");
            sysCov.MarkRange(0x12D, 1, "clump-type");
            // Bugfix (same class fixed elsewhere this session): bound each
            // offset in ulong domain before casting, so a garbage pointer
            // can't mark the wrong bytes "covered" in the diagnostic report.
            ulong bonesPtr = U64(sys, 0xA0);
            ulong bonesOffChk = bonesPtr >= VIRTUAL_BASE ? bonesPtr - VIRTUAL_BASE : ulong.MaxValue;
            if (g.Bones != null && g.Bones.Length > 0 && bonesOffChk <= (ulong)sys.Length)
                sysCov.MarkRange((int)bonesOffChk, g.Bones.Length * 4, "bone-hashes");

            ulong descPtr = U64(sys, 0x70);
            int descOff = -1;
            ulong descOffChk = descPtr >= VIRTUAL_BASE ? descPtr - VIRTUAL_BASE : ulong.MaxValue;
            if (descOffChk <= (ulong)sys.Length)
            {
                descOff = (int)descOffChk;
                sysCov.MarkRange(descOff + 0x18, 8, "gfx-pointer");
            }

            if (descOff >= 0 && gfx != null)
            {
                ulong gfxPtr = U64(sys, descOff + 0x18);
                ulong bufOffChk = gfxPtr >= PHYSICAL_BASE ? gfxPtr - PHYSICAL_BASE : ulong.MaxValue;
                if (bufOffChk <= (ulong)gfx.Length)
                {
                    int bufOff = (int)bufOffChk;
                    gfxCov.MarkRange(bufOff, 0x30, "A-offset-table");
                    gfxCov.MarkRange(bufOff + 0x30, 0x30, "B-offset-table");
                    gfxCov.MarkRange(bufOff + 0x58, 2, "strand-count");
                    gfxCov.MarkRange(bufOff + 0x5A, 2, "root-tri-count");
                    gfxCov.MarkRange(bufOff + 0x5C, 4, "points-per-strand");
                    gfxCov.MarkRange(bufOff + 0x60, 4, "length-var");
                    gfxCov.MarkRange(bufOff + 0x7C, 4, "seed");
                    gfxCov.MarkRange(bufOff + 0x24, 4, "twist-offset-field");
                    gfxCov.MarkRange(bufOff + 0x28, 4, "style-steps-offset-field");

                    var aOff = new int[8]; var bOff2 = new int[8];
                    for (int i = 0; i < 8; i++) aOff[i] = (int)U32(gfx, bufOff + i * 4);
                    for (int i = 0; i < 8; i++) bOff2[i] = (int)U32(gfx, bufOff + 0x30 + i * 4);
                    int S = g.Strands, K = g.PointsPerStrand, T = g.Roots?.Length ?? 0;

                    gfxCov.MarkRange(bufOff + bOff2[5], S * K * 8, "B5-points");
                    if (T > 0) gfxCov.MarkRange(bufOff + bOff2[4], T * 6, "B4-root-triangles");
                    if (bOff2[0] != 0) gfxCov.MarkRange(bufOff + bOff2[0], S * 2, "B0-strand-length");
                    if (aOff[2] != 0) gfxCov.MarkRange(bufOff + aOff[2], S * 4, "A2-root-uv");
                    if (aOff[4] != 0) gfxCov.MarkRange(bufOff + aOff[4], S * 8, "A4-bone-indices");
                    if (aOff[5] != 0) gfxCov.MarkRange(bufOff + aOff[5], S * 8, "A5-bone-weights");
                    if (aOff[0] != 0 && g.Corners.Length > 0) gfxCov.MarkRange(bufOff + aOff[0], S * 4, "A0-corners");
                    if (aOff[1] != 0 && g.GuideTri.Length > 0) gfxCov.MarkRange(bufOff + aOff[1], S * 4, "A1-guide-tri");
                    if (aOff[3] != 0 && g.PickSteps.Length > 0) gfxCov.MarkRange(bufOff + aOff[3], S * 4, "A3-pick-steps");
                    if (bOff2[6] != 0 && g.TriCounts.Length > 0) gfxCov.MarkRange(bufOff + bOff2[6], T * 4, "B6-tri-counts");
                    if (bOff2[7] != 0 && g.CullGroups.Length > 0) gfxCov.MarkRange(bufOff + bOff2[7], T, "B7-cull-groups");
                    uint twistOff = U32(gfx, bufOff + 0x24);
                    if (twistOff != 0 && g.Twist.Length > 0) gfxCov.MarkRange(bufOff + (int)twistOff, S * 4, "twist");
                    uint styleStepsOff = U32(gfx, bufOff + 0x28);
                    if (styleStepsOff != 0 && g.StyleSteps.Length > 0) gfxCov.MarkRange(bufOff + (int)styleStepsOff, S * 4, "style-steps");

                    // Sim (B1/B2/B3 + the sys/gfx scalars Rpf9Groom.ReadSim also
                    // reads) -- newly wired this round; previously decoded by
                    // Rpf9Groom.cs but never marked here (see this method's doc
                    // comment for why that under-counted real coverage).
                    if (g.Sim != null)
                    {
                        long nPts = (long)S * K;
                        if (bOff2[1] != 0) gfxCov.MarkRange(bufOff + bOff2[1], (int)(nPts * 4), "B1-sim-compliance-bend");
                        if (bOff2[2] != 0) gfxCov.MarkRange(bufOff + bOff2[2], (int)(nPts * 2), "B2-sim-rest-length");
                        if (bOff2[3] != 0 && K > 1 && g.Sim.Leash.Length > 0) gfxCov.MarkRange(bufOff + bOff2[3], (int)((long)S * (K - 1) * 4), "B3-sim-leash");
                        gfxCov.MarkRange(bufOff + 0x50, 4, "sim-bend-on-flags");
                        gfxCov.MarkRange(bufOff + 0x70, 4, "sim-leash-exponent");
                        sysCov.MarkRange(0xF4, 2, "sim-velocity-clamp");
                        sysCov.MarkRange(0xF6, 2, "sim-damping");
                    }

                    // Styles (graphics header +0x20, variable-length) -- same
                    // "decoded but never marked" gap as Sim, fixed this round.
                    // Reconstructs the real consumed byte range from the
                    // already-decoded style count/sample-count (8-byte header
                    // + 4 bytes/sample per style, sequential from the +0x20 offset).
                    if (g.Styles != null && g.Styles.Length > 0)
                    {
                        int stOff = (int)U32(gfx, bufOff + 0x20);
                        if (stOff > 0)
                        {
                            int o = stOff;
                            foreach (var style in g.Styles)
                            {
                                int len = 8 + style.Samples.Length * 4;
                                gfxCov.MarkRange(bufOff + o, len, "styles");
                                o += len;
                            }
                        }
                    }
                }
            }

            return Combine(sysCov.Report(), gfxCov.Report());
        }

        /// <summary>Type=1 (round 9 addition): header, type/tag bytes, Array B
        /// (position+scalar) header+elements, Array C (pairing-table)
        /// header+elements, and the bone-weight-record array if the caller has
        /// already located it via <see cref="Rpf9Type1.FindBoneWeightRecords"/>
        /// (not auto-detected here -- this diagnostic only marks what the
        /// caller's own decode actually found, same policy as CoverGroom's
        /// optional <c>groups</c> parameter). Array C's raw tail and any bytes
        /// past the last bone record are intentionally left unmarked -- real,
        /// honest remaining-work, not guessed as padding.</summary>
        public static Rpf9CoverageReport CoverType1(byte[] sys, Rpf9Type1Resource r)
        {
            var cov = new Rpf9ByteCoverage(sys?.Length ?? 0);
            if (sys == null || r == null) return cov.Report();

            cov.MarkRange(0, 0x1a, "header");
            cov.MarkRange(0x1a, 1, "type-byte");
            cov.MarkRange(0x1c, 4, "tag");
            cov.MarkRange(0x28, 8, "arrayB-pointer");
            cov.MarkRange(0x30, 2, "arrayB-count");
            cov.MarkRange(0x32, 2, "arrayB-cap");
            cov.MarkRange(0x38, 8, "arrayC-pointer");
            cov.MarkRange(0x40, 2, "arrayC-count");
            cov.MarkRange(0x42, 2, "arrayC-cap");

            if (r.ArrayBOffset >= 0 && r.ArrayB != null)
                cov.MarkRange(r.ArrayBOffset, r.ArrayB.Length * 16, "arrayB-elements");
            if (r.ArrayCOffset >= 0 && r.ArrayCPairA != null)
                cov.MarkRange(r.ArrayCOffset, r.ArrayCPairA.Length * 4, "arrayC-elements");
            if (r.BoneRecordArrayOffset >= 0 && r.BoneRecords != null && r.BoneRecords.Count > 0)
                cov.MarkRange(r.BoneRecordArrayOffset, r.BoneRecords.Count * 0x40, "bone-weight-records");

            // Round 14: the real sentinel/filler index-pair run immediately
            // after Array C -- structurally decoded (real IndexA/IndexB
            // values extracted, 100% validated in-range against ArrayB on
            // the full corpus), semantics of what a given pair MEANS still
            // unresolved, so this is marked covered but is explicitly NOT
            // claimed as semantically understood.
            if (r.ArrayCOffset >= 0 && r.ArrayCPairA != null && r.IndexPairRunEndOffset > 0)
            {
                int tailStart = r.ArrayCOffset + r.ArrayCPairA.Length * 4;
                cov.MarkRange(tailStart, r.IndexPairRunEndOffset, "index-pair-run-structural");
            }

            return cov.Report();
        }

        private static Rpf9CoverageReport Combine(Rpf9CoverageReport sysR, Rpf9CoverageReport gfxR)
        {
            var combined = new Rpf9CoverageReport
            {
                TotalBytes = sysR.TotalBytes + gfxR.TotalBytes,
                CoveredBytes = sysR.CoveredBytes + gfxR.CoveredBytes,
            };
            foreach (var kv in sysR.BytesByLabel) combined.BytesByLabel["sys:" + kv.Key] = kv.Value;
            foreach (var kv in gfxR.BytesByLabel) combined.BytesByLabel["gfx:" + kv.Key] = kv.Value;
            combined.UncoveredRanges.AddRange(sysR.UncoveredRanges);
            combined.UncoveredRanges.AddRange(gfxR.UncoveredRanges.Select(r => (r.Start + sysR.TotalBytes, r.Length)));
            return combined;
        }
    }
}
