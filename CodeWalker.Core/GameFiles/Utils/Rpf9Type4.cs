// RPF9 (GTA VI) "type=4" soft-tagged resource: only 2 real instances exist in
// the whole packs.rpf corpus (round 7/8 of this session's type=88
// investigation). Structurally confirmed to share the same "pointer +
// count/cap" header idiom and bilateral mirror-quad convention already
// found in Rpf9Volumes/Rpf9Type1 -- genuinely new work, no reference
// implementation (SixNG/forge9/foxhound) recognizes this byte shape.
//
// With only n=2 samples, field semantics beyond the confirmed byte shapes
// are NOT statistically validatable. This decoder deliberately covers only
// what both real samples agree on structurally; AuxScalar, TrailingIndex,
// and TailBlock keep neutral names since their meaning is still unresolved.
//
// Round 9: found the resource's rotation field is a real unit quaternion
// with x=z=0 (axis fixed to Y, not free 3-axis), and a previously-missed
// 4th header pointer that round 9 believed was present only in sample A.
//
// Round 10 CORRECTION: that "optional pointer" is present in BOTH real
// samples -- round 9's conclusion was a misread caused by a hardcoded
// single offset (+0x88) that happens to be correct only for sample A;
// sample B's equivalent {count,cap,ptr} record sits 16 bytes earlier, at
// +0x78. The decoder now checks both known offsets rather than assuming a
// fixed one. The pointed-to content's SHAPE also genuinely differs between
// the two samples (confirmed by direct comparison, not assumed) -- sample
// A's target has an identity-vec4 plus 3 hash-shaped u32s, sample B's does
// not -- so round 10 preserves the target raw instead of forcing a shared
// struct. Round 9's 3 hash candidates were re-checked this round against
// the real in-process Rpf9HashDict (closing round 9's Python/empty-file
// tooling gap) and remain genuinely unresolved -- a real negative now, not
// a tooling block.
using System;

namespace CodeWalker.GameFiles
{
    public class Rpf9Type4Exception : Exception
    {
        public Rpf9Type4Exception(string message) : base(message) { }
    }

    /// <summary>Decoded "type=4" resource. See Rpf9Type4.cs file header for
    /// the n=2 sample-size caveat.</summary>
    public class Rpf9Type4Info
    {
        public byte TypeByte;
        public uint Tag;
        /// <summary>Record pointed to by the header's first pointer
        /// (+0x08): observed as {u64=0, u32=1, u32=0} identically in both
        /// real samples -- likely a flag/count record, semantics unresolved.</summary>
        public uint Ptr1Flag;
        /// <summary>Single float pointed to by the header's second pointer
        /// (+0x28): differs between the two real samples (0.305 / 0.230).
        /// Semantics unresolved -- neutral name.
        ///
        /// Round 11: precisely confirmed (completing round 9's partial note
        /// that the quat-dup is "reached a second way via Ptr2") that Ptr2's
        /// full target is ONE contiguous 32-byte record, not just this one
        /// float: {vec4(0,0,0,AuxScalar), vec4(qx,qy,qz,qw)} -- the second
        /// half is a byte-exact copy of the main rotation quaternion
        /// (<see cref="RotationAngleDeg"/>'s source), verified identical to
        /// the separately-documented quat-dup at +0xd0-0xdf in both real
        /// samples. AuxScalar is therefore stored immediately adjacent to a
        /// redundant copy of the resource's own orientation, not in an
        /// unrelated record -- a real structural fact, though AuxScalar's
        /// own semantic role (relative to that orientation) remains
        /// unresolved.</summary>
        public float AuxScalar;
        /// <summary>Round 9: the 16 bytes at +0x60-0x6F (and their redundant
        /// copy at +0xd0-0xdf, reached a second way via Ptr2 -- see
        /// <see cref="AuxScalar"/>) are a real unit quaternion {x,y,z,w}
        /// with x and z CONFIRMED exactly zero in both real samples
        /// (verified: x=z=0.0f exactly, and x^2+y^2+z^2+w^2 = 1.00 +/-1e-4
        /// in both). That means this is NOT a free axis-angle rotation --
        /// the rotation axis is fixed to local Y in both real samples. y/w
        /// are the half-angle sin/cos of a standard quaternion
        /// (y=sin(theta/2), w=cos(theta/2)), so <see cref="RotationAngleDeg"/>
        /// below (computed as atan2(y,w)*180/pi, kept unchanged from round 8
        /// for API stability) is actually the HALF of the real rotation
        /// angle under that convention: sample A's quaternion is
        /// (0, 0.3827, 0, 0.9239) = atan2 gives 22.5 deg, but the real full
        /// rotation (if this is read as a standard engine quaternion) would
        /// be 45 deg about local Y; sample B is (0,0,0,1), full identity,
        /// 0 deg either way. Round 7/8 mistook this field's differing VALUE
        /// between the two samples for a structural divergence; it is a
        /// real difference in the authored angle, not a format version
        /// difference.</summary>
        public float RotationAngleDeg;
        /// <summary>Round 9: true in both real samples -- the quaternion's
        /// x and z components are exactly zero, confirming the rotation
        /// axis is fixed to local Y rather than a free 3-axis rotation.
        /// Kept as an explicit diagnostic flag rather than assumed.</summary>
        public bool RotationAxisConfirmedY;
        /// <summary>+0x90-0x9F: negative half of the bilateral mirror quad
        /// (same redundant-storage convention as Rpf9Volumes' +-Half).</summary>
        public float[] MirrorQuadNegative; // length 4
        /// <summary>+0xA0-0xAF: positive half of the bilateral mirror quad.</summary>
        public float[] MirrorQuadPositive; // length 4
        /// <summary>Trailing u32 at the header's third pointer's target
        /// (+0x38 -> +0x4C0 in both real samples), immediately after a
        /// re-reference to MirrorQuadPositive's first 3 floats. Value is 6
        /// in BOTH real samples -- possibly the same real field as
        /// Rpf9BoxVolume.TrailingIndex (values 6/70 seen there), reused here;
        /// not confirmed, semantics unresolved.</summary>
        public uint TrailingIndex;
        /// <summary>Round 9: 4 real, distinct, per-sample floats at
        /// +0xE0-0xEF, immediately after AuxScalar's block -- never
        /// individually attributed before this round. Sample A:
        /// [8.3, 8.1, 259.0, 0.25]; sample B: [17.1, 14.5, 58.2, 0.244].
        /// The first 3 are plausible real-world-scale magnitudes (unlike
        /// anything else decoded in this resource so far); the 4th is a
        /// small fraction close to but not exactly 0.25 in both -- possibly
        /// unrelated to the first 3. Semantics completely unresolved --
        /// preserved raw, neutral name.</summary>
        public float[] TailBlock; // length 4, offsets 0xE0,0xE4,0xE8,0xEC
        /// <summary>Round 10 CORRECTION of round 9's finding: this
        /// count/capacity/pointer record is present in BOTH real samples --
        /// round 9's "null in sample B" conclusion was a misread caused by
        /// reading at a single hardcoded offset (+0x80/+0x84/+0x88, correct
        /// only for sample A). Direct comparison of the two samples' full
        /// 0x00-0x100 headers found the record occupies a DIFFERENT fixed
        /// offset in sample B: +0x70/+0x74/+0x78 (16 bytes earlier than
        /// A's +0x80/+0x84/+0x88). The 16-byte block immediately preceding
        /// the record (the quaternion's padding region/a reserved slot) and
        /// the record itself appear to SWAP positions between the two
        /// samples -- confirmed by checking both candidate offsets in both
        /// samples: whichever offset held {1,1,ptr} in one sample is
        /// all-zero in the other, and vice versa. With n=2 it is not yet
        /// possible to tell whether this is a genuine 2-slot array (either
        /// slot may be used) or some other condition selects a 16-byte
        /// base offset per-resource; <see cref="Ptr4SlotOffset"/> records
        /// which offset was actually found non-zero for this resource, as a
        /// diagnostic rather than an assumed-fixed field.</summary>
        public bool Ptr4Present;
        /// <summary>Round 10: the header offset (0x70 or 0x80 in both real
        /// samples seen so far) where the real {count=1,cap=1,ptr} record
        /// was found non-zero for this resource. See <see cref="Ptr4Present"/>.</summary>
        public int Ptr4SlotOffset;
        /// <summary>Round 10: the real content at Ptr4's target, preserved
        /// RAW (not forced into a fixed struct) because the two real
        /// samples' targets have DIFFERENT shapes, confirmed by direct
        /// comparison: sample A's target is {smallVec4, identityVec4
        /// (0,0,0,1.0), 3 hash-shaped u32s, 0} (48 bytes); sample B's target
        /// at the SAME relative file offset (0x5c0 in both, apparently
        /// coincidental given both resources are similarly sized, not a
        /// confirmed shared convention) is a shorter, differently-shaped
        /// {0,0,float~0.2,0,2 more u32s,0} with NO identity-vec4 pattern at
        /// all. This rules out "a fixed hash-triple struct" as a general
        /// Ptr4-target shape; it may be a variable-length, resource-specific
        /// payload. Round 9's 3 candidate hashes from sample A
        /// (0x4b189680/0x49742400/0x239a3c72) remain UNRESOLVED: checked
        /// this round against the real, in-process `Rpf9HashDict.Shared`
        /// C#-side dictionary (no Python needed, closing round 9's exact
        /// tooling gap) -- all 3 still return no match, a real negative, not
        /// a tooling block this time. The archive's own TOC NameHash check
        /// (round 9) also found no match. Preserved raw rather than
        /// discarded.
        ///
        /// Round 11: confirmed no count/capacity header precedes this
        /// target in either sample (32 bytes immediately before the target
        /// are all-zero in both) -- ruling out the "pointer+count/cap"
        /// idiom used everywhere else in this family for THIS specific
        /// pointer. Sample B's 2 remaining hashes (0x48f42400/0x5e6312db)
        /// were also checked against `Rpf9HashDict.Shared` -- both also
        /// UNRESOLVED, so all 5 real candidate hashes across both samples
        /// are now a complete, exhausted negative. Real, falsifiable but
        /// UNPROVEN-at-n=2 hypothesis: this may be a count-dependent list
        /// (3 real hash entries in A vs 2 in B, with no explicit stored
        /// count -- just zero-padded to a fixed 48-byte slot: sample B
        /// uses only 24 of 48 bytes, the rest zero), and sample A's
        /// identity-vec4 may be a rest/reference-orientation marker that's
        /// simply unneeded in sample B because sample B's own main
        /// rotation (<see cref="RotationAngleDeg"/>) already equals
        /// identity -- plausible and internally consistent, but not
        /// provable with only 2 real samples. Does NOT match Rpf9Type1's
        /// bone-attachment-record shape (pad/boneHash/index/weight) --
        /// checked directly, a clean negative, correctly not forced.</summary>
        public byte[] Ptr4RawTail; // up to 48 bytes at the real pointer target, or null if Ptr4Present is false
    }

    public static class Rpf9Type4
    {
        private const byte TYPE_4 = 4;
        private const uint SOFT_TAG = 0x7d8f_3db3;
        private const ulong VIRTUAL_BASE = 0x5000_0000;

        // Round 15: U32/U64/F32 moved to the shared Rpf9Content helpers
        // (confirmed byte-for-byte identical via characterization tests,
        // project_gta6_type88_round15_bytereader.md) -- local aliases kept
        // so every existing call site below needs no further edits.
        private static uint U32(byte[] b, int o) => Rpf9Content.U32(b, o);
        private static ulong U64(byte[] b, int o) => Rpf9Content.U64(b, o);
        private static float F32(byte[] b, int o) => Rpf9Content.F32(b, o);

        /// <summary>Raw-payload classifier: checks only internal byte
        /// patterns (+0x1A/+0x1C), NOT the real container ResourceType --
        /// same caveat as Rpf9Cloth.IsCloth/Rpf9Volumes.Classify (both fixed
        /// this session after a real false positive was found). With only 2
        /// real samples this has not been proven to false-positive on any
        /// unrelated resource, but the same defensive pattern is applied
        /// pre-emptively since the root cause (no ResourceType check) is
        /// identical.</summary>
        public static bool IsType4(byte[] sys)
        {
            if (sys == null || sys.Length < 0x48) return false;
            return sys[0x1a] == TYPE_4 && (U32(sys, 0x1c) == SOFT_TAG || U32(sys, 0x1c) == 0);
        }

        /// <summary>Resource-aware classifier: returns false immediately if
        /// <paramref name="resourceType"/> isn't 88.</summary>
        public static bool IsType4(byte[] sys, uint resourceType)
        {
            if (resourceType != 88) return false;
            return IsType4(sys);
        }

        public static Rpf9Type4Info Decode(byte[] sys)
        {
            if (!IsType4(sys))
                throw new Rpf9Type4Exception("not a type=4 resource (type byte / SOFT_TAG mismatch)");

            var info = new Rpf9Type4Info
            {
                TypeByte = sys[0x1a],
                Tag = U32(sys, 0x1c),
            };

            ulong ptr1 = U64(sys, 0x08);
            if (ptr1 >= VIRTUAL_BASE)
            {
                ulong off1 = ptr1 - VIRTUAL_BASE;
                if (off1 + 4 <= (ulong)sys.Length) info.Ptr1Flag = U32(sys, (int)off1 + 8);
            }

            ulong ptr2 = U64(sys, 0x28);
            if (ptr2 >= VIRTUAL_BASE)
            {
                ulong off2 = ptr2 - VIRTUAL_BASE;
                if (off2 + 16 <= (ulong)sys.Length) info.AuxScalar = F32(sys, (int)off2 + 0x0c);
            }

            float qx = F32(sys, 0x60), qy = F32(sys, 0x64), qz = F32(sys, 0x68), qw = F32(sys, 0x6c);
            info.RotationAngleDeg = (float)(Math.Atan2(qy, qw) * 180.0 / Math.PI);
            info.RotationAxisConfirmedY = qx == 0f && qz == 0f;

            info.MirrorQuadNegative = new[] { F32(sys, 0x90), F32(sys, 0x94), F32(sys, 0x98), F32(sys, 0x9c) };
            info.MirrorQuadPositive = new[] { F32(sys, 0xa0), F32(sys, 0xa4), F32(sys, 0xa8), F32(sys, 0xac) };

            ulong ptr3 = U64(sys, 0x38);
            if (ptr3 >= VIRTUAL_BASE)
            {
                ulong off3 = ptr3 - VIRTUAL_BASE;
                if (off3 + 16 <= (ulong)sys.Length) info.TrailingIndex = U32(sys, (int)off3 + 0x0c);
            }

            if (0xec + 4 <= sys.Length)
                info.TailBlock = new[] { F32(sys, 0xe0), F32(sys, 0xe4), F32(sys, 0xe8), F32(sys, 0xec) };

            // Round 10: try both real candidate slot offsets found across the
            // two samples (+0x70 and +0x80) instead of a single hardcoded
            // offset -- see Ptr4Present's XML doc for why both are checked.
            int[] slotCandidates = { 0x70, 0x80 };
            foreach (var slot in slotCandidates)
            {
                ulong cnt = U32(sys, slot);
                ulong cap = U32(sys, slot + 4);
                ulong ptr4 = U64(sys, slot + 8);
                if (cnt != 0 && cap != 0 && ptr4 >= VIRTUAL_BASE)
                {
                    info.Ptr4Present = true;
                    info.Ptr4SlotOffset = slot;
                    ulong off4 = ptr4 - VIRTUAL_BASE;
                    int tailLen = (int)Math.Min(48, (ulong)sys.Length - off4);
                    if (tailLen > 0)
                    {
                        info.Ptr4RawTail = new byte[tailLen];
                        Array.Copy(sys, (int)off4, info.Ptr4RawTail, 0, tailLen);
                    }
                    break;
                }
            }

            return info;
        }
    }
}
