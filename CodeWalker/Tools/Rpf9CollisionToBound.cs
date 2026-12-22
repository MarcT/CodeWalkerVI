using CodeWalker.GameFiles;
using SharpDX;
using System;
using System.Collections.Generic;
using System.Linq;

namespace CodeWalker
{
    /// <summary>Builds a real, in-memory <see cref="YbnFile"/> (GTA5's collision-bound
    /// object graph) out of a decoded RPF9 <see cref="Rpf9Collision"/>, so the existing
    /// real D3D11 <c>ModelForm</c>/<c>Renderer.RenderCollisionMesh</c> pipeline can render
    /// it solid-shaded exactly like a real .ybn -- instead of building a second renderer
    /// from scratch for RPF9 content. Not a file format converter: nothing here is ever
    /// serialized back to bytes, it only has to satisfy what the renderer actually reads
    /// at runtime (see RenderableBoundGeometry.Init(BoundGeometry) and
    /// Renderer.RenderCollisionMesh for exactly which fields those are).
    ///
    /// Scope for this first cut: triangle mesh only, one BoundGeometry child per RPF9
    /// material group (collision.ByMaterial). RPF9's simple-shape primitives
    /// (collision.Primitives -- spheres/capsules/boxes) are NOT converted yet: GTA5's
    /// primitive polygon types (BoundPolygonSphere/Capsule/Box) encode their shape as
    /// special entries threaded through the same Vertices/indices arrays as the triangle
    /// mesh, which is a real, separate piece of work -- left as plain wireframe-only
    /// (unconverted) for now rather than guessed at.</summary>
    public static class Rpf9CollisionToBound
    {
        /// <summary>GTA5 vertex indices are packed into a ushort with the top bit used as
        /// a flag (see BoundPolygonTriangle.vertIndex1/2/3), leaving 15 bits -- 32767
        /// vertices -- per BoundGeometry. A material group bigger than that can't be
        /// expressed as a single BoundGeometry; skipped rather than corrupted.</summary>
        private const int MaxVertsPerGeometry = 32767;

        /// <summary>Rpf9Bounds.IsBound is a content heuristic, not a guarantee -- a
        /// false-positive match on non-bound data could hand us a huge or
        /// degenerate "mesh". A bad GPU buffer size/content is a native-level
        /// failure (access violation / driver crash) a managed try/catch can't
        /// stop, so the only real defense is rejecting implausible data before
        /// it ever reaches Renderer/Load. No real GTA6 bound is anywhere near
        /// this many triangles.</summary>
        private const int MaxTotalTriangles = 2_000_000;

        public static YbnFile Build(Rpf9Collision collision, string name)
        {
            int totalTris = 0;
            foreach (var m in collision.ByMaterial.Values) totalTris += m.Indices.Count / 3;
            if (totalTris > MaxTotalTriangles)
            {
                throw new InvalidOperationException($"collision mesh looks implausible ({totalTris} triangles) -- probably a false-positive bound match, not rendering it");
            }

            var geoms = new List<Bounds>();
            var allMin = new Vector3(float.MaxValue);
            var allMax = new Vector3(float.MinValue);
            bool any = false;

            foreach (var mat in collision.ByMaterial.Values)
            {
                if (mat.Positions == null || mat.Positions.Count == 0) continue;

                // A material group bigger than MaxVertsPerGeometry (eg. one big terrain
                // mesh under a single surface-material id -- common) can't be expressed as
                // a single BoundGeometry; greedily pack its triangles into as many chunks
                // as needed instead of dropping the whole group (dropping emptied out every
                // real-world large mesh, rendering nothing -- this is what that bug was).
                var chunkVerts = new List<Vector3>();
                var chunkPolys = new List<BoundPolygon>();
                var remap = new Dictionary<uint, int>(); // original mat.Positions index -> chunk-local index

                void FlushChunk()
                {
                    if (chunkPolys.Count == 0) return;
                    var verts = chunkVerts.ToArray();
                    var min = new Vector3(float.MaxValue);
                    var max = new Vector3(float.MinValue);
                    foreach (var v0 in verts)
                    {
                        var v = v0;
                        Vector3.Min(ref min, ref v, out min);
                        Vector3.Max(ref max, ref v, out max);
                    }
                    allMin = Vector3.Min(allMin, min);
                    allMax = Vector3.Max(allMax, max);
                    any = true;

                    geoms.Add(new BoundGeometry
                    {
                        Type = BoundsType.Geometry,
                        Vertices = verts,
                        Polygons = chunkPolys.ToArray(),
                        CenterGeom = Vector3.Zero, // verts are already in the bound's own local space
                        BoxMin = min,
                        BoxMax = max,
                        BoxCenter = (min + max) * 0.5f,
                        // Transform/TransformInv default to Identity, which is correct here:
                        // every RPF9 material group already shares one coordinate space (see
                        // the wireframe viewer, which draws them all untransformed together).
                    });

                    chunkVerts = new List<Vector3>();
                    chunkPolys = new List<BoundPolygon>();
                    remap.Clear();
                }

                int ChunkIndexFor(uint origIndex)
                {
                    if (remap.TryGetValue(origIndex, out int ci)) return ci;
                    ci = chunkVerts.Count;
                    chunkVerts.Add(mat.Positions[(int)origIndex]);
                    remap[origIndex] = ci;
                    return ci;
                }

                int triCount = mat.Indices.Count / 3;
                for (int i = 0; i < triCount; i++)
                {
                    uint i0 = mat.Indices[i * 3], i1 = mat.Indices[i * 3 + 1], i2 = mat.Indices[i * 3 + 2];
                    var p0 = mat.Positions[(int)i0]; var p1 = mat.Positions[(int)i1]; var p2 = mat.Positions[(int)i2];
                    if (!IsFinite(p0) || !IsFinite(p1) || !IsFinite(p2)) continue; // corrupt/garbage floats -- don't hand NaN/Inf to the GPU

                    // How many NEW chunk vertices would this triangle add? If it would push
                    // the chunk over the limit, flush first and start a fresh chunk (whose
                    // remap is now empty, so this triangle's verts are "new" again below).
                    int newCount = 0;
                    if (!remap.ContainsKey(i0)) newCount++;
                    if (!remap.ContainsKey(i1)) newCount++;
                    if (!remap.ContainsKey(i2)) newCount++;
                    if (chunkVerts.Count + newCount > MaxVertsPerGeometry) FlushChunk();

                    chunkPolys.Add(new BoundPolygonTriangle
                    {
                        Type = BoundPolygonType.Triangle,
                        vertIndex1 = ChunkIndexFor(i0),
                        vertIndex2 = ChunkIndexFor(i1),
                        vertIndex3 = ChunkIndexFor(i2),
                        // MaterialCustom (set via the Material property) short-circuits
                        // the normal Owner/Index-based material lookup entirely -- there's
                        // no real per-material-group RPF9->GTA5 material type mapping yet,
                        // so every triangle just gets the same placeholder (Type 0, which
                        // GetMaterialColour falls back to a plain light grey for).
                        Material = default
                    });
                }
                FlushChunk();
            }

            var composite = new BoundComposite
            {
                Type = BoundsType.Composite,
                Children = new ResourcePointerArray64<Bounds> { data_items = geoms.ToArray() },
            };

            if (any)
            {
                var center = (allMin + allMax) * 0.5f;
                float radius = 0f;
                foreach (var g in geoms)
                {
                    if (g is BoundGeometry bg && bg.Vertices != null)
                    {
                        foreach (var v in bg.Vertices)
                            radius = Math.Max(radius, Vector3.Distance(v, center));
                    }
                }
                composite.SphereCenter = center;
                composite.SphereRadius = Math.Max(0.1f, radius);
                composite.BoxMin = allMin;
                composite.BoxMax = allMax;
                composite.BoxCenter = center;
            }

            var ybn = new YbnFile { Bounds = composite, Name = name };
            composite.OwnerName = name;
            ybn.Loaded = true;
            return ybn;
        }

        private static bool IsFinite(Vector3 v) =>
            !float.IsNaN(v.X) && !float.IsInfinity(v.X) &&
            !float.IsNaN(v.Y) && !float.IsInfinity(v.Y) &&
            !float.IsNaN(v.Z) && !float.IsInfinity(v.Z);
    }
}
