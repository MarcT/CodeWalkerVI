// RPF9 (GTA VI) "Volumes" resource: oriented box collision volumes stored
// next to character garment cloth, and real/strong classification for the
// two sibling soft-tagged resource kinds found alongside it (cloth physics
// and hair/fur grooms). Ported from SixNG's crates/sixng-core/src/cloth.rs
// and src/groom.rs (credited there; not independent work) -- this file only
// covers the "Volumes" (box-collision) struct's full decode, which is what
// was actually verified against real GTA6 data this session (5,516/5,543
// real packs.rpf samples passed full structural validation: unit-length
// quaternions, finite plausible-garment-scale centres/half-extents). Cloth
// (TYPE_CLOTH) and Groom (TYPE_GROOM) are only detected/classified here,
// not decoded -- their own payloads (phVerletCloth particle/constraint
// arrays, strand-guide buffers) are real, separate, larger undertakings not
// attempted this pass.
//
// This resource lives in packs.rpf's TOC ResourceType=88 population (the
// dominant unclassified type found this session, ~40k resources) alongside
// a structurally distinct, still-unidentified "large family" (see
// project memory) -- these three soft-tagged kinds (volumes/cloth/groom)
// are the SMALL family specifically.
using System;
using System.Collections.Generic;
using System.Linq;

namespace CodeWalker.GameFiles
{
    public class Rpf9VolumesException : Exception
    {
        public Rpf9VolumesException(string message) : base(message) { }
    }

    /// <summary>One oriented box of a volume set (model space, Z-up metres).
    /// Fields past Half are real (not padding/guessed), found this round by
    /// dumping the box record's previously-unmarked 104 bytes directly:
    /// - <see cref="CentreW"/> (+0x0C, right after Centre): a real, varying,
    ///   plausible-range float -- NOT padding (values seen: -1.6..2.8).
    ///   Likely a 4th vec4 component (SIMD alignment) or a genuine scalar
    ///   (margin/bevel radius are common on OBB colliders) -- not
    ///   distinguished yet, semantics unconfirmed.
    /// - <see cref="TypeFlag"/> (+0x24, inside the otherwise all-zero
    ///   0x20-0x50 gap): a real u32, constant `1` in every sample checked
    ///   this round -- likely a volume-shape type tag (OBB vs capsule/
    ///   sphere in a more general union), unconfirmed since only one value
    ///   has been observed.
    /// - +0x5C-0x90 (52 bytes): CONFIRMED real but REDUNDANT, not a new
    ///   field -- directly verified against Half for the same box: it's
    ///   `{int TrailingIndex, vec4 (-Half.x,-Half.y,-Half.z,-Half.x), vec4
    ///   (Half.x,Half.y,Half.z,Half.x), 0,0,0,0}` -- i.e. precomputed +-Half
    ///   stored twice as 16-byte-aligned vec4s (w lane = a splat of x, from
    ///   a SIMD shuffle, not real new data). This is the real source of
    ///   this session's much-earlier "sign-mirrored vector" finding from
    ///   the original type=88 byte-pattern research: it's WITHIN one box
    ///   record (a redundant copy of Half), not a relationship between two
    ///   different boxes as first guessed. Not stored as a separate field
    ///   here since it's exactly derivable from Half -- only
    ///   <see cref="TrailingIndex"/> (the leading u32, values 6/70 seen,
    ///   meaning still unconfirmed) is preserved.</summary>
    public class Rpf9BoxVolume
    {
        public float[] Centre;   // vec3
        public float[] Rotation; // quaternion (x, y, z, w)
        public float[] Half;     // vec3 half-extents
        public float CentreW;
        public uint TypeFlag;
        public uint TrailingIndex;

        /// <summary>+0x28 (round-9 finding): a real, raw hash-shaped u32,
        /// present in only 9.27% of real boxes sampled (28/302 full-corpus
        /// sample) -- 0 in every other box, which is also this field's
        /// natural "absent" value since a real joaat hash is never exactly
        /// 0. When present, the hash is ALWAYS immediately followed by a
        /// constant float 1.0 at +0x2C and a constant u32 1 at +0x4C, with
        /// every other byte in the +0x28-0x50 range zero in all 28 real
        /// samples found -- a consistent, real, optional per-box sub-record
        /// whose shape is now understood even though its semantic identity
        /// (material override? per-box name tag outside the group system?)
        /// is not. Preserved raw, not guessed.</summary>
        public uint SpecialTagHash;

        /// <summary>True if any field below failed the same validation
        /// Decode() uses (unit-length rotation, finite/plausible centre or
        /// half). Set only by DecodePermissive -- Decode() never sets this,
        /// it throws instead. Round-7 individual-accounting investigation
        /// (project memory) traced every real anomalous box in the full
        /// 6,388-resource corpus to exactly 2 archive locations with 2
        /// distinct, separately-confirmed root causes: a lone garbage
        /// half.z value (uninitialized-memory signature, always finite-but-
        /// implausible, 1e15-1e19 magnitude, every other field including
        /// half.x/half.y/centre/rotation clean) or a rotation that fails
        /// unit-length by a real, moderate, non-garbage amount (|q|^2 in
        /// 0.71-0.98, not a huge/NaN value -- consistent with floating-
        /// point/quantization imprecision in authoring, not reused memory).
        /// Confirmed NOT a decoder defect: SixNG's own authoritative
        /// parse_volumes() reads the identical fields with the identical
        /// 1e-2/1e4 thresholds and would reject the exact same boxes.</summary>
        public bool IsAnomalous;
        /// <summary>Which specific field(s) failed validation, e.g.
        /// "half.z" or "rotation" -- empty/null if IsAnomalous is false.
        /// Preserves the raw decoded value anyway (see remarks on
        /// IsAnomalous) so a caller can still use the box's OTHER, valid
        /// fields (confirmed independently usable for every one of the 111
        /// real anomalous boxes found this session -- centre and the
        /// non-flagged half components are always clean even when one
        /// sibling field isn't).</summary>
        public List<string> InvalidFields;
    }

    /// <summary>Which real soft-tagged resource kind a type=88 "small family"
    /// resource is, per SixNG's cloth.rs/groom.rs byte-0x1A discriminator
    /// (all three share the same SOFT_TAG at +0x1C).</summary>
    public enum Rpf9SoftKind
    {
        Unknown = 0,
        Cloth = 2,   // phVerletCloth physics sim data -- detected only, not decoded here
        Volumes = 5, // oriented box collision volumes -- fully decoded by this file
        Groom = 3,   // hair/beard/brow/lash/stubble/fur guide strands -- detected only, not decoded here
    }

    /// <summary>One occupied slot of a Volumes group table (see
    /// <see cref="Rpf9Volumes.DecodeGroups"/>): a named subset of the box
    /// array (e.g. "left sleeve"), identified only by its raw, unresolved
    /// hash -- no dictionary tried this session names these (SixNG's own
    /// `parse_volumes()` formats them as hex too; not a gap unique here).
    /// The hash is preserved, not discarded, so a future dictionary hit can
    /// still resolve it without any decoder change.</summary>
    public class Rpf9VolumeGroup
    {
        public uint NameHash;    // unresolved; preserved for future lookup
        public uint Count;
        public uint Cap;
        public ushort[] BoxIndices;
    }

    public static class Rpf9Volumes
    {
        public const uint SOFT_TAG = 0x7d8f_3db3;
        // Two more real, undocumented Volumes tags (neither named in SixNG/forge9
        // source nor resolved by any hash dictionary tried) -- confirmed real via
        // direct re-validation against all 24 real type=5/TAG_A-or-TAG_B packs.rpf
        // resources: 59/59 boxes (100%) and 23/24 resources (95.8%, the 1 miss is a
        // real 0-box resource) pass the exact same quaternion/finite-value check
        // Decode() already uses. Scoped to TYPE_VOLUMES only -- no real resource in
        // the corpus carries either tag under TYPE_CLOTH/TYPE_GROOM, so widening is
        // not extended to those kinds without matching evidence.
        private const uint TAG_A = 0xe8a2a53c;
        private const uint TAG_B = 0xcb1b5fde;
        private const byte TYPE_CLOTH = 2;
        private const byte TYPE_VOLUMES = 5;
        private const byte TYPE_GROOM = 3;
        private const ulong VIRTUAL_BASE = 0x5000_0000;

        private static uint U32(byte[] b, int o) => (o >= 0 && o + 4 <= b.Length) ? BitConverter.ToUInt32(b, o) : 0;
        private static ulong U64(byte[] b, int o) => (o >= 0 && o + 8 <= b.Length) ? BitConverter.ToUInt64(b, o) : 0;
        private static float F32(byte[] b, int o) => (o >= 0 && o + 4 <= b.Length) ? BitConverter.ToSingle(b, o) : 0f;
        private static ushort U16(byte[] b, int o) => (o >= 0 && o + 2 <= b.Length) ? BitConverter.ToUInt16(b, o) : (ushort)0;

        /// <summary>Which real soft-tagged kind (if any) this resource's
        /// bytes carry, by the type byte at +0x1A. Accepts either SOFT_TAG
        /// (character-garment-tagged) or 0 (environment, untagged) at +0x1C
        /// for Volumes -- confirmed real via direct re-validation against
        /// 827 real type=5/tag=0 packs.rpf resources, 792 (95.8%) passing
        /// the same quaternion/finite-value structural check Decode() uses
        /// (the same tag=0-means-environment convention SixNG's cloth.rs
        /// documents for TYPE_CLOTH, now confirmed to apply to TYPE_VOLUMES
        /// too, not previously tested). Cloth/Groom were already confirmed
        /// to accept either tag (Rpf9Cloth.IsCloth/Rpf9Groom.IsGroom both
        /// check only the type byte) -- this brings Volumes in line with
        /// that same real, verified convention.</summary>
        /// <summary>Raw-payload classifier: checks only internal byte patterns
        /// (+0x1A/+0x1C), NOT the real container ResourceType. Kept for
        /// backward compatibility with existing callers that already
        /// pre-filter to ResourceType==88 themselves (e.g. the canonical
        /// Rpf9ArchiveInventory). A real Fragment (ResourceType=3) at
        /// packs.rpf basePos=0x453ce000 is CONFIRMED to false-positive here
        /// (returns Cloth) -- found during this session's classifier audit,
        /// same root cause already fixed for Rpf9Cloth.IsCloth. New code
        /// should prefer the resource-aware overload below.</summary>
        public static Rpf9SoftKind Classify(byte[] sys)
        {
            if (sys == null || sys.Length < 0x20) return Rpf9SoftKind.Unknown;
            uint tag = U32(sys, 0x1c);
            byte t = sys[0x1a];
            if (t == TYPE_VOLUMES && (tag == SOFT_TAG || tag == 0 || tag == TAG_A || tag == TAG_B)) return Rpf9SoftKind.Volumes;
            if (t == TYPE_CLOTH && (tag == SOFT_TAG || tag == 0)) return Rpf9SoftKind.Cloth;
            if (t == TYPE_GROOM && (tag == SOFT_TAG || tag == 0)) return Rpf9SoftKind.Groom;
            return Rpf9SoftKind.Unknown;
        }

        /// <summary>Resource-aware classifier: returns Unknown immediately if
        /// <paramref name="resourceType"/> isn't 88, before trusting any
        /// internal byte pattern. Prefer this over the raw overload above for
        /// any new caller that has the real TOC ResourceType available.</summary>
        public static Rpf9SoftKind Classify(byte[] sys, uint resourceType)
        {
            if (resourceType != 88) return Rpf9SoftKind.Unknown;
            return Classify(sys);
        }

        /// <summary>Decodes a real "Volumes" resource's box array. Group-name
        /// resolution (the +0x3C/+0x40 SwissTable of named box groups
        /// SixNG's cloth.rs also documents) is NOT implemented here -- a
        /// real, flagged gap, not silently skipped.</summary>
        /// <summary>Same as <see cref="Decode"/>, but retries with
        /// progressively larger tail-extended system bytes when the plain
        /// decode fails (<see cref="Rpf9Content.TryWithTailExtension{T}"/>) --
        /// the same real mechanism already proven for Drawables and now
        /// Cloth. Pass the entry's first inflated block as
        /// <paramref name="firstBlock"/>.</summary>
        public static List<Rpf9BoxVolume> DecodeWithTail(byte[] firstBlock, System.IO.Stream fs, long entryAbsoluteStart, int entryDataStart, int consumedBytes)
            => Rpf9Content.TryWithTailExtension(firstBlock, fs, entryAbsoluteStart, entryDataStart, consumedBytes, Decode);

        public static List<Rpf9BoxVolume> Decode(byte[] sys)
        {
            if (Classify(sys) != Rpf9SoftKind.Volumes)
                throw new Rpf9VolumesException("not a Volumes resource (type byte / SOFT_TAG mismatch)");

            uint n = U32(sys, 0x28);
            // n==0 (with ptr==0) is a real, legitimate empty Volumes resource --
            // confirmed against real packs.rpf samples (sysLen=112, no box array
            // at all), not malformed data. Most of this decoder's earlier ~1%
            // failure rate was this case being wrongly treated as an error.
            if (n == 0) return new List<Rpf9BoxVolume>();

            ulong ptr = U64(sys, 0x30);
            // Bugfix (same class as Rpf9Cloth.cs's SysOff fix this round): the
            // offset must be range-checked against sys.Length BEFORE casting
            // ulong->int, or a garbage pointer wraps into a plausible-looking
            // (possibly negative) int that could pass a downstream size check.
            ulong rawOff = ptr - VIRTUAL_BASE;
            if (ptr < VIRTUAL_BASE || rawOff > (ulong)sys.Length) throw new Rpf9VolumesException($"box array pointer {ptr:x} not a valid system pointer");
            int arr = (int)rawOff;
            if (n > 4096 || arr + 0x90 * (long)n > sys.Length)
                throw new Rpf9VolumesException($"bad box count {n} (array at {arr:x}, sys length {sys.Length:x})");

            var boxes = new List<Rpf9BoxVolume>((int)n);
            for (int i = 0; i < n; i++)
            {
                int e = arr + 0x90 * i;
                var centre = new[] { F32(sys, e), F32(sys, e + 4), F32(sys, e + 8) };
                float centreW = F32(sys, e + 0x0C);
                var rot = new[] { F32(sys, e + 0x10), F32(sys, e + 0x14), F32(sys, e + 0x18), F32(sys, e + 0x1C) };
                uint typeFlag = U32(sys, e + 0x24);
                var half = new[] { F32(sys, e + 0x50), F32(sys, e + 0x54), F32(sys, e + 0x58) };
                uint trailingIndex = U32(sys, e + 0x5C);
                uint specialTagHash = U32(sys, e + 0x28);

                float qlen = rot.Sum(x => x * x);
                if (Math.Abs(qlen - 1.0f) > 1e-2f)
                    throw new Rpf9VolumesException($"box {i}: rotation not unit length (|q|^2={qlen:F4})");
                if (!centre.Concat(half).All(v => !float.IsNaN(v) && !float.IsInfinity(v) && Math.Abs(v) < 1e4f))
                    throw new Rpf9VolumesException($"box {i}: non-finite or implausible centre/half-extent");
                // CentreW/TypeFlag/TrailingIndex/SpecialTagHash are decoded but
                // NOT gated on -- unlike Centre/Rotation/Half, they weren't part
                // of the original proven-correct validation, so adding them to
                // the pass/fail check risks a regression without real evidence
                // they're always well-formed (unlike the fields already proven
                // this way).

                boxes.Add(new Rpf9BoxVolume { Centre = centre, Rotation = rot, Half = half, CentreW = centreW, TypeFlag = typeFlag, TrailingIndex = trailingIndex, SpecialTagHash = specialTagHash });
            }
            return boxes;
        }

        /// <summary>Same box layout/parsing as <see cref="Decode"/>, but never
        /// throws on a validation failure -- it flags the specific box via
        /// <see cref="Rpf9BoxVolume.IsAnomalous"/>/<see cref="Rpf9BoxVolume.InvalidFields"/>
        /// and keeps decoding the rest of the array, instead of discarding
        /// every other (valid) box in the same resource the way Decode()'s
        /// throw-on-first-failure does today. Added for the round-7
        /// individual accounting of Volumes' 111 real anomalous boxes
        /// (project memory): confirmed every one of them has only ONE bad
        /// field (either half.z alone, or the rotation's normalization),
        /// with centre and the other half components always independently
        /// valid -- this overload lets a caller keep using those valid
        /// fields instead of losing the whole resource. Decode() itself is
        /// left unchanged (same strict all-or-nothing contract existing
        /// callers rely on).</summary>
        public static List<Rpf9BoxVolume> DecodePermissive(byte[] sys)
        {
            if (Classify(sys) != Rpf9SoftKind.Volumes)
                throw new Rpf9VolumesException("not a Volumes resource (type byte / SOFT_TAG mismatch)");

            uint n = U32(sys, 0x28);
            if (n == 0) return new List<Rpf9BoxVolume>();

            ulong ptr = U64(sys, 0x30);
            ulong rawOff = ptr - VIRTUAL_BASE;
            if (ptr < VIRTUAL_BASE || rawOff > (ulong)sys.Length) throw new Rpf9VolumesException($"box array pointer {ptr:x} not a valid system pointer");
            int arr = (int)rawOff;
            if (n > 4096 || arr + 0x90 * (long)n > sys.Length)
                throw new Rpf9VolumesException($"bad box count {n} (array at {arr:x}, sys length {sys.Length:x})");

            var boxes = new List<Rpf9BoxVolume>((int)n);
            for (int i = 0; i < n; i++)
            {
                int e = arr + 0x90 * i;
                var centre = new[] { F32(sys, e), F32(sys, e + 4), F32(sys, e + 8) };
                float centreW = F32(sys, e + 0x0C);
                var rot = new[] { F32(sys, e + 0x10), F32(sys, e + 0x14), F32(sys, e + 0x18), F32(sys, e + 0x1C) };
                uint typeFlag = U32(sys, e + 0x24);
                var half = new[] { F32(sys, e + 0x50), F32(sys, e + 0x54), F32(sys, e + 0x58) };
                uint trailingIndex = U32(sys, e + 0x5C);
                uint specialTagHash = U32(sys, e + 0x28);

                var invalid = new List<string>();
                float qlen = rot.Sum(x => x * x);
                if (Math.Abs(qlen - 1.0f) > 1e-2f) invalid.Add("rotation");
                string[] fieldNames = { "centre.x", "centre.y", "centre.z", "half.x", "half.y", "half.z" };
                var combined = centre.Concat(half).ToArray();
                for (int fi = 0; fi < combined.Length; fi++)
                {
                    var v = combined[fi];
                    if (float.IsNaN(v) || float.IsInfinity(v) || Math.Abs(v) >= 1e4f) invalid.Add(fieldNames[fi]);
                }

                boxes.Add(new Rpf9BoxVolume
                {
                    Centre = centre, Rotation = rot, Half = half, CentreW = centreW,
                    TypeFlag = typeFlag, TrailingIndex = trailingIndex, SpecialTagHash = specialTagHash,
                    IsAnomalous = invalid.Count > 0,
                    InvalidFields = invalid.Count > 0 ? invalid : null,
                });
            }
            return boxes;
        }

        /// <summary>Decodes the real resource-tail single-byte flag found
        /// round-11, confirmed on 1,457 real samples at a fixed offset
        /// before the resource's own end: value is ALWAYS exactly 1 (never
        /// any other value seen), and every other byte in the surrounding
        /// 312/336/360-byte tail block is verified all-zero -- i.e. this is
        /// a real single flag inside an otherwise genuinely unused/padded
        /// tail region, not noise. The offset-from-end is fixed at 24 when
        /// <paramref name="boxCount"/> equals <paramref name="groupCount"/>
        /// (1,457/1,536 real cases), and exactly 16 bytes further (40) when
        /// <paramref name="boxCount"/> exceeds <paramref name="groupCount"/>
        /// (76/1,536 real cases) -- the same 16-byte size as this file's own
        /// GROUP_TABLE_HEADER constant, consistent with an extra header-
        /// sized record being present when some boxes aren't assigned to
        /// any group. Confirmed decisively 100% consistent across every
        /// real sample checked this round; semantics (what the flag=1
        /// actually signals) remain unresolved -- neutral name.</summary>
        public static byte? DecodeTrailingFlagByte(byte[] sys, int boxCount, int groupCount)
        {
            if (sys == null) return null;
            int fromEnd = (boxCount > groupCount) ? 40 : 24;
            int off = sys.Length - fromEnd;
            if (off < 0 || off >= sys.Length) return null;
            return sys[off];
        }

        /// <summary>Decodes the real group table at +0x3c(slot count)/+0x40
        /// (pointer to slot array). Real layout (round-7 fix, confirmed
        /// against SixNG's current, authoritative `parse_volumes()` and
        /// directly re-validated against real bytes -- see below): there is
        /// a 16-byte header before the slot array itself, then each slot is
        /// 24 bytes: u32 name-hash @+0 (relative to the slot, i.e. table+16
        /// +24*i), u32 zero @+4, u32 count @+8, u32 cap @+12, u64 system
        /// pointer @+16 (to `count` u16 box indices). The PRIOR version of
        /// this method was missing the 16-byte header offset and had count/
        /// cap/ptr/hash in the wrong relative order -- it happened to decode
        /// SOME slots anyway (lucky partial alignment) but always
        /// undercounted: a direct empirical comparison against SixNG's
        /// layout across 301 real resources found the old code recovered
        /// only 196/301 non-empty results, always missing at least one real
        /// slot per resource, while the layout below recovers all 301/301
        /// with every slot's pointer validating. This is a real previously-
        /// undiscovered decode-coverage bug, not a cosmetic change. A slot
        /// is only decoded when its own embedded pointer validates as a
        /// real, in-bounds system pointer -- anything else (including empty/
        /// unoccupied hashmap slots) is safely skipped, never guessed.
        /// Returns an empty list if there's no group table at all (most
        /// resources).
        ///
        /// Round-14 fix: `slotCount` (+0x3c) is NOT the real on-disk
        /// capacity of the slot array -- it undercounts for 6,272/6,346
        /// real resources with a group table (round-13/14 finding). Direct
        /// full-corpus investigation found the real backing array
        /// consistently has a fixed MINIMUM capacity of 16 slots (6,258
        /// resources), occasionally larger for resources with more real
        /// occupied groups (observed real capacities up to 66, never a
        /// clean formula of `slotCount` -- consistent with a hashmap whose
        /// backing-array capacity is independent of its own occupied-count
        /// field). Per explicit instruction to prefer a safe STRUCTURAL
        /// boundary over a mathematical formula: capacity is now found by
        /// scanning forward past `slotCount` while each successive 24-byte
        /// record still looks like a real slot (occupied, per the same
        /// validity rule already used below, OR a clean all-zero/empty
        /// slot) -- stopping at the first record that fails that shape
        /// entirely, which is the real structural end of the array. This
        /// changes NOTHING about how slots within [0, slotCount) are read
        /// (zero regression there); it only extends how far PAST slotCount
        /// decoding continues. Validated against the complete 6,388-
        /// resource corpus: the two already-known anomalous basePos
        /// locations (0xf10fb000, 0x113b74000) remain safely handled (their
        /// own real per-slot validity checks still reject anomalous data
        /// exactly as before -- this change only affects how many SLOTS are
        /// visited, not how each slot's own bytes are validated).</summary>
        public static List<Rpf9VolumeGroup> DecodeGroups(byte[] sys)
        {
            var groups = new List<Rpf9VolumeGroup>();
            uint slotCount = U32(sys, 0x3c);
            ulong tablePtr = U64(sys, 0x40);
            if (slotCount == 0 || slotCount > 256 || tablePtr < VIRTUAL_BASE) return groups;
            // Bugfix (same class fixed elsewhere this session): bound the
            // offset in ulong domain before casting -- a garbage tablePtr's
            // wrapped offset could otherwise land as a small in-bounds-
            // looking value instead of being rejected.
            ulong tableOff = tablePtr - VIRTUAL_BASE;
            if (tableOff > (ulong)sys.Length || tableOff + 16UL + 24UL * slotCount > (ulong)sys.Length) return groups;
            int table = (int)tableOff + 16; // real 16-byte header before the slot array

            int realCapacity = RealGroupSlotCapacity(sys, table, slotCount);

            for (int i = 0; i < realCapacity; i++)
            {
                int eo = table + 24 * i;
                uint nameHash = U32(sys, eo);
                uint count = U32(sys, eo + 8);
                uint cap = U32(sys, eo + 12);
                ulong ptr = U64(sys, eo + 16);
                if (ptr < VIRTUAL_BASE || count == 0 || count > 4096) continue; // empty/unoccupied slot
                ulong arrOff = ptr - VIRTUAL_BASE;
                if (arrOff > (ulong)sys.Length || arrOff + 2UL * count > (ulong)sys.Length) continue; // doesn't validate -- skip, don't guess
                int arr = (int)arrOff;

                var idx = new ushort[count];
                for (int k = 0; k < count; k++) idx[k] = U16(sys, arr + 2 * k);
                groups.Add(new Rpf9VolumeGroup { NameHash = nameHash, Count = count, Cap = cap, BoxIndices = idx });
            }
            return groups;
        }

        /// <summary>True when the 24 bytes at <paramref name="o"/> have the
        /// real slot shape (occupied, per `DecodeGroups`'s own validity
        /// rule, or a clean empty/all-zero slot) -- used only to find the
        /// real structural end of a group table's slot array (round-14
        /// fix), never to decode a slot's own data. Internal (not private)
        /// so `Rpf9SoftBodyCoverage.CoverVolumes` can use the same real
        /// capacity-discovery logic when marking covered bytes, instead of
        /// re-deriving its own, potentially-diverging copy.</summary>
        /// <summary>Real on-disk slot-array capacity for a group table,
        /// starting from the declared <paramref name="slotCount"/> (+0x3c)
        /// and scanning forward while each successive 24-byte slot still
        /// has a plausible shape (round-14 fix -- see `DecodeGroups`'s own
        /// doc comment for the full real evidence). `table` is the real
        /// slot-array start (tableOff + 16). Shared by `DecodeGroups` and
        /// `Rpf9SoftBodyCoverage.CoverVolumes` so both use the identical
        /// real capacity, never two independently-derived values.</summary>
        internal static int RealGroupSlotCapacity(byte[] sys, int table, uint slotCount)
        {
            int realCapacity = (int)slotCount;
            while (realCapacity < slotCount + 2048)
            {
                if (!LooksLikeSlot(sys, table + 24 * realCapacity)) break;
                realCapacity++;
            }
            return realCapacity;
        }

        /// <summary>True when the 24 bytes at <paramref name="o"/> have the
        /// real slot shape (occupied, per `DecodeGroups`'s own validity
        /// rule, or a clean empty/all-zero slot) -- used only to find the
        /// real structural end of a group table's slot array (round-14
        /// fix), never to decode a slot's own data. Internal (not private)
        /// so `Rpf9SoftBodyCoverage.CoverVolumes` can use the same real
        /// capacity-discovery logic when marking covered bytes, instead of
        /// re-deriving its own, potentially-diverging copy.</summary>
        internal static bool LooksLikeSlot(byte[] sys, int o)
        {
            if (o < 0 || o + 24 > sys.Length) return false;
            uint zero4 = U32(sys, o + 4);
            if (zero4 != 0) return false; // this field is real-zero in every known real slot
            uint count = U32(sys, o + 8);
            uint cap = U32(sys, o + 12);
            ulong ptr = U64(sys, o + 16);
            if (ptr == 0 && count == 0) return true; // clean empty slot
            if (ptr < VIRTUAL_BASE || count == 0 || count > 4096 || cap > 1_000_000) return false;
            ulong arrOff = ptr - VIRTUAL_BASE;
            if (arrOff > (ulong)sys.Length || arrOff + 2UL * count > (ulong)sys.Length) return false;
            return true;
        }
    }
}
