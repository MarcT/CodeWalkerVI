// RPF9 (GTA VI) Verlet cloth ("phVerletCloth"): the real identity of
// packs.rpf's type=88 "large family" (TYPE_CLOTH=2, tag=0 -- SixNG's
// cloth.rs documents "environment cloth has tag 0", as opposed to
// character garment cloth which carries SOFT_TAG at +0x1C, see
// Rpf9Volumes.cs). Ported from SixNG's crates/sixng-core/src/cloth.rs
// (credited there; not independent work).
//
// Extended this pass (Workstream C) to cover the full real struct SixNG's
// cloth.rs documents: both LOD 0 (+0x020) and LOD 1 (+0x2C0, optional, same
// 0x2A0-byte layout, LOD_STRIDE apart), per-LOD asset GUID (+0x0F0), total
// mass (+0x120), the exact stretch/shear/bend edge-count partition
// (+0x298/0x29A/0x29C), quad surface topology (+0x240/+0x248), the SoA
// SIMD-8 rest-state buffer's frame-quaternion and Voronoi-area arrays
// (+0x268), dual 8-bone skinning tables (+0x190 garment-morph "GM_*",
// +0x200 body skeleton "BM_*"/"MH_*"/"RB_*"), named per-vertex weight/pin
// channels (+0x230/+0x238, e.g. "default"/"Legacy"), named vertex-selection
// sets (+0x270/+0x278, e.g. corner/anchor indices), and the tail LOD
// transfer-weight tables (+0x568/+0x570, +0x578/+0x580) -- both the row
// counts AND the real 8-float-per-row values (SixNG's own cloth.rs only
// ever validates the count, never reads the row floats; decoding the
// actual values is new work this pass, using SixNG's own confirmed
// stride/bounds formula). Box-volume group-name resolution lives in
// Rpf9Volumes.cs, not here.
using System;
using System.Collections.Generic;
using System.Linq;

namespace CodeWalker.GameFiles
{
    public class Rpf9ClothException : Exception
    {
        public Rpf9ClothException(string message) : base(message) { }
    }

    /// <summary>One Verlet-cloth particle (model space, Z-up metres).</summary>
    public struct Rpf9ClothParticle
    {
        public float X, Y, Z;
        /// <summary>1 / (areal_density * voronoi_area); per cloth.rs.</summary>
        public float InvMass;
    }

    /// <summary>One constraint edge between two particle indices. Padding
    /// lanes (a==0 &amp;&amp; b==0 &amp;&amp; k==0, from 8-wide SIMD batch
    /// graph-coloring) are included with <see cref="IsPadding"/> set, not
    /// filtered out, so callers can reproduce the real edge count.</summary>
    public struct Rpf9ClothEdge
    {
        public ushort A, B;
        public float RestLength;
        public float Stiffness;
        public uint Flags;
        public bool IsPadding;
    }

    /// <summary>Up to 8 bone influences for one cloth particle (real layout:
    /// 8 x u32 bone-name joaat hash + 8 x u8 weight, summing to ~255).</summary>
    public struct Rpf9ClothParticleSkin
    {
        public uint[] Bones;   // length 8
        public byte[] Weights; // length 8
    }

    /// <summary>One named per-vertex u8 weight/pin-radius channel
    /// (+0x230/+0x238 inside a LOD block). <see cref="Name"/> is only
    /// populated for the two hashes SixNG's cloth.rs itself names
    /// ("default"/"Legacy") -- everything else is left as a raw hash,
    /// honestly unresolved rather than guessed.</summary>
    public class Rpf9ClothVertexChannel
    {
        public uint Hash;
        public string Name;
        public byte[] Values;
    }

    /// <summary>One named vertex-selection set (+0x270/+0x278, a SwissTable
    /// hash map). The hash is left as a raw hex string -- no literal name
    /// exists for these in SixNG's source beyond one documented example
    /// (0x89ddc1f5 = corner/anchor vertices), not resolved generically here.</summary>
    public class Rpf9ClothVertexSelection
    {
        public string HashHex;
        public ushort[] Indices;
    }

    /// <summary>One decoded phVerletCloth LOD set (0x2A0 bytes). LOD 0 is
    /// always present; LOD 1 (same shape, +LOD_STRIDE further) is optional
    /// and only returned when the resource is large enough to hold it AND
    /// it decodes cleanly -- a missing/malformed LOD 1 is not an error for
    /// the whole resource, matching SixNG's own "ignored when absent or
    /// malformed" behaviour for LOD 1 specifically.</summary>
    public class Rpf9ClothLod0
    {
        public Rpf9ClothParticle[] Particles;
        public Rpf9ClothEdge[] Edges;

        /// <summary>Per-LOD asset GUID (+0x0F0). 0 if this LOD block is too
        /// short to hold the full 0x2A0-byte struct (can happen for a
        /// resource with no real LOD 1, see <see cref="Rpf9Cloth.DecodeAll"/>).</summary>
        public ulong Guid;
        /// <summary>Total cloth mass in kg (+0x120); should equal
        /// sum(1/InvMass) over real particles when both are present.</summary>
        public float TotalMassKg;
        /// <summary>Exact non-padding edge partition (+0x298/0x29A/0x29C).
        /// NStretch + NShear + NBend + (padding edge count) should equal
        /// Edges.Length.</summary>
        public ushort NStretch, NShear;
        public uint NBend;
        /// <summary>Quad surface topology (+0x240 count / +0x248 pointer):
        /// groups of 4 particle indices forming the render-mesh quads.
        /// Empty if the resource has none or the quad data didn't validate
        /// (every index must be a real particle index).</summary>
        public ushort[][] Quads;
        /// <summary>Per-particle tangent-frame unit quaternions (x,y,z,w)
        /// from the SoA rest-state buffer (+0x268, arrays 3..6 of 9).
        /// Empty if absent or any quaternion isn't unit-length within 5%
        /// (the same tolerance SixNG's own parser uses).</summary>
        public float[][] FrameQuats;
        /// <summary>Per-particle Voronoi area in m^2 (SoA array 8 of 9).
        /// Empty under the same conditions as <see cref="FrameQuats"/>
        /// (both arrays live in the same validated SoA buffer).</summary>
        public float[] VoronoiAreas;
        /// <summary>Primary 8-bone skinning table (+0x190): garment-morph
        /// "GM_*" body-slider rig on character-tagged cloth. Empty for
        /// environment cloth or if the table is absent/out of range.</summary>
        public Rpf9ClothParticleSkin[] GarmentBindings;
        /// <summary>Secondary 8-bone skinning table (+0x200): the
        /// "BM_*"/"MH_*"/"RB_*" animation-skeleton binding. Empty under the
        /// same conditions as <see cref="GarmentBindings"/>.</summary>
        public Rpf9ClothParticleSkin[] BodyBindings;
        /// <summary>Named per-vertex weight/pin-radius channels (+0x230/+0x238).</summary>
        public List<Rpf9ClothVertexChannel> Channels = new List<Rpf9ClothVertexChannel>();
        /// <summary>Named vertex-selection sets (+0x270/+0x278).</summary>
        public List<Rpf9ClothVertexSelection> Selections = new List<Rpf9ClothVertexSelection>();
        /// <summary>Round 5: real neighbor-index tables found near
        /// SixNG's documented "+0x150..+0x180 four u16[align8(n)] neighbor
        /// tables" region -- but the REAL byte layout there does not match
        /// that doc comment's "+ptr,+ptr,+ptr,+ptr" assumption, confirmed by
        /// direct hex inspection of 5 real resources: `+0x150` is a constant
        /// `u64=0` in every sample checked (never a pointer -- either this
        /// 4th table is genuinely never populated in LOD0/environment
        /// samples checked, or SixNG's doc offset for it is off; NOT
        /// resolved, reported honestly rather than guessed), `+0x158` holds
        /// a real `{u32 n, u32 n}` count/cap pair (not a pointer), and only
        /// THREE real pointers exist at `+0x160`/`+0x170`/`+0x180`, each
        /// followed by its OWN `{u32 align8(n), u32 align8(n)}` count/cap
        /// pair at `ptr_offset+8` (the opposite count-then-pointer order
        /// every OTHER array in this struct uses). Two of three
        /// (`+0x170`/`+0x180`) are 100% clean on every real sample checked
        /// (every index &lt; Particles.Length, zero out-of-range, zero
        /// sentinel); the third (`+0x160`) is only partially valid (a real
        /// mix of valid/out-of-range indices on every sample) -- NOT decoded
        /// here, a genuine open question (wrong element size? a different
        /// per-element meaning, e.g. a signed delta not a plain index?).
        /// Index 0 = the `+0x170` table, index 1 = the `+0x180` table.
        /// <para>Round 6/7, MEANING CONFIRMED (full 13,067-resource corpus,
        /// not a sample): `+0x180` (index 1) is a fixed one-entry-per-particle
        /// table (length always == Particles.Length, zero exceptions). `+0x170`
        /// (index 0) is variable-degree (length/particleCount ratio ranges
        /// 1.0-2.0 across the corpus, consistent with a mesh adjacency list,
        /// not fixed-k neighbors) and, where it has exactly one entry per
        /// particle, `(particle i, table[0][i])` is a REAL constraint edge of
        /// that same particle in 20,000/20,000 tested pairs (100%) -- i.e.
        /// `+0x170` is a redundant, differently-indexed cache of the SAME
        /// connectivity the constraint-edge array already encodes (most
        /// likely a solver's precomputed "primary neighbor" lookup), not new
        /// independent topology. See <see cref="Rpf9Cloth.ValidatePrimaryNeighborTable"/>
        /// for the validation check.</para>
        /// <para>Round 8, the real match rate FULLY EXPLAINED (full-corpus
        /// pooled rate 85.80% of 115,176 tested slots, not the universal
        /// 100% the round-6 sample suggested): every single one of the
        /// remaining mismatching slots (16,356/16,356, 100%) is a real
        /// 2-hop neighbor of particle `i` in the constraint-edge graph, not
        /// an unrelated particle -- and 94.6% of those occur specifically at
        /// particles whose edge-graph degree is below the resource's
        /// median (mesh boundary/low-connectivity particles). So `+0x170`
        /// is a direct edge-neighbor at well-connected interior particles
        /// and falls back to a real 2-hop edge-neighbor at boundary
        /// particles where a direct neighbor in whatever fixed traversal
        /// order the table encodes isn't available -- fully consistent
        /// with a solver-side "next in some canonical order" cache that
        /// degrades gracefully at mesh edges, not a decode defect or a
        /// second unrelated structure.</para>
        /// <para>Round 10: re-read SixNG's own `cloth.rs` header doc comment
        /// (`+0x150..+0x180: four u16[align8(n)] neighbor tables (+V, -V,
        /// -U, +U)`) and tested its positional UV-grid-direction naming
        /// directly (a clue earlier rounds noted but never re-tested after
        /// correcting the POINTER-LAYOUT part of that same doc comment,
        /// which genuinely is wrong -- see above). Under that naming,
        /// index 0 here (`+0x170`) = "-U" and index 1 (`+0x180`) = "+U".
        /// If true, moving -U then +U should often return to the start
        /// particle (a round-trip). Tested directly, full corpus (1,410
        /// applicable resources, 98,820 slots): REAL round-trip match
        /// 43.59%, vs a shuffled-table1 NEGATIVE CONTROL of only 1.13%
        /// (~38x above chance) -- a real, decisive signal that index
        /// 0/index 1 ARE a directionally-paired relationship, not two
        /// independent tables, even though the match isn't universal
        /// (consistent with an irregular/non-rectangular mesh region where
        /// many points lack a real neighbor in one of the two directions).
        /// This is positive, partial evidence FOR the UV-grid-direction
        /// reading over the plain "redundant primary-neighbor cache"
        /// framing from rounds 6-9 -- genuinely new evidence, not yet
        /// strong enough to rename the fields or fully explain the 2-hop
        /// fallback geometrically. Four separate graph-topology-only
        /// selection rules (storage order, edge storage index, lowest
        /// global degree, highest stiffness, lowest rest-length) were also
        /// tested this round as literal predictors of table[0][i] and all
        /// failed (6.55%-18.67% match, confirming and extending round 9's
        /// negative) -- consistent with the real selection depending on
        /// UV-parametric information not present in the edge-connectivity
        /// graph alone, exactly as the grid-direction reading would
        /// predict.</para>
        /// <para>Round 11: confirmed no decodable UV field exists anywhere
        /// in Cloth (particles only ever carry `[x,y,z,inv_mass]`, per
        /// cloth.rs; `+V/-V/-U/+U` is SixNG's own descriptive naming, not a
        /// literal stored UV coordinate) -- the direct-reconstruction-in-
        /// UV-space tests this implies are blocked by that real absence,
        /// not a missing tool. Tested geometric 3D distance directly as a
        /// reconstruction rule (not tried as distinct from rest-length
        /// before): nearest-neighbor 18.73% match, farthest 0.01% (sanity
        /// check), both full-corpus -- a clean negative, further
        /// corroborating that the real selection needs UV-parametric data
        /// absent from positions/topology alone. Also ruled out two
        /// specific plausible confounds: seam/duplicate-position particles
        /// (1,234 found) NEVER have table[0] point back at their own
        /// duplicate (0/1,234); and a "lower particle index wins near-ties"
        /// secondary rule scores 30.61% on 37,432 real near-tie cases --
        /// below chance, not a real signal. Directional semantics
        /// (round 10's 38x finding) remain CONFIRMED; the exact per-particle
        /// selection/generation algorithm remains UNRESOLVED, now with
        /// stronger evidence it depends on real UV-parametric
        /// garment-authoring data not present in this resource at
        /// all -- an evidence-backed blocker, not a gap in this
        /// port.</para></summary>
        public ushort[][] NeighborTables = Array.Empty<ushort[]>();
    }

    /// <summary>A full cloth resource: LOD 0 (always), LOD 1 (if present and
    /// valid), and the tail LOD-transfer-table row counts (the rows
    /// themselves -- 8 floats/vertex -- are real and documented by SixNG
    /// but not decoded here, a flagged remaining gap).</summary>
    public class Rpf9ClothResource
    {
        public Rpf9ClothLod0 Lod0;
        public Rpf9ClothLod0 Lod1; // null if absent/malformed -- not an error
        public int Lod1TransferCount; // rows at +0x568/+0x570 (weights for LOD1 verts)
        public int Lod0TransferCount; // rows at +0x578/+0x580 (weights for LOD0 verts)
        /// <summary>The LOD1-transfer rows' actual 8-float values (one row
        /// per LOD1 vertex, blending weights onto LOD0 vertices). SixNG's
        /// own cloth.rs never decodes these either -- it only counts them
        /// (same bounds formula used here: `po + 32*cnt &lt;= len`) -- this is
        /// new, not a port, but uses SixNG's own confirmed row stride/offset.
        /// Empty if <see cref="Lod1TransferCount"/> is 0.</summary>
        public float[][] Lod1TransferRows = Array.Empty<float[]>();
        /// <summary>Same as <see cref="Lod1TransferRows"/> for the LOD0-transfer table (+0x578/+0x580).</summary>
        public float[][] Lod0TransferRows = Array.Empty<float[]>();
    }

    public static class Rpf9Cloth
    {
        private const byte TYPE_CLOTH = 2;
        public const int LOD0_BASE = 0x020;
        public const int LOD_STRIDE = 0x2A0;
        private const ulong VIRTUAL_BASE = 0x5000_0000;

        public const uint CHANNEL_DEFAULT = 0xe4df_46d5; // joaat("default")
        public const uint CHANNEL_LEGACY = 0xe3da_9c8b;  // joaat("Legacy")

        // Round 15: U32/U64/F32 moved to the shared Rpf9Content helpers
        // (confirmed byte-for-byte identical via characterization tests,
        // project_gta6_type88_round15_bytereader.md) -- local aliases kept
        // so every existing call site below needs no further edits.
        private static uint U32(byte[] b, int o) => Rpf9Content.U32(b, o);
        private static ulong U64(byte[] b, int o) => Rpf9Content.U64(b, o);
        private static ushort U16(byte[] b, int o) => (o >= 0 && o + 2 <= b.Length) ? BitConverter.ToUInt16(b, o) : (ushort)0;
        private static float F32(byte[] b, int o) => Rpf9Content.F32(b, o);
        private static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
        /// <summary>Real bugfix: a garbage pointer (>= VIRTUAL_BASE but by a
        /// huge amount, e.g. a corrupted/misaligned read) used to overflow
        /// the `(int)` cast into a NEGATIVE offset, which then silently
        /// PASSED every downstream `off.Value + N > sys.Length` bounds check
        /// (a very negative number is never greater than sys.Length) instead
        /// of being rejected -- confirmed as the real cause of 19 real
        /// `ArgumentOutOfRangeException`s in `ReadBindings` (packs.rpf
        /// basePos=0x453ce000 row=13: ptr - VIRTUAL_BASE overflowed to
        /// -276824032). Now rejects any offset outside `[0, sys.Length)`
        /// up front, so every caller's existing bounds check works as
        /// intended instead of being silently bypassed for corrupt pointers
        /// in OTHER resources too (this bug could have produced garbage
        /// decoded data, not just thrown, in cases that happened not to
        /// overflow far enough to hit an actual array-copy exception).</summary>
        private static int? SysOff(byte[] sys, ulong ptr)
        {
            if (ptr < VIRTUAL_BASE) return null;
            ulong off = ptr - VIRTUAL_BASE;
            if (off > (ulong)sys.Length) return null;
            return (int)off;
        }
        private static string KnownChannelName(uint hash) => hash == CHANNEL_DEFAULT ? "default" : hash == CHANNEL_LEGACY ? "Legacy" : null;

        /// <summary>True if this resource's bytes are a real Verlet-cloth
        /// (TYPE_CLOTH at +0x1A). Does NOT check the +0x1C tag (0 for
        /// environment cloth, SOFT_TAG for character garment cloth --
        /// both are the same cloth struct, see <see cref="Rpf9Volumes.Classify"/>
        /// for distinguishing character-tagged cloth from Volumes/Groom).</summary>
        public static bool IsCloth(byte[] sys) => sys != null && sys.Length >= 0x48 && sys[0x1a] == TYPE_CLOTH;

        /// <summary>Defensive overload, round 5: same check as <see cref="IsCloth(byte[])"/>
        /// but ALSO requires the real TOC `ResourceType==88` first. Added
        /// after this exact gap (every `IsCloth(byte[])` caller must
        /// remember to pre-filter by ResourceType itself) caused a real,
        /// multi-round false-positive saga this session: a Fragment
        /// resource (ResourceType=3) at a real `packs.rpf` location happened
        /// to have `sys[0x1A]==2` and was miscounted as Cloth by more than
        /// one throwaway script that called the byte-only overload without
        /// gating first. The canonical `Rpf9ArchiveInventory` already gates
        /// correctly and is unaffected either way -- this overload exists so
        /// a FUTURE one-off script can't make the same mistake by using the
        /// safer entry point instead. The original `byte[]`-only overload is
        /// kept unchanged for the one real existing caller
        /// (`Rpf9ArchiveInventory.cs`, which already gates correctly) and
        /// any other code relying on its exact (narrower) contract.</summary>
        public static bool IsCloth(byte[] sys, (ulong Q, uint ResourceType)? resource) => resource?.ResourceType == 88 && IsCloth(sys);

        /// <summary>Decodes LOD 0 only (unchanged public entry point from the
        /// prior round, now with the extended fields populated too -- purely
        /// additive, existing callers that only read Particles/Edges are
        /// unaffected). Throws if LOD 0 itself is missing/malformed; LOD 0
        /// always exists for a real cloth resource per SixNG's own parser.</summary>
        public static Rpf9ClothLod0 DecodeLod0(byte[] sys)
        {
            if (!IsCloth(sys)) throw new Rpf9ClothException("not a Verlet-cloth resource (type byte mismatch)");
            var set = ReadSet(sys, LOD0_BASE);
            if (set == null) throw new Rpf9ClothException("LOD 0: no particles");
            return set;
        }

        /// <summary>Decodes the full resource: LOD 0 (required) plus LOD 1
        /// and the LOD-transfer row counts (both optional, absent/malformed
        /// does not fail the whole decode -- matches SixNG's own "ignored
        /// when absent or malformed" behaviour for LOD 1).</summary>
        /// <summary>Same as <see cref="DecodeAll"/>, but first retries against
        /// ALL of the entry's already-inflated blocks concatenated (not just
        /// the first), then falls back to progressively larger tail-extended
        /// system bytes read straight from the archive file
        /// (<see cref="Rpf9Content.TryWithTailExtension{T}"/>) if that still
        /// fails. Confirmed real root cause of the dominant remaining Cloth
        /// structural-decode failure bucket (527/546 "bad particle count"
        /// cases, far more common than the pure tail-extension case the
        /// single-block overload already fixed): many Cloth resources have
        /// NO separate graphics chunk at all -- the real system segment is
        /// every inflated block concatenated (block 2+ is more system data,
        /// not graphics), the same quirk already documented for Drawables
        /// ("some resources have no separate graphics chunk at all"). A
        /// particle-array pointer can resolve past `blocks[0].Length` but
        /// well within the full concatenation's length. Verified on a real
        /// failing sample (packs.rpf basePos=0x113b74000 row=55, 2 blocks
        /// 65536+30048 bytes): the pointer at 77024 needs 4176 more bytes,
        /// exceeding block 0 alone (65536) but fitting the 95584-byte
        /// concatenation -- decodes 261 particles/872 edges correctly once
        /// concatenated, no archive-tail read needed at all for this case.</summary>
        public static Rpf9ClothResource DecodeAllWithTail(System.Collections.Generic.List<byte[]> blocks, System.IO.Stream fs, long entryAbsoluteStart, int entryDataStart, int consumedBytes)
        {
            byte[] firstBlock = blocks.Count > 0 ? blocks[0] : Array.Empty<byte>();
            if (blocks.Count > 1)
            {
                byte[] concat = new byte[blocks.Sum(b => b.Length)];
                int pos = 0;
                foreach (var b in blocks) { Array.Copy(b, 0, concat, pos, b.Length); pos += b.Length; }
                try { return DecodeAll(concat); } catch (Rpf9ClothException) { /* fall through to tail extension on firstBlock */ }
            }
            return Rpf9Content.TryWithTailExtension(firstBlock, fs, entryAbsoluteStart, entryDataStart, consumedBytes, DecodeAll);
        }

        /// <summary>Single-block-only overload, kept for any existing caller
        /// that doesn't have the full inflated block list handy -- does NOT
        /// get the block-concatenation fix above, only raw-archive-tail
        /// extension. Prefer the <see cref="System.Collections.Generic.List{T}"/>
        /// overload when the caller has it.</summary>
        public static Rpf9ClothResource DecodeAllWithTail(byte[] firstBlock, System.IO.Stream fs, long entryAbsoluteStart, int entryDataStart, int consumedBytes)
            => Rpf9Content.TryWithTailExtension(firstBlock, fs, entryAbsoluteStart, entryDataStart, consumedBytes, DecodeAll);

        public static Rpf9ClothResource DecodeAll(byte[] sys)
        {
            var lod0 = DecodeLod0(sys);
            Rpf9ClothLod0 lod1 = null;
            try { lod1 = ReadSet(sys, LOD0_BASE + LOD_STRIDE); } catch { /* real behaviour: ignore a bad LOD1 */ }

            int lod1Count = 0, lod0Count = 0;
            float[][] lod1Rows = Array.Empty<float[]>(), lod0Rows = Array.Empty<float[]>();
            if (sys.Length >= 0x588)
            {
                (lod1Count, lod1Rows) = ReadTransferTable(sys, 0x568, 0x570);
                (lod0Count, lod0Rows) = ReadTransferTable(sys, 0x578, 0x580);
            }
            return new Rpf9ClothResource { Lod0 = lod0, Lod1 = lod1, Lod1TransferCount = lod1Count, Lod0TransferCount = lod0Count, Lod1TransferRows = lod1Rows, Lod0TransferRows = lod0Rows };
        }

        /// <summary>Count + the real 8-float-per-row values of one LOD
        /// transfer table (+0x568/0x570 or +0x578/0x580). Row stride/bounds
        /// formula (`po + 32*cnt &lt;= len`) is SixNG's own confirmed one
        /// (cloth.rs only ever uses it to validate the count, never reads
        /// the row floats) -- decoding the actual values here is new.</summary>
        private static (int Count, float[][] Rows) ReadTransferTable(byte[] sys, int cntOff, int ptrOff)
        {
            uint cnt = U32(sys, cntOff);
            if (cnt == 0 || cnt > 65536) return (0, Array.Empty<float[]>());
            var po = SysOff(sys, U64(sys, ptrOff));
            if (po == null || po.Value + 32L * cnt > sys.Length) return (0, Array.Empty<float[]>());
            var rows = new float[cnt][];
            for (int i = 0; i < cnt; i++)
            {
                int o = po.Value + 32 * i;
                var row = new float[8];
                for (int k = 0; k < 8; k++) row[k] = F32(sys, o + 4 * k);
                rows[i] = row;
            }
            return ((int)cnt, rows);
        }

        private static Rpf9ClothLod0 ReadSet(byte[] sys, int baseOff)
        {
            int at = baseOff + 0x008;
            if (sys.Length < at + 0x1C) return null;

            ulong pPtr = U64(sys, at), ePtr = U64(sys, at + 0x10);
            ushort n = U16(sys, at + 8), m = U16(sys, at + 0x18);
            if (n == 0) return null;

            var pOffN = SysOff(sys, pPtr);
            if (pOffN == null) throw new Rpf9ClothException($"particle array pointer {pPtr:x} not a valid system pointer");
            int pOff = pOffN.Value;
            int eOff = 0;
            if (m > 0)
            {
                var eOffN = SysOff(sys, ePtr);
                if (eOffN == null) throw new Rpf9ClothException($"edge array pointer {ePtr:x} not a valid system pointer");
                eOff = eOffN.Value;
            }
            if (n > 10000 || pOff + n * 16L > sys.Length) throw new Rpf9ClothException($"bad particle count {n}");
            if (m > 20000 || eOff + m * 16L > sys.Length) throw new Rpf9ClothException($"bad edge count {m}");

            var particles = new Rpf9ClothParticle[n];
            for (int i = 0; i < n; i++)
            {
                int o = pOff + i * 16;
                var p = new Rpf9ClothParticle { X = F32(sys, o), Y = F32(sys, o + 4), Z = F32(sys, o + 8), InvMass = F32(sys, o + 12) };
                if (!Finite(p.X) || !Finite(p.Y) || !Finite(p.Z) || !Finite(p.InvMass))
                    throw new Rpf9ClothException($"particle {i}: non-finite value");
                particles[i] = p;
            }

            var edges = new Rpf9ClothEdge[m];
            for (int i = 0; i < m; i++)
            {
                int o = eOff + i * 16;
                ushort a = U16(sys, o), b = U16(sys, o + 2);
                float restLen = F32(sys, o + 4), k = F32(sys, o + 8);
                uint flags = U32(sys, o + 12);
                bool padding = a == 0 && b == 0 && k == 0;
                if (!padding && (a >= n || b >= n))
                    throw new Rpf9ClothException($"edge {i}: particle index out of range (a={a}, b={b}, n={n})");
                edges[i] = new Rpf9ClothEdge { A = a, B = b, RestLength = restLen, Stiffness = k, Flags = flags, IsPadding = padding };
            }

            var result = new Rpf9ClothLod0 { Particles = particles, Edges = edges };

            bool hasFull = baseOff + LOD_STRIDE <= sys.Length;
            if (!hasFull) return result; // real LOD1 blocks can be this short; core data is still valid

            result.Guid = U64(sys, baseOff + 0x0F0);
            float massVal = F32(sys, baseOff + 0x120);
            result.TotalMassKg = (Finite(massVal) && massVal >= 0f) ? massVal : 0f;
            result.NStretch = U16(sys, baseOff + 0x298);
            result.NShear = U16(sys, baseOff + 0x29A);
            result.NBend = U32(sys, baseOff + 0x29C);

            // Quad surface topology: +0x240 count, +0x248 pointer to u16[count].
            result.Quads = Array.Empty<ushort[]>();
            uint qcount = U32(sys, baseOff + 0x240);
            if (qcount >= 4 && qcount % 4 == 0 && qcount <= 65536)
            {
                var qo = SysOff(sys, U64(sys, baseOff + 0x248));
                if (qo != null && qo.Value + 2L * qcount <= sys.Length)
                {
                    var tmp = new List<ushort[]>((int)(qcount / 4));
                    bool valid = true;
                    for (int i = 0; i < qcount; i += 4)
                    {
                        var q = new[] { U16(sys, qo.Value + 2 * i), U16(sys, qo.Value + 2 * (i + 1)), U16(sys, qo.Value + 2 * (i + 2)), U16(sys, qo.Value + 2 * (i + 3)) };
                        if (q.Any(v => v >= n)) { valid = false; break; }
                        tmp.Add(q);
                    }
                    if (valid) result.Quads = tmp.ToArray();
                }
            }

            // SoA SIMD-8 rest state: +0x268, 9 x align8(n) f32 arrays; we only need arrays 3..6 (frame quat) and 8 (voronoi area).
            result.FrameQuats = Array.Empty<float[]>();
            result.VoronoiAreas = Array.Empty<float>();
            int a8 = (n + 7) & ~7;
            var so = SysOff(sys, U64(sys, baseOff + 0x268));
            if (so != null && so.Value + 9L * a8 * 4 <= sys.Length)
            {
                var qs = new List<float[]>(n); var areas = new List<float>(n); bool ok = true;
                for (int i = 0; i < n; i++)
                {
                    var q = new[] { F32(sys, so.Value + (3 * a8 + i) * 4), F32(sys, so.Value + (4 * a8 + i) * 4), F32(sys, so.Value + (5 * a8 + i) * 4), F32(sys, so.Value + (6 * a8 + i) * 4) };
                    float area = F32(sys, so.Value + (8 * a8 + i) * 4);
                    float qn = q[0] * q[0] + q[1] * q[1] + q[2] * q[2] + q[3] * q[3];
                    if (!Finite(area) || area < 0f || !Finite(qn) || Math.Abs(qn - 1f) > 0.05f) { ok = false; break; }
                    qs.Add(q); areas.Add(area);
                }
                if (ok) { result.FrameQuats = qs.ToArray(); result.VoronoiAreas = areas.ToArray(); }
            }

            // Two of the three real neighbor-index tables found near
            // SixNG's documented +0x150..+0x180 region (see NeighborTables'
            // own doc comment for the real, non-matching byte layout found
            // this round) -- +0x170/+0x180, each a real pointer followed by
            // its own {count,cap}=align8(n) pair, validated clean (every
            // index < n) on every real sample checked.
            var neighborTables = new List<ushort[]>();
            foreach (int ptrOff in new[] { 0x170, 0x180 })
            {
                var npo = SysOff(sys, U64(sys, baseOff + ptrOff));
                if (npo == null) continue;
                uint ncnt = U32(sys, baseOff + ptrOff + 8);
                if (ncnt == 0 || ncnt > 65536 || npo.Value + 2L * ncnt > sys.Length) continue;
                var tbl = new ushort[ncnt];
                bool ok = true;
                for (int i = 0; i < ncnt; i++) { tbl[i] = U16(sys, npo.Value + 2 * i); if (i < n && tbl[i] >= n) { ok = false; break; } }
                if (ok) neighborTables.Add(tbl);
            }
            result.NeighborTables = neighborTables.ToArray();

            result.GarmentBindings = ReadBindings(sys, baseOff + 0x190, n);
            result.BodyBindings = ReadBindings(sys, baseOff + 0x200, n);

            // Named per-vertex channels: +0x230 count, +0x238 pointer to 24-byte headers {u32 hash, u32 0, u32 count, ptr}.
            uint nch = Math.Min(U32(sys, baseOff + 0x230), 64);
            if (nch > 0)
            {
                var co = SysOff(sys, U64(sys, baseOff + 0x238));
                if (co != null && co.Value + 24L * nch <= sys.Length)
                {
                    for (int i = 0; i < nch; i++)
                    {
                        int e = co.Value + 24 * i;
                        uint hash = U32(sys, e);
                        uint cnt = U32(sys, e + 8);
                        if (cnt != n) continue;
                        var vo = SysOff(sys, U64(sys, e + 16));
                        if (vo == null || vo.Value + cnt > sys.Length) continue;
                        var values = new byte[cnt];
                        Array.Copy(sys, vo.Value, values, 0, (int)cnt);
                        result.Channels.Add(new Rpf9ClothVertexChannel { Hash = hash, Name = KnownChannelName(hash), Values = values });
                    }
                }
            }

            // Named vertex-selection sets: +0x270 count, +0x278 SwissTable (16 control bytes then count x 24-byte entries).
            uint nsel = Math.Min(U32(sys, baseOff + 0x270), 64);
            if (nsel > 0)
            {
                var selOff = SysOff(sys, U64(sys, baseOff + 0x278));
                if (selOff != null)
                {
                    for (int k = 0; k < nsel; k++)
                    {
                        int e = selOff.Value + 16 + 24 * k;
                        if (e + 24 > sys.Length) break;
                        uint key = U32(sys, e);
                        uint cnt = U32(sys, e + 8);
                        if (cnt == 0 || cnt > n) continue;
                        var lo = SysOff(sys, U64(sys, e + 16));
                        if (lo == null || lo.Value + 2L * cnt > sys.Length) continue;
                        var idxs = new ushort[cnt];
                        bool ok = true;
                        for (int j = 0; j < cnt; j++) { idxs[j] = U16(sys, lo.Value + 2 * j); if (idxs[j] >= n) { ok = false; break; } }
                        if (ok) result.Selections.Add(new Rpf9ClothVertexSelection { HashHex = $"{key:x8}", Indices = idxs });
                    }
                }
            }

            return result;
        }

        private static Rpf9ClothParticleSkin[] ReadBindings(byte[] sys, int ptrOff, int n)
        {
            if (ptrOff + 8 > sys.Length || n == 0) return Array.Empty<Rpf9ClothParticleSkin>();
            var off = SysOff(sys, U64(sys, ptrOff));
            if (off == null || off.Value + 40L * n > sys.Length) return Array.Empty<Rpf9ClothParticleSkin>();
            var result = new Rpf9ClothParticleSkin[n];
            for (int i = 0; i < n; i++)
            {
                int o = off.Value + 40 * i;
                var bones = new uint[8];
                for (int k = 0; k < 8; k++) bones[k] = U32(sys, o + 4 * k);
                var weights = new byte[8];
                Array.Copy(sys, o + 32, weights, 0, 8);
                result[i] = new Rpf9ClothParticleSkin { Bones = bones, Weights = weights };
            }
            return result;
        }

        /// <summary>Fraction of real (non-padding) edges whose RestLength
        /// matches the actual distance between its two decoded particles,
        /// within 2cm or 15% (whichever is looser) -- the LOOSE tolerance
        /// this session originally used to confirm the format against live
        /// data. Kept as-is (unchanged from the prior round) for backward
        /// compatibility; see <see cref="ValidateRestLengthsStrict"/> for
        /// SixNG's own, much tighter, authoritative tolerance.</summary>
        public static double ValidateRestLengths(Rpf9ClothLod0 lod0)
        {
            int real = 0, matching = 0;
            foreach (var e in lod0.Edges)
            {
                if (e.IsPadding) continue;
                real++;
                var pa = lod0.Particles[e.A];
                var pb = lod0.Particles[e.B];
                float dx = pa.X - pb.X, dy = pa.Y - pb.Y, dz = pa.Z - pb.Z;
                float dist = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (Math.Abs(dist - e.RestLength) < 0.02f || Math.Abs(dist - e.RestLength) < e.RestLength * 0.15f) matching++;
            }
            return real > 0 ? (double)matching / real : 0.0;
        }

        /// <summary>Same check as <see cref="ValidateRestLengths"/>, but
        /// using SixNG's own real, authoritative tolerance (cloth.rs's
        /// `rest_matches`: 1mm absolute + 0.1% relative) instead of this
        /// session's original looser guess -- added this round per the
        /// explicit "do not weaken validation criteria" instruction: the
        /// real spec's own tolerance is the correct bar, and this method
        /// reports the TRUE pass rate under it rather than quietly keeping
        /// the old, looser number. Does not replace/break
        /// <see cref="ValidateRestLengths"/>, which existing callers may
        /// still rely on -- this is an additive, stricter alternative.</summary>
        public static double ValidateRestLengthsStrict(Rpf9ClothLod0 lod0)
        {
            int real = 0, matching = 0;
            foreach (var e in lod0.Edges)
            {
                if (e.IsPadding) continue;
                real++;
                var pa = lod0.Particles[e.A];
                var pb = lod0.Particles[e.B];
                float dx = pa.X - pb.X, dy = pa.Y - pb.Y, dz = pa.Z - pb.Z;
                float dist = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (Math.Abs(dist - e.RestLength) <= 1e-3f + 1e-3f * e.RestLength) matching++;
            }
            return real > 0 ? (double)matching / real : 0.0;
        }

        /// <summary>Round 7: validates the confirmed round-6 finding that
        /// <see cref="Rpf9ClothLod0.NeighborTables"/>[0] (the `+0x170` table)
        /// is a redundant cache of real constraint-edge connectivity, not
        /// independent topology. For every particle `i` with a corresponding
        /// entry in table[0] (only defined where the table has exactly one
        /// entry per particle -- see field docs), checks whether `(i,
        /// table[0][i])` is a real edge (in either direction) in
        /// <paramref name="lod0"/>.Edges. Returns the fraction that match;
        /// 1.0 on a genuine primary-neighbor cache, lower on a resource
        /// where this relationship doesn't hold (e.g. table[0] isn't
        /// per-particle for that resource -- those are skipped, not counted
        /// as failures, since the field's own docs say the relationship is
        /// only expected in the one-entry-per-particle case).</summary>
        public static double ValidatePrimaryNeighborTable(Rpf9ClothLod0 lod0)
        {
            if (lod0?.NeighborTables == null || lod0.NeighborTables.Length < 1) return 0.0;
            var table0 = lod0.NeighborTables[0];
            int n = lod0.Particles?.Length ?? 0;
            if (table0 == null || table0.Length != n || n == 0) return 0.0;

            var edgeSet = new System.Collections.Generic.HashSet<long>();
            foreach (var e in lod0.Edges)
            {
                if (e.IsPadding) continue;
                edgeSet.Add(((long)Math.Min(e.A, e.B) << 16) | (uint)Math.Max(e.A, e.B));
            }

            int matching = 0;
            for (int i = 0; i < n; i++)
            {
                int j = table0[i];
                if (j < 0 || j >= n) continue;
                long key = ((long)Math.Min(i, j) << 16) | (uint)Math.Max(i, j);
                if (edgeSet.Contains(key)) matching++;
            }
            return (double)matching / n;
        }

        /// <summary>Breakdown of <see cref="ValidatePrimaryNeighborTable"/>'s
        /// pooled result into the three real slot categories round 8
        /// established: a direct constraint-edge match, a real 2-hop
        /// neighbor in the edge graph (the real explanation for every
        /// previously-"unexplained" slot, confirmed 100% at full-corpus
        /// scale), or genuinely unexplained (expected to be 0 given round
        /// 8's finding, kept as a real category rather than assumed away).</summary>
        public struct Rpf9NeighborTableBreakdown
        {
            public int DirectEdgeMatches;
            public int TwoHopMatches;
            public int Unexplained;
            public int Total;
            public double DirectEdgeRate => Total > 0 ? (double)DirectEdgeMatches / Total : 0.0;
            public double TwoHopRate => Total > 0 ? (double)TwoHopMatches / Total : 0.0;
            public double UnexplainedRate => Total > 0 ? (double)Unexplained / Total : 0.0;
        }

        /// <summary>Round 9: classifies every slot of <see
        /// cref="Rpf9ClothLod0.NeighborTables"/>[0] into direct-edge /
        /// 2-hop / unexplained, instead of <see
        /// cref="ValidatePrimaryNeighborTable"/>'s single pooled fraction.
        /// Only defined where table[0] has exactly one entry per particle
        /// (same applicability condition as the pooled check); returns a
        /// zeroed struct otherwise.</summary>
        public static Rpf9NeighborTableBreakdown ValidatePrimaryNeighborTableDetailed(Rpf9ClothLod0 lod0)
        {
            var result = new Rpf9NeighborTableBreakdown();
            if (lod0?.NeighborTables == null || lod0.NeighborTables.Length < 1) return result;
            var table0 = lod0.NeighborTables[0];
            int n = lod0.Particles?.Length ?? 0;
            if (table0 == null || table0.Length != n || n == 0) return result;

            var adjacency = new System.Collections.Generic.HashSet<long>();
            var neighbors = new System.Collections.Generic.List<int>[n];
            for (int i = 0; i < n; i++) neighbors[i] = new System.Collections.Generic.List<int>();
            foreach (var e in lod0.Edges)
            {
                if (e.IsPadding) continue;
                if (e.A >= n || e.B >= n) continue;
                adjacency.Add(((long)Math.Min(e.A, e.B) << 16) | (uint)Math.Max(e.A, e.B));
                neighbors[e.A].Add(e.B);
                neighbors[e.B].Add(e.A);
            }

            result.Total = n;
            for (int i = 0; i < n; i++)
            {
                int j = table0[i];
                if (j < 0 || j >= n) { result.Unexplained++; continue; }
                long key = ((long)Math.Min(i, j) << 16) | (uint)Math.Max(i, j);
                if (adjacency.Contains(key)) { result.DirectEdgeMatches++; continue; }
                bool twoHop = false;
                foreach (var mid in neighbors[i]) { if (neighbors[mid].Contains(j)) { twoHop = true; break; } }
                if (twoHop) result.TwoHopMatches++; else result.Unexplained++;
            }
            return result;
        }
    }
}
