// RPF9 (GTA VI) fragment (fragType / fragPhysicsLOD equivalent): rigid-body
// archetype, breakable groups and children, collision bounds, and per-bone
// joint limits. Ported from SixNG's crates/sixng-core/src/fragphys.rs
// (credited there; not independent work). A fragment's main drawable
// (mesh geometry) is the same structure Rpf9Drawable already decodes --
// this file only adds the physics/collision layer on top of it, reusing
// Rpf9Drawable for the geometry itself. Physics simulation and collision
// response are explicitly out of scope: this only decodes the data.
using System;
using System.Collections.Generic;
using System.Linq;
using SharpDX;

namespace CodeWalker.GameFiles
{
    public class Rpf9BoundInfo
    {
        /// <summary>1 capsule, 3 box, 4 geometry, 5 BVH, 6 composite, 8 disc; 2, 9, 13 unnamed.</summary>
        public byte Kind;
        public float Radius;
        public float Margin;
        public Vector3 BboxMin, BboxMax;
        public Vector3 Centroid;
        public Vector3 Cg;
        public float Volume;
    }

    public class Rpf9Archetype
    {
        public uint Kind;
        public string Name;
        public float Mass;
        public Vector3 Inertia;
        public float GravityFactor, MaxSpeed, MaxAngSpeed, BuoyancyFactor;
        /// <summary>Linear C,V,V2, angular C,V,V2.</summary>
        public Vector3[] Damping = new Vector3[6];
        public ulong TypeFlags, IncludeFlags;
    }

    public class Rpf9FragGroup
    {
        public int Index;
        public string NameHash; // hex string, matches a bone's joaat when known
        public ushort Bone;
        public ushort? Parent;
        public ushort? FirstChildGroup;
        public ushort ChildGroupCount;
        public ushort FirstChild, ChildEnd;
        public float Strength, ForceTransmissionUp, ForceTransmissionDown, JointStiffness, MinDamageForce, DamageHealth;
        /// <summary>Sum of in-use child masses.</summary>
        public float Mass;
        /// <summary>36 half-floats at +0x28 (TuningNames indexes the named ones).</summary>
        public float[] TuningRaw;
        public uint[] Flags = new uint[2];
    }

    public class Rpf9FragChild
    {
        public int Index;
        public ushort? Number;
        public bool InUse;
        public ushort Group;
        public float Mass;
        public Vector3 Inertia;
        public Vector4 Rotation;
        public Vector3 Offset;
        public ulong TypeFlags, IncludeFlags;
        public Rpf9BoundInfo Bound;
        /// <summary>Full collision geometry for this child's bound (triangles/primitives,
        /// not just the summary header in <see cref="Bound"/>) -- decoded via
        /// Rpf9Bounds.Decode(sys, offset) at the same offset <see cref="Bound"/> came
        /// from. Null when the bound is a simple shape with nothing more than the
        /// header already has (sphere/capsule/box), or isn't a composite/geometry/BVH
        /// bound Rpf9Bounds recognizes.</summary>
        public Rpf9Collision FullBound;
        /// <summary>Composite transform translation (model space), when resolvable.</summary>
        public Vector3? Position;
    }

    public class Rpf9JointLimit
    {
        public uint BoneHash;
        public Vector3 Min, Max;
    }

    public class Rpf9FragPhysics
    {
        public Rpf9Archetype Archetype;
        public Vector3 CentreOfGravity;
        public Vector4 BoundingSphere; // xyz centre, w radius
        public List<Rpf9FragGroup> Groups = new List<Rpf9FragGroup>();
        public List<Rpf9FragChild> Children = new List<Rpf9FragChild>();
        /// <summary>Root floats +0xB8..+0xD8 (meaning mostly unknown; [0]=flags bits, [1]=min move force).</summary>
        public float[] RootTail;
        public List<Rpf9JointLimit> RotationLimits = new List<Rpf9JointLimit>();
        public List<Rpf9JointLimit> TranslationLimits = new List<Rpf9JointLimit>();
        /// <summary>The fragment's main drawable (mesh), decoded via Rpf9Drawable -- null if it has no graphics data.</summary>
        public Rpf9DrawableModel MainDrawable;
    }

    public class Rpf9FragmentException : Exception
    {
        public Rpf9FragmentException(string message) : base(message) { }
    }

    public static class Rpf9Fragment
    {
        public const int GroupSize = 0x70;
        public const int ChildSize = 0x50;
        public const int JointLimitSize = 0x30;
        private const ulong VIRTUAL_BASE = 0x5000_0000;
        private const ulong MAX_SYSTEM = 32 << 20;

        // Same bounds-checked reader convention as Rpf9Drawable.
        private class Res
        {
            public readonly byte[] Sys;
            public Res(byte[] sys) { Sys = sys; }

            private static float Int32BitsToSingle(int bits) => BitConverter.ToSingle(BitConverter.GetBytes(bits), 0);

            public byte U8(int at) => (at >= 0 && at < Sys.Length) ? Sys[at] : throw new Rpf9FragmentException($"read u8 at {at:x} out of bounds");
            public ushort U16(int at) => (at >= 0 && at + 2 <= Sys.Length) ? BitConverter.ToUInt16(Sys, at) : throw new Rpf9FragmentException($"read u16 at {at:x} out of bounds");
            public uint U32(int at) => (at >= 0 && at + 4 <= Sys.Length) ? BitConverter.ToUInt32(Sys, at) : throw new Rpf9FragmentException($"read u32 at {at:x} out of bounds");
            public ulong U64(int at) => (at >= 0 && at + 8 <= Sys.Length) ? BitConverter.ToUInt64(Sys, at) : throw new Rpf9FragmentException($"read u64 at {at:x} out of bounds");
            public float F32(int at) => Int32BitsToSingle((int)U32(at));
            public Vector3 V3(int at) => new Vector3(F32(at), F32(at + 4), F32(at + 8));

            /// <summary>Like SixNG's Resource::sys_off: the system offset the (tagged) pointer at <paramref name="at"/> refers to, or null if untagged/out of range. Does not throw -- callers decide what a missing pointer means.</summary>
            public int? SysOff(ulong p)
            {
                if (p < VIRTUAL_BASE || p >= VIRTUAL_BASE + MAX_SYSTEM) return null;
                ulong off = p - VIRTUAL_BASE;
                return off <= (ulong)Sys.Length ? (int)off : (int?)null;
            }

            public string Cstr(int at)
            {
                if (at < 0 || at >= Sys.Length) return null;
                int end = at;
                while (end < Sys.Length && Sys[end] != 0) end++;
                return System.Text.Encoding.ASCII.GetString(Sys, at, end - at);
            }
        }

        private static bool Finite(Vector3 v) => !float.IsNaN(v.X) && !float.IsInfinity(v.X) && !float.IsNaN(v.Y) && !float.IsInfinity(v.Y) && !float.IsNaN(v.Z) && !float.IsInfinity(v.Z);
        private static ushort? Opt(ushort v) => v != 0xFFFF ? v : (ushort?)null;

        /// <summary>Half-float (IEEE 754 binary16) to float32.</summary>
        private static float F16(ushort h)
        {
            int sign = (h >> 15) & 1, exp = (h >> 10) & 0x1F, mant = h & 0x3FF;
            if (exp == 0) return (sign == 1 ? -1f : 1f) * mant * (1f / 1024f) * (1f / 16384f); // subnormal: mant/1024 * 2^-14
            if (exp == 31) return mant == 0 ? (sign == 1 ? float.NegativeInfinity : float.PositiveInfinity) : float.NaN;
            float val = (1f + mant / 1024f) * (float)Math.Pow(2, exp - 15);
            return sign == 1 ? -val : val;
        }

        /// <summary>Read a bound header (any type) at system offset <paramref name="o"/>. Null if the layout doesn't check out.</summary>
        public static Rpf9BoundInfo BoundInfo(byte[] sys, int o)
        {
            var r = new Res(sys);
            if (o + 0x70 > sys.Length) return null;
            try
            {
                var mx = r.V3(o + 0x20);
                var mn = r.V3(o + 0x30);
                if (!Finite(mx) || !Finite(mn)) return null;
                if (mn.X > mx.X + 1e-4f || mn.Y > mx.Y + 1e-4f || mn.Z > mx.Z + 1e-4f) return null;
                return new Rpf9BoundInfo
                {
                    Kind = r.U8(o + 0x10),
                    Radius = r.F32(o + 0x14),
                    Margin = r.F32(o + 0x2C),
                    BboxMin = mn,
                    BboxMax = mx,
                    Centroid = r.V3(o + 0x40),
                    Cg = r.V3(o + 0x50),
                    Volume = r.F32(o + 0x6C),
                };
            }
            catch (Rpf9FragmentException) { return null; }
        }

        /// <summary>Read a phArchetype at system offset <paramref name="o"/> (fragment root+0x10). Null if the layout doesn't check out.</summary>
        public static Rpf9Archetype Archetype(byte[] sys, int o)
        {
            var r = new Res(sys);
            if (o + 0xD0 > sys.Length) return null;
            try
            {
                float mass = r.F32(o + 0x4C);
                float inv = r.F32(o + 0x5C);
                if (!(mass > 0.0f) || float.IsNaN(mass) || float.IsInfinity(mass) || Math.Abs(mass * inv - 1.0f) >= 1e-3f) return null;

                var damping = new Vector3[6];
                for (int k = 0; k < 6; k++) damping[k] = r.V3(o + 0x70 + 16 * k);

                string name = null;
                var namePtrOff = r.SysOff(r.U64(o + 0x18));
                if (namePtrOff.HasValue) name = r.Cstr(namePtrOff.Value);

                return new Rpf9Archetype
                {
                    Kind = r.U32(o + 0x10),
                    Name = name,
                    Mass = mass,
                    Inertia = r.V3(o + 0x40),
                    GravityFactor = r.F32(o + 0x60),
                    MaxSpeed = r.F32(o + 0x64),
                    MaxAngSpeed = r.F32(o + 0x68),
                    BuoyancyFactor = r.F32(o + 0x6C),
                    Damping = damping,
                    TypeFlags = r.U64(o + 0x28),
                    IncludeFlags = r.U64(o + 0x30),
                };
            }
            catch (Rpf9FragmentException) { return null; }
        }

        /// <summary>Rotation and translation joint limits behind a fragment's main drawable at system offset <paramref name="d"/>.
        /// Drawable+0x90 is itself a pointer to the joint-limit block ("j"); counts/sub-pointers are read relative to j, not d.</summary>
        public static (List<Rpf9JointLimit> Rotation, List<Rpf9JointLimit> Translation) JointLimits(byte[] sys, int d)
        {
            var r = new Res(sys);
            int n = sys.Length;
            int? jOpt;
            try { jOpt = r.SysOff(r.U64(d + 0x90)); } catch (Rpf9FragmentException) { jOpt = null; }
            if (!jOpt.HasValue || jOpt.Value + 0x48 > n) return (new List<Rpf9JointLimit>(), new List<Rpf9JointLimit>());
            int j = jOpt.Value;

            List<Rpf9JointLimit> Read(int co, int po)
            {
                try
                {
                    int count = r.U16(j + co);
                    var tOff = r.SysOff(r.U64(j + po));
                    if (!tOff.HasValue) return new List<Rpf9JointLimit>();
                    int t = tOff.Value;
                    if (count > 1024 || t + JointLimitSize * count > n) return new List<Rpf9JointLimit>();
                    var list = new List<Rpf9JointLimit>();
                    for (int i = 0; i < count; i++)
                    {
                        int o = t + JointLimitSize * i;
                        var min = r.V3(o); var max = r.V3(o + 0x10);
                        if (!Finite(min) || !Finite(max)) return new List<Rpf9JointLimit>();
                        list.Add(new Rpf9JointLimit { BoneHash = r.U32(o + 0x20), Min = min, Max = max });
                    }
                    return list;
                }
                catch (Rpf9FragmentException) { return new List<Rpf9JointLimit>(); }
            }
            return (Read(0x28, 0x30), Read(0x38, 0x40));
        }

        /// <summary>Decode a fragment's physics (root at system offset 0). Throws Rpf9FragmentException with which check failed, matching SixNG's try_decode.</summary>
        public static Rpf9FragPhysics TryDecode(byte[] sys, byte[] gfx)
        {
            var r = new Res(sys);
            int n = sys.Length;
            if (n < 0x100) throw new Rpf9FragmentException("short");

            int ngroups = r.U16(0x34);
            int nchildren = r.U16(0x36);
            if (ngroups < 1 || ngroups > 255) throw new Rpf9FragmentException("counts");
            if (nchildren < 1 || nchildren > 1024) throw new Rpf9FragmentException("counts");

            var archOff = r.SysOff(r.U64(0x10));
            if (!archOff.HasValue) throw new Rpf9FragmentException("archetype ptr");
            var archetype = Archetype(sys, archOff.Value);
            if (archetype == null) throw new Rpf9FragmentException("archetype");

            var gpOff = r.SysOff(r.U64(0x20));
            var cpOff = r.SysOff(r.U64(0x28));
            if (!gpOff.HasValue) throw new Rpf9FragmentException("groups ptr");
            if (!cpOff.HasValue) throw new Rpf9FragmentException("children ptr");
            int gp = gpOff.Value, cp = cpOff.Value;
            if (gp < 8 || (int)r.U64(gp - 8) != ngroups || gp + GroupSize * ngroups > n || cp + ChildSize * nchildren > n)
                throw new Rpf9FragmentException("arrays");

            // Composite bound of the archetype: children and their transforms (optional).
            int? comp = null;
            var compOff = r.SysOff(r.U64(archOff.Value + 0x20));
            if (compOff.HasValue && compOff.Value + 0xA0 <= n && r.U8(compOff.Value + 0x10) == 6) comp = compOff.Value;
            int? xforms = null;
            if (comp.HasValue)
            {
                int count = r.U16(comp.Value + 0x98);
                var tOff = r.SysOff(r.U64(comp.Value + 0x78));
                if (tOff.HasValue && count == nchildren && tOff.Value + 64 * count <= n) xforms = tOff.Value;
            }

            var children = new List<Rpf9FragChild>(nchildren);
            for (int i = 0; i < nchildren; i++)
            {
                int o = cp + ChildSize * i;
                float mass = r.F32(o + 0x2C);
                var rotation = new Vector4(r.F32(o), r.F32(o + 4), r.F32(o + 8), r.F32(o + 12));
                var number = Opt(r.U16(o + 0x4A));
                if (float.IsNaN(mass) || float.IsInfinity(mass) || mass < 0.0f) throw new Rpf9FragmentException("child");
                if (float.IsNaN(rotation.X) || float.IsNaN(rotation.Y) || float.IsNaN(rotation.Z) || float.IsNaN(rotation.W)) throw new Rpf9FragmentException("child");
                if (number.HasValue && number.Value > i) throw new Rpf9FragmentException("child");

                var boundOff = r.SysOff(r.U64(o + 0x30));
                children.Add(new Rpf9FragChild
                {
                    Index = i,
                    Number = number,
                    InUse = number.HasValue,
                    Group = r.U16(o + 0x48),
                    Mass = mass,
                    Inertia = r.V3(o + 0x20),
                    Rotation = rotation,
                    Offset = r.V3(o + 0x10),
                    TypeFlags = r.U64(o + 0x38),
                    IncludeFlags = r.U64(o + 0x40),
                    Bound = boundOff.HasValue ? BoundInfo(sys, boundOff.Value) : null,
                    FullBound = boundOff.HasValue ? Rpf9Bounds.Decode(sys, boundOff.Value) : null,
                    Position = xforms.HasValue ? r.V3(xforms.Value + 64 * i + 48) : (Vector3?)null,
                });
            }

            var groups = new List<Rpf9FragGroup>(ngroups);
            for (int g = 0; g < ngroups; g++)
            {
                int o = gp + GroupSize * g;
                ushort U(int k) => r.U16(o + 0x10 + 2 * k);
                var tuning = new float[36];
                for (int k = 0; k < 36; k++) tuning[k] = F16(r.U16(o + 0x28 + 2 * k));
                ushort firstChild = U(5), childEnd = U(6);
                if (firstChild > childEnd || childEnd > nchildren) throw new Rpf9FragmentException("group range");
                float mass = 0;
                for (int ci = firstChild; ci < childEnd; ci++) if (children[ci].InUse) mass += children[ci].Mass;
                groups.Add(new Rpf9FragGroup
                {
                    Index = g,
                    NameHash = r.U32(o + 8).ToString("x8"),
                    Flags = new[] { r.U32(o), r.U32(o + 4) },
                    Bone = U(0),
                    FirstChildGroup = Opt(U(2)),
                    Parent = Opt(U(3)),
                    ChildGroupCount = U(4),
                    FirstChild = firstChild,
                    ChildEnd = childEnd,
                    Strength = tuning[0],
                    ForceTransmissionUp = tuning[1],
                    ForceTransmissionDown = tuning[2],
                    JointStiffness = tuning[7],
                    MinDamageForce = tuning[4],
                    DamageHealth = tuning[5],
                    Mass = mass,
                    TuningRaw = tuning,
                });
            }
            if (groups.Any(g => g.Parent.HasValue && g.Parent.Value >= ngroups)) throw new Rpf9FragmentException("links");
            if (children.Any(c => c.Group >= ngroups)) throw new Rpf9FragmentException("links");

            var rotationLimits = new List<Rpf9JointLimit>();
            var translationLimits = new List<Rpf9JointLimit>();
            var drawableOff = r.SysOff(r.U64(0x18));
            if (drawableOff.HasValue && drawableOff.Value + 0x98 <= n)
            {
                var (rot, trans) = JointLimits(sys, drawableOff.Value);
                rotationLimits = rot; translationLimits = trans;
            }

            Rpf9DrawableModel mainDrawable = null;
            if (drawableOff.HasValue)
            {
                try { mainDrawable = Rpf9Drawable.Parse(sys, gfx ?? new byte[0], 0); }
                catch (Rpf9DrawableException) { /* graphics-less or unparseable main drawable: not fatal to the physics decode */ }
            }

            var rootTail = new float[9];
            for (int k = 0; k < 9; k++) rootTail[k] = r.F32(0xB8 + 4 * k);

            return new Rpf9FragPhysics
            {
                Archetype = archetype,
                CentreOfGravity = r.V3(0x60),
                BoundingSphere = new Vector4(r.F32(0x80), r.F32(0x84), r.F32(0x88), r.F32(0x8C)),
                Groups = groups,
                Children = children,
                RootTail = rootTail,
                RotationLimits = rotationLimits,
                TranslationLimits = translationLimits,
                MainDrawable = mainDrawable,
            };
        }

        public static Rpf9FragPhysics Decode(byte[] sys, byte[] gfx)
        {
            try { return TryDecode(sys, gfx); }
            catch (Rpf9FragmentException) { return null; }
        }

        private static byte[] Concat(List<byte[]> blocks)
        {
            int total = 0; foreach (var b in blocks) total += b.Length;
            var outp = new byte[total];
            int pos = 0;
            foreach (var b in blocks) { Array.Copy(b, 0, outp, pos, b.Length); pos += b.Length; }
            return outp;
        }

        /// <summary>Decodes a fragment from the inflated blocks of its entry (system blocks first,
        /// then graphics), same split-search strategy as Rpf9Drawable.ParseBlocks: try the page map's
        /// declared system-block count first, then every other boundary.</summary>
        public static Rpf9FragPhysics ParseBlocks(List<byte[]> blocks)
        {
            if (blocks.Count == 0) throw new Rpf9FragmentException("empty entry");
            if (blocks.Count < 2) throw new Rpf9FragmentException("fragment entry is a single block, so its system/graphics split is unknown");

            byte[] all = Concat(blocks);
            int? declared = null;
            var pc = Rpf9Drawable.PageCounts(all);
            if (pc.HasValue && pc.Value.System >= 1 && pc.Value.System < blocks.Count) declared = pc.Value.System;

            var splits = new List<int>();
            if (declared.HasValue) splits.Add(declared.Value);
            for (int s = 1; s < blocks.Count; s++) if (s != declared) splits.Add(s);

            Exception firstError = null;
            foreach (var split in splits)
            {
                byte[] sys = Concat(blocks.GetRange(0, split));
                byte[] gfx = Concat(blocks.GetRange(split, blocks.Count - split));
                try { return TryDecode(sys, gfx); }
                catch (Exception e) { if (firstError == null) firstError = e; }
            }
            throw firstError;
        }

        // ---- Named bit tables (data only, ported verbatim; see fragphys.rs for the evidence behind each). ----

        /// <summary>Group tuning half-float indices (Group.TuningRaw) that have a confirmed name, from SixNG's TUNING_NAMES.</summary>
        public static readonly (int Index, string Name, bool Confirmed)[] TuningNames =
        {
            (0, "strength", true), (1, "force_transmission_up", true), (2, "force_transmission_down", true),
            (3, "disappears_when_dead_chance", true), (4, "min_damage_force", true), (5, "damage_health", true),
            (6, "weapon_health", true), (7, "joint_stiffness", true), (8, "motor_frequency", true),
            (9, "motor_damping", true), (11, "motor_max_torque", true), (12, "joint_latch_strength", false),
            (13, "joint_limit_strength", true), (14, "joint_limit_elasticity", false), (15, "joint_plastic_deflection_speed", false),
            (16, "joint_angle_plastic_deflection", true), (17, "melee_scale", true), (18, "weapon_scale", true),
            (19, "vehicle_scale", true), (20, "ped_scale", true), (21, "horse_scale", true),
            (22, "ragdoll_scale", true), (23, "explosion_scale", true), (24, "object_scale", true),
            (25, "ped_inv_mass_scale", true), (26, "horse_inv_mass_scale", false), (27, "vehicle_inv_mass_scale", false),
            (33, "weapon_inv_mass_scale", true), (34, "ped_melee_inv_mass_scale", true), (35, "bike_scale", true),
        };

        /// <summary>Group flag bits (word, bit, name, confirmed), from SixNG's GROUP_FLAGS.</summary>
        public static readonly (int Word, int Bit, string Name, bool Confirmed)[] GroupFlags =
        {
            (0, 0, "break_when_damaged", true), (0, 1, "made_of_glass", false), (0, 2, "damage_when_broken", true),
            (0, 3, "doesnt_affect_vehicles", true), (0, 8, "break_when_parent_damaged", true), (0, 11, "enable_motor", true),
            (0, 12, "damage_around_break", true), (0, 14, "disappear_when_broken", true), (0, 16, "disable_map_collision_until_break", true),
            (0, 18, "override_vehicle_defaults", false), (0, 20, "break_when_walked_over", false),
            (0, 23, "collide_convex_against_ground_or_larger_bounds", false), (0, 28, "obliterate_at_high_speed", false),
            (0, 29, "obliterate_at_very_high_speed", false), (0, 30, "break_when_tilted", false),
            (1, 0, "fade_with_time", false), (1, 3, "collide_convex_against_ground_or_larger_bounds", false),
        };

        /// <summary>Fragment root flag bits (u32 at root+0xB8 == RootTail[0]), from SixNG's ROOT_FLAGS.</summary>
        public static readonly (int Bit, string Name, bool Confirmed)[] RootFlags =
        {
            (2, "any_group_flag_13", true), (3, "any_group_disable_map_collision_until_break", true),
            (8, "vegetation", false), (10, "vehicle", false), (16, "has_breakable_groups", false),
            (20, "any_group_joint_angle_plastic_deflection", true), (21, "any_group_obliterate_at_high_speed", true),
            (24, "has_breakable_groups", false), (22, "any_group_obliterate_at_very_high_speed", true),
            (23, "any_group_break_when_tilted", true), (28, "any_group_flag2_1", true), (29, "any_group_flag2_2", true),
        };

        /// <summary>Collision layer bits (bit, name, checked), from SixNG's LAYERS (GTA V layer order).</summary>
        public static readonly (int Bit, string Name, bool Checked)[] Layers =
        {
            (1, "map_weapon", true), (2, "map_dynamic", false), (3, "map_animal", false), (4, "map_cover", true),
            (5, "map_vehicle", true), (6, "vehicle_not_bvh", true), (7, "vehicle_bvh", false), (8, "vehicle_box", false),
            (9, "ped", true), (10, "ragdoll", false), (11, "animal", true), (12, "animal_ragdoll", false),
            (13, "object", false), (14, "object_env_cloth", false), (15, "plant", false), (16, "projectile", true),
            (17, "explosion", false), (18, "pickup", false), (19, "foliage", true), (20, "forklift_forks", false),
            (21, "test_weapon", true), (22, "test_camera", true), (23, "test_ai", true), (24, "test_script", false),
            (25, "test_vehicle_wheel", true), (26, "glass", false), (27, "map_river", true), (28, "smoke", false),
            (29, "unsmashed", false), (30, "map_stairs", true), (31, "map_deep_surface", true),
        };
    }
}
