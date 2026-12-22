using CodeWalker.GameFiles;
using SharpDX;
using System;
using System.Collections.Generic;
using System.Linq;
using Color = System.Drawing.Color;

namespace Rpf9Explorer
{
    /// <summary>Round 9 prototype: optional visualization layers for the real
    /// decoded type=88 soft-body family (Volumes/Cloth/Groom/Type1/Type4),
    /// built ONLY from already-decoded resources (never synthetic/approximated
    /// geometry) -- consumed by <see cref="WireframeViewport"/>'s existing
    /// `List&lt;(Vector3,Vector3,Color)&gt;` edge-line primitive. Deliberately
    /// contains no simulation/deformation logic of its own -- a layer that
    /// wants to preview a deformation experiment's result should build its
    /// edges from that experiment's own static output snapshot, not call into
    /// a live simulation from here (keeps experimental code out of what's
    /// otherwise a thin, inert rendering adapter).
    ///
    /// Each layer is a standalone static method so a caller (a future UI, or
    /// this round's own prototype harness) can toggle any subset on
    /// independently -- there is no single "build everything" entry point by
    /// design, matching the task's "optional... layers" framing.</summary>
    public enum SoftBodyLayer
    {
        Skeleton,
        CollisionVolumes,
        ClothParticles,
        ClothConstraints,
        ClothNeighborTopology,
        GroomStrands,
        GroomLodChain,
        Type1ControlPoints,
        Type1BoneAttachments,
        Type1Remapping,
        Type4Structure,
    }

    public static class SoftBodyViz
    {
        private const float PointCrossSize = 0.01f;

        /// <summary>A small 3-axis cross standing in for a point primitive --
        /// WireframeViewport only draws line segments, so a "point" layer is
        /// rendered as a tiny tripod of edges at that position.</summary>
        private static void AddPointCross(List<(Vector3, Vector3, Color)> edges, Vector3 p, Color c, float size = PointCrossSize)
        {
            edges.Add((p - new Vector3(size, 0, 0), p + new Vector3(size, 0, 0), c));
            edges.Add((p - new Vector3(0, size, 0), p + new Vector3(0, size, 0), c));
            edges.Add((p - new Vector3(0, 0, size), p + new Vector3(0, 0, size), c));
        }

        // ---- Skeleton -----------------------------------------------------

        /// <summary>Real bone hierarchy as parent-to-child line segments, using
        /// each bone's real bind-pose pivot (model space). Bones without an
        /// attached bind pose (Pivot == null) are skipped rather than guessed.</summary>
        public static List<(Vector3, Vector3, Color)> BuildSkeletonEdges(List<Rpf9Bone> bones)
        {
            var edges = new List<(Vector3, Vector3, Color)>();
            var byIndex = bones.ToDictionary(b => b.Index);
            foreach (var b in bones)
            {
                if (b.Pivot == null || b.Parent == null) continue;
                if (!byIndex.TryGetValue(b.Parent.Value, out var parent) || parent.Pivot == null) continue;
                edges.Add((parent.Pivot.Value, b.Pivot.Value, Color.White));
            }
            return edges;
        }

        // ---- Volumes (collision boxes) ------------------------------------

        /// <summary>Real oriented-box wireframes from decoded <see cref="Rpf9BoxVolume"/>
        /// records -- 12 edges per box, built from the real Centre/Rotation/Half.</summary>
        public static List<(Vector3, Vector3, Color)> BuildVolumesEdges(List<Rpf9BoxVolume> boxes)
        {
            var edges = new List<(Vector3, Vector3, Color)>();
            foreach (var box in boxes)
            {
                var c = new Vector3(box.Centre[0], box.Centre[1], box.Centre[2]);
                var q = new Quaternion(box.Rotation[0], box.Rotation[1], box.Rotation[2], box.Rotation[3]);
                var h = new Vector3(box.Half[0], box.Half[1], box.Half[2]);
                var corners = new Vector3[8];
                int i = 0;
                for (int sx = -1; sx <= 1; sx += 2)
                    for (int sy = -1; sy <= 1; sy += 2)
                        for (int sz = -1; sz <= 1; sz += 2)
                            corners[i++] = c + Vector3.Transform(new Vector3(sx * h.X, sy * h.Y, sz * h.Z), q);
                // corners indexed as (sx,sy,sz) bits: 0=---,1=--+,2=-+-,3=-++,4=+--,5=+-+,6=++-,7=+++
                void E(int a, int b) => edges.Add((corners[a], corners[b], Color.Orange));
                E(0, 1); E(0, 2); E(0, 4); E(1, 3); E(1, 5); E(2, 3);
                E(2, 6); E(3, 7); E(4, 5); E(4, 6); E(5, 7); E(6, 7);
            }
            return edges;
        }

        // ---- Cloth ----------------------------------------------------------

        /// <summary>Real Lod0 particle positions as point crosses, colour
        /// scaled by InvMass (pinned/near-zero-invMass particles render red,
        /// free particles render cyan) -- real decoded data, no simulation.</summary>
        public static List<(Vector3, Vector3, Color)> BuildClothParticleEdges(Rpf9ClothLod0 lod)
        {
            var edges = new List<(Vector3, Vector3, Color)>();
            if (lod?.Particles == null) return edges;
            foreach (var p in lod.Particles)
            {
                var pos = new Vector3(p.X, p.Y, p.Z);
                var col = p.InvMass < 1e-4f ? Color.Red : Color.Cyan;
                AddPointCross(edges, pos, col);
            }
            return edges;
        }

        /// <summary>Real constraint edges (Verlet-cloth structural links)
        /// between real decoded particle positions. SIMD-padding lanes
        /// (IsPadding) are skipped -- they aren't real constraints.</summary>
        public static List<(Vector3, Vector3, Color)> BuildClothConstraintEdges(Rpf9ClothLod0 lod)
        {
            var edges = new List<(Vector3, Vector3, Color)>();
            if (lod?.Particles == null || lod.Edges == null) return edges;
            foreach (var e in lod.Edges)
            {
                if (e.IsPadding) continue;
                if (e.A >= lod.Particles.Length || e.B >= lod.Particles.Length) continue;
                var pa = lod.Particles[e.A]; var pb = lod.Particles[e.B];
                edges.Add((new Vector3(pa.X, pa.Y, pa.Z), new Vector3(pb.X, pb.Y, pb.Z), Color.LightGreen));
            }
            return edges;
        }

        /// <summary>The confirmed-redundant "+0x170" primary-neighbor table
        /// (round 8: a direct edge-neighbor cache at interior particles,
        /// falling back to a real 2-hop neighbor at mesh boundaries) drawn as
        /// a SEPARATE colour from the real constraint edges above, so the two
        /// real topologies (stored constraints vs. the neighbor-cache view of
        /// the same mesh) can be visually compared.</summary>
        public static List<(Vector3, Vector3, Color)> BuildClothNeighborTopologyEdges(Rpf9ClothLod0 lod)
        {
            var edges = new List<(Vector3, Vector3, Color)>();
            if (lod?.Particles == null || lod.NeighborTables == null || lod.NeighborTables.Length == 0) return edges;
            var table0 = lod.NeighborTables[0];
            if (table0 == null) return edges;
            for (int i = 0; i < table0.Length && i < lod.Particles.Length; i++)
            {
                int j = table0[i];
                if (j < 0 || j >= lod.Particles.Length || j == i) continue;
                var pa = lod.Particles[i]; var pb = lod.Particles[j];
                edges.Add((new Vector3(pa.X, pa.Y, pa.Z), new Vector3(pb.X, pb.Y, pb.Z), Color.Magenta));
            }
            return edges;
        }

        // ---- Groom ------------------------------------------------------------

        /// <summary>Real decoded hair/fur strand guide polylines (consecutive
        /// points of each real strand joined edge-to-edge).</summary>
        public static List<(Vector3, Vector3, Color)> BuildGroomStrandEdges(Rpf9GroomData groom, int maxStrands = 200)
        {
            var edges = new List<(Vector3, Vector3, Color)>();
            if (groom?.Points == null) return edges;
            int n = Math.Min(maxStrands, groom.Points.Length);
            for (int s = 0; s < n; s++)
            {
                var pts = groom.Points[s];
                if (pts == null) continue;
                int count = pts.Length / 3;
                for (int p = 0; p + 1 < count; p++)
                {
                    var a = new Vector3(pts[p * 3], pts[p * 3 + 1], pts[p * 3 + 2]);
                    var b = new Vector3(pts[(p + 1) * 3], pts[(p + 1) * 3 + 1], pts[(p + 1) * 3 + 2]);
                    edges.Add((a, b, Color.Goldenrod));
                }
            }
            return edges;
        }

        /// <summary>Real cross-resource LOD-chain links: connects each chain
        /// member's representative point (its own strand-0 root, if present)
        /// to the next-higher-LOD member, in a distinct colour per chain id
        /// so separate chains are visually distinguishable. Takes the real,
        /// already-catalogued <see cref="Rpf9Groom.Rpf9GroomInfo"/> list
        /// (as produced by <see cref="Rpf9Groom.CatalogLodChains"/>, which
        /// only reads headers) plus the caller's own already-fully-decoded
        /// per-resource Groom data for the strand-root positions (never
        /// re-decodes).</summary>
        public static List<(Vector3, Vector3, Color)> BuildGroomLodChainEdges(IEnumerable<Rpf9Groom.Rpf9GroomInfo> cataloged, Func<Rpf9Groom.Rpf9GroomInfo, Rpf9GroomData> decodedByInfo)
        {
            var edges = new List<(Vector3, Vector3, Color)>();
            var palette = new[] { Color.Red, Color.Lime, Color.Blue, Color.Yellow, Color.Cyan, Color.Magenta };
            var byChain = cataloged.Where(g => g.Chain != 0).GroupBy(g => g.Chain);
            foreach (var chainGroup in byChain)
            {
                var col = palette[(int)(chainGroup.Key % (uint)palette.Length)];
                Vector3? prev = null;
                foreach (var member in chainGroup.OrderBy(g => g.Lod))
                {
                    var g = decodedByInfo(member);
                    if (g?.Points == null || g.Points.Length == 0 || g.Points[0] == null || g.Points[0].Length < 3) { prev = null; continue; }
                    var root = new Vector3(g.Points[0][0], g.Points[0][1], g.Points[0][2]);
                    if (prev.HasValue) edges.Add((prev.Value, root, col));
                    prev = root;
                }
            }
            return edges;
        }

        // ---- Type=1 -------------------------------------------------------

        /// <summary>Real Array B control points as point crosses, colour
        /// scaled by the real (semantically-unconfirmed) scalar: exact 1.0
        /// renders white, anything else renders yellow -- a visual aid for
        /// the open "boundary vs interior" evidence, not a claim of meaning.</summary>
        public static List<(Vector3, Vector3, Color)> BuildType1ControlPointEdges(Rpf9Type1Resource t1)
        {
            var edges = new List<(Vector3, Vector3, Color)>();
            if (t1?.ArrayB == null) return edges;
            foreach (var pt in t1.ArrayB)
            {
                var col = Math.Abs(pt.Scalar - 1f) < 1e-4f ? Color.White : Color.Yellow;
                AddPointCross(edges, new Vector3(pt.X, pt.Y, pt.Z), col);
            }
            return edges;
        }

        /// <summary>Real round-8 bone-attachment records: a line from each
        /// matched Array B control point to its real attached bone's bind
        /// pivot (model space), via the caller-supplied, already-decoded
        /// skeleton. Records whose Index doesn't resolve to a real Array B
        /// element, or whose BoneHash doesn't resolve to a real bone in
        /// `bones`, are skipped (not guessed).</summary>
        public static List<(Vector3, Vector3, Color)> BuildType1BoneAttachmentEdges(Rpf9Type1Resource t1, List<Rpf9Type1BoneRef> boneRefs, List<Rpf9Bone> bones)
        {
            var edges = new List<(Vector3, Vector3, Color)>();
            if (t1?.ArrayB == null || boneRefs == null || bones == null) return edges;
            var boneByHash = bones.Where(b => b.Pivot != null)
                                   .ToDictionary(b => Rpf9Hashes.Joaat(b.Name ?? string.Empty), b => b.Pivot.Value);
            foreach (var r in boneRefs)
            {
                if (r.Index >= t1.ArrayB.Length) continue;
                if (!boneByHash.TryGetValue(r.BoneHash, out var bonePos)) continue;
                var pt = t1.ArrayB[(int)r.Index];
                var weightCol = Color.FromArgb(255, (int)(255 * Math.Min(1f, Math.Max(0f, r.Weight))), 64, 64);
                edges.Add((new Vector3(pt.X, pt.Y, pt.Z), bonePos, weightCol));
            }
            return edges;
        }

        /// <summary>Real Array C pairing links (round 7): a line between each
        /// non-self-paired index pair's real Array B positions -- self-pairs
        /// (identity, ~70% of entries) are skipped since they'd render as
        /// zero-length edges.</summary>
        public static List<(Vector3, Vector3, Color)> BuildType1RemappingEdges(Rpf9Type1Resource t1)
        {
            var edges = new List<(Vector3, Vector3, Color)>();
            if (t1?.ArrayB == null || t1.ArrayCPairA == null || t1.ArrayCPairB == null) return edges;
            for (int i = 0; i < t1.ArrayCPairA.Length; i++)
            {
                int a = t1.ArrayCPairA[i], b = t1.ArrayCPairB[i];
                if (a == b) continue; // self-pair, not an interesting edge
                if (a < 0 || a >= t1.ArrayB.Length || b < 0 || b >= t1.ArrayB.Length) continue;
                var pa = t1.ArrayB[a]; var pb = t1.ArrayB[b];
                edges.Add((new Vector3(pa.X, pa.Y, pa.Z), new Vector3(pb.X, pb.Y, pb.Z), Color.DeepSkyBlue));
            }
            return edges;
        }

        // ---- Type=4 -------------------------------------------------------

        /// <summary>Real type=4 structure: the confirmed bilateral mirror-quad
        /// (first 3 components of each half as a position) joined by one
        /// edge, plus the real rotation angle rendered as a short indicator
        /// line from the quad's midpoint. Only 2 real resources exist in the
        /// whole corpus -- this is necessarily a 2-sample visualization, not a
        /// general-population one.</summary>
        public static List<(Vector3, Vector3, Color)> BuildType4Edges(Rpf9Type4Info t4)
        {
            var edges = new List<(Vector3, Vector3, Color)>();
            if (t4?.MirrorQuadNegative == null || t4.MirrorQuadPositive == null) return edges;
            var neg = new Vector3(t4.MirrorQuadNegative[0], t4.MirrorQuadNegative[1], t4.MirrorQuadNegative[2]);
            var pos = new Vector3(t4.MirrorQuadPositive[0], t4.MirrorQuadPositive[1], t4.MirrorQuadPositive[2]);
            edges.Add((neg, pos, Color.Plum));
            var mid = (neg + pos) * 0.5f;
            double rad = t4.RotationAngleDeg * Math.PI / 180.0;
            var indicator = mid + new Vector3((float)Math.Cos(rad), (float)Math.Sin(rad), 0) * 0.05f;
            edges.Add((mid, indicator, Color.White));
            return edges;
        }
    }
}
