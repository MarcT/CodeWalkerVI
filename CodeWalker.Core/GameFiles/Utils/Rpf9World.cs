// RPF9 (GTA VI) world/entity-placement data: the functional equivalent of
// GTA5's .ymap (map placements) and .ytyp (archetype definitions). GTA6 has
// no separate binary container for these -- they live inside self-describing
// "0DRP v0x7a" metadata resources (CMapData/CEntityDef/CBaseArchetypeDef
// structs), the same resource kind described in forge9's drawable_format.md
// under "0DRP v0x7a metadata". Ported from SixNG's meta7a.rs (generic
// struct/field decoder) and lodlinks.rs (entity/archetype field layout),
// credited there -- not independent work. SCOPE CUT from the full port:
// this covers struct-table parsing, object enumeration and entity/archetype
// placement data only. SixNG's cross-file LOD-parent resolution (the bulk of
// lodlinks.rs's `build()`), and interiorents.rs/scenarios.rs/occluders.rs/
// batches.rs entirely, are NOT ported here -- out of scope for this pass.
using System;
using System.Collections.Generic;
using System.Linq;

namespace CodeWalker.GameFiles
{
    /// <summary>Bounds-safe little-endian reader over a resource's decoded
    /// system-page bytes, with system-pointer (0x5000_0000-tagged) resolution.
    /// Mirrors SixNG's `resource::Resource` accessors.</summary>
    public struct Rpf9MetaReader
    {
        public byte[] Sys;
        public Rpf9MetaReader(byte[] sys) { Sys = sys; }

        public ushort U16(int o) => (o >= 0 && o + 2 <= Sys.Length) ? BitConverter.ToUInt16(Sys, o) : (ushort)0;
        public uint U32(int o) => (o >= 0 && o + 4 <= Sys.Length) ? BitConverter.ToUInt32(Sys, o) : 0;
        public ulong U64(int o) => (o >= 0 && o + 8 <= Sys.Length) ? BitConverter.ToUInt64(Sys, o) : 0;
        public float F32(int o) => Int32BitsToSingle((int)U32(o));
        private static float Int32BitsToSingle(int bits) => BitConverter.ToSingle(BitConverter.GetBytes(bits), 0);

        /// <summary>Resolve a system pointer (0x5000_0000 | offset) to an
        /// offset into <see cref="Sys"/>, or -1 if it isn't one or is out of range.</summary>
        public int SysOff(ulong ptr)
        {
            if ((ptr >> 28) != 5) return -1;
            long o = (long)(ptr & 0x0FFF_FFFF);
            return (o < Sys.Length) ? (int)o : -1;
        }
    }

    public class Rpf9MetaMember
    {
        public uint Hash, Off, Extra;
        public byte Ty, Sub;
        public ushort Reference;
    }

    public class Rpf9MetaStruct
    {
        public uint Hash, Size;
        public List<Rpf9MetaMember> Members = new List<Rpf9MetaMember>();
    }

    /// <summary>Self-describing "0DRP v0x7a" metadata resource: its own
    /// struct table plus the instance blocks that hold real objects. Ported
    /// from SixNG's `meta7a::Meta` (struct-table/object-enumeration subset
    /// only -- the full type decoder for arrays/maps/polymorphic pointers in
    /// `Meta::value` is NOT ported; only the plain scalar integer/float
    /// types this file's callers need).</summary>
    public class Rpf9Meta
    {
        public Rpf9MetaReader R;
        public Dictionary<uint, Rpf9MetaStruct> Structs = new Dictionary<uint, Rpf9MetaStruct>();
        /// <summary>(struct hash, byte size, sys offset) per instance block.</summary>
        public List<(uint Hash, uint Size, int Off)> Blocks = new List<(uint, uint, int)>();
        /// <summary>True for a PSO file (see Rpf9Pso.cs) -- its pointers are
        /// pool references only (no real-system-pointer fallback), matching
        /// SixNG meta7a.rs's `Meta::pso`/`Meta::ptr`.</summary>
        public bool IsPso;

        public const uint ENTITY = 0xce50_1483;
        public const uint MAPDATA = 0xd359_3fa6;
        public const uint ARCHETYPE_DEF = 0x82d6_fc83;
        public const uint TIME_ARCHETYPE_DEF = 0x76b0_c56c;
        public const uint TIME_FLAGS_FIELD = 0x8609_d52c;

        public static bool IsMeta(byte[] sys) =>
            sys.Length >= 0x15 && sys[0x10] == (byte)'0' && sys[0x11] == (byte)'D' && sys[0x12] == (byte)'R' && sys[0x13] == (byte)'P' && sys[0x14] == (byte)'z';

        /// <summary>Parses the struct table and instance block list of a
        /// "0DRP v0x7a" resource's decoded system bytes. Null if it isn't one.</summary>
        public static Rpf9Meta Parse(byte[] sys)
        {
            if (!IsMeta(sys)) return null;
            var r = new Rpf9MetaReader(sys);
            int nst = r.U16(0x48);
            int nbl = r.U16(0x4C);
            int st = r.SysOff(r.U64(0x28));
            if (st < 0) return null;

            var m = new Rpf9Meta { R = r };
            for (int i = 0; i < nst; i++)
            {
                int o = st + 32 * i;
                uint hash = r.U32(o);
                int mp = r.SysOff(r.U64(o + 0x10));
                if (mp < 0) return null;
                uint size = r.U32(o + 0x18);
                int mc = r.U16(o + 0x1E);
                var sd = new Rpf9MetaStruct { Hash = hash, Size = size };
                for (int k = 0; k < mc; k++)
                {
                    int mo = mp + 16 * k;
                    sd.Members.Add(new Rpf9MetaMember
                    {
                        Hash = r.U32(mo),
                        Off = r.U32(mo + 4),
                        Ty = mo < sys.Length ? sys[mo + 8] : (byte)0,
                        Sub = mo < sys.Length ? sys[mo + 9] : (byte)0,
                        Reference = r.U16(mo + 10),
                        Extra = r.U32(mo + 12),
                    });
                }
                m.Structs[hash] = sd;
            }

            int it = r.SysOff(r.U64(0x38));
            if (it < 0) return null;
            for (int i = 0; i < nbl; i++)
            {
                int o = it + 16 * i;
                uint hash = r.U32(o);
                uint size = r.U32(o + 4);
                int off = r.SysOff(r.U64(o + 8)); // -1 if this block lives in graphics pages we don't have
                m.Blocks.Add((hash, size, off));
            }
            return m;
        }

        /// <summary>System offsets of every object of one struct type.</summary>
        public List<int> Objects(uint hash)
        {
            if (!Structs.TryGetValue(hash, out var sd)) return new List<int>();
            int sz = (int)Math.Max(sd.Size, 1);
            var v = new List<int>();
            foreach (var (h, size, o) in Blocks)
            {
                if (h != hash || o < 0) continue;
                for (int k = 0; k < size / sz; k++)
                {
                    if (o + (k + 1) * sz <= R.Sys.Length) v.Add(o + k * sz);
                }
            }
            return v;
        }

        /// <summary>Plain scalar fields only (type codes 0x10-0x17 ints, 0x21
        /// f32, 0x08/0x4f as a hex-formatted u64) -- enough for entity/
        /// archetype placement fields. Arrays, maps, embedded structs and
        /// pointers (SixNG's `Meta::value` full type decoder) are not ported;
        /// such a member is simply absent from the result.</summary>
        public Dictionary<uint, long> ScalarsByHash(uint structHash, int o)
        {
            var outp = new Dictionary<uint, long>();
            if (!Structs.TryGetValue(structHash, out var sd)) return outp;
            foreach (var mem in sd.Members)
            {
                if (mem.Hash == 0x100) continue;
                int p = o + (int)mem.Off;
                switch (mem.Ty)
                {
                    case 0x10: outp[mem.Hash] = (sbyte)(p < R.Sys.Length ? R.Sys[p] : 0); break;
                    case 0x11: outp[mem.Hash] = p < R.Sys.Length ? R.Sys[p] : 0; break;
                    case 0x12: outp[mem.Hash] = (short)R.U16(p); break;
                    case 0x13: outp[mem.Hash] = R.U16(p); break;
                    case 0x14: outp[mem.Hash] = (int)R.U32(p); break;
                    case 0x15: case 0x4a: outp[mem.Hash] = R.U32(p); break;
                    case 0x16: outp[mem.Hash] = (long)R.U64(p); break;
                    case 0x17: outp[mem.Hash] = (long)R.U64(p); break;
                    default: break; // not a plain scalar int; not needed by this file's callers
                }
            }
            return outp;
        }
    }

    /// <summary>An archetype definition's LOD/bounds data (`CBaseArchetypeDef`
    /// / `CTimeArchetypeDef`).</summary>
    public class Rpf9WorldArchetype
    {
        public uint Hash;
        public float LodDist, HdTextureDist, BsRadius;
        public float[] BsCentre; // 3
        public uint Flags;
        public ulong[] TuningKeys; // 3
        public uint? TimeFlags; // set only for CTimeArchetypeDef
        public uint AssetType, EntityType;
    }

    /// <summary>One entity placement (`CEntityDef`).</summary>
    public class Rpf9WorldEntity
    {
        public long Level = -1, ParentIndex = -1, ParentInstance = -1, NumChildren = -1;
        public uint Archetype;
        public float[] Pos; // 3
        /// <summary>Real per-entity rotation, (x,y,z,w) quaternion. Confirmed
        /// against real data, not guessed: the real field-name hash
        /// joaat("rotation") matches a member of the real CEntityDef struct
        /// table at offset 0x10, type 0x34, and that field ends exactly where
        /// the next real field begins at 0x20 -- 16 bytes, a whole Vector4,
        /// with no gap or overlap (the same self-consistency check that
        /// already validates Pos's own 0x38/type-0x32/12-byte reading).</summary>
        public float[] Rotation; // 4: x,y,z,w
        /// <summary>Real non-uniform scale, same reconstruction GTA5's own
        /// CEntityDef uses for its (scaleXY, scaleZ) pair (confirmed live at
        /// YmapFile.cs's `Vector3(scaleXY, scaleXY, scaleZ)`): the two floats
        /// this struct stores 4 bytes apart are that same pair, not two
        /// readings of one uniform value. The previous `Max(Abs,Abs)` here
        /// was a real bug -- it silently discarded anisotropic scale on any
        /// entity that wasn't scaled equally on X/Y vs Z.</summary>
        public float[] Scale; // 3: (scaleXY, scaleXY, scaleZ)
    }

    public class Rpf9WorldFile
    {
        /// <summary>This map file's own identity hash (CMapData +0x08) --
        /// NOT an archetype/model hash. Multiple LOD levels covering the
        /// same world area are separate map files, each with its own
        /// NameHash, chained together via ParentHash (ported from SixNG's
        /// lodlinks.rs `read_file`: "the file's parent_hash names a file").
        /// 0 if this resource has no CMapData root (e.g. it only carries
        /// loose archetype defs).</summary>
        public uint NameHash;
        /// <summary>CMapData +0x68 -- the hash of the parent/master map file
        /// for this area at the next LOD level up. 0 if none (root LOD, or
        /// this file isn't itself chained).</summary>
        public uint ParentHash;
        /// <summary>CMapData's `6c0f9c8c` ("region") field, where present.</summary>
        public long Region = -1;

        /// <summary>Real authored streaming-trigger AABB -- confirmed via the
        /// struct's own field-name hashes (joaat("streamingExtentsMin"/"Max")
        /// matched real CMapData members at 0x90/0xa0, type 0x33, each a real
        /// Vector3 stored 16 bytes apart -- SIMD-padded, w unused). This is
        /// the same field the real GTA5 pipeline tests camera position
        /// against to decide whether to stream a map file in at all
        /// (CodeWalker.Core/World/Space.cs's GetVisibleYmaps); RPF9 keeping
        /// the exact same field name/purpose means the real per-map
        /// streaming trigger can be ported directly, not approximated.</summary>
        public float[] StreamingExtentsMin, StreamingExtentsMax; // 3 each
        /// <summary>CMapData's actual computed entity-content bounds (as
        /// opposed to the authored streaming trigger above) -- joaat
        /// ("entitiesExtentsMin"/"Max") matched real members at 0xb0/0xc0,
        /// same type/spacing.</summary>
        public float[] EntitiesExtentsMin, EntitiesExtentsMax; // 3 each

        public List<Rpf9WorldEntity> Entities = new List<Rpf9WorldEntity>();
        public List<Rpf9WorldArchetype> Archetypes = new List<Rpf9WorldArchetype>();
    }

    public static class Rpf9World
    {
        private static readonly uint ENTITY_LEVEL = Rpf9Hashes.Joaat("lodLevel");
        private static readonly uint ENTITY_PARENT_INDEX = Rpf9Hashes.Joaat("parentIndex");
        private static readonly uint ENTITY_PARENT_INSTANCE = Rpf9Hashes.Joaat("parentInstance");
        private static readonly uint ENTITY_NUM_CHILDREN = Rpf9Hashes.Joaat("numChildren");
        private const uint MAPDATA_REGION = 0x6c0f_9c8c;

        /// <summary>Reads every CEntityDef placement and CBaseArchetypeDef/
        /// CTimeArchetypeDef definition out of a decoded "0DRP v0x7a"
        /// resource's system bytes. Null if it isn't one, or has none of
        /// either (ported subset of SixNG lodlinks.rs's `read_file`, minus
        /// prop batches/cross-file parent resolution -- out of scope here).</summary>
        public static Rpf9WorldFile ReadFile(byte[] sys)
        {
            var m = Rpf9Meta.Parse(sys);
            if (m == null) return null;
            var r = m.R;

            var entsO = m.Objects(Rpf9Meta.ENTITY);
            var archO = m.Objects(Rpf9Meta.ARCHETYPE_DEF);
            var timeO = m.Objects(Rpf9Meta.TIME_ARCHETYPE_DEF);
            var rootO = m.Objects(Rpf9Meta.MAPDATA);
            if (entsO.Count == 0 && archO.Count == 0 && timeO.Count == 0 && rootO.Count == 0) return null;

            var file = new Rpf9WorldFile();
            if (rootO.Count > 0)
            {
                int o = rootO[0];
                file.NameHash = r.U32(o + 8);
                file.ParentHash = r.U32(o + 0x68);
                file.StreamingExtentsMin = new[] { r.F32(o + 0x90), r.F32(o + 0x94), r.F32(o + 0x98) };
                file.StreamingExtentsMax = new[] { r.F32(o + 0xA0), r.F32(o + 0xA4), r.F32(o + 0xA8) };
                file.EntitiesExtentsMin = new[] { r.F32(o + 0xB0), r.F32(o + 0xB4), r.F32(o + 0xB8) };
                file.EntitiesExtentsMax = new[] { r.F32(o + 0xC0), r.F32(o + 0xC4), r.F32(o + 0xC8) };
                var rootFields = m.ScalarsByHash(Rpf9Meta.MAPDATA, o);
                if (rootFields.TryGetValue(MAPDATA_REGION, out long region)) file.Region = region;
            }
            foreach (var o in entsO)
            {
                var f = m.ScalarsByHash(Rpf9Meta.ENTITY, o);
                long Get(uint h, long def) => f.TryGetValue(h, out var v) ? v : def;
                file.Entities.Add(new Rpf9WorldEntity
                {
                    Level = Get(ENTITY_LEVEL, -1),
                    ParentIndex = Get(ENTITY_PARENT_INDEX, -1),
                    ParentInstance = Get(ENTITY_PARENT_INSTANCE, -1),
                    NumChildren = Get(ENTITY_NUM_CHILDREN, -1),
                    Archetype = r.U32(o + 0x44),
                    Pos = new[] { r.F32(o + 0x38), r.F32(o + 0x3C), r.F32(o + 0x40) },
                    Rotation = new[] { r.F32(o + 0x10), r.F32(o + 0x14), r.F32(o + 0x18), r.F32(o + 0x1C) },
                    Scale = new[] { r.F32(o + 0x54), r.F32(o + 0x54), r.F32(o + 0x58) },
                });
            }

            Rpf9WorldArchetype ReadArch(int o, uint? timeFlags) => new Rpf9WorldArchetype
            {
                Hash = r.U32(o + 0x74),
                LodDist = r.F32(o + 0x38),
                HdTextureDist = r.F32(o + 0x70),
                BsRadius = r.F32(o + 0x64),
                BsCentre = new[] { r.F32(o + 0x58), r.F32(o + 0x5C), r.F32(o + 0x60) },
                Flags = r.U32(o + 0x68),
                TuningKeys = new[] { r.U64(o + 0x08), r.U64(o + 0x10), r.U64(o + 0x28) },
                TimeFlags = timeFlags,
                AssetType = r.U32(o + 0x84),
                EntityType = r.U32(o + 0xB0),
            };
            foreach (var o in archO) file.Archetypes.Add(ReadArch(o, null));
            foreach (var o in timeO)
            {
                var f = m.ScalarsByHash(Rpf9Meta.TIME_ARCHETYPE_DEF, o);
                uint tf = f.TryGetValue(Rpf9Meta.TIME_FLAGS_FIELD, out var v) ? (uint)v : 0;
                file.Archetypes.Add(ReadArch(o, tf));
            }
            return file;
        }

        /// <summary>In-game hours (0..23) a time archetype's `timeFlags` mask
        /// shows the model in (bit h = hour h).</summary>
        public static List<int> TimeHours(uint timeFlags)
        {
            var hours = new List<int>();
            for (int h = 0; h < 24; h++) if (((timeFlags >> h) & 1) != 0) hours.Add(h);
            return hours;
        }
    }
}
