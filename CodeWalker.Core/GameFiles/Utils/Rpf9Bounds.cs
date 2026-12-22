// RPF9 (GTA VI) physics bounds (collision), the GTA V `.ybn` / `phBound`
// equivalent. Ported from SixNG's crates/sixng-core/src/bounds.rs (credited
// there; not independent work). Rpf9Fragment.cs's BoundInfo reads only the
// common 0x70-byte header (kind/bbox/radius/margin/centroid/cg) shared by
// every bound type; this file decodes the actual per-type collision shape
// data (composite children, and geometry/BVH triangles, spheres, capsules,
// boxes, cylinders) on top of that. Physics simulation and collision
// response are explicitly out of scope: this only decodes the data.
using System;
using System.Collections.Generic;
using System.Linq;
using SharpDX;

namespace CodeWalker.GameFiles
{
    /// <summary>One decoded collision triangle set for one surface-material id.</summary>
    public class Rpf9BoundMaterial
    {
        /// <summary>u16 material id (15-bit hash of the surface-type name; the hash function is unknown).</summary>
        public ushort Id;
        /// <summary>The whole 8-byte material record, as stored.</summary>
        public byte[] Raw;
        public List<Vector3> Positions = new List<Vector3>();
        public List<uint> Indices = new List<uint>();
    }

    public class Rpf9BoundPrimitive
    {
        /// <summary>"sphere", "capsule", or "cylinder".</summary>
        public string Kind;
        public Vector3 A, B; // B unused for sphere
        public float Radius;
        public ushort MaterialId;
    }

    public class Rpf9BoundStats
    {
        public int Children, Triangles, Boxes, Spheres, Capsules, Cylinders, OtherPolygons;
        public Dictionary<byte, int> OtherBoundTypes = new Dictionary<byte, int>();
    }

    /// <summary>Decoded collision of one bounds resource (or embedded composite
    /// bound), in RAGE world/model space (Z-up). Meshed per surface-material id,
    /// same as SixNG's `Collision`.</summary>
    public class Rpf9Collision
    {
        public Dictionary<ushort, Rpf9BoundMaterial> ByMaterial = new Dictionary<ushort, Rpf9BoundMaterial>();
        public List<Rpf9BoundPrimitive> Primitives = new List<Rpf9BoundPrimitive>();
        public Rpf9BoundStats Stats = new Rpf9BoundStats();
        public Vector3 BboxMin, BboxMax;

        // Vertex dedupe per material (quantized position bits -> index), same as SixNG's `lookup`.
        private Dictionary<ushort, Dictionary<(uint, uint, uint), uint>> _lookup = new Dictionary<ushort, Dictionary<(uint, uint, uint), uint>>();

        internal Rpf9BoundMaterial MatFor(ushort id, byte[] raw)
        {
            if (!ByMaterial.TryGetValue(id, out var m))
            {
                m = new Rpf9BoundMaterial { Id = id, Raw = raw };
                ByMaterial[id] = m;
            }
            return m;
        }

        internal void AddTriangle(ushort id, byte[] raw, Vector3 a, Vector3 b, Vector3 c)
        {
            var mat = MatFor(id, raw);
            if (!_lookup.TryGetValue(id, out var lk)) { lk = new Dictionary<(uint, uint, uint), uint>(); _lookup[id] = lk; }
            uint FloatBits(float f) => BitConverter.ToUInt32(BitConverter.GetBytes(f), 0);
            void AddV(Vector3 v)
            {
                var key = (FloatBits(v.X), FloatBits(v.Y), FloatBits(v.Z));
                if (!lk.TryGetValue(key, out uint ix))
                {
                    mat.Positions.Add(v);
                    ix = (uint)(mat.Positions.Count - 1);
                    lk[key] = ix;
                }
                mat.Indices.Add(ix);
            }
            AddV(a); AddV(b); AddV(c);
        }
    }

    public static class Rpf9Bounds
    {
        private const ulong VIRTUAL_BASE = 0x5000_0000;
        private const ulong MAX_SYSTEM = 32 << 20;
        private const int MAX_DEPTH = 8;

        private class Res
        {
            public readonly byte[] Sys;
            public Res(byte[] sys) { Sys = sys; }
            public byte U8(int at) => (at >= 0 && at < Sys.Length) ? Sys[at] : (byte)0;
            public ushort U16(int at) => (at >= 0 && at + 2 <= Sys.Length) ? BitConverter.ToUInt16(Sys, at) : (ushort)0;
            public uint U32(int at) => (at >= 0 && at + 4 <= Sys.Length) ? BitConverter.ToUInt32(Sys, at) : 0;
            public ulong U64(int at) => (at >= 0 && at + 8 <= Sys.Length) ? BitConverter.ToUInt64(Sys, at) : 0;
            public float F32(int at) => BitConverter.ToSingle(BitConverter.GetBytes(U32(at)), 0);
            public Vector3 V3(int at) => new Vector3(F32(at), F32(at + 4), F32(at + 8));
            public short I16(int at) => (at >= 0 && at + 2 <= Sys.Length) ? BitConverter.ToInt16(Sys, at) : (short)0;

            /// <summary>SixNG's Resource::sys_off: the system offset a tagged pointer refers to, or null if untagged/out of range.</summary>
            public int? SysOff(ulong p)
            {
                if (p < VIRTUAL_BASE || p >= VIRTUAL_BASE + MAX_SYSTEM) return null;
                ulong off = p - VIRTUAL_BASE;
                return off <= (ulong)Sys.Length ? (int)off : (int?)null;
            }
        }

        /// <summary>True if the resource's root looks like a bound (composite or geometry).</summary>
        public static bool IsBound(byte[] sys) => IsBound(sys, 0);

        /// <summary>Same as <see cref="IsBound(byte[])"/>, but checked at system offset
        /// <paramref name="o"/> instead of the buffer's own start -- for a bound embedded
        /// inside a larger structure (e.g. a fragment child's own bound, see
        /// Rpf9Fragment.cs), not just a standalone bound resource. Pointer resolution
        /// stays correct unsliced: <see cref="Res.SysOff"/> maps virtual addresses
        /// against the whole buffer, the same one every embedded pointer was written
        /// relative to, regardless of where within it this particular bound starts.</summary>
        public static bool IsBound(byte[] sys, int o)
        {
            var r = new Res(sys);
            if (o < 0 || o + 0x140 > sys.Length) return false;
            byte t = r.U8(o + 0x10);
            float margin = r.F32(o + 0x2C);
            if (t != 5 && t != 6) return false;
            if (r.U32(o + 0x3C) < 1) return false;
            if (!(margin >= 0.0f && margin < 0.5f)) return false;
            return r.SysOff(r.U64(o + (t == 6 ? 0x70 : 0x88))) != null;
        }

        /// <summary>Byte offset the bound's own top-level pointer (composite
        /// children list, or geometry vertex/polygon list) reaches, even when
        /// that's past the end of <paramref name="sys"/> -- a real caller uses
        /// this as the `need` for <see cref="Rpf9Content.ExtendTail"/> before
        /// retrying <see cref="Decode"/>, since some bounds keep this array
        /// stored raw past the entry's own declared size (see that method's
        /// doc). Null if `sys` is too short to even hold the header's own
        /// pointer field, or the root doesn't look like a bound at all.</summary>
        public static int? RequiredExtent(byte[] sys)
        {
            if (sys.Length < 0x90) return null;
            byte t = new Res(sys).U8(0x10);
            if (t != 5 && t != 6) return null;
            ulong p = new Res(sys).U64(t == 6 ? 0x70 : 0x88);
            // Bugfix: bound the offset before casting to int (same overflow
            // class found and fixed elsewhere this session) -- defensive,
            // this method has no caller yet but would silently return a
            // wrapped garbage extent once wired up otherwise.
            if (p < VIRTUAL_BASE) return null;
            ulong off = p - VIRTUAL_BASE;
            return off <= int.MaxValue ? (int)off : (int?)null;
        }

        private struct M4
        {
            public float[] V; // 16, column-major
            public static M4 Identity() => new M4 { V = new float[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 } };
        }

        private static Vector3 Xf(M4 m, Vector3 p)
        {
            var v = m.V;
            return new Vector3(
                v[0] * p.X + v[4] * p.Y + v[8] * p.Z + v[12],
                v[1] * p.X + v[5] * p.Y + v[9] * p.Z + v[13],
                v[2] * p.X + v[6] * p.Y + v[10] * p.Z + v[14]);
        }

        private static M4 Mul(M4 a, M4 b)
        {
            var o = new float[16];
            for (int rr = 0; rr < 4; rr++)
                for (int c = 0; c < 4; c++)
                {
                    float s = 0;
                    for (int k = 0; k < 4; k++) s += a.V[k * 4 + rr] * b.V[c * 4 + k];
                    o[c * 4 + rr] = s;
                }
            return new M4 { V = o };
        }

        /// <summary>Decodes a bound resource's full collision geometry (triangles per
        /// material, spheres/capsules/cylinders, stats, bbox). Null if the root
        /// doesn't look like a bound. Ported from SixNG's `bounds::decode`/`walk`/`geometry`.</summary>
        public static Rpf9Collision Decode(byte[] sys) => Decode(sys, 0);

        /// <summary>Same as <see cref="Decode(byte[])"/>, but for a bound embedded at system
        /// offset <paramref name="o"/> inside a larger structure -- see <see cref="IsBound(byte[], int)"/>.</summary>
        public static Rpf9Collision Decode(byte[] sys, int o)
        {
            var r = new Res(sys);
            if (!IsBound(sys, o)) return null;
            var c = new Rpf9Collision { BboxMin = r.V3(o + 0x30), BboxMax = r.V3(o + 0x20) };
            Walk(r, o, M4.Identity(), 0, c);
            return c;
        }

        private static void Walk(Res r, int o, M4 m, int depth, Rpf9Collision c)
        {
            if (depth > MAX_DEPTH || o + 0x140 > r.Sys.Length) return;
            byte t = r.U8(o + 0x10);
            if (t == 6)
            {
                int n = r.U16(o + 0x98);
                var kp = r.SysOff(r.U64(o + 0x70));
                var tp = r.SysOff(r.U64(o + 0x78));
                if (kp == null) return;
                for (int i = 0; i < Math.Min(n, 4096); i++)
                {
                    var k = r.SysOff(r.U64(kp.Value + 8 * i));
                    if (k == null) continue;
                    M4 local = M4.Identity();
                    if (tp.HasValue && tp.Value + 64 * (i + 1) <= r.Sys.Length)
                    {
                        var x = new float[16];
                        for (int j = 0; j < 16; j++) x[j] = r.F32(tp.Value + 64 * i + 4 * j);
                        // stored with w = 0 in the last row
                        x[3] = 0f; x[7] = 0f; x[11] = 0f; x[15] = 1f;
                        local = new M4 { V = x };
                    }
                    c.Stats.Children++;
                    Walk(r, k.Value, Mul(m, local), depth + 1, c);
                }
            }
            else if (t == 5)
            {
                Geometry(r, o, m, c);
            }
            else
            {
                c.Stats.OtherBoundTypes.TryGetValue(t, out int cnt);
                c.Stats.OtherBoundTypes[t] = cnt + 1;
            }
        }

        private static void Geometry(Res r, int o, M4 m, Rpf9Collision c)
        {
            int nv = (int)r.U32(o + 0xD0);
            int np = (int)r.U32(o + 0xD4);
            // Defensive bugfix: a corrupted u32 count above int.MaxValue
            // wraps negative on cast; "offset + 6*nv > Sys.Length" then
            // silently PASSES (a negative product makes the sum smaller),
            // instead of rejecting the malformed resource. No real GTA6
            // geometry has a count anywhere near this, but reject explicitly
            // rather than rely on that.
            if (nv < 0 || np < 0) return;
            var q = r.V3(o + 0x90);
            var cen = r.V3(o + 0xA0);
            var vp = r.SysOff(r.U64(o + 0xB0));
            var pp = r.SysOff(r.U64(o + 0x88));
            if (vp == null || pp == null) return;
            if (vp.Value + 6L * nv > r.Sys.Length || pp.Value + 16L * np > r.Sys.Length) return;

            int nm = r.U8(o + 0x120);
            byte[][] mats = Array.Empty<byte[]>();
            var mp = r.SysOff(r.U64(o + 0xF0));
            if (mp.HasValue && mp.Value + 8 * nm <= r.Sys.Length)
            {
                mats = new byte[nm][];
                for (int j = 0; j < nm; j++)
                {
                    mats[j] = new byte[8];
                    Array.Copy(r.Sys, mp.Value + 8 * j, mats[j], 0, 8);
                }
            }
            var pmiOff = r.SysOff(r.U64(o + 0x118));
            bool pmiValid = pmiOff.HasValue && pmiOff.Value + np <= r.Sys.Length;

            Vector3 Vert(ushort iRaw)
            {
                int i = iRaw & 0x7FFF;
                if (i >= nv) return cen;
                short sx = r.I16(vp.Value + 6 * i);
                short sy = r.I16(vp.Value + 6 * i + 2);
                short sz = r.I16(vp.Value + 6 * i + 4);
                var local = new Vector3(sx * q.X + cen.X, sy * q.Y + cen.Y, sz * q.Z + cen.Z);
                return Xf(m, local);
            }

            for (int i = 0; i < np; i++)
            {
                int p = pp.Value + 16 * i;
                ushort U(int k) => (ushort)(r.Sys[p + k] | (r.Sys[p + k + 1] << 8));
                byte type = r.Sys[p + 3];
                int mi = pmiValid ? r.Sys[pmiOff.Value + i] : 0;
                byte[] rec = (mi >= 0 && mi < mats.Length) ? mats[mi] : (mats.Length > 0 ? mats[0] : new byte[8]);
                ushort id = (ushort)(rec[0] | (rec[1] << 8));

                switch (type)
                {
                    case 0: // triangle
                        c.Stats.Triangles++;
                        c.AddTriangle(id, rec, Vert(U(4)), Vert(U(6)), Vert(U(8)));
                        break;
                    case 3: // box: four alternate corners
                        c.Stats.Boxes++;
                        foreach (var tri in BoxTris(Vert(U(4)), Vert(U(6)), Vert(U(8)), Vert(U(10))))
                            c.AddTriangle(id, rec, tri[0], tri[1], tri[2]);
                        break;
                    case 1: case 2: case 4: // sphere, capsule, cylinder
                        {
                            float rad = BitConverter.ToSingle(r.Sys, p + 4);
                            var a = Vert(U(0));
                            string kind = type == 1 ? "sphere" : type == 2 ? "capsule" : "cylinder";
                            if (type == 1) c.Stats.Spheres++; else if (type == 2) c.Stats.Capsules++; else c.Stats.Cylinders++;
                            if (type == 1)
                            {
                                c.Primitives.Add(new Rpf9BoundPrimitive { Kind = kind, A = a, Radius = rad, MaterialId = id });
                                foreach (var tri in SphereTris(a, rad)) c.AddTriangle(id, rec, tri[0], tri[1], tri[2]);
                            }
                            else
                            {
                                var b = Vert(U(8));
                                c.Primitives.Add(new Rpf9BoundPrimitive { Kind = kind, A = a, B = b, Radius = rad, MaterialId = id });
                                foreach (var tri in PrismTris(a, b, rad, type == 2)) c.AddTriangle(id, rec, tri[0], tri[1], tri[2]);
                            }
                            break;
                        }
                    default:
                        c.Stats.OtherPolygons++;
                        break;
                }
                // Ensure the material record is registered even for primitives that add no triangle.
                c.MatFor(id, rec);
            }
        }

        /// <summary>A box from four alternate corners v0..v3. Their mirror images
        /// through the centre, w0..w3, are the other four corners; w_i is
        /// opposite v_i. Each face holds two v's (one diagonal) and the two w's
        /// of the other indices (the other diagonal), so the 6 faces are the 6
        /// pairs (i, j).</summary>
        private static List<Vector3[]> BoxTris(Vector3 v0, Vector3 v1, Vector3 v2, Vector3 v3)
        {
            var v = new[] { v0, v1, v2, v3 };
            var cen = (v0 + v1 + v2 + v3) / 4.0f;
            var w = v.Select(x => 2.0f * cen - x).ToArray();
            var outp = new List<Vector3[]>();
            for (int i = 0; i < 4; i++)
            {
                for (int j = i + 1; j < 4; j++)
                {
                    var rest = new List<int>();
                    for (int x = 0; x < 4; x++) if (x != i && x != j) rest.Add(x);
                    int k = rest[0], l = rest[1];
                    foreach (var tri0 in new[] { new[] { v[i], w[k], v[j] }, new[] { v[i], v[j], w[l] } })
                    {
                        var t = (Vector3[])tri0.Clone();
                        var n = Vector3.Cross(t[1] - t[0], t[2] - t[0]);
                        if (Vector3.Dot(n, t[0] - cen) < 0.0f) { var tmp = t[1]; t[1] = t[2]; t[2] = tmp; }
                        outp.Add(t);
                    }
                }
            }
            return outp;
        }

        /// <summary>Low-poly sphere (octahedron).</summary>
        private static List<Vector3[]> SphereTris(Vector3 c, float r)
        {
            Vector3 P(float x, float y, float z) => new Vector3(c.X + x * r, c.Y + y * r, c.Z + z * r);
            var px = P(1, 0, 0); var nx = P(-1, 0, 0); var py = P(0, 1, 0); var ny = P(0, -1, 0); var pz = P(0, 0, 1); var nz = P(0, 0, -1);
            return new List<Vector3[]>
            {
                new[]{px,py,pz}, new[]{py,nx,pz}, new[]{nx,ny,pz}, new[]{ny,px,pz},
                new[]{py,px,nz}, new[]{nx,py,nz}, new[]{ny,nx,nz}, new[]{px,ny,nz},
            };
        }

        /// <summary>8-sided prism between a and b (capsules get pyramid caps).</summary>
        private static List<Vector3[]> PrismTris(Vector3 a, Vector3 b, float r, bool caps)
        {
            var ax = Vector3.Normalize(b - a);
            var helper = Math.Abs(ax.Z) < 0.9f ? new Vector3(0, 0, 1) : new Vector3(1, 0, 0);
            var u = Vector3.Normalize(Vector3.Cross(ax, helper));
            var v = Vector3.Cross(ax, u);
            List<Vector3> Ring(Vector3 c)
            {
                var ring = new List<Vector3>();
                for (int i = 0; i < 8; i++)
                {
                    float t = i * (float)(Math.PI * 2) / 8.0f;
                    float s = (float)Math.Sin(t), co = (float)Math.Cos(t);
                    ring.Add(new Vector3(c.X + r * (co * u.X + s * v.X), c.Y + r * (co * u.Y + s * v.Y), c.Z + r * (co * u.Z + s * v.Z)));
                }
                return ring;
            }
            var ra = Ring(a); var rb = Ring(b);
            var outp = new List<Vector3[]>();
            for (int i = 0; i < 8; i++)
            {
                int j = (i + 1) % 8;
                outp.Add(new[] { ra[i], ra[j], rb[j] });
                outp.Add(new[] { ra[i], rb[j], rb[i] });
            }
            Vector3 ta = caps ? a - r * ax : a;
            Vector3 tb = caps ? b + r * ax : b;
            for (int i = 0; i < 8; i++)
            {
                int j = (i + 1) % 8;
                outp.Add(new[] { ta, ra[j], ra[i] });
                outp.Add(new[] { tb, rb[i], rb[j] });
            }
            return outp;
        }
    }
}
