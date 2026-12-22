// RPF9 (GTA VI) "type=1" resource (480 real resources in packs.rpf, byte +0x1A==1,
// all SOFT_TAG). PROVISIONAL structural decoder -- field names are neutral where
// semantics remain unconfirmed. Not yet cross-validated to the bar of
// Volumes/Cloth/Groom (no single decisive physical invariant proven); do not
// treat ArrayB/ArrayC's semantic labels below as final.
//
// Real, evidenced history (see project memory): Array B was originally mistaken
// for a quaternion array (16-byte elements); round 6 reframed it as a real
// {x,y,z,w} position+scalar struct, byte-identical in shape to Rpf9Cloth's own
// particle struct {x,y,z,invMass}. Round 7 (this file) found: W==1.0 exactly for
// 73.4% of elements; W never equals exactly 0 anywhere in the real corpus; the
// remaining ~26.4% (fractional W) are overwhelmingly (99.3%) positioned at the
// resource's own bounding-box boundary on at least one axis -- real evidence W
// correlates with boundary/interior role, not proof of a specific physical
// meaning (mass/inverse-mass/mobility/weighting all remain plausible). Array C
// was re-tested under this corrected framing as a Cloth-style 16-byte edge
// struct (0.00% rest-length match, disproven again) and as plain 4-byte (u16,u16)
// index pairs -- a real, decisive structural finding: EVERY source index has
// out-degree exactly 1 (it's a strict pairing/remap table, not a variable-degree
// adjacency list or edge/constraint list). 69.7% of pairs are self-pairs (a==b,
// identity); of the remaining ~30%, 56.3% are exact bilateral mirror partners
// (x-negated, y/z/w identical) of Array B's own already-confirmed mirror pairs,
// and the average real distance between any paired (non-self) points is only
// ~0.098 units -- consistent with "this point's symmetric/paired partner index,"
// not a general mesh/constraint edge. The remaining ~44% of non-self pairs are
// real but not yet explained (not forced into the mirror-pair story).
// Round 8 found a real Groom-bone-weight record structure (see
// Rpf9Type1BoneRef/FindBoneWeightRecords below): a repeating 0x40-byte slab
// whose LAST 16 bytes are {pad u32=0, boneHash u32 @+0x34, index u32 @+0x38,
// weight f32 @+0x3C}. Found by cross-referencing a resource's nearby real
// Groom resources' DriverBones (sys+0xB8..0xC4) against every 4-byte value in
// the type=1 resource at every possible 0x40-aligned base offset, keeping the
// base with the most matches at +0x34. Full-corpus measurement (344 type=1
// resources with >=1 nearby Groom, 140 of them show a consistent-base match):
// 622 real matches, 99.7% of which have a +0x3C value in the plausible [0,1]
// weight range (vs. 2 float-decode outliers on what may be padding/noise, not
// forced into the weight story). +0x38's value is mostly sequential across
// consecutive matched records (delta 0-4 for ~90% of consecutive pairs),
// consistent with a real per-record index, exact role unconfirmed. Negative
// control: the SAME 201 real Groom DriverBone hashes (2,000-resource sample)
// produce ZERO raw 4-byte matches across 200 real Volumes + 200 real Cloth
// resources (1.68M total u32 positions scanned) -- decisively rules out "this
// hash just appears everywhere," confirming a real, specific Groom<->type=1
// relationship. NOT yet pointer-located within type=1's own header (no field
// points at this array yet) -- detection is heuristic/cross-reference-only
// (requires a caller-supplied candidate bone-hash set from a real nearby
// Groom resource), not a standalone decode from type=1 bytes alone.
using System;
using System.Collections.Generic;
using System.Linq;

namespace CodeWalker.GameFiles
{
    public class Rpf9Type1Exception : Exception
    {
        public Rpf9Type1Exception(string message) : base(message) { }
    }

    /// <summary>One real element of Array B: a 3D position plus a scalar whose
    /// exact semantic role is unconfirmed (mass/inverse-mass/mobility/boundary
    /// weighting all remain plausible candidates per this round's evidence).</summary>
    public struct Rpf9Type1Point
    {
        public float X, Y, Z;
        public float Scalar; // neutral name -- NOT confirmed as mass/invMass
    }

    /// <summary>One real decoded type=1 resource. ArrayC's pairing semantics are
    /// evidenced but not proven -- see this file's header comment.</summary>
    public class Rpf9Type1Resource
    {
        public Rpf9Type1Point[] ArrayB;
        /// <summary>For index i, ArrayCPair[i] is the real paired/partner index
        /// found in Array C (equal to i itself for the ~70% self-paired case).
        /// Length equals the real Array C element count, NOT necessarily equal
        /// to ArrayB.Length -- callers must bounds-check before indexing ArrayB.</summary>
        public int[] ArrayCPairA;
        public int[] ArrayCPairB;
        /// <summary>Raw, unresolved bytes of Array C beyond what's captured by
        /// ArrayCPairA/B's 4-byte-per-element reading, preserved per the
        /// standing "never discard unresolved bytes" rule. Null if Array C
        /// wasn't found/decodable. Round 14: the LEADING portion of this tail
        /// is now further decoded into <see cref="IndexPairs"/> where a real
        /// sentinel-marked record run is found -- RawArrayCTail is kept
        /// unchanged (still the full raw bytes) so no existing caller's view
        /// of this field changes; IndexPairs is a new, additive, parallel
        /// decode of the SAME bytes' leading run.</summary>
        public byte[] RawArrayCTail;

        /// <summary>Round-14 finding: real, sentinel-discriminated index-pair
        /// records decoded from the leading run of the tail (see
        /// Rpf9Type1IndexPair's own doc comment). Empty if the tail is too
        /// short, or if the very first 16-byte chunk isn't itself part of a
        /// sentinel/filler run (i.e. this resource's tail doesn't start with
        /// this substructure at all -- a real, non-trivial fraction of
        /// resources, not a decode failure). Only REAL sentinel-marked (index,
        /// index) pairs are included here -- filler slots (sentinel==0) are
        /// consumed as part of establishing the substructure's real element
        /// count but are not themselves added to this list.</summary>
        public List<Rpf9Type1IndexPair> IndexPairs = new List<Rpf9Type1IndexPair>();
        /// <summary>Round-14: offset (relative to the resource's own tail
        /// start, i.e. right after Array C) where the index-pair/filler run
        /// ends and the rest of the tail begins. -1 if no such run was found
        /// at the tail's start.</summary>
        public int IndexPairRunEndOffset = -1;

        /// <summary>Real system-offset Array B's element data starts at
        /// (round 9 addition, for coverage accounting / header documentation --
        /// not previously exposed). -1 if Array B wasn't decoded.</summary>
        public int ArrayBOffset = -1;
        /// <summary>Real system-offset Array C's element data starts at.
        /// -1 if Array C wasn't decoded.</summary>
        public int ArrayCOffset = -1;
        /// <summary>Real system-offset of the bone-weight-record array, once
        /// found via <see cref="Rpf9Type1.FindBoneWeightRecords"/> (heuristic,
        /// cross-reference-dependent -- not populated by <see cref="Rpf9Type1.Decode"/>
        /// itself, only by code that separately calls FindBoneWeightRecords and
        /// chooses to record this). -1 if not found/not attempted.</summary>
        public int BoneRecordArrayOffset = -1;
        public List<Rpf9Type1BoneRef> BoneRecords;
    }

    /// <summary>One real 0x40-byte bone-weight record found in round 8 (see
    /// this file's header comment). Only the last 16 bytes' semantics are
    /// evidenced; <see cref="LeadingScalar"/> (the record's first 4 bytes)
    /// varies per record (values seen: 1.0, 3.0, 5.0, 10.0) and its role is
    /// unconfirmed -- preserved, not discarded.</summary>
    public struct Rpf9Type1BoneRef
    {
        public float LeadingScalar;
        public uint BoneHash;
        public uint Index;
        public float Weight;
        public int RecordOffset;
    }

    /// <summary>Round-14 finding: a real, 16-byte, sentinel-discriminated
    /// index-pair record living in the "tail" bytes immediately after Array
    /// C (see Rpf9Type1Resource.ArrayCPairA/B/RawArrayCTail). Layout: {u16
    /// IndexA, u16 IndexB, f32 const=1.0, f32 const=0.0, u16 zero, u16
    /// sentinel}. A slot with IndexA=IndexB=0 and sentinel=0 (not 0x7FFF) is
    /// a real, empty/unused filler slot, not a real (0,0) pair -- the
    /// sentinel is what discriminates "this slot holds a real pair" from
    /// "this slot is unused," not the index values themselves. Full-corpus
    /// validation (round 14): 1,134 real sentinel-marked records found
    /// across 244/480 resources, 1,134/1,134 (100%) have BOTH indices
    /// in-range against that same resource's own ArrayB.Length (zero
    /// out-of-range) -- real, decisive, structural confirmation that
    /// IndexA/IndexB reference Array B elements. 864/1,134 (76.2%) are
    /// consecutive pairs (IndexB == IndexA + 1); the real semantic meaning
    /// of a given pair (e.g. a constraint/adjacency edge, a mirror-pair
    /// cross-reference distinct from Array C's own pairing, or something
    /// else) is NOT yet established -- only the structural shape and the
    /// Array-B-index relationship are confirmed.</summary>
    public struct Rpf9Type1IndexPair
    {
        public ushort IndexA;
        public ushort IndexB;
        public int RecordOffset;
    }

    public static class Rpf9Type1
    {
        public const byte TYPE_1 = 1;
        private const int OffArrBPtr = 0x28, OffArrBCount = 0x30, OffArrBCap = 0x32;
        private const int OffArrCPtr = 0x38, OffArrCCount = 0x40, OffArrCCap = 0x42;

        private static uint U32(byte[] b, int o) => (o >= 0 && o + 4 <= b.Length) ? BitConverter.ToUInt32(b, o) : 0;
        private static ulong U64(byte[] b, int o) => (o >= 0 && o + 8 <= b.Length) ? BitConverter.ToUInt64(b, o) : 0;
        private static ushort U16(byte[] b, int o) => (o >= 0 && o + 2 <= b.Length) ? BitConverter.ToUInt16(b, o) : (ushort)0;
        private static float F32(byte[] b, int o) => (o >= 0 && o + 4 <= b.Length) ? BitConverter.ToSingle(b, o) : 0f;

        /// <summary>Raw-payload classifier: checks only +0x1A, not ResourceType.
        /// See Rpf9Cloth.IsCloth's doc comment for why this class of classifier
        /// is kept but should be paired with a ResourceType check by new callers.</summary>
        public static bool IsType1(byte[] sys) => sys != null && sys.Length > 0x1A && sys[0x1A] == TYPE_1;

        public static bool IsType1(byte[] sys, uint resourceType) => resourceType == 88 && IsType1(sys);

        private static int SysOff(ulong ptr)
        {
            if (ptr < 0x50000000UL) return -1;
            ulong rel = ptr - 0x50000000UL;
            if (rel > int.MaxValue) return -1;
            return (int)rel;
        }

        /// <summary>Decodes Array B (positions+scalar) and Array C (pairing
        /// table), per this round's real evidence. Throws if the header isn't
        /// shaped as expected; does not guess past what's structurally real.</summary>
        public static Rpf9Type1Resource Decode(byte[] sys)
        {
            if (!IsType1(sys)) throw new Rpf9Type1Exception("not a type=1 resource (+0x1A != 1)");
            if (sys.Length < 0x44) throw new Rpf9Type1Exception("resource too short for the real type=1 header");

            ulong ptrB = U64(sys, OffArrBPtr);
            ushort countB = U16(sys, OffArrBCount);
            int offB = SysOff(ptrB);
            if (offB < 0 || offB + countB * 16 > sys.Length)
                throw new Rpf9Type1Exception("Array B pointer/count out of range");

            var arrB = new Rpf9Type1Point[countB];
            for (int i = 0; i < countB; i++)
            {
                int e = offB + i * 16;
                arrB[i] = new Rpf9Type1Point
                {
                    X = F32(sys, e), Y = F32(sys, e + 4), Z = F32(sys, e + 8), Scalar = F32(sys, e + 12)
                };
            }

            var result = new Rpf9Type1Resource { ArrayB = arrB, ArrayBOffset = offB };

            ulong ptrC = U64(sys, OffArrCPtr);
            ushort countC = U16(sys, OffArrCCount);
            int offC = SysOff(ptrC);
            if (offC >= 0 && offC + countC * 4 <= sys.Length && countC > 0)
            {
                var pa = new int[countC];
                var pb = new int[countC];
                for (int i = 0; i < countC; i++)
                {
                    int e = offC + i * 4;
                    pa[i] = U16(sys, e);
                    pb[i] = U16(sys, e + 2);
                }
                result.ArrayCPairA = pa;
                result.ArrayCPairB = pb;
                result.ArrayCOffset = offC;

                int consumed = offC + countC * 4;
                int tailLen = Math.Max(0, sys.Length - consumed);
                // preserve a bounded raw tail only -- do not assume it all belongs to C
                int keep = Math.Min(tailLen, 4096);
                if (keep > 0)
                {
                    result.RawArrayCTail = new byte[keep];
                    Array.Copy(sys, consumed, result.RawArrayCTail, 0, keep);
                }

                // Round 14: decode the leading sentinel/filler run as IndexPairs.
                int runEnd = 0;
                for (int o = consumed; o + 16 <= sys.Length; o += 16)
                {
                    ushort i0 = U16(sys, o), i1 = U16(sys, o + 2);
                    float f1 = F32(sys, o + 4), f2 = F32(sys, o + 8);
                    ushort t0 = U16(sys, o + 12), t1 = U16(sys, o + 14);
                    bool isOneZero = Math.Abs(f1 - 1.0f) < 1e-6f && f2 == 0f;
                    if (isOneZero && t0 == 0 && t1 == 32767)
                    {
                        result.IndexPairs.Add(new Rpf9Type1IndexPair { IndexA = i0, IndexB = i1, RecordOffset = o - consumed });
                        runEnd = (o - consumed) + 16;
                    }
                    else if (isOneZero && t0 == 0 && t1 == 0 && i0 == 0 && i1 == 0)
                    {
                        // real empty/filler slot, part of the same run, no pair to add
                        runEnd = (o - consumed) + 16;
                    }
                    else break; // first non-filler/non-sentinel chunk ends the run
                }
                result.IndexPairRunEndOffset = runEnd > 0 ? runEnd : -1;
            }

            return result;
        }

        /// <summary>Real diagnostic (not a pass/fail validator -- no single
        /// invariant is proven yet): fraction of ArrayC pairs that are either
        /// a self-pair (a==b) or an exact bilateral mirror of ArrayB (x
        /// negated, y/z/scalar identical). High numbers corroborate, they do
        /// not prove, the pairing-table hypothesis.</summary>
        public static double SelfOrMirrorPairFraction(Rpf9Type1Resource r, float tol = 0.01f)
        {
            if (r?.ArrayCPairA == null || r.ArrayCPairA.Length == 0) return 0.0;
            int total = 0, matched = 0;
            for (int i = 0; i < r.ArrayCPairA.Length; i++)
            {
                int a = r.ArrayCPairA[i], b = r.ArrayCPairB[i];
                if (a < 0 || a >= r.ArrayB.Length || b < 0 || b >= r.ArrayB.Length) continue;
                total++;
                if (a == b) { matched++; continue; }
                var pa = r.ArrayB[a]; var pb = r.ArrayB[b];
                bool isMirror = Math.Abs(pa.X + pb.X) < tol && Math.Abs(pa.Y - pb.Y) < tol && Math.Abs(pa.Z - pb.Z) < tol;
                if (isMirror) matched++;
            }
            return total > 0 ? (double)matched / total : 0.0;
        }

        /// <summary>Round-9 addition: structural+semantic self-check for a
        /// decoded resource, reported as separate rates per the standing
        /// "report identification/structural/semantic/coverage separately"
        /// requirement. Structural = did Array B/C's own pointers/counts
        /// resolve to in-range data (always true if Decode() didn't throw --
        /// this exists so a caller doesn't have to catch an exception just to
        /// get a rate). Semantic = SelfOrMirrorPairFraction (the only real
        /// semantic corroboration this resource kind has to date).</summary>
        public struct Rpf9Type1Diagnostics
        {
            public bool StructuralOk;
            public double SemanticSelfOrMirrorFraction;
            public int ArrayBCount;
            public int ArrayCCount;
        }

        public static Rpf9Type1Diagnostics Validate(Rpf9Type1Resource r)
        {
            return new Rpf9Type1Diagnostics
            {
                StructuralOk = r?.ArrayB != null,
                SemanticSelfOrMirrorFraction = SelfOrMirrorPairFraction(r),
                ArrayBCount = r?.ArrayB?.Length ?? 0,
                ArrayCCount = r?.ArrayCPairA?.Length ?? 0,
            };
        }

        /// <summary>Heuristic, cross-reference-dependent detector for the real
        /// round-8 bone-weight record array (see this file's header comment).
        /// <paramref name="candidateBoneHashes"/> must come from a real nearby
        /// Groom resource (e.g. its DriverBones at sys+0xB8..0xC4) -- type=1's
        /// own bytes alone don't yet give an independent way to locate this
        /// array (no pointer to it has been found). Scans every possible
        /// 0x40-aligned base offset in [0, 0x40) and keeps whichever base
        /// yields the most matches of a candidate hash at that base's +0x34
        /// position, then returns every matching record at that base. Returns
        /// an empty list if no base yields any match (most type=1 resources
        /// without a confirmed nearby Groom, or without this record array at
        /// all, will return empty -- this is expected, not a decode failure).</summary>
        public static List<Rpf9Type1BoneRef> FindBoneWeightRecords(byte[] sys, IEnumerable<uint> candidateBoneHashes)
        {
            var result = new List<Rpf9Type1BoneRef>();
            if (sys == null || candidateBoneHashes == null) return result;
            var hashes = new HashSet<uint>(candidateBoneHashes.Where(h => h != 0));
            if (hashes.Count == 0) return result;

            int bestBase = -1, bestCount = 0;
            for (int baseOff = 0; baseOff < 0x40; baseOff += 4)
            {
                int c = 0;
                for (int rec = baseOff; rec + 0x40 <= sys.Length; rec += 0x40)
                    if (hashes.Contains(U32(sys, rec + 0x34))) c++;
                if (c > bestCount) { bestCount = c; bestBase = baseOff; }
            }
            if (bestCount == 0) return result;

            for (int rec = bestBase; rec + 0x40 <= sys.Length; rec += 0x40)
            {
                uint h = U32(sys, rec + 0x34);
                if (!hashes.Contains(h)) continue;
                result.Add(new Rpf9Type1BoneRef
                {
                    LeadingScalar = F32(sys, rec),
                    BoneHash = h,
                    Index = U32(sys, rec + 0x38),
                    Weight = F32(sys, rec + 0x3C),
                    RecordOffset = rec,
                });
            }
            return result;
        }
    }
}
