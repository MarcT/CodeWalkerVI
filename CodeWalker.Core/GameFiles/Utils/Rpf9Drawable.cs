// RPF9 (GTA VI) drawable (model) geometry decode: paged-resource page map,
// drawable/drawable-dictionary header, LOD group/model/geometry, vertex
// buffer+layout (quantized positions, octahedral normals, texcoords, vertex
// colors), and the clustered (meshlet) index buffer. Ported from forge9's
// src/formats/drawable.rs (credited there; not independent work). Texture
// resolution against .ttpf stores and CodeWalker's D3D rendering pipeline
// are explicitly out of scope here.
//
// ParseBlocksWithTail below is new work, not from forge9/SixNG: on real
// small drawable-dictionary entries (packs.rpf entry_000007.rpf, confirmed
// via embedded .#dr labels), the system/graphics split is NOT a single
// contiguous division of the concatenated chunk buffer -- every such split
// point, byte-swept exhaustively, failed. The real layout: graphics is the
// SECOND decoded chunk standalone (not "everything after system"), and
// system is the FIRST chunk extended with extra raw bytes read straight
// from the archive file past the entry's own declared Stored size (the
// same mechanism Rpf9Content.ExtendTail already proved for collision
// bounds). Validated on all 6 real hand-drawable entries in that archive:
// real names, vertex/triangle counts, AABBs and normal-vs-face-normal
// agreement all check out (see commit history for exact numbers).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using SharpDX;

namespace CodeWalker.GameFiles
{
    public class Rpf9Mesh
    {
        public string Name;
        public Vector3[] Positions;
        public Vector3[] Normals; // null if absent
        public Vector2[] Uvs;     // texcoord set 0, null if absent
        public Vector2[] Uvs1;    // texcoord set 1, null if absent
        public byte[][] Colors;   // RGBA8 per vertex (semantic 24), null if absent
        public uint[] Indices;
        public int? Material;
        /// <summary>Skinning palette (peds): sorted-ascending joaat bone-name
        /// hashes that JointIndices index into -- NOT the shared skeleton's own
        /// bone order (ported from SixNG's Model::bone_palette; credited there).
        /// Null for non-skinned meshes.</summary>
        public uint[] BonePalette;
        /// <summary>Per-vertex palette-local bone indices, 4 influences (a
        /// second set of 4 for up to 8 influences exists in real data but isn't
        /// decoded yet). Null for non-skinned meshes.</summary>
        public ushort[][] JointIndices;
        /// <summary>Per-vertex weights matching <see cref="JointIndices"/>,
        /// normalized to sum to 1 (the real fixed-point scale of the packed
        /// 20-bit weight isn't confirmed, so each vertex's 4 raw values are
        /// divided by their own sum rather than by an assumed denominator).
        /// Null for non-skinned meshes.</summary>
        public float[][] JointWeights;
    }

    public class Rpf9TextureRef
    {
        public uint Param;     // joaat of the shader parameter name (e.g. "diffusetex")
        public uint NameHash;
        public ulong Key;      // looked up in a .ttpf texture store (not done here)
    }

    public class Rpf9Material
    {
        public string Name;
        public uint Shader;
        public List<Rpf9TextureRef> Textures = new List<Rpf9TextureRef>();
    }

    public class Rpf9DrawableModel
    {
        public string Name;
        public int Lod;
        public List<Rpf9Mesh> Meshes = new List<Rpf9Mesh>();
        public List<Rpf9Material> Materials = new List<Rpf9Material>();
        public List<string> Skipped = new List<string>();
    }

    /// <summary>Every LOD a drawable actually has (sparse: a drawable can have anywhere from
    /// 1 to <see cref="Rpf9Drawable.LodCount"/> of the 4 LOD slots populated), plus the header's
    /// own 4 LOD-distance thresholds (header +0x70, f32x4) for picking which to show.</summary>
    public class Rpf9DrawableLods
    {
        public string Name;
        /// <summary>Keyed by LOD index (0 = highest detail); missing keys mean that LOD slot is empty.</summary>
        public Dictionary<int, Rpf9DrawableModel> Models = new Dictionary<int, Rpf9DrawableModel>();
        /// <summary>Header's own 4 LOD-distance thresholds, null if the header couldn't be read.</summary>
        public float[] LodDistances;
        public List<string> Skipped = new List<string>();
    }

    public class Rpf9DrawableException : Exception
    {
        public Rpf9DrawableException(string message) : base(message) { }
    }

    public static class Rpf9Drawable
    {
        public const int LodCount = 4;
        private const int HEADER = 176;
        private const ulong VIRTUAL_BASE = 0x5000_0000;
        private const ulong PHYSICAL_BASE = 0x6000_0000;
        private const ulong MAX_SYSTEM = 32 << 20;
        private const int NORMAL_SEMANTIC = 4;
        private static readonly int[] UV_SEMANTICS = { 28, 29 };
        private const int COLOR_SEMANTIC = 24;

        private static ushort? U16(byte[] d, int at) => (at >= 0 && at + 2 <= d.Length) ? BitConverter.ToUInt16(d, at) : (ushort?)null;
        private static uint? U32(byte[] d, int at) => (at >= 0 && at + 4 <= d.Length) ? BitConverter.ToUInt32(d, at) : (uint?)null;
        private static ulong? U64(byte[] d, int at) => (at >= 0 && at + 8 <= d.Length) ? BitConverter.ToUInt64(d, at) : (ulong?)null;

        // netstandard2.0 has no Int32BitsToSingle.
        private static float Int32BitsToSingle(int bits) => BitConverter.ToSingle(BitConverter.GetBytes(bits), 0);

        private static bool SystemPtr(ulong p) => p >= VIRTUAL_BASE && p < VIRTUAL_BASE + MAX_SYSTEM;
        private static bool Finite(Vector3 v) =>
            IsFiniteSmall(v.X) && IsFiniteSmall(v.Y) && IsFiniteSmall(v.Z);
        private static bool IsFiniteSmall(float f) => !float.IsNaN(f) && !float.IsInfinity(f) && Math.Abs(f) < 1e7f;

        private static Vector3? Vec3(byte[] d, int at)
        {
            var x = U32(d, at); var y = U32(d, at + 4); var z = U32(d, at + 8);
            if (x == null || y == null || z == null) return null;
            return new Vector3(Int32BitsToSingle((int)x.Value), Int32BitsToSingle((int)y.Value), Int32BitsToSingle((int)z.Value));
        }

        public struct Quantization { public float[] Bias; public uint Axis; public float[] Scale; }

        /// <summary>Quantization header of format-66 vertex data (+0x60 f32x3 bias, +0x6C u32 axis order, +0x70 f32x3 scale).</summary>
        public static Quantization? GetQuantization(byte[] vertex)
        {
            var bias = Vec3(vertex, 96); var axis = U32(vertex, 108); var scale = Vec3(vertex, 112);
            if (bias == null || axis == null || scale == null) return null;
            return new Quantization { Bias = new[] { bias.Value.X, bias.Value.Y, bias.Value.Z }, Axis = axis.Value, Scale = new[] { scale.Value.X, scale.Value.Y, scale.Value.Z } };
        }

        /// <summary><paramref name="count"/> positions stored at <paramref name="at"/> of vertex data in
        /// <paramref name="format"/> 66 (quantization header read from the same data) or 99 (float3).</summary>
        public static Vector3[] DecodePositions(byte[] vertex, uint format, int at, int count)
        {
            int stride;
            if (format == 99) stride = 12;
            else if (format == 66) stride = 8;
            else throw new Rpf9DrawableException($"unsupported position format {format} (handled: 66 quantized, 99 float3)");
            if (at + count * stride > vertex.Length) throw new Rpf9DrawableException($"positions {at:x}+{count}x{stride} overflow the {vertex.Length:x}-byte vertex data");

            if (stride == 12)
            {
                var result = new Vector3[count];
                for (int i = 0; i < count; i++) result[i] = Vec3(vertex, at + i * 12).Value;
                return result;
            }
            if (at < 128) throw new Rpf9DrawableException("quantized positions overlap their origin/scale at +0x60");
            var q = GetQuantization(vertex).Value;
            var outp = new Vector3[count];
            for (int i = 0; i < count; i++)
            {
                ulong word = U64(vertex, at + i * 8).Value;
                ulong[] lanes = {
                    (word >> 8) & 0xFF_FFFF,
                    (((word >> 32) & 0xFFFF) << 8) | (word & 0xFF),
                    word >> 48,
                };
                float[] c = new float[3];
                for (int k = 0; k < 3; k++) c[k] = (float)((double)q.Bias[k] + (double)q.Scale[k] * lanes[k]);
                outp[i] = q.Axis == 0 ? new Vector3(c[2], c[1], c[0]) : q.Axis == 1 ? new Vector3(c[1], c[2], c[0]) : new Vector3(c[0], c[1], c[2]);
            }
            return outp;
        }

        /// <summary>Drawable header check at system offset <paramref name="at"/>. Standalone drawables carry
        /// the page map pointer at +0x08; drawables inside a dictionary have zero there.</summary>
        private static bool HeaderAt(byte[] sys, int at, bool standalone)
        {
            bool Ptr(int off) { var p = U64(sys, at + off); return p.HasValue && SystemPtr(p.Value); }
            if (sys.Length < at + HEADER) return false;
            if (U64(sys, at) != 0) return false;
            if (!Ptr(16) || !Ptr(80) || !Ptr(168)) return false;
            bool ptr8 = Ptr(8);
            if (standalone != ptr8) return false;
            if (!standalone && U64(sys, at + 8) != 0) return false;
            foreach (var off in new[] { 88, 96, 104 })
                if (!(U64(sys, at + off) == 0 || Ptr(off))) return false;
            var min = Vec3(sys, at + 48);
            var max = Vec3(sys, at + 64);
            if (min == null || max == null) return false;
            var radiusWord = U32(sys, at + 44);
            if (radiusWord == null) return false;
            float radius = Int32BitsToSingle((int)radiusWord.Value);
            if (!Finite(min.Value) || !Finite(max.Value)) return false;
            if (!(min.Value.X <= max.Value.X && min.Value.Y <= max.Value.Y && min.Value.Z <= max.Value.Z)) return false;
            return radius >= 0.0f && radius < 1e6f;
        }

        public static bool LooksLike(byte[] sys) => HeaderAt(sys, 0, true);

        /// <summary>System offsets of the drawables of a drawable dictionary, in table order. Null if not a dictionary.</summary>
        public static List<int> Dictionary(byte[] sys)
        {
            var withHashes = DictionaryWithHashes(sys);
            if (withHashes == null) return null;
            var result = new List<int>();
            foreach (var (hash, off) in withHashes) result.Add(off);
            return result;
        }

        /// <summary>Same as <see cref="Dictionary"/>, but keeps each member's
        /// own u32 joaat name-hash (the dictionary's own hash table, +0x20 in
        /// the doc's byte layout -- "hashes are u32 joaat of each drawable
        /// name without its .#dr suffix, sorted ascending") alongside its
        /// header offset, instead of discarding it. This is the hash
        /// population a world archetype's model-name hash should be checked
        /// against -- not a TOC entry's own NameHash, which only identifies
        /// the dictionary's container file, never an individual member.</summary>
        public static List<(uint Hash, int Offset)> DictionaryWithHashes(byte[] sys)
        {
            (int off, int n)? ListAt(int at)
            {
                var p = U64(sys, at); var n16 = U16(sys, at + 8);
                if (p == null || n16 == null) return null;
                if (!SystemPtr(p.Value)) return null;
                int cnt = n16.Value;
                if (cnt < 1 || cnt > 4096) return null;
                var cap = U16(sys, at + 10);
                if (cap == null || cap.Value != cnt) return null;
                return ((int)(p.Value - VIRTUAL_BASE), cnt);
            }

            if (U64(sys, 0) != 0) return null;
            var p8 = U64(sys, 8);
            if (p8 == null || !SystemPtr(p8.Value)) return null;
            if (U64(sys, 16) != 0) return null;
            var hashesList = ListAt(32);
            var valuesList = ListAt(48);
            if (hashesList == null || valuesList == null) return null;
            var (hashes, n) = hashesList.Value;
            var (values, m) = valuesList.Value;
            if (n != m) return null;
            if (hashes + n * 4 > sys.Length) return null;

            var result = new List<(uint, int)>();
            for (int i = 0; i < n; i++)
            {
                var p = U64(sys, values + i * 8);
                if (p == null || !SystemPtr(p.Value)) return null;
                int at = (int)(p.Value - VIRTUAL_BASE);
                if (!HeaderAt(sys, at, false)) return null;
                var h = U32(sys, hashes + i * 4);
                if (h == null) return null;
                result.Add((h.Value, at));
            }
            return result;
        }

        /// <summary>System and graphics page counts from the page map that +0x08 points to.</summary>
        public static (byte System, byte Graphics)? PageCounts(byte[] sys)
        {
            var p = U64(sys, 8);
            if (p == null || !SystemPtr(p.Value)) return null;
            int at = (int)(p.Value - VIRTUAL_BASE);
            if (at + 10 > sys.Length) return null;
            return (sys[at + 8], sys[at + 9]);
        }

        /// <summary>Finds how many leading blocks (of <paramref name="blocks"/>,
        /// each one independently-inflated chunk) belong to the system
        /// segment, the rest being graphics. NOT a declared-page-count split:
        /// ported faithfully from SixNG's `resource.rs::read_sys`, the real
        /// function its own working model/map viewer (sixng-gui) uses. Two
        /// phases: (1) extend while shorter than the page-map pointer's own
        /// *offset* value (not the page map's declared page count -- a
        /// materially different threshold than every earlier attempt this
        /// session tried); (2) keep extending further while 8-aligned,
        /// 4-byte-aligned-value system pointers inside the confirmed region
        /// densely target the next block (threshold `max(2, nextLen/65536)`),
        /// or the next block starts exactly where a pointer lands and is
        /// small (&lt;=1MB) -- this second case exists specifically for
        /// collision geometry whose vertex array sits in a tiny trailing
        /// block only its own vertex pointer reaches.</summary>
        public static int FindSysBlockCount(List<byte[]> blocks)
        {
            if (blocks.Count == 0) return 0;
            var sys = new List<byte>(blocks[0]);
            int n = 1;

            var pm = U64(sys.ToArray(), 8);
            if (pm.HasValue && SystemPtr(pm.Value))
            {
                long need = (long)(pm.Value - VIRTUAL_BASE) + 8;
                while (sys.Count < need && n < blocks.Count)
                {
                    sys.AddRange(blocks[n]);
                    n++;
                }
            }

            while (n < blocks.Count)
            {
                int len = sys.Count;
                int next = blocks[n].Length;
                var sysArr = sys.ToArray();
                int targetCount = 0;
                bool exactStart = false;
                bool anyAlign = Environment.GetEnvironmentVariable("RPF9_SYS_ANY_ALIGN") == "1";
                for (int o = 0; o + 8 <= sysArr.Length; o += 8)
                {
                    ulong p = BitConverter.ToUInt64(sysArr, o);
                    if ((p >> 28) != 5) continue;
                    if ((p & 3) != 0 && !anyAlign) continue;
                    long target = (long)(p & 0x0FFF_FFFF);
                    if (target >= len && target < len + next)
                    {
                        targetCount++;
                        if (target == len) exactStart = true;
                    }
                }
                if (Environment.GetEnvironmentVariable("RPF9_DEBUG_SYS") == "1")
                    Console.Error.WriteLine($"FindSysBlockCount: len={len} next={next} targetCount={targetCount} exactStart={exactStart} threshold={Math.Max(2, next / 65536)}");
                if (next <= 1 << 20 && exactStart) { /* counts regardless of density */ }
                else if (targetCount < Math.Max(2, next / 65536)) break;

                sys.AddRange(blocks[n]);
                n++;
            }
            return n;
        }

        /// <summary>The embedded names (header +0xA8) of a drawable, or of each drawable of a drawable
        /// dictionary, from its entry content; empty for anything else.</summary>
        public static List<string> Labels(byte[] sys)
        {
            List<int> members = Dictionary(sys);
            if (members == null)
            {
                if (LooksLike(sys)) members = new List<int> { 0 };
                else return new List<string>();
            }
            var r = new Res(sys, Array.Empty<byte>());
            var result = new List<string>();
            foreach (var at in members)
            {
                try { result.Add(r.Name(at + 168)); } catch { }
            }
            return result;
        }

        /// <summary>Decodes a drawable, or every drawable of a drawable dictionary (merged), from the
        /// inflated blocks of its entry: system blocks first, then graphics. The page map's declared
        /// system block count is tried first, then every other boundary.</summary>
        public static Rpf9DrawableModel ParseBlocks(List<byte[]> blocks, int lod)
        {
            if (blocks.Count == 0) throw new Rpf9DrawableException("empty entry");
            byte[] first = blocks[0];
            byte[] all = Concat(blocks);
            if (!LooksLike(first) && Dictionary(all) == null)
            {
                string what = "";
                if (first.Length >= 0x14 && Encoding.ASCII.GetString(first, 0x10, 4) == "0DRP")
                    what = $" (0DRP v{first[0x14]:x} metadata resource)";
                else
                {
                    var pc = PageCounts(all);
                    if (pc.HasValue && pc.Value.Graphics == 0)
                        what = $" (paged resource with {pc.Value.System} system and no graphics pages)";
                }
                throw new Rpf9DrawableException($"not a drawable or drawable dictionary{what}; fragments are not supported yet");
            }
            if (blocks.Count < 2) throw new Rpf9DrawableException("drawable entry is a single block, so its system/graphics split is unknown");

            int? realSplit = null;
            try
            {
                int rs = FindSysBlockCount(blocks);
                if (rs >= 1 && rs < blocks.Count) realSplit = rs;
            }
            catch { }

            int? declared = null;
            var pcAll = PageCounts(all);
            if (pcAll.HasValue && pcAll.Value.System >= 1 && pcAll.Value.System < blocks.Count) declared = pcAll.Value.System;

            var splitsToTry = new List<int>();
            if (realSplit.HasValue) splitsToTry.Add(realSplit.Value);
            if (declared.HasValue && declared != realSplit) splitsToTry.Add(declared.Value);
            for (int s = 1; s < blocks.Count; s++) if (s != declared && s != realSplit) splitsToTry.Add(s);
            // Some real resources have no separate graphics chunk at all --
            // every block is system data (SixNG's resource.rs::read_sys notes
            // "some resources have a small second sys stream"). Try that too.
            if (declared != blocks.Count) splitsToTry.Add(blocks.Count);

            var splitErrors = new List<string>();
            foreach (var split in splitsToTry)
            {
                byte[] sys = Concat(blocks.Take(split).ToList());
                byte[] gfx = Concat(blocks.Skip(split).ToList());
                try
                {
                    var members = Dictionary(sys);
                    Rpf9DrawableModel result = members != null ? ParseDictionary(sys, gfx, members, lod) : Parse(sys, gfx, lod);
                    return result;
                }
                catch (Exception e)
                {
                    splitErrors.Add($"split={split}: {e.Message}");
                }
            }
            throw new Rpf9DrawableException("no split of " + blocks.Count + " blocks decoded: " + string.Join(" | ", splitErrors));
        }

        // Stepped rather than one big read, so the common case (a few KB
        // short) doesn't pull megabytes off disk for every resource -- but
        // the last step must reach Rpf9Content.ExtendTail's own real ceiling
        // (16 MiB), not stop short of it on a separate, arbitrary guess (a
        // real failure this session: capped at 1 MiB, then re-capped at
        // 8 MiB, while a real resource needed ~2 MiB -- fixed by matching
        // the actual underlying limit instead of picking another number).
        private static readonly int[] TailExtensionTries = { 8192, 16384, 32768, 65536, 131072, 262144, 524288, 1048576, 2097152, 4194304, 8388608, 16 * 1024 * 1024 };

        /// <summary>Same as <see cref="ParseBlocks"/>, but tries the real layout
        /// first (see this file's header comment): graphics = the second decoded
        /// chunk alone (or the second and third concatenated, if that alone falls
        /// short), system = the first chunk extended with extra raw file bytes
        /// via <see cref="Rpf9Content.ExtendTail"/> as needed. Falls back to
        /// <see cref="ParseBlocks"/>'s contiguous-split search if this real
        /// layout doesn't decode (e.g. resources this session hasn't seen the
        /// shape of yet). Needs real file access because the extension can
        /// reach past the entry's own declared Stored span.</summary>
        public static Rpf9DrawableModel ParseBlocksWithTail(List<byte[]> blocks, int lod, Stream fs, long entryAbsoluteStart, int entryDataStart, int consumedBytes)
        {
            return ResolveSysGfxWithTail(blocks, lod, fs, entryAbsoluteStart, entryDataStart, consumedBytes, out _, out _);
        }

        /// <summary>Same sys/graphics-split + tail-extension search as <see cref="ParseBlocksWithTail"/>,
        /// but also hands back the exact (sys, gfx) byte arrays that successfully decoded -- needed by
        /// research helpers (<see cref="DumpVertexSemantics"/>) that want to inspect the real resource
        /// bytes behind an already-working decode, e.g. to find a skinned mesh's blend-weight/index
        /// semantic by elimination against the already-known ones.</summary>
        public static Rpf9DrawableModel ResolveSysGfxWithTail(List<byte[]> blocks, int lod, Stream fs, long entryAbsoluteStart, int entryDataStart, int consumedBytes, out byte[] sysUsed, out byte[] gfxUsed)
        {
            if (blocks.Count >= 2)
            {
                var gfxCandidates = new List<byte[]> { blocks[1] };
                if (blocks.Count >= 3) gfxCandidates.Add(Concat(new List<byte[]> { blocks[1], blocks[2] }));

                foreach (var gfx in gfxCandidates)
                {
                    byte[] sysTry = blocks[0];
                    try
                    {
                        var m = ParseBlocks(new List<byte[]> { sysTry, gfx }, lod);
                        sysUsed = sysTry; gfxUsed = gfx;
                        return m;
                    }
                    catch (Rpf9DrawableException) { /* try extending sys below */ }

                    foreach (var need in TailExtensionTries)
                    {
                        if (need <= sysTry.Length) continue;
                        byte[] extended;
                        try { extended = Rpf9Content.ExtendTail(fs, entryAbsoluteStart, entryDataStart, consumedBytes, blocks[0], need); }
                        catch { continue; }
                        if (extended.Length <= sysTry.Length) continue; // no more bytes available; further tries would repeat this one
                        sysTry = extended;
                        try
                        {
                            var m = ParseBlocks(new List<byte[]> { sysTry, gfx }, lod);
                            sysUsed = sysTry; gfxUsed = gfx;
                            return m;
                        }
                        catch (Rpf9DrawableException) { /* keep extending, or try the next gfx candidate */ }
                    }
                }
            }
            var fallback = ParseBlocks(blocks, lod);
            sysUsed = blocks.Count > 0 ? blocks[0] : Array.Empty<byte>();
            gfxUsed = blocks.Count > 1 ? blocks[1] : Array.Empty<byte>();
            return fallback;
        }

        private static byte[] Concat(List<byte[]> blocks)
        {
            int total = blocks.Sum(b => b.Length);
            var outp = new byte[total];
            int pos = 0;
            foreach (var b in blocks) { Array.Copy(b, 0, outp, pos, b.Length); pos += b.Length; }
            return outp;
        }

        private static Rpf9DrawableModel ParseDictionary(byte[] sys, byte[] gfx, List<int> members, int lod)
        {
            var parts = new List<Rpf9DrawableModel>();
            var errors = new List<string>();
            for (int i = 0; i < members.Count; i++)
            {
                try
                {
                    var d = ParseAt(sys, gfx, members[i], lod);
                    string prefix = new string(d.Name.Select(c => (char.IsLetterOrDigit(c) && c < 128) || "_.#-".IndexOf(c) >= 0 ? c : '_').ToArray());
                    foreach (var m in d.Meshes) m.Name = $"{prefix}/{m.Name}";
                    foreach (var mat in d.Materials) mat.Name = $"{prefix}/{mat.Name}";
                    d.Skipped = d.Skipped.Select(s => $"{prefix}/{s}").ToList();
                    parts.Add(d);
                }
                catch (Exception e)
                {
                    errors.Add($"drawable {i}: {e.Message}");
                }
            }
            var merged = Merge($"drawable dictionary ({members.Count} drawables)", parts);
            if (merged.Meshes.Count == 0) throw new Rpf9DrawableException($"no decodable drawable in the dictionary: {string.Join("; ", errors)}");
            merged.Skipped.AddRange(errors);
            return merged;
        }

        /// <summary>Several drawables as one scene: meshes, materials and skip notes concatenated, material indices rebased.</summary>
        public static Rpf9DrawableModel Merge(string name, List<Rpf9DrawableModel> parts)
        {
            var result = new Rpf9DrawableModel { Name = name, Lod = parts.Count > 0 ? parts[0].Lod : 0 };
            foreach (var d in parts)
            {
                int baseIdx = result.Materials.Count;
                foreach (var m in d.Meshes)
                {
                    if (m.Material.HasValue) m.Material = baseIdx + m.Material.Value;
                    result.Meshes.Add(m);
                }
                result.Materials.AddRange(d.Materials);
                result.Skipped.AddRange(d.Skipped);
            }
            return result;
        }

        /// <summary>Decodes one LOD of a standalone drawable given its system and graphics segments.</summary>
        public static Rpf9DrawableModel Parse(byte[] sys, byte[] gfx, int lod)
        {
            if (!LooksLike(sys)) throw new Rpf9DrawableException("not a standalone drawable header");
            return ParseAt(sys, gfx, 0, lod);
        }

        /// <summary>Header +0x70, f32x4: the drawable's own 4 LOD-distance thresholds (forge9's doc:
        /// "+0x70 f32x4 LOD distances", a real sample showing 9998.0 x4 -- not every drawable
        /// actually varies these). Null if the header can't be read at <paramref name="baseOff"/>.</summary>
        public static float[] LodDistances(byte[] sys, int baseOff = 0)
        {
            var vals = new float[LodCount];
            for (int i = 0; i < LodCount; i++)
            {
                var w = U32(sys, baseOff + 0x70 + i * 4);
                if (w == null) return null;
                vals[i] = Int32BitsToSingle((int)w.Value);
            }
            return vals;
        }

        /// <summary>Decodes every LOD a standalone drawable actually has (not just LOD0), plus its
        /// own 4 LOD-distance thresholds. A missing LOD slot (header's LOD pointer is 0) is skipped,
        /// not an error -- forge9's doc shows real drawables with as few as 1 of the 4 slots used.</summary>
        public static Rpf9DrawableLods ParseAllLods(byte[] sys, byte[] gfx)
        {
            if (!LooksLike(sys)) throw new Rpf9DrawableException("not a standalone drawable header");
            return ParseAllLodsAt(sys, gfx, 0);
        }

        private static Rpf9DrawableLods ParseAllLodsAt(byte[] sys, byte[] gfx, int baseOff)
        {
            var result = new Rpf9DrawableLods { LodDistances = LodDistances(sys, baseOff) };
            for (int lod = 0; lod < LodCount; lod++)
            {
                try
                {
                    var model = ParseAt(sys, gfx, baseOff, lod);
                    result.Models[lod] = model;
                    result.Name = model.Name;
                }
                catch (Rpf9DrawableException e) when (e.Message.StartsWith("drawable has no LOD"))
                {
                    // Not every drawable uses all 4 slots -- expected, not a failure.
                }
                catch (Exception e)
                {
                    result.Skipped.Add($"LOD {lod}: {e.Message}");
                }
            }
            if (result.Models.Count == 0) throw new Rpf9DrawableException($"no decodable LOD: {string.Join("; ", result.Skipped)}");
            return result;
        }

        /// <summary>Same as <see cref="ParseAllLods"/>, from the inflated blocks of a drawable's entry
        /// (see <see cref="ParseBlocks"/> for the system/graphics split logic this reuses).</summary>
        public static Rpf9DrawableLods ParseBlocksAllLods(List<byte[]> blocks)
        {
            if (blocks.Count == 0) throw new Rpf9DrawableException("empty entry");
            byte[] first = blocks[0];
            byte[] all = Concat(blocks);
            if (!LooksLike(first) && Dictionary(all) == null)
                throw new Rpf9DrawableException("not a standalone drawable (dictionaries: call ParseAllLods per member; use ParseBlocks's own detection for the fragment/metadata diagnostics)");
            if (blocks.Count < 2) throw new Rpf9DrawableException("drawable entry is a single block, so its system/graphics split is unknown");

            int? declared = null;
            var pcAll = PageCounts(all);
            if (pcAll.HasValue && pcAll.Value.System >= 1 && pcAll.Value.System < blocks.Count) declared = pcAll.Value.System;
            var splitsToTry = new List<int>();
            if (declared.HasValue) splitsToTry.Add(declared.Value);
            for (int s = 1; s < blocks.Count; s++) if (s != declared) splitsToTry.Add(s);
            // Some real resources have no separate graphics chunk at all --
            // every block is system data (SixNG's resource.rs::read_sys notes
            // "some resources have a small second sys stream"). Try that too.
            if (declared != blocks.Count) splitsToTry.Add(blocks.Count);

            Exception firstError = null;
            foreach (var split in splitsToTry)
            {
                byte[] sys = Concat(blocks.Take(split).ToList());
                byte[] gfx = Concat(blocks.Skip(split).ToList());
                try { return ParseAllLods(sys, gfx); }
                catch (Exception e) { if (firstError == null) firstError = e; }
            }
            throw firstError;
        }

        /// <summary>Picks a LOD index for <paramref name="distance"/> given a drawable's own 4
        /// LOD-distance thresholds (ascending: threshold[i] is the distance up to which LOD i is
        /// used). Simple threshold picker, not a curve -- forge9's doc notes real drawables where
        /// all 4 thresholds are identical, so a fancier scheme wouldn't be using real data anyway.
        /// Returns the lowest-detail LOD actually available if <paramref name="distance"/> exceeds
        /// every threshold, or -1 (cull) if <paramref name="distance"/> exceeds <paramref name="cullDistance"/>.</summary>
        public static int SelectLod(float distance, float[] lodDistances, Dictionary<int, Rpf9DrawableModel> available, float cullDistance = float.MaxValue)
        {
            if (distance > cullDistance) return -1;
            int best = -1;
            if (lodDistances != null)
            {
                for (int i = 0; i < lodDistances.Length; i++)
                {
                    if (!available.ContainsKey(i)) continue;
                    if (distance <= lodDistances[i]) return i;
                    best = i; // furthest-out LOD seen so far that still has a threshold
                }
            }
            if (best >= 0) return best;
            // No threshold matched (or none supplied) -- fall back to the lowest-detail LOD we have.
            return available.Count > 0 ? available.Keys.Max() : -1;
        }

        /// <summary>Research helper (ped/skeleton decode): dumps every declared vertex semantic slot
        /// (0..51, matching the span Mesh() already reads size/format from at layout+0xD0/+0x104) for
        /// one geometry, whether or not this file currently understands it -- so a skinned mesh's real
        /// blend-weight/blend-index semantic IDs can be found by elimination against the already-known
        /// ones (4=normal, 24=color, 28/29=uv) rather than guessed.</summary>
        public static List<(int Sem, int DeclaredSize, int DeclaredFormat, int? FoundOffset)> DumpVertexSemantics(byte[] sys, byte[] gfx, int baseOff, int lod, int modelIndex, int geomIndex, out byte[] vertexBytes)
        {
            var r = new Res(sys, gfx);
            int lodField = baseOff + 80 + 8 * lod;
            int group = r.Ptr(lodField, 16);
            int models = r.U16(group + 8);
            int list = r.Ptr(group, models * 8);
            int model = r.Ptr(list + modelIndex * 8, 56);
            int count = r.U16(model + 16);
            int geometries = r.Ptr(model + 8, count * 8);
            int g = r.Ptr(geometries + geomIndex * 8, 160);
            int vb = r.Ptr(g + 8, 80);
            int layout = r.Ptr(vb + 64, 320);
            int len = (int)r.U32(vb + 8) * r.U16(vb + 12);
            byte[] vertex = r.GfxBytes(vb + 24, len);
            vertexBytes = vertex;

            var result = new List<(int, int, int, int?)>();
            for (int sem = 0; sem < 52; sem++)
            {
                byte declaredSize = r.U8(layout + 0xD0 + sem);
                byte declaredFormat = r.U8(layout + 0x104 + sem);
                if (declaredSize == 0 && declaredFormat == 0) continue;
                uint at = r.U32(layout + sem * 4);
                int? found = null;
                for (int i = 0; i < 16; i++)
                {
                    var d = U32(vertex, i * 4);
                    if (d == null) continue;
                    uint dv = d.Value;
                    uint descAt = (dv >> 7) & 0x1FF_FFFC;
                    uint descSize = (dv >> 3) & 60;
                    uint descKind = dv & 15;
                    if (descAt == at) { found = (int)at; break; }
                    if (i == 0) continue; // just for readability; descAt/descSize/descKind kept for a debugger watch
                }
                result.Add((sem, declaredSize, declaredFormat, found));
            }
            return result;
        }

        private static Rpf9DrawableModel ParseAt(byte[] sys, byte[] gfx, int baseOff, int lod)
        {
            if (lod < 0 || lod >= LodCount) throw new Rpf9DrawableException($"LOD {lod} out of range (0..{LodCount})");
            var r = new Res(sys, gfx);
            string name = r.Name(baseOff + 168);
            int lodField = baseOff + 80 + 8 * lod;
            if (r.U64(lodField) == 0) throw new Rpf9DrawableException($"drawable has no LOD {lod}");
            int group = r.Ptr(lodField, 16);
            int models = r.U16(group + 8);
            if (models < 1 || models > 256 || models != r.U16(group + 10)) throw new Rpf9DrawableException($"bad LOD model count {models}");
            int list = r.Ptr(group, models * 8);

            var meshes = new List<Rpf9Mesh>();
            var skipped = new List<string>();
            List<Rpf9Material> materials;
            try { materials = r.Shaders(baseOff + 16); }
            catch (Exception e) { skipped.Add($"shader group: {e.Message}"); materials = new List<Rpf9Material>(); }

            for (int mi = 0; mi < models; mi++)
            {
                int model = r.Ptr(list + mi * 8, 56);
                int count = r.U16(model + 16);
                if (count < 1 || count > 1024 || count != r.U16(model + 18)) throw new Rpf9DrawableException($"model {mi}: bad geometry count {count}");
                int geometries = r.Ptr(model + 8, count * 8);
                int? shaderIx = r.U64(model + 32) == 0 ? (int?)null : r.Ptr(model + 32, count * 2);
                uint[] bonePalette = r.BonePalette(model);
                for (int gi = 0; gi < count; gi++)
                {
                    string geomName = $"model_{mi}_geometry_{gi}";
                    try
                    {
                        int g = r.Ptr(geometries + gi * 8, 160);
                        var m = r.Mesh(g, geomName, bonePalette);
                        if (shaderIx.HasValue)
                        {
                            int idx = r.U16(shaderIx.Value + gi * 2);
                            m.Material = idx < materials.Count ? idx : (int?)null;
                        }
                        meshes.Add(m);
                    }
                    catch (Exception e)
                    {
                        skipped.Add($"{geomName}: {e.Message}");
                    }
                }
            }
            if (meshes.Count == 0) throw new Rpf9DrawableException($"no decodable geometry in LOD {lod}: {string.Join("; ", skipped)}");
            return new Rpf9DrawableModel { Name = name, Lod = lod, Meshes = meshes, Materials = materials, Skipped = skipped };
        }

        private class Res
        {
            public readonly byte[] Sys, Gfx;
            public Res(byte[] sys, byte[] gfx) { Sys = sys; Gfx = gfx; }

            public byte U8(int at)
            {
                if (at < 0 || at >= Sys.Length) throw new Rpf9DrawableException($"system read at {at:x} out of bounds");
                return Sys[at];
            }
            public ushort U16(int at)
            {
                var v = Rpf9Drawable.U16(Sys, at);
                if (v == null) throw new Rpf9DrawableException($"system read at {at:x} out of bounds");
                return v.Value;
            }
            public uint U32(int at)
            {
                var v = Rpf9Drawable.U32(Sys, at);
                if (v == null) throw new Rpf9DrawableException($"system read at {at:x} out of bounds");
                return v.Value;
            }
            public ulong U64(int at)
            {
                var v = Rpf9Drawable.U64(Sys, at);
                if (v == null) throw new Rpf9DrawableException($"system read at {at:x} out of bounds");
                return v.Value;
            }

            /// <summary>System offset of the <paramref name="size"/>-byte object the pointer at <paramref name="at"/> refers to.</summary>
            public int Ptr(int at, int size)
            {
                ulong p = U64(at);
                if (p < VIRTUAL_BASE) throw new Rpf9DrawableException($"system pointer {p:x} at {at:x} (+{size:x}) out of range");
                ulong off = p - VIRTUAL_BASE;
                if (off + (ulong)size > (ulong)Sys.Length) throw new Rpf9DrawableException($"system pointer {p:x} at {at:x} (+{size:x}) out of range");
                return (int)off;
            }

            /// <summary>The <paramref name="size"/> graphics bytes the pointer at <paramref name="at"/> refers to.</summary>
            public byte[] GfxBytes(int at, int size)
            {
                ulong p = U64(at);
                if (p < PHYSICAL_BASE) throw new Rpf9DrawableException($"graphics pointer {p:x} at {at:x} (+{size:x}) out of range");
                ulong off = p - PHYSICAL_BASE;
                if (off + (ulong)size > (ulong)Gfx.Length) throw new Rpf9DrawableException($"graphics pointer {p:x} at {at:x} (+{size:x}) out of range");
                var result = new byte[size];
                Array.Copy(Gfx, (long)off, result, 0, size);
                return result;
            }

            public string Name(int at)
            {
                int s = Ptr(at, 1);
                int end = -1;
                int maxLen = Math.Min(Sys.Length - s, 256);
                for (int i = 0; i < maxLen; i++) if (Sys[s + i] == 0) { end = i; break; }
                if (end < 0) throw new Rpf9DrawableException("unterminated drawable name");
                return Encoding.ASCII.GetString(Sys, s, end);
            }

            /// <summary>Skinning palette of a model record: a sorted-ascending array
            /// of u32 joaat bone-name hashes. SixNG's model_palette documents this
            /// at model+0x0C (count)/model+0x20 (pointer), credited there, but this
            /// GTA6 build's model struct is shifted +8 bytes from SixNG's generic
            /// description relative to this file's own already-proven geometry
            /// count/capacity fields (model+0x10/+0x12 here vs SixNG's documented
            /// +0x08/+0x0A) -- applying the same +8 shift empirically gives real,
            /// sane, ascending bone-hash arrays. Vehicle models reuse these fields
            /// for something else (the list isn't ascending there), so only an
            /// ascending list is accepted -- null otherwise. A one-bone palette (a
            /// rigid part, e.g. an animal's eyes/tongue on SKEL_Head) is valid and
            /// carries no per-vertex joints.</summary>
            public uint[] BonePalette(int model)
            {
                int n = U16(model + 0x14);
                if (n < 1 || n > 1024) return null;
                int p;
                try { p = Ptr(model + 0x28, 4 * n); }
                catch (Rpf9DrawableException) { return null; }
                var v = new uint[n];
                for (int k = 0; k < n; k++) v[k] = U32(p + 4 * k);
                for (int k = 1; k < n; k++) if (v[k - 1] >= v[k]) return null;
                return v;
            }

            /// <summary>Per-vertex skin joints/weights (semantics 20 and 21, a real
            /// GTA6 ped-skin format confirmed this session and cross-checked against
            /// SixNG's own documented "4 x u32, joint index in the low 12 bits"
            /// encoding -- the packed value's upper 20 bits track a dominant-weight
            /// pattern consistent with a weight, though SixNG's own confirmed
            /// decode is for a separate 4xu8-summing-to-255 stream, not this packed
            /// form, so the weight's exact fixed-point scale here isn't confirmed;
            /// weights are normalized per-vertex instead of trusting a scale.
            /// Indices are palette-local (see <see cref="BonePalette"/>), not
            /// indices into the shared skeleton directly. Null if absent.</summary>
            public (ushort[][] Indices, float[][] Weights) Joints(int layout, int count, byte[] vertex)
            {
                var atOpt = AttributeAnySemanticKind(layout, 20, 16, 3, count, vertex);
                if (atOpt == null) return (null, null);
                int at = atOpt.Value;
                var indices = new ushort[count][];
                var weights = new float[count][];
                for (int i = 0; i < count; i++)
                {
                    var idx = new ushort[4];
                    var wt = new float[4];
                    float sum = 0f;
                    for (int k = 0; k < 4; k++)
                    {
                        uint packed = Rpf9Drawable.U32(vertex, at + i * 16 + k * 4).Value;
                        idx[k] = (ushort)(packed & 0xFFF);
                        float raw = packed >> 12;
                        wt[k] = raw;
                        sum += raw;
                    }
                    if (sum > 0f) for (int k = 0; k < 4; k++) wt[k] /= sum;
                    indices[i] = idx;
                    weights[i] = wt;
                }
                return (indices, weights);
            }

            /// <summary>Same lookup as <see cref="Attribute"/> but without requiring a
            /// specific descriptor "kind" bit pattern -- used where the (semantic,
            /// size, format) tuple has already been confirmed against real data but
            /// the real kind value for peds' skin-joint attribute hasn't been
            /// independently verified, so a wrong assumed kind would silently
            /// reject real data instead of only accepting it.</summary>
            public int? AttributeAnySemanticKind(int layout, int sem, int size, byte format, int count, byte[] vertex)
            {
                byte declaredSize = U8(layout + 0xD0 + sem);
                byte declaredFormat = U8(layout + 0x104 + sem);
                if (!(declaredSize == size && declaredFormat == format)) return null;
                uint at = U32(layout + sem * 4);
                bool described = false;
                for (int i = 0; i < 16; i++)
                {
                    var d = Rpf9Drawable.U32(vertex, i * 4);
                    if (d == null) continue;
                    uint dv = d.Value;
                    if (((dv >> 7) & 0x1FF_FFFC) == at && ((dv >> 3) & 60) == (uint)size) { described = true; break; }
                }
                if (described && at + count * size <= vertex.Length) return (int)at;
                return null;
            }

            public Rpf9Mesh Mesh(int geometry, string name, uint[] bonePalette = null)
            {
                int vb = Ptr(geometry + 8, 80);
                int layout = Ptr(vb + 64, 320);
                uint flags = U32(layout + 0x138);
                int count = (int)(flags >> 10);
                if ((flags & 1) == 0 || count < 1 || count > 1_000_000) throw new Rpf9DrawableException($"bad vertex layout flags {flags:x}");
                int len = (int)U32(vb + 8) * U16(vb + 12);
                byte[] vertex = GfxBytes(vb + 24, len);
                int at = (int)U32(layout);
                byte size = U8(layout + 0xD0);
                byte format = U8(layout + 0x104);
                var descriptorOpt = Rpf9Drawable.U32(vertex, 0);
                if (descriptorOpt == null) throw new Rpf9DrawableException("vertex buffer shorter than its descriptors");
                uint descriptor = descriptorOpt.Value;
                int stride;
                uint posFormat = descriptor & 127;
                if (posFormat == 99) stride = 12;
                else if (posFormat == 66) stride = 8;
                else throw new Rpf9DrawableException($"unsupported position format {posFormat} (handled: 66 quantized, 99 float3)");
                if (!(size == stride && format == (stride == 12 ? 6 : 16)))
                    throw new Rpf9DrawableException($"position format {posFormat} disagrees with layout size {size} / format {format}");
                if (!(at >= 96 && at + count * stride <= len))
                    throw new Rpf9DrawableException($"positions {at:x}+{count}x{stride} overflow the {len:x}-byte vertex buffer");
                Quantization? quant = stride == 8 ? GetQuantization(vertex) : (Quantization?)null;
                if (quant.HasValue)
                {
                    var q = quant.Value;
                    bool okBias = q.Bias.All(IsFiniteSmall), okScale = q.Scale.All(IsFiniteSmall) && q.Scale.All(s => s >= 0.0f);
                    if (q.Axis > 2 || !okBias || !okScale) throw new Rpf9DrawableException("bad quantization origin/scale");
                }
                var positions = DecodePositions(vertex, posFormat, at, count);
                if (!positions.All(Finite)) throw new Rpf9DrawableException("non-finite vertex positions");

                var normals = Normals(layout, count, vertex);
                var uvs = Uvs(layout, UV_SEMANTICS[0], count, vertex);
                var uvs1 = Uvs(layout, UV_SEMANTICS[1], count, vertex);
                int? colorAt = Attribute(layout, COLOR_SEMANTIC, 4, 28, 6, count, vertex);
                byte[][] colors = null;
                if (colorAt.HasValue)
                {
                    colors = new byte[count][];
                    for (int i = 0; i < count; i++)
                        colors[i] = new[] { vertex[colorAt.Value + i * 4], vertex[colorAt.Value + i * 4 + 1], vertex[colorAt.Value + i * 4 + 2], vertex[colorAt.Value + i * 4 + 3] };
                }

                uint[] indices = Indices(geometry, count);
                var (jointIndices, jointWeights) = Joints(layout, count, vertex);

                return new Rpf9Mesh
                {
                    Name = name, Positions = positions, Normals = normals, Uvs = uvs, Uvs1 = uvs1, Colors = colors, Indices = indices,
                    BonePalette = jointIndices != null ? bonePalette : null, JointIndices = jointIndices, JointWeights = jointWeights,
                };
            }

            /// <summary>Shaders of the shader group the pointer at <paramref name="at"/> refers to, with their texture references.</summary>
            public List<Rpf9Material> Shaders(int at)
            {
                int group = Ptr(at, 32);
                int n = U16(group + 24);
                if (n > 256 || n != U16(group + 26)) throw new Rpf9DrawableException($"bad shader count {n}");
                var result = new List<Rpf9Material>();
                if (n == 0) return result;
                int list = Ptr(group + 16, n * 8);
                for (int i = 0; i < n; i++)
                {
                    int shader = Ptr(list + i * 8, 48);
                    int table = Ptr(shader + 32, 8);
                    var textures = new List<Rpf9TextureRef>();
                    int texCount = U8(table + 1);
                    for (int k = 0; k < texCount; k++)
                    {
                        uint param = U32(table + 8 + k * 8);
                        uint slotWord = U32(table + 12 + k * 8);
                        if ((slotWord & ~0xFCu) != 0) throw new Rpf9DrawableException($"shader {i}: texture parameter {param:x8} has slot word {slotWord:x}");
                        int slot = Ptr(shader + 16, (int)slotWord * 2 + 8) + (int)slotWord * 2;
                        if (U64(slot) == 0) continue;
                        int texRef = Ptr(slot, 80);
                        int nameAt = Ptr(texRef + 48, 16);
                        ulong tagged = U64(nameAt);
                        ulong masked = tagged & ~15UL;
                        if (masked < VIRTUAL_BASE) throw new Rpf9DrawableException($"shader {i}: bad texture name pointer {tagged:x}");
                        // Bugfix: bound the offset (ulong domain, against
                        // Sys.Length) BEFORE casting to int, matching this
                        // file's own already-safe Ptr() convention -- the
                        // old code cast first and checked after, which could
                        // let a garbage pointer's wrapped offset silently
                        // pass as a small in-bounds-looking value and read
                        // the wrong bytes as this texture's name/key instead
                        // of being rejected.
                        ulong recOff = masked - VIRTUAL_BASE;
                        if (recOff + 16 > (ulong)Sys.Length) throw new Rpf9DrawableException($"shader {i}: bad texture name pointer {tagged:x}");
                        int rec = (int)recOff;
                        textures.Add(new Rpf9TextureRef { Param = param, NameHash = U32(rec + 8), Key = U64(nameAt + 8) });
                    }
                    uint hash = U32(shader);
                    result.Add(new Rpf9Material { Name = $"shader_{i}_{hash:x8}", Shader = hash, Textures = textures });
                }
                return result;
            }

            /// <summary>Offset of semantic <paramref name="sem"/> when the layout declares (size, format) and a vertex
            /// descriptor of <paramref name="kind"/> (&amp; 15) and size points at the same offset.</summary>
            public int? Attribute(int layout, int sem, int size, byte format, uint kind, int count, byte[] vertex)
            {
                byte declaredSize = U8(layout + 0xD0 + sem);
                byte declaredFormat = U8(layout + 0x104 + sem);
                if (!(declaredSize == size && declaredFormat == format)) return null;
                uint at = U32(layout + sem * 4);
                bool described = false;
                for (int i = 0; i < 16; i++)
                {
                    var d = Rpf9Drawable.U32(vertex, i * 4);
                    if (d == null) continue;
                    uint dv = d.Value;
                    if (((dv >> 7) & 0x1FF_FFFC) == at && ((dv >> 3) & 60) == (uint)size && (dv & 15) == kind) { described = true; break; }
                }
                if (described && at + count * size <= vertex.Length) return (int)at;
                return null;
            }

            /// <summary>Semantic 4 as a 10:10 unorm octahedral unit vector; null when absent or in another encoding.</summary>
            public Vector3[] Normals(int layout, int count, byte[] vertex)
            {
                var atOpt = Attribute(layout, NORMAL_SEMANTIC, 4, 41, 1, count, vertex);
                if (atOpt == null) return null;
                int at = atOpt.Value;
                var result = new Vector3[count];
                for (int i = 0; i < count; i++)
                {
                    uint w = Rpf9Drawable.U32(vertex, at + i * 4).Value;
                    float x = (w & 1023) / 511.5f - 1.0f;
                    float y = ((w >> 10) & 1023) / 511.5f - 1.0f;
                    float z = 1.0f - Math.Abs(x) - Math.Abs(y);
                    if (z < 0.0f)
                    {
                        float nx = CopySign(1.0f - Math.Abs(y), x);
                        float ny = CopySign(1.0f - Math.Abs(x), y);
                        x = nx; y = ny;
                    }
                    float l = (float)Math.Sqrt(x * x + y * y + z * z);
                    result[i] = new Vector3(x / l, y / l, z / l);
                }
                return result;
            }

            private static float CopySign(float mag, float sign) => sign < 0 ? -Math.Abs(mag) : Math.Abs(mag);

            /// <summary>Texcoords of semantic <paramref name="sem"/> as float2 or scaled snorm16x2; null when absent.</summary>
            public Vector2[] Uvs(int layout, int sem, int count, byte[] vertex)
            {
                var snorm = Attribute(layout, sem, 4, 38, 8, count, vertex);
                var floatAt = Attribute(layout, sem, 8, 16, 2, count, vertex);
                int at; bool isFloat; int size;
                if (snorm.HasValue) { at = snorm.Value; isFloat = false; size = 4; }
                else if (floatAt.HasValue) { at = floatAt.Value; isFloat = true; size = 8; }
                else return null;

                float scale = 1.0f;
                if (!isFloat)
                {
                    var scaleWord = Rpf9Drawable.U32(vertex, 124);
                    if (scaleWord == null) return null;
                    float s = Int32BitsToSingle((int)scaleWord.Value);
                    if (!(IsFiniteSmall(s) && s > 0.0f && s <= 1e6f)) return null;
                    scale = s;
                }

                var uv = new Vector2[count];
                for (int i = 0; i < count; i++)
                {
                    int p = at + i * size;
                    float u, v;
                    if (isFloat)
                    {
                        u = Int32BitsToSingle((int)Rpf9Drawable.U32(vertex, p).Value);
                        v = Int32BitsToSingle((int)Rpf9Drawable.U32(vertex, p + 4).Value);
                    }
                    else
                    {
                        short su = unchecked((short)U16(p));
                        short sv = unchecked((short)U16(p + 2));
                        u = Math.Max(su / 32767.0f, -1.0f) * scale;
                        v = Math.Max(sv / 32767.0f, -1.0f) * scale;
                    }
                    if (!IsFiniteSmall(u) || Math.Abs(u) > 1e6f || !IsFiniteSmall(v) || Math.Abs(v) > 1e6f) return null;
                    uv[i] = new Vector2(u, v);
                }
                return uv;
            }

            /// <summary>Triangle list from the clustered (meshlet) index buffer.</summary>
            public uint[] Indices(int geometry, int vertexCount)
            {
                int desc = Ptr(geometry + 64, 16);
                int ib = Ptr(desc, 64);
                if (U16(ib + 12) != 4) throw new Rpf9DrawableException("index buffer stride is not 4");
                int len = (int)U32(ib + 8) * 4;
                if (len < 32) throw new Rpf9DrawableException("index buffer too short");
                byte[] data = GfxBytes(ib + 24, len);
                uint Word(int at)
                {
                    var w = Rpf9Drawable.U32(data, at);
                    if (w == null) throw new Rpf9DrawableException("index data truncated");
                    return w.Value;
                }
                uint head = Word(0);
                bool palette = (head & 0x4000_0000) != 0;
                int clusters = (int)(head & (palette ? 0xFFFFu : 0x7FFF_FFFFu));
                int triangles = (int)Word(4);
                int refs = (int)Word(8);
                uint binding = U32(desc + 12);
                if (!(clusters >= 1 && clusters <= 2048 && triangles > 0 && refs > 0
                    && clusters == U16(desc + 8)
                    && triangles == (U16(desc + 10) | (int)((binding & 127) << 16))
                    && refs == (int)((binding >> 8) & 0x7F_FFFF)))
                    throw new Rpf9DrawableException($"index header ({clusters} clusters, {triangles} triangles, {refs} refs) disagrees with its descriptor");
                int refSize = (head & 0x8000_0000) != 0 ? 2 : 4;
                int triAt = 12 + clusters * 16;
                int refsAt = triAt + triangles * 4;
                if (refsAt + refs * refSize > len) throw new Rpf9DrawableException($"cluster tables overflow the {len:x}-byte index buffer");

                var table = new uint[refs];
                for (int i = 0; i < refs; i++)
                    table[i] = refSize == 2 ? Rpf9Drawable.U16(data, refsAt + i * 2).Value : Rpf9Drawable.U32(data, refsAt + i * 4).Value;
                foreach (var v in table) if (v >= (uint)vertexCount) throw new Rpf9DrawableException($"vertex reference past {vertexCount} vertices");

                var outp = new List<uint>(triangles * 3);
                int refNext = 0, triNext = 0;
                for (int cluster = 0; cluster < clusters; cluster++)
                {
                    uint packed = Word(12 + cluster * 16);
                    uint offsets = Word(16 + cluster * 16);
                    int verts = (int)(packed & 127) + 1;
                    int tris = (int)((packed >> 7) & 127) + 1;
                    int vstart = (int)((offsets & 0xFFFF) | (((packed >> 14) & 1) << 16));
                    int tstart = (int)((offsets >> 16) | (((packed >> 15) & 1) << 16));
                    if (!(vstart == refNext && tstart == triNext && vstart + verts <= refs && tstart + tris <= triangles))
                        throw new Rpf9DrawableException($"cluster {cluster} ranges are not contiguous");
                    for (int t = tstart; t < tstart + tris; t++)
                    {
                        uint w = Word(triAt + t * 4);
                        int taggedCluster = (int)(w >> 21);
                        if (taggedCluster != cluster) throw new Rpf9DrawableException($"triangle {t} tagged for cluster {taggedCluster} not {cluster}");
                        for (int corner = 0; corner < 3; corner++)
                        {
                            int local = (int)((w >> (corner * 7)) & 127);
                            if (local >= verts) throw new Rpf9DrawableException($"triangle {t} corner past its cluster's {verts} vertices");
                            outp.Add(table[vstart + local]);
                        }
                    }
                    refNext += verts; triNext += tris;
                }
                if (!(refNext == refs && triNext == triangles)) throw new Rpf9DrawableException("clusters do not cover the index tables");
                return outp.ToArray();
            }
        }
    }
}
