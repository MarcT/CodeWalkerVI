// RPF9 (GTA VI) "Groom" resource: hair/beard/brow/lash/stubble/animal-fur
// guide strands. Ported from SixNG's crates/sixng-core/src/groom.rs
// (credited there; not independent work). Decodes the CORE payload
// (strand points, lengths, root triangles, root UV, bone skinning) plus,
// as of this pass, every ADDITIONAL field groom.rs documents at a fixed,
// simple offset with a plain scalar/small-array shape: the second
// ("group") bounding box, driver bones, context/LOD preset hashes,
// tint/length/MatMap texture hashes, strand width, taper curve, tint
// weight, clump scale/type, two curl-style records, strand seed, length
// variance, and the five remaining per-strand/per-triangle arrays that
// share the already-decoded A/B section-offset table convention (A0
// corners, A1 guide_tri, A3 pick_steps, B6 tri_counts, B7 cull_groups),
// plus twist/style_steps (byte-offset fields inside the graphics header,
// same per-guide cardinality as the A/B arrays). NONE of these additional
// fields have been independently re-derived from raw bytes this pass --
// per groom.rs's own field doc comments, used directly and only sanity-
// checked for plausible ranges against real resources (see
// Rpf9GroomCoverage.cs-style notes in this session's memory ledger for
// which were spot-verified vs taken as-documented).
//
// As of this pass, `styles` (groom.rs's `Style` record, a variable-shaped,
// "medium confidence" format per groom.rs's own words) and `sim` (`SimData`,
// the strand-simulation input block: per-point compliance/bend/rest-length
// from B1/B2, optional B3 leash, system +0xF4/+0xF6/+0x50/+0x70 scalars) are
// ALSO decoded, ported verbatim from groom.rs's own real parse logic (not
// re-derived). STILL NOT decoded: the tail weights/Q0-Q3 sections -- groom.rs's
// own header comment states outright these are "not decoded" even by SixNG
// itself (crates/sixng-core/src/groom.rs line 18), a genuine upstream
// limitation, not a gap specific to this port.
//
// This resource lives in packs.rpf's TOC ResourceType=88 population
// alongside Cloth (Rpf9Cloth.cs) and Volumes (Rpf9Volumes.cs) -- all three
// share the TYPE_GROOM/TYPE_CLOTH/TYPE_VOLUMES discriminator byte at
// system offset +0x1A and (for character-tagged resources) the same
// SOFT_TAG at +0x1C that Rpf9Volumes.cs already defines and classifies.
using System;
using System.Collections.Generic;

namespace CodeWalker.GameFiles
{
    public class Rpf9GroomException : Exception
    {
        public Rpf9GroomException(string message) : base(message) { }
    }

    /// <summary>Core decoded payload of one Groom resource (one LOD). See
    /// this file's header comment for what groom.rs documents but is NOT
    /// decoded here.</summary>
    public class Rpf9GroomData
    {
        public int Strands;
        public int PointsPerStrand;
        /// <summary>Strands * PointsPerStrand, strand-major, model space, Z-up metres.</summary>
        public float[][] Points; // [strand][point*3 + axis] flattened per strand for simplicity below
        /// <summary>Per-point w (non-zero at the root; thickness/mass, per groom.rs unconfirmed).</summary>
        public float[][] PointW;
        /// <summary>Root triangles: 3 strand indices each (may be empty).</summary>
        public uint[][] Roots;
        /// <summary>Per-strand stored length (may be empty if B0 absent).</summary>
        public float[] Lengths;
        /// <summary>Per-strand root UV (may be empty if A2 absent).</summary>
        public float[][] RootUv;
        /// <summary>Real bone joaat hashes this groom's skinning indices reference.</summary>
        public uint[] Bones;
        /// <summary>Per-strand 8 bone indices into <see cref="Bones"/> (may be empty if A4 absent).</summary>
        public byte[][] SkinBones;
        /// <summary>Per-strand 8 skinning weights, raw bytes summing to ~255 (may be empty if A5 absent).</summary>
        public byte[][] SkinWeights;
        public float[] RootBoxMin;
        public float[] RootBoxMax;

        // --- Fields added this pass, per groom.rs's documented fixed offsets ---
        /// <summary>Second box (system +0x50/+0x60), equal across one groom's LODs. Null if all-zero.</summary>
        public float[] GroupBoxMin;
        public float[] GroupBoxMax;
        /// <summary>System +0xB8..+0xC7: four primary driver/collider skeleton bone joaat hashes.</summary>
        public uint[] DriverBones;
        /// <summary>System +0xC8: HairContextSetupPresetDatabase preset hash (0 when absent).</summary>
        public uint ContextPreset;
        /// <summary>System +0xCC: HairLODPresetDatabase preset hash (0 when absent).</summary>
        public uint LodPreset;
        /// <summary>System +0x78/+0x80/+0x88: 64-bit .ttpf texture hashes (tint/length/MatMap; 0 when absent).</summary>
        public ulong TintMap, LengthMap, MatMap;
        /// <summary>System +0xF0 (f16): strand width in metres (0 when not stored).</summary>
        public float Width;
        /// <summary>System +0x110: 16 width-taper steps root-to-tip, raw byte/255.</summary>
        public byte[] Taper;
        /// <summary>System +0x12C (byte/255): root-tint blend weight.</summary>
        public float TintWeight;
        /// <summary>System +0x12A/+0x12B (byte/255): clump offset reach along the clump's two axes.</summary>
        public float[] ClumpScale;
        /// <summary>System +0x12D: 0=hashed clump centres, 1=single-guide clump transport, 2=triangle-centroid, other=no clumping.</summary>
        public byte ClumpType;
        /// <summary>System +0xF8 and +0x104: two Style records (bend, fade, noise, curl, noise_freq, curl_freq).</summary>
        public float[][] Curl;
        /// <summary>Graphics header +0x7C: strand-generation seed.</summary>
        public uint Seed;
        /// <summary>Graphics header +0x60: [variance, lowest factor] for generated-strand length.</summary>
        public float[] LengthVar;
        /// <summary>A0: per-guide-strand [density, clump radius mm, ?, ?] (empty if absent).</summary>
        public byte[][] Corners;
        /// <summary>A1 low 16 bits: per-guide-strand root-triangle index into Roots (empty if absent).</summary>
        public uint[] GuideTri;
        /// <summary>A3: per-guide-strand 4 cumulative threshold bytes selecting a colour-ramp variant (empty if absent).</summary>
        public byte[][] PickSteps;
        /// <summary>B6: per-root-triangle [grown strands, clumped strands, clumps, ?] (empty if absent).</summary>
        public byte[][] TriCounts;
        /// <summary>B7: per-root-triangle cull/region group id (empty if absent).</summary>
        public byte[] CullGroups;
        /// <summary>Graphics header +0x24 byte-offset table: per-guide 4 twist angle bytes (empty if the offset is 0).</summary>
        public byte[][] Twist;
        /// <summary>Graphics header +0x28 byte-offset table: per-guide 4 cumulative style-selection thresholds (empty if the offset is 0).</summary>
        public byte[][] StyleSteps;
        /// <summary>Graphics header +0x20 byte-offset (0=none): up to 4 strand-style
        /// records, "medium confidence" per groom.rs's own words. Empty for most pieces.</summary>
        public Rpf9GroomStyle[] Styles;
        /// <summary>The game's strand simulation inputs (B1/B2, optionally B3), or
        /// null when this groom stores none (not simulated).</summary>
        public Rpf9GroomSimData Sim;

        /// <summary>System +0xDE: real strand count, read directly from the
        /// header (groom.rs's `catalog()` reads this WITHOUT touching the
        /// graphics buffer at all -- a redundant copy of the same count
        /// this decoder already derives from the graphics descriptor's own
        /// `S` field during <see cref="Rpf9Groom.DecodeWithGfx"/>). Exposed
        /// separately so LOD-chain cataloging (<see cref="Rpf9Groom.CatalogLodChains"/>)
        /// can run on system pages alone, matching groom.rs's own real
        /// "no graphics pages read" cataloging path.</summary>
        public int HeaderStrandCount;
        /// <summary>System +0xDC: real root-triangle count, same header-only
        /// redundant-copy rationale as <see cref="HeaderStrandCount"/>.</summary>
        public int HeaderRootTriangleCount;
        /// <summary>Body region guessed from <see cref="Rpf9GroomData.Bones"/> and
        /// the root box, via <see cref="Rpf9Groom.Category"/> -- ported directly
        /// from groom.rs's own `category`/`category_by_bones` (a real, documented
        /// heuristic, not independently re-derived; groom.rs itself calls it "a
        /// guess for browsing").</summary>
        public string Category;
        /// <summary>groom.rs's `head` field: the graphics header's own first
        /// 0xC0 bytes, kept verbatim (not further decoded -- it's the same
        /// section-offset tables and scalars already individually decoded
        /// above, preserved raw as groom.rs itself does, for round-tripping/
        /// export rather than as a field with its own separate meaning).</summary>
        public byte[] RawHeaderBlob;
    }

    /// <summary>One strand style record (groom.rs's `Style`): a 2D offset range
    /// across the strand's length plus packed x(10b)/y(10b)/z(12b) samples.</summary>
    public class Rpf9GroomStyle
    {
        public float[] Lo; // [x,y]
        public float[] Hi; // [x,y]
        public uint[] Samples;
    }

    /// <summary>The game's strand-simulation inputs (groom.rs's `SimData`), per
    /// guide point, strand-major like <see cref="Rpf9GroomData.Points"/>.</summary>
    public class Rpf9GroomSimData
    {
        /// <summary>B1 low half, per point: compliance of the pull toward the posed guide.</summary>
        public float[] C;
        /// <summary>B1 high half, per point: compliance of the bend constraint.</summary>
        public float[] Bend;
        /// <summary>Graphics header +0x50 bit 7: the bend constraint is on.</summary>
        public bool BendOn;
        /// <summary>B2, per point: rest length of the segment ending at this point.</summary>
        public float[] Rest;
        /// <summary>System +0xF4: max point velocity clamp in m/s (65504=uncapped).</summary>
        public float VelocityClamping;
        /// <summary>System +0xF6: velocity damping rate per second.</summary>
        public float Damping;
        /// <summary>B3 byte 3 / 600m, per point (0 at roots); empty if B3 absent.</summary>
        public float[] Leash;
        /// <summary>System +0x70 byte 2: leash exponent is 3*LeashE/255 (0=no leash).</summary>
        public byte LeashE;
    }

    public static class Rpf9Groom
    {
        public const uint GROOM_TAG = 0x7d8f_3db3;
        private const byte TYPE_GROOM = 3;
        private const ulong VIRTUAL_BASE = 0x5000_0000;
        private const ulong PHYSICAL_BASE = 0x6000_0000;

        // Round 15: U32/U64/F32 moved to the shared Rpf9Content helpers
        // (confirmed byte-for-byte identical via characterization tests,
        // project_gta6_type88_round15_bytereader.md) -- local aliases kept
        // so every existing call site below needs no further edits.
        private static uint U32(byte[] b, int o) => Rpf9Content.U32(b, o);
        private static ushort U16(byte[] b, int o) => (o >= 0 && o + 2 <= b.Length) ? BitConverter.ToUInt16(b, o) : (ushort)0;
        private static ulong U64(byte[] b, int o) => Rpf9Content.U64(b, o);
        private static float F32(byte[] b, int o) => Rpf9Content.F32(b, o);

        /// <summary>Half-float (IEEE 754 binary16) to float32. Same algorithm
        /// as Rpf9Fragment.cs's private F16 (duplicated, not shared, matching
        /// this codebase's existing per-file-helper convention).</summary>
        private static float F16(ushort h)
        {
            int sign = (h >> 15) & 1, exp = (h >> 10) & 0x1F, mant = h & 0x3FF;
            if (exp == 0) return (sign == 1 ? -1f : 1f) * mant * (1f / 1024f) * (1f / 16384f);
            if (exp == 31) return mant == 0 ? (sign == 1 ? float.NegativeInfinity : float.PositiveInfinity) : float.NaN;
            float val = (1f + mant / 1024f) * (float)Math.Pow(2, exp - 15);
            return sign == 1 ? -val : val;
        }

        /// <summary>Raw-payload check: byte 3 at +0x1A only. Does not
        /// require GROOM_TAG -- SixNG's own header comment documents both
        /// tagged and untagged grooms exist, same convention as Cloth's
        /// tagged/untagged split. Kept for backward compatibility with
        /// callers that already pre-filter to ResourceType==88 themselves
        /// (e.g. the canonical Rpf9ArchiveInventory). Same unguarded-byte-
        /// pattern class of bug proven to false-positive for Rpf9Cloth.IsCloth
        /// and Rpf9Volumes.Classify against a real Fragment (ResourceType=3)
        /// at packs.rpf basePos=0x453ce000 -- no live false positive found
        /// for IsGroom specifically, but the same structural gap exists.
        /// New code should prefer the resource-aware overload below.</summary>
        public static bool IsGroom(byte[] sys) => sys != null && sys.Length >= 0xA8 && sys[0x1a] == TYPE_GROOM;

        /// <summary>Resource-aware check: returns false immediately if
        /// <paramref name="resourceType"/> isn't 88, before trusting any
        /// internal byte pattern. Prefer this over the raw overload above
        /// for any new caller that has the real TOC ResourceType available.</summary>
        public static bool IsGroom(byte[] sys, uint resourceType) => resourceType == 88 && IsGroom(sys);

        private static bool SysPtr(ulong p) => p >= VIRTUAL_BASE && p < VIRTUAL_BASE + (64u << 20);
        private static bool GfxPtr(ulong p) => p >= PHYSICAL_BASE && p < PHYSICAL_BASE + (256u << 20);

        /// <summary>Full decode: <paramref name="sys"/> is the resource's
        /// system bytes, <paramref name="gfx"/> its graphics bytes (the
        /// second inflated block, same convention as Rpf9Drawable). The
        /// graphics pointer at sys+0x70's descriptor+0x18 is resolved
        /// against PHYSICAL_BASE into an offset within <paramref name="gfx"/>.</summary>
        /// <summary>Same as <see cref="DecodeWithGfx"/>, but retries with
        /// progressively larger tail-extended SYSTEM bytes when the plain
        /// decode fails (<see cref="Rpf9Content.TryWithTailExtension{T}"/>) --
        /// <paramref name="gfx"/> is held fixed (same convention as
        /// Drawable's own tail extension, which only ever extends the system
        /// segment). Groom was already at 100% structural success before
        /// this change; this is a defensive, evidence-driven addition in
        /// case a not-yet-seen real Groom resource hits the same symptom
        /// Cloth did, not a response to an observed Groom failure.</summary>
        public static Rpf9GroomData DecodeWithGfxTail(byte[] sysFirstBlock, byte[] gfx, System.IO.Stream fs, long entryAbsoluteStart, int entryDataStart, int consumedBytes)
            => Rpf9Content.TryWithTailExtension(sysFirstBlock, fs, entryAbsoluteStart, entryDataStart, consumedBytes, sys => DecodeWithGfx(sys, gfx));

        public static Rpf9GroomData DecodeWithGfx(byte[] sys, byte[] gfx)
        {
            if (!IsGroom(sys)) throw new Rpf9GroomException("not a Groom resource (type byte mismatch)");

            var data = new Rpf9GroomData
            {
                RootBoxMin = new[] { F32(sys, 0x30), F32(sys, 0x34), F32(sys, 0x38) },
                RootBoxMax = new[] { F32(sys, 0x40), F32(sys, 0x44), F32(sys, 0x48) },
                HeaderStrandCount = U16(sys, 0xDE),
                HeaderRootTriangleCount = U16(sys, 0xDC),
                GroupBoxMin = new[] { F32(sys, 0x50), F32(sys, 0x54), F32(sys, 0x58) },
                GroupBoxMax = new[] { F32(sys, 0x60), F32(sys, 0x64), F32(sys, 0x68) },
                DriverBones = new[] { U32(sys, 0xB8), U32(sys, 0xBC), U32(sys, 0xC0), U32(sys, 0xC4) },
                ContextPreset = U32(sys, 0xC8),
                LodPreset = U32(sys, 0xCC),
                TintMap = U64(sys, 0x78),
                LengthMap = U64(sys, 0x80),
                MatMap = U64(sys, 0x88),
                Width = F16(U16(sys, 0xF0)),
                TintWeight = sys.Length > 0x12C ? sys[0x12C] / 255f : 0f,
                ClumpScale = new[]
                {
                    sys.Length > 0x12A ? sys[0x12A] / 255f : 0f,
                    sys.Length > 0x12B ? sys[0x12B] / 255f : 0f,
                },
                ClumpType = sys.Length > 0x12D ? sys[0x12D] : (byte)0,
            };
            data.Taper = new byte[16];
            if (sys.Length >= 0x110 + 16) Array.Copy(sys, 0x110, data.Taper, 0, 16);
            data.Curl = new float[2][];
            for (int c = 0; c < 2; c++)
            {
                int co = c == 0 ? 0xF8 : 0x104;
                data.Curl[c] = new[] { F16(U16(sys, co)), F16(U16(sys, co + 2)), F16(U16(sys, co + 4)), F16(U16(sys, co + 6)), F16(U16(sys, co + 8)), F16(U16(sys, co + 10)) };
            }

            uint boneCount = U32(sys, 0x98);
            ulong bonesPtr = U64(sys, 0xA0);
            if (boneCount > 0)
            {
                if (!SysPtr(bonesPtr)) throw new Rpf9GroomException($"bone hash pointer {bonesPtr:x} not a valid system pointer");
                int bOff = (int)(bonesPtr - VIRTUAL_BASE);
                if (boneCount > 4096 || bOff + boneCount * 4L > sys.Length)
                    throw new Rpf9GroomException($"bad bone count {boneCount}");
                data.Bones = new uint[boneCount];
                for (int i = 0; i < boneCount; i++) data.Bones[i] = U32(sys, bOff + i * 4);
            }
            else data.Bones = Array.Empty<uint>();
            data.Category = Category(data.Bones, data.RootBoxMin, data.RootBoxMax);

            ulong descPtr = U64(sys, 0x70);
            if (!SysPtr(descPtr)) throw new Rpf9GroomException($"buffer descriptor pointer {descPtr:x} not a valid system pointer");
            int descOff = (int)(descPtr - VIRTUAL_BASE);
            ulong gfxPtr = U64(sys, descOff + 0x18);
            if (!GfxPtr(gfxPtr)) throw new Rpf9GroomException($"graphics buffer pointer {gfxPtr:x} not a valid graphics pointer");
            int bufOff = (int)(gfxPtr - PHYSICAL_BASE);
            if (bufOff < 0 || bufOff + 0x60 > gfx.Length) throw new Rpf9GroomException($"graphics buffer header out of range (off={bufOff:x}, gfx len={gfx.Length:x})");

            var aOff = new int[8];
            var bOff2 = new int[8];
            for (int i = 0; i < 8; i++) aOff[i] = (int)U32(gfx, bufOff + i * 4);
            for (int i = 0; i < 8; i++) bOff2[i] = (int)U32(gfx, bufOff + 0x30 + i * 4);
            int S = U16(gfx, bufOff + 0x58);
            int T = U16(gfx, bufOff + 0x5A);
            int K = (int)U32(gfx, bufOff + 0x5C);

            if (S <= 0 || S > 200000) throw new Rpf9GroomException($"bad strand count {S}");
            if (K <= 0 || K > 256) throw new Rpf9GroomException($"bad points-per-strand {K}");
            if (T < 0 || T > 400000) throw new Rpf9GroomException($"bad root triangle count {T}");

            data.Strands = S;
            data.PointsPerStrand = K;

            // B5: S*K points of 4xf16 (x,y,z,w), strand-major.
            int b5 = bufOff + bOff2[5];
            if (b5 < 0 || b5 + (long)S * K * 8 > gfx.Length)
                throw new Rpf9GroomException($"B5 point buffer out of range (off={b5:x}, need={(long)S * K * 8:x}, len={gfx.Length:x})");
            data.Points = new float[S][];
            data.PointW = new float[S][];
            for (int s = 0; s < S; s++)
            {
                var pts = new float[K * 3];
                var ws = new float[K];
                for (int k = 0; k < K; k++)
                {
                    int p = b5 + (s * K + k) * 8;
                    pts[k * 3 + 0] = F16(U16(gfx, p));
                    pts[k * 3 + 1] = F16(U16(gfx, p + 2));
                    pts[k * 3 + 2] = F16(U16(gfx, p + 4));
                    ws[k] = F16(U16(gfx, p + 6));
                }
                data.Points[s] = pts;
                data.PointW[s] = ws;
            }

            // B4: T*3 u16 strand indices (root triangles).
            if (T > 0)
            {
                int b4 = bufOff + bOff2[4];
                if (b4 < 0 || b4 + (long)T * 6 > gfx.Length)
                    throw new Rpf9GroomException($"B4 root-triangle buffer out of range (off={b4:x})");
                data.Roots = new uint[T][];
                for (int t = 0; t < T; t++)
                {
                    int p = b4 + t * 6;
                    data.Roots[t] = new uint[] { U16(gfx, p), U16(gfx, p + 2), U16(gfx, p + 4) };
                }
            }
            else data.Roots = Array.Empty<uint[]>();

            // B0: S x f16 strand length (section offset 0 means absent per groom.rs convention).
            if (bOff2[0] != 0)
            {
                int b0 = bufOff + bOff2[0];
                if (b0 < 0 || b0 + (long)S * 2 > gfx.Length) throw new Rpf9GroomException("B0 length buffer out of range");
                data.Lengths = new float[S];
                for (int s = 0; s < S; s++) data.Lengths[s] = F16(U16(gfx, b0 + s * 2));
            }
            else data.Lengths = Array.Empty<float>();

            // A2: S x 2 f16 root UV.
            if (aOff[2] != 0)
            {
                int a2 = bufOff + aOff[2];
                if (a2 < 0 || a2 + (long)S * 4 > gfx.Length) throw new Rpf9GroomException("A2 root-UV buffer out of range");
                data.RootUv = new float[S][];
                for (int s = 0; s < S; s++)
                    data.RootUv[s] = new[] { F16(U16(gfx, a2 + s * 4)), F16(U16(gfx, a2 + s * 4 + 2)) };
            }
            else data.RootUv = Array.Empty<float[]>();

            // A4/A5: S x 8 bone indices / weights.
            if (aOff[4] != 0 && aOff[5] != 0)
            {
                int a4 = bufOff + aOff[4], a5 = bufOff + aOff[5];
                if (a4 < 0 || a4 + (long)S * 8 > gfx.Length) throw new Rpf9GroomException("A4 bone-index buffer out of range");
                if (a5 < 0 || a5 + (long)S * 8 > gfx.Length) throw new Rpf9GroomException("A5 bone-weight buffer out of range");
                data.SkinBones = new byte[S][];
                data.SkinWeights = new byte[S][];
                for (int s = 0; s < S; s++)
                {
                    var bi = new byte[8]; var bw = new byte[8];
                    Array.Copy(gfx, a4 + s * 8, bi, 0, 8);
                    Array.Copy(gfx, a5 + s * 8, bw, 0, 8);
                    for (int i = 0; i < 8; i++)
                        if (bw[i] != 0 && (data.Bones.Length == 0 || bi[i] >= data.Bones.Length))
                            throw new Rpf9GroomException($"strand {s} slot {i}: bone index {bi[i]} out of range ({data.Bones.Length} bones) with nonzero weight {bw[i]}");
                    data.SkinBones[s] = bi;
                    data.SkinWeights[s] = bw;
                }
            }
            else { data.SkinBones = Array.Empty<byte[]>(); data.SkinWeights = Array.Empty<byte[]>(); }

            data.Seed = U32(gfx, bufOff + 0x7C);
            data.LengthVar = new[] { F16(U16(gfx, bufOff + 0x60)), F16(U16(gfx, bufOff + 0x62)) };

            // A0: per-guide-strand 4 bytes (density, clump radius, ?, ?).
            data.Corners = aOff[0] != 0 ? ReadByte4Array(gfx, bufOff + aOff[0], S, "A0 corners") : Array.Empty<byte[]>();

            // A1: per-guide-strand root-triangle index, low 16 bits of a u32.
            if (aOff[1] != 0)
            {
                int a1 = bufOff + aOff[1];
                if (a1 < 0 || a1 + (long)S * 4 > gfx.Length) throw new Rpf9GroomException("A1 guide-triangle buffer out of range");
                data.GuideTri = new uint[S];
                for (int s = 0; s < S; s++) data.GuideTri[s] = U32(gfx, a1 + s * 4) & 0xFFFF;
            }
            else data.GuideTri = Array.Empty<uint>();

            // A3: per-guide-strand 4 cumulative threshold bytes.
            data.PickSteps = aOff[3] != 0 ? ReadByte4Array(gfx, bufOff + aOff[3], S, "A3 pick_steps") : Array.Empty<byte[]>();

            // B6: per-root-triangle 4 bytes (grown/clumped strand counts, clumps, ?).
            data.TriCounts = bOff2[6] != 0 ? ReadByte4Array(gfx, bufOff + bOff2[6], T, "B6 tri_counts") : Array.Empty<byte[]>();

            // B7: per-root-triangle 1-byte cull/region group id.
            if (bOff2[7] != 0)
            {
                int b7 = bufOff + bOff2[7];
                if (b7 < 0 || b7 + T > gfx.Length) throw new Rpf9GroomException("B7 cull_groups buffer out of range");
                data.CullGroups = new byte[T];
                Array.Copy(gfx, b7, data.CullGroups, 0, T);
            }
            else data.CullGroups = Array.Empty<byte>();

            // Graphics header +0x24/+0x28: byte-offset fields (not part of the A/B table) to
            // per-guide-strand 4-byte twist/style-selection arrays; 0 = none stored.
            uint twistOff = U32(gfx, bufOff + 0x24);
            data.Twist = twistOff != 0 ? ReadByte4Array(gfx, bufOff + (int)twistOff, S, "twist") : Array.Empty<byte[]>();
            uint styleStepsOff = U32(gfx, bufOff + 0x28);
            data.StyleSteps = styleStepsOff != 0 ? ReadByte4Array(gfx, bufOff + (int)styleStepsOff, S, "style_steps") : Array.Empty<byte[]>();

            data.Styles = ReadStyles(gfx, bufOff, aOff, bOff2);
            data.Sim = ReadSim(sys, gfx, bufOff, bOff2, S, K);

            int headLen = Math.Min(0xC0, gfx.Length - bufOff);
            data.RawHeaderBlob = headLen > 0 ? new byte[headLen] : Array.Empty<byte>();
            if (headLen > 0) Array.Copy(gfx, bufOff, data.RawHeaderBlob, 0, headLen);

            return data;
        }

        /// <summary>Body region guessed from a groom's bone hashes and root
        /// box, ported directly from groom.rs's `category`/`category_by_bones`
        /// (groom.rs's own words: "a guess for browsing", not an authoritative
        /// field). Bone hashes are resolved to names via <see cref="Rpf9HashDict"/>
        /// where known; an unresolved hash can never match any of the
        /// substring checks below, so it safely falls through to "other"
        /// rather than mis-categorizing.</summary>
        public static string Category(uint[] bones, float[] rootBoxMin, float[] rootBoxMax)
        {
            string c = CategoryByBones(bones);
            if (c == "scalp" && rootBoxMax != null && rootBoxMax.Length >= 3 && rootBoxMax[2] < 0.74f && rootBoxMax[1] < 0f)
                return "face";
            return c;
        }

        private static string CategoryByBones(uint[] bones)
        {
            // Bugfix (round 5): Rpf9HashDict stores bone names LOWERCASE (this
            // session's confirmed real hashing convention -- a bone's stored/
            // displayed name is mixed-case but the game hashes it lowercase),
            // but every check below compared against mixed-case literals
            // ("SKEL_Head" etc) -- a real, pre-existing bug (present before
            // this round's new bone-name entries were ever added) that made
            // this function return "other" unconditionally for every real
            // resource, confirmed by direct test: 5,000/5,000 real Grooms
            // returned "other" even after 96 new, hash-verified bone names
            // were added to the dictionary. Fixed by lowercasing names once.
            var names = new string[bones?.Length ?? 0];
            for (int i = 0; i < names.Length; i++) names[i] = (Rpf9HashDict.Shared.Name(bones[i]) ?? "").ToLowerInvariant();
            bool Has(Func<string, bool> f) { foreach (var b in names) if (f(b)) return true; return false; }

            if (Has(b => b.StartsWith("skel_tail") || b.StartsWith("mh_tail") || b.Contains("_fin") || b.Contains("paw") || b.Contains("wing"))) return "animal";
            if (Has(b => b.Contains("brow") || b.Contains("lid") || b.Contains("lash"))) return "brows / lashes";
            if (Has(b => b.Contains("ear") || b.Contains("cheek") || b.Contains("throat") || b.Contains("chin") || b.Contains("jaw") || b.Contains("lip"))) return "face";
            if (Has(b => b == "bm_head" || b == "skel_head" || b.Contains("occipitalis"))) return "scalp";
            if (Has(b => b.Contains("pectoralis") || b.Contains("scapula") || b.Contains("spine") || b.Contains("pelvis") || b.Contains("thigh") || b.Contains("arm"))) return "body";
            // Round 6: real, evidence-based addition -- a full-corpus scan
            // found 16 distinct REAL resolved bone names (already in
            // Rpf9HashDict, not guessed) landing in "other" despite being
            // unambiguous limb/extremity bones: skel_l/r_calf, _foot, _hand,
            // _toe0, _toe1, mh_l/r_bicep, mh_l/r_knee. Added as their own
            // category rather than forcing them into "body". `mover` and
            // `skel_root` (also found resolved-but-uncategorized) are
            // deliberately NOT included here -- they're root/motion nodes,
            // not a body region, and correctly stay "other".
            if (Has(b => b.Contains("calf") || b.Contains("_foot") || b.Contains("_hand") || b.Contains("toe") || b.Contains("bicep") || b.Contains("knee"))) return "limbs";
            return "other";
        }

        /// <summary>One groom's identity+summary for LOD-chain cataloging
        /// (<see cref="CatalogLodChains"/>) -- deliberately NOT the full
        /// <see cref="Rpf9GroomData"/>, matching groom.rs's own "system pages
        /// only, no graphics pages read" cataloging path (every field here
        /// comes from the header alone: <see cref="Rpf9GroomData.Bones"/>,
        /// <see cref="Rpf9GroomData.HeaderStrandCount"/>, etc).</summary>
        public class Rpf9GroomInfo
        {
            public long Off;
            public uint[] Bones;
            public int Strands;
            public int RootTriangles;
            public string Category;
            /// <summary>1-based chain id; grooms with the same bones and a
            /// strictly decreasing strand count, in TOC order, belong to the
            /// same chain.</summary>
            public uint Chain;
            /// <summary>0 = the densest groom in its chain (the LOD actually
            /// rendered up close); increases down the chain.</summary>
            public uint Lod;
        }

        /// <summary>Groups a set of real Groom resources into LOD chains, via
        /// groom.rs's own exact real algorithm (`catalog()`): sort by archive
        /// offset (TOC order), then walk in order -- a resource continues the
        /// previous chain (lod = previous lod + 1) exactly when it shares the
        /// previous resource's bone set AND has fewer strands; otherwise it
        /// starts a new chain. Confirmed real (not independently re-derived):
        /// groom.rs documents "LOD chain: consecutive grooms with the same
        /// bones and fewer strands each time (inferred); lod 0 is the
        /// densest." This is a genuine per-RESOURCE relationship across the
        /// archive, not bytes inside any single resource -- there is no
        /// separate "LOD1 of a groom" structure to decode the way Cloth has
        /// LOD0/LOD1 inside one resource; each Groom TOC entry already IS one
        /// complete LOD's full payload, already covered end to end by
        /// <see cref="DecodeWithGfx"/>.</summary>
        public static List<Rpf9GroomInfo> CatalogLodChains(IEnumerable<Rpf9GroomInfo> grooms)
        {
            var v = new List<Rpf9GroomInfo>(grooms);
            v.Sort((a, b) => a.Off.CompareTo(b.Off));
            uint chain = 0;
            for (int i = 0; i < v.Count; i++)
            {
                bool cont = i > 0 && BonesEqual(v[i].Bones, v[i - 1].Bones) && v[i].Strands < v[i - 1].Strands;
                v[i].Lod = cont ? v[i - 1].Lod + 1 : 0;
                if (!cont) chain++;
                v[i].Chain = chain;
            }
            return v;
        }

        private static bool BonesEqual(uint[] a, uint[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        /// <summary>Strand styles (graphics header +0x20, a byte offset; 0=none):
        /// up to 4 variable-length records, each 8 header bytes (lo/hi f16x2)
        /// plus packed u32 samples, ending where the next known section starts
        /// or the arc-position wraps back to 0. Ported verbatim from groom.rs's
        /// own real parse loop -- "medium confidence" per its own doc comment,
        /// not independently re-derived.</summary>
        private static Rpf9GroomStyle[] ReadStyles(byte[] gfx, int bufOff, int[] aOff, int[] bOff2)
        {
            int st = (int)U32(gfx, bufOff + 0x20);
            if (st <= 0) return Array.Empty<Rpf9GroomStyle>();

            int bufLen = gfx.Length - bufOff;
            var candidates = new List<int>();
            candidates.AddRange(aOff);
            candidates.Add((int)U32(gfx, bufOff + 0x20));
            candidates.Add((int)U32(gfx, bufOff + 0x24));
            candidates.Add((int)U32(gfx, bufOff + 0x28));
            candidates.Add((int)U32(gfx, bufOff + 0x2C));
            candidates.AddRange(bOff2);
            int end = bufLen;
            foreach (var c in candidates) if (c > st && c < end) end = c;

            var styles = new List<Rpf9GroomStyle>();
            int o = st;
            while (o + 12 <= end && styles.Count < 4)
            {
                var lo = new[] { F16(U16(gfx, bufOff + o)), F16(U16(gfx, bufOff + o + 2)) };
                var hi = new[] { F16(U16(gfx, bufOff + o + 4)), F16(U16(gfx, bufOff + o + 6)) };
                var samples = new List<uint>();
                int q = o + 8;
                while (q + 4 <= end)
                {
                    uint v = U32(gfx, bufOff + q);
                    if (samples.Count > 0 && (v >> 20) < (samples[samples.Count - 1] >> 20)) break;
                    samples.Add(v);
                    q += 4;
                }
                bool finite(float x) => !float.IsNaN(x) && !float.IsInfinity(x);
                if (!finite(lo[0]) || !finite(lo[1]) || !finite(hi[0]) || !finite(hi[1]) || samples.Count < 2) break;
                if (styles.Count > 0 && styles[0].Samples.Length != samples.Count) break;
                styles.Add(new Rpf9GroomStyle { Lo = lo, Hi = hi, Samples = samples.ToArray() });
                o = q;
            }
            return styles.ToArray();
        }

        /// <summary>The game's strand-simulation inputs (B1/B2, optional B3) --
        /// null when the groom stores none (not simulated). Ported verbatim
        /// from groom.rs's real decode (its own finite/range sanity checks
        /// included, not loosened or re-derived).</summary>
        private static Rpf9GroomSimData ReadSim(byte[] sys, byte[] gfx, int bufOff, int[] bOff2, int S, int K)
        {
            if (bOff2[1] == 0 || bOff2[2] == 0) return null;
            int b1 = bufOff + bOff2[1], b2 = bufOff + bOff2[2];
            long nPts = (long)S * K;
            if (b1 < 0 || b1 + nPts * 4 > gfx.Length) return null;
            if (b2 < 0 || b2 + nPts * 2 > gfx.Length) return null;

            var c = new float[nPts]; var bend = new float[nPts]; var rest = new float[nPts];
            bool ok = true;
            for (int i = 0; i < nPts; i++)
            {
                c[i] = F16(U16(gfx, b1 + i * 4));
                bend[i] = F16(U16(gfx, b1 + i * 4 + 2));
                rest[i] = F16(U16(gfx, b2 + i * 2));
                if (!(c[i] >= 0f && c[i] < 1e4f) || !(rest[i] >= 0f && rest[i] < 1e4f) || float.IsNaN(bend[i]) || float.IsInfinity(bend[i])) ok = false;
            }
            if (!ok) return null;

            var leash = Array.Empty<float>();
            if (bOff2[3] != 0 && K > 1)
            {
                int b3 = bufOff + bOff2[3];
                long need = (long)S * (K - 1) * 4;
                if (b3 >= 0 && b3 + need <= gfx.Length)
                {
                    leash = new float[nPts];
                    for (int i = 0; i < nPts; i++)
                    {
                        if (i % K == 0) { leash[i] = 0f; continue; }
                        int seg = (i / K) * (K - 1) + (i % K) - 1;
                        leash[i] = gfx[b3 + seg * 4 + 3] / 600f;
                    }
                }
            }

            byte leashE = (byte)((U32(gfx, bufOff + 0x70) >> 16) & 0xFF);
            float vClamp = F16(U16(sys, 0xF4));
            if (!(vClamp > 0f) || float.IsNaN(vClamp) || float.IsInfinity(vClamp)) vClamp = 65504f;
            float damping = F16(U16(sys, 0xF6));
            if (!(damping >= 0f) || float.IsNaN(damping) || float.IsInfinity(damping)) damping = 0f;
            bool bendOn = (U32(gfx, bufOff + 0x50) & 0x80) != 0;

            return new Rpf9GroomSimData { C = c, Bend = bend, BendOn = bendOn, Rest = rest, VelocityClamping = vClamp, Damping = damping, Leash = leash, LeashE = leashE };
        }

        /// <summary>Reads a plain, fixed-stride [4]byte-per-entry array -- the
        /// common shape of several groom.rs-documented sections (A0/A3/B6 and
        /// the twist/style_steps byte-offset fields).</summary>
        private static byte[][] ReadByte4Array(byte[] gfx, int off, int count, string label)
        {
            if (off < 0 || off + (long)count * 4 > gfx.Length) throw new Rpf9GroomException($"{label} buffer out of range (off={off:x}, count={count})");
            var result = new byte[count][];
            for (int i = 0; i < count; i++)
            {
                var row = new byte[4];
                Array.Copy(gfx, off + i * 4, row, 0, 4);
                result[i] = row;
            }
            return result;
        }

        /// <summary>Real semantic self-check (not just successful parsing):
        /// every strand's root point (index 0) must lie within the resource's
        /// own stored root bounding box (with a small tolerance for f16
        /// rounding) -- a genuine geometric invariant, same discipline as
        /// Rpf9Cloth.ValidateRestLengths. Returns the fraction of strands
        /// whose root point passes.</summary>
        public static double ValidateRootsInBox(Rpf9GroomData g)
        {
            if (g.Strands == 0) return 0.0;
            const float tol = 0.05f;
            int pass = 0;
            for (int s = 0; s < g.Strands; s++)
            {
                var p = g.Points[s];
                bool ok = true;
                for (int axis = 0; axis < 3; axis++)
                {
                    float v = p[axis];
                    if (v < g.RootBoxMin[axis] - tol || v > g.RootBoxMax[axis] + tol) ok = false;
                }
                if (ok) pass++;
            }
            return (double)pass / g.Strands;
        }
    }
}
