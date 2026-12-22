// RPF9 (GTA VI) ped skeleton: the bone hierarchy shared by a ped's body,
// head, hands and clothing. Ported from SixNG's
// sixng-core/src/drawable.rs::scan_skeletons and sixng-core/src/pedskel.rs
// (credited there; not independent work), then confirmed this session
// against real game data (real bone names, a real anatomical hierarchy
// SKEL_L_Hand -> SKEL_L_Forearm -> ... -> SKEL_ROOT, and two genuinely
// different real body proportions for the male/female reference rigs).
//
// The bone-record byte layout here is NOT the same as GTA5's own Bone
// struct (CodeWalker.Core/GameFiles/Resources/Drawable.cs): same 0x50-byte
// record size, but different field offsets (confirmed by direct testing --
// GTA5's offsets found zero real bones in GTA6 data; these offsets found
// full, real, anatomically-correct skeletons). Never assume byte
// compatibility between the two formats' similarly-named structures.
//
// Bind-pose (inverse bind matrix) decode is not implemented yet -- only the
// hierarchy (name, parent, local rotation/translation/scale) is decoded so
// far. See SixNG's attach_binds for the real approach when that's needed.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using SharpDX;

namespace CodeWalker.GameFiles
{
    public class Rpf9Bone
    {
        public ushort Index;
        public string Name;
        /// <summary>Parent bone index, null for the root.</summary>
        public ushort? Parent;
        public ushort? NextSibling;
        public ushort Flags;
        public ushort Hash16;
        /// <summary>Local rotation (x, y, z, w) as stored in the bone record.</summary>
        public Quaternion Rotation;
        /// <summary>Local translation as stored in the bone record, metres.</summary>
        public Vector3 Translation;
        public Vector3 Scale;
        /// <summary>joaat of the parent bone in another skeleton (only read for root
        /// bones, 0 = none) -- used by clothing helper bones (e.g. GM_U01_*) that
        /// are roots of the drawable's own small skeleton and name their real
        /// parent in the shared ped skeleton here.</summary>
        public uint ParentHash;
        /// <summary>Bind pose in model space (bone -> model), column-major,
        /// column-vector convention (p' = M * p, translation in the last column,
        /// bottom row [0,0,0,1]) -- the file's own natural form, not transposed
        /// into this codebase's usual row-vector convention, to avoid a
        /// convention-mismatch bug. Null until <see cref="Rpf9Skeleton.AttachBinds"/>
        /// has been called (the hierarchy alone doesn't carry it).</summary>
        public float[] BindMatrix;
        /// <summary>Translation part of <see cref="BindMatrix"/> (the pivot, model
        /// space). Null until bind matrices are attached.</summary>
        public Vector3? Pivot;
    }

    public static class Rpf9Skeleton
    {
        private const int RecordSize = 0x50;
        private const ulong VIRTUAL_BASE = 0x50000000;

        private static float F32(byte[] d, int o) => BitConverter.ToSingle(d, o);
        private static ushort U16(byte[] d, int o) => BitConverter.ToUInt16(d, o);
        private static uint U32(byte[] d, int o) => BitConverter.ToUInt32(d, o);
        private static ulong U64(byte[] d, int o) => BitConverter.ToUInt64(d, o);

        private static string Cstr(byte[] sys, int off, int max = 96)
        {
            if (off < 0 || off >= sys.Length) return null;
            int end = -1;
            int lim = Math.Min(sys.Length - off, max);
            for (int i = 0; i < lim; i++) if (sys[off + i] == 0) { end = i; break; }
            return end < 0 ? null : Encoding.ASCII.GetString(sys, off, end);
        }

        // Vehicle skeletons name their breakable joints with dashes
        // (connect-chassis-bumper_f-1); a stricter charset cuts a motorhome's
        // skeleton short before its wheel bones (SixNG's own finding).
        private static bool OkName(string s) => !string.IsNullOrEmpty(s) && s.Length < 96 &&
            s.All(c => char.IsLetterOrDigit(c) || "_-. #+".IndexOf(c) >= 0);

        private static Rpf9Bone Rec(byte[] sys, int q, ushort k)
        {
            if (q < 0 || q + RecordSize > sys.Length) return null;
            ulong namePtr = U64(sys, q + 0x30);
            // Bugfix: the lower-bound check alone let a garbage pointer's
            // subtracted offset overflow on the ulong->int cast, silently
            // wrapping into a small in-bounds-looking value instead of
            // being rejected (same bug class found and fixed this session
            // in Rpf9Cloth.cs/Rpf9SoftBodyCoverage.cs's SysOff()) -- a
          // coincidentally-small wrapped offset could make Cstr() read a
            // real but WRONG string that happens to pass OkName(), accepting
            // a false bone record instead of throwing/returning null.
            if (namePtr < VIRTUAL_BASE) return null;
            ulong nameOff = namePtr - VIRTUAL_BASE;
            if (nameOff > (ulong)sys.Length) return null;
            string name = Cstr(sys, (int)nameOff);
            if (name == null || !OkName(name)) return null;
            if (U16(sys, q + 0x48) != k) return null;

            ushort? Opt(ushort v) => v == 0xffff ? (ushort?)null : v;
            var parent = Opt(U16(sys, q + 0x46));
            return new Rpf9Bone
            {
                Index = k,
                Name = name,
                Parent = parent,
                NextSibling = Opt(U16(sys, q + 0x44)),
                Flags = U16(sys, q + 0x40),
                Hash16 = U16(sys, q + 0x4a),
                Rotation = new Quaternion(F32(sys, q), F32(sys, q + 4), F32(sys, q + 8), F32(sys, q + 12)),
                Translation = new Vector3(F32(sys, q + 0x10), F32(sys, q + 0x14), F32(sys, q + 0x18)),
                Scale = new Vector3(F32(sys, q + 0x20), F32(sys, q + 0x24), F32(sys, q + 0x28)),
                ParentHash = parent == null ? U32(sys, q + 0x2c) : 0,
            };
        }

        /// <summary>Finds the first bone array in a resource's system page: a run of
        /// consecutive 0x50-byte records whose index field counts 0, 1, 2... and
        /// whose name pointer resolves to a real name. Returns an empty list if
        /// this resource has none.</summary>
        public static List<Rpf9Bone> Scan(byte[] sys) => ScanWithOffset(sys, out _);

        private static List<Rpf9Bone> ScanWithOffset(byte[] sys, out int start)
        {
            int p = 0;
            while (p + RecordSize <= sys.Length)
            {
                var b0 = Rec(sys, p, 0);
                if (b0 != null && b0.Parent == null)
                {
                    var v = new List<Rpf9Bone> { b0 };
                    while (true)
                    {
                        var b = Rec(sys, p + v.Count * RecordSize, (ushort)v.Count);
                        if (b == null) break;
                        v.Add(b);
                    }
                    if (v.Count >= 2) { start = p; return v; }
                }
                p += 16;
            }
            start = -1;
            return new List<Rpf9Bone>();
        }

        /// <summary>Same as <see cref="Scan"/>, plus real bind-pose matrices (ported
        /// from SixNG's attach_binds; credited there): the bone array's own system
        /// offset is tagged (0x50000000 | offset) and stored as a plain u64
        /// somewhere else in the resource -- a small "skeleton header" record whose
        /// own +0x08 field points at the real inverse-bind-matrix table (64 bytes
        /// per bone, indexed by bone.Index, not array position). Each bone's
        /// <see cref="Rpf9Bone.BindMatrix"/>/<see cref="Rpf9Bone.Pivot"/> stay null
        /// if the header isn't found or its own parent-index table (at +0x18, when
        /// present) disagrees with the already-decoded hierarchy -- a sanity check
        /// against resolving the wrong table.</summary>
        public static List<Rpf9Bone> ScanWithBinds(byte[] sys)
        {
            var bones = ScanWithOffset(sys, out int start);
            if (bones.Count == 0 || start < 0) return bones;
            AttachBinds(sys, start, bones);
            return bones;
        }

        private static void AttachBinds(byte[] sys, int start, List<Rpf9Bone> bones)
        {
            ulong target = VIRTUAL_BASE | (uint)start;
            int hdr = -1;
            for (int o = 0; o + 8 <= sys.Length - 0x20; o += 8)
            {
                if (U64(sys, o) == target) { hdr = o; break; }
            }
            if (hdr < 0) return;

            // Bugfix: bound the offset (as ulong, against sys.Length) BEFORE
            // casting to int -- the old code cast first and only checked
            // "< 0", which neither rejects a garbage pointer whose wrapped
            // offset lands as a huge positive int (silently overflowing the
            // later "ibm + 64*n" bounds-check addition too) nor the small
            // in-bounds-looking wrap that would just read wrong bytes.
            ulong ibmPtr = U64(sys, hdr + 8);
            if (ibmPtr < VIRTUAL_BASE) return;
            ulong ibmOff = ibmPtr - VIRTUAL_BASE;
            int n = bones.Count;
            if (ibmOff > (ulong)sys.Length || (long)ibmOff + 64L * n > sys.Length) return;
            int ibm = (int)ibmOff;

            ulong parPtr = U64(sys, hdr + 0x18);
            if (parPtr >= VIRTUAL_BASE)
            {
                ulong parOffU = parPtr - VIRTUAL_BASE;
                if (parOffU <= (ulong)sys.Length && (long)parOffU + 2L * n <= sys.Length)
                {
                    int par = (int)parOffU;
                    foreach (var b in bones)
                    {
                        ushort v = U16(sys, par + 2 * b.Index);
                        bool ok = b.Parent.HasValue ? b.Parent.Value == v : v == 0xffff;
                        if (!ok) return; // real parent table disagrees -- wrong header, bail rather than attach bad binds
                    }
                }
            }

            foreach (var b in bones)
            {
                int o = ibm + 64 * b.Index;
                var m = new float[16];
                for (int k = 0; k < 16; k++) m[k] = F32(sys, o + 4 * k);
                // Clear the projective row (column-major flat indices 3,7,11,15 =
                // matrix row 3 across all 4 columns) so this is a clean affine
                // matrix before inverting, matching SixNG's own clean-up step.
                m[3] = 0f; m[7] = 0f; m[11] = 0f; m[15] = 1f;
                var inv = AffineInverseColumnMajor(m);
                b.BindMatrix = inv;
                b.Pivot = new Vector3(inv[12], inv[13], inv[14]);
            }
        }

        /// <summary>Inverts a column-major affine 4x4 matrix (last row 0,0,0,1),
        /// ported from SixNG's affine_inverse (credited there) rather than routed
        /// through SharpDX.Matrix's own row-vector convention, to avoid a
        /// convention-mismatch bug when the source data's own convention differs.</summary>
        private static float[] AffineInverseColumnMajor(float[] m)
        {
            float A(int r, int c) => m[c * 4 + r];
            float det = A(0, 0) * (A(1, 1) * A(2, 2) - A(1, 2) * A(2, 1))
                      - A(0, 1) * (A(1, 0) * A(2, 2) - A(1, 2) * A(2, 0))
                      + A(0, 2) * (A(1, 0) * A(2, 1) - A(1, 1) * A(2, 0));
            float id = Math.Abs(det) < 1e-12f ? 0f : 1f / det;
            var inv3 = new float[9];
            inv3[0] = (A(1, 1) * A(2, 2) - A(1, 2) * A(2, 1)) * id;
            inv3[1] = (A(0, 2) * A(2, 1) - A(0, 1) * A(2, 2)) * id;
            inv3[2] = (A(0, 1) * A(1, 2) - A(0, 2) * A(1, 1)) * id;
            inv3[3] = (A(1, 2) * A(2, 0) - A(1, 0) * A(2, 2)) * id;
            inv3[4] = (A(0, 0) * A(2, 2) - A(0, 2) * A(2, 0)) * id;
            inv3[5] = (A(0, 2) * A(1, 0) - A(0, 0) * A(1, 2)) * id;
            inv3[6] = (A(1, 0) * A(2, 1) - A(1, 1) * A(2, 0)) * id;
            inv3[7] = (A(0, 1) * A(2, 0) - A(0, 0) * A(2, 1)) * id;
            inv3[8] = (A(0, 0) * A(1, 1) - A(0, 1) * A(1, 0)) * id;
            var t = new[] { A(0, 3), A(1, 3), A(2, 3) };
            var o = new float[16];
            for (int r = 0; r < 3; r++)
            {
                for (int c = 0; c < 3; c++) o[c * 4 + r] = inv3[r * 3 + c];
                o[12 + r] = -(inv3[r * 3] * t[0] + inv3[r * 3 + 1] * t[1] + inv3[r * 3 + 2] * t[2]);
            }
            o[15] = 1f;
            return o;
        }

        /// <summary>Every bone array in a resource, in system-page order (a resource
        /// can hold several -- ped clothing can carry multiple small helper-bone
        /// sets, one per attachment region).</summary>
        public static List<List<Rpf9Bone>> ScanAll(byte[] sys)
        {
            var result = new List<List<Rpf9Bone>>();
            int p = 0;
            while (p + RecordSize <= sys.Length)
            {
                var b0 = Rec(sys, p, 0);
                if (b0 != null && b0.Parent == null)
                {
                    var v = new List<Rpf9Bone> { b0 };
                    while (true)
                    {
                        var b = Rec(sys, p + v.Count * RecordSize, (ushort)v.Count);
                        if (b == null) break;
                        v.Add(b);
                    }
                    if (v.Count >= 2)
                    {
                        result.Add(v);
                        p += v.Count * RecordSize;
                        continue;
                    }
                }
                p += 16;
            }
            return result;
        }

        // ---- Reference skeleton naming (ported from SixNG's pedskel.rs; credited there). ----
        //
        // Real fragment names, all confirmed this session in packs.rpf's
        // "ambient creature fragments" pack (an archive region that, non-obviously,
        // also holds the shared human ped skeletons -- don't assume ped skeletons
        // live in a ped-named pack). None carry a TOC-level NameHash (RPF9's TOC
        // NameHash is joaat-only, confirmed elsewhere this session); the real name
        // is only found by scanning a resource's FULL decoded content for an
        // embedded ".#ft" label, not just its first decoded block.
        //
        // Each sex/body-type has several resources (full body, head-only,
        // upper-only, upper-nohead, upper-nohead-nohands, upper-nohead-noarms,
        // upper-short, upper-nohead-short) that are LOD/streaming-scope cuts of
        // the SAME rig, not separate skinning targets -- always resolve clothing
        // against the full "Body" name below, never a partial-scope one.

        /// <summary>Full-body reference skeleton fragment name for a sex (male/female
        /// adult). Resolves to the canonical, full-scope resource -- never one of
        /// the real archive's partial-scope siblings (ambient_malebody_head,
        /// ambient_malebody_upper, ambient_malebody_upper_nohead, etc).</summary>
        public static string BodySourceName(bool female) => female ? "ambient_femalebody" : "ambient_malebody";

        /// <summary>Fit tag of a ped part name: the first `_`-delimited token that is a
        /// sex+body-type+number code (mr1, fr1, mk1, mb1, mo1, mi1, mc1...), or the
        /// bare body msk1/fsk1.</summary>
        public static string FitTag(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            foreach (var t in name.Split('_'))
            {
                if (t.Length == 3 && (t[0] == 'm' || t[0] == 'f') && char.IsLetter(t[1]) && char.IsDigit(t[2])) return t;
                if (t.Length == 4 && (t.StartsWith("msk") || t.StartsWith("fsk")) && char.IsDigit(t[3])) return t;
            }
            return null;
        }

        /// <summary>Has a fit tag (see <see cref="FitTag"/>): is a recognizable ped part name.</summary>
        public static bool IsPedName(string name) => FitTag(name) != null;

        /// <summary>Female unless the fit tag starts with 'm' (mr1, mb1, mo1, mc1,
        /// msk1...). Names without a fit tag count as female (matches SixNG's own
        /// convention).</summary>
        public static bool IsFemaleName(string name)
        {
            var tag = FitTag(name);
            return tag == null || tag[0] != 'm';
        }

        /// <summary>Child body (fit tag mk1/mi1/fk1/fi1: kid or infant). These have
        /// their own reference skeletons, not a scaled adult rig.</summary>
        public static bool IsChildName(string name)
        {
            var tag = FitTag(name);
            return tag != null && tag.Length > 1 && (tag[1] == 'k' || tag[1] == 'i');
        }

        /// <summary>Reference skeleton fragment name for a ped part: the kid and
        /// infant bodies have their own; every other body type uses the full male
        /// or female body (the "bb" and "xxl" skeletons have the same joint
        /// positions as the plain body, per SixNG's own finding, not independently
        /// re-verified here).</summary>
        public static string SourceFor(string partName)
        {
            var tag = FitTag(partName);
            if (tag != null && tag.Length > 1)
            {
                if (tag[1] == 'k') return "ambient_kidbody";
                if (tag[1] == 'i') return "ambient_infantbody";
            }
            return BodySourceName(IsFemaleName(partName));
        }
    }
}
