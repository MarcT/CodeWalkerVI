using CodeWalker.GameFiles;
using System;
using System.Linq;
using System.Text;

namespace Rpf9Explorer
{
    /// <summary>Round 10, item 5: read-only soft-body (type=88) resource
    /// inspection text, built entirely from CodeWalker.Core's existing
    /// Rpf9Volumes/Rpf9Cloth/Rpf9Groom/Rpf9Type1/Rpf9Type4 decoders and
    /// Rpf9SoftBodyCoverage -- no parsing logic duplicated here, no
    /// editing/serialization, just formatting of real decoded fields plus
    /// their real byte offsets for cross-reference against the hex dump
    /// already shown below this text in MainForm.
    ///
    /// Only called for resources with ResourceType==88 (see MainForm's
    /// Tree_AfterSelect/ShowEntry); the resource-aware classifier overloads
    /// are used throughout so this never misclassifies a resource the way
    /// the raw byte[0x1A]-only overloads could (see the Cloth/Volumes/Groom
    /// false-positive history in project memory).</summary>
    public static class SoftBodyInspect
    {
        public static string Describe(byte[] sys, uint resourceType)
        {
            var sb = new StringBuilder();
            sb.AppendLine();
            sb.AppendLine("=== Soft-body (type=88) inspection ===");

            if (sys == null || sys.Length < 0x20)
            {
                sb.AppendLine("(too short to classify)");
                return sb.ToString();
            }

            byte typeByte = sys.Length > 0x1A ? sys[0x1A] : (byte)0;
            uint tag = sys.Length >= 0x20 ? BitConverter.ToUInt32(sys, 0x1C) : 0;
            sb.AppendLine($"Subtype byte (+0x1A): {typeByte}    Tag (+0x1C): 0x{tag:x8}");

            if (Rpf9Volumes.Classify(sys, resourceType) == Rpf9SoftKind.Volumes)
            {
                DescribeVolumes(sys, sb);
            }
            else if (Rpf9Cloth.IsCloth(sys, (default(ulong), resourceType)))
            {
                DescribeCloth(sys, sb);
            }
            else if (Rpf9Groom.IsGroom(sys, resourceType))
            {
                DescribeGroom(sys, sb);
            }
            else if (Rpf9Type1.IsType1(sys, resourceType))
            {
                DescribeType1(sys, sb);
            }
            else if (Rpf9Type4.IsType4(sys, resourceType))
            {
                DescribeType4(sys, sb);
            }
            else
            {
                sb.AppendLine("Resolved subtype: unknown (not Volumes/Cloth/Groom/Type1/Type4 per the canonical classifiers)");
            }

            return sb.ToString();
        }

        private static void DescribeVolumes(byte[] sys, StringBuilder sb)
        {
            sb.AppendLine("Resolved subtype: Volumes (oriented box collision)");
            try
            {
                var boxes = Rpf9Volumes.Decode(sys);
                sb.AppendLine($"Box count: {boxes.Count}");
                int anomalous = 0;
                for (int i = 0; i < boxes.Count; i++)
                {
                    var b = boxes[i];
                    if (i < 5)
                        sb.AppendLine($"  box[{i}]: centre=({b.Centre[0]:F3},{b.Centre[1]:F3},{b.Centre[2]:F3}) half=({b.Half[0]:F3},{b.Half[1]:F3},{b.Half[2]:F3}) trailingIndex={b.TrailingIndex} specialTagHash=0x{b.SpecialTagHash:x8}");
                    if (b.IsAnomalous) anomalous++;
                }
                if (boxes.Count > 5) sb.AppendLine($"  ... ({boxes.Count - 5} more boxes not shown)");
                if (anomalous > 0) sb.AppendLine($"Validation warning: {anomalous}/{boxes.Count} boxes flagged anomalous (see DecodePermissive diagnostics)");

                var permissive = Rpf9Volumes.DecodePermissive(sys);
                var warn = permissive.Where(b => b.IsAnomalous && b.InvalidFields != null && b.InvalidFields.Count > 0).ToList();
                foreach (var w in warn.Take(5))
                    sb.AppendLine($"  anomaly: invalid field(s) [{string.Join(",", w.InvalidFields)}]");

                System.Collections.Generic.List<Rpf9VolumeGroup> groups = null;
                try { groups = Rpf9Volumes.DecodeGroups(sys); } catch { }
                if (groups != null)
                {
                    sb.AppendLine($"Group count: {groups.Count}");
                    foreach (var g in groups.Take(5))
                        sb.AppendLine($"  group: nameHash=0x{g.NameHash:x8} (unresolved) count={g.Count} cap={g.Cap}");
                }
                else
                {
                    sb.AppendLine("Group table: not present on this resource (confirmed, not a decode failure -- see project memory on anomalous-asset group tables)");
                }

                var cov = Rpf9SoftBodyCoverage.CoverVolumes(sys, boxes, groups);
                sb.AppendLine($"Payload coverage: {cov.CoveredBytes}/{cov.TotalBytes} bytes ({cov.CoveredFraction:P1})");
                if (cov.UncoveredRanges.Count > 0)
                    sb.AppendLine($"Uncovered ranges: {string.Join(", ", cov.UncoveredRanges.Take(5).Select(r => $"+0x{r.Start:x}..+0x{r.Start + r.Length:x}"))}" + (cov.UncoveredRanges.Count > 5 ? " ..." : ""));
            }
            catch (Exception ex)
            {
                sb.AppendLine($"Decode failed: {ex.Message}");
            }
        }

        private static void DescribeCloth(byte[] sys, StringBuilder sb)
        {
            sb.AppendLine("Resolved subtype: Cloth (Verlet physics, phVerletCloth)");
            try
            {
                var r = Rpf9Cloth.DecodeAll(sys);
                var lod0 = r.Lod0;
                sb.AppendLine($"LOD0: particles={lod0?.Particles?.Length ?? 0} edges={lod0?.Edges?.Length ?? 0}");
                sb.AppendLine($"LOD1 transfer rows: {r.Lod1TransferCount}    LOD0 transfer rows: {r.Lod0TransferCount}");

                if (lod0 != null)
                {
                    double restFrac = Rpf9Cloth.ValidateRestLengths(lod0);
                    sb.AppendLine($"Validation: rest-length match (loose) = {restFrac:P1}");
                    var breakdown = Rpf9Cloth.ValidatePrimaryNeighborTableDetailed(lod0);
                    sb.AppendLine($"Validation: primary-neighbor table -- direct-edge={breakdown.DirectEdgeMatches} two-hop={breakdown.TwoHopMatches} unexplained={breakdown.Unexplained} (of {breakdown.Total})");
                }

                var cov = Rpf9SoftBodyCoverage.CoverClothFull(sys, r);
                sb.AppendLine($"Payload coverage: {cov.CoveredBytes}/{cov.TotalBytes} bytes ({cov.CoveredFraction:P1})");
                if (cov.UncoveredRanges.Count > 0)
                    sb.AppendLine($"Uncovered ranges: {string.Join(", ", cov.UncoveredRanges.Take(5).Select(rg => $"+0x{rg.Start:x}..+0x{rg.Start + rg.Length:x}"))}" + (cov.UncoveredRanges.Count > 5 ? " ..." : ""));
            }
            catch (Exception ex)
            {
                sb.AppendLine($"Decode failed: {ex.Message}");
            }
        }

        private static void DescribeGroom(byte[] sys, StringBuilder sb)
        {
            sb.AppendLine("Resolved subtype: Groom (hair/fur strand guides)");
            sb.AppendLine("(Groom's full payload needs the resource's graphics block too -- only header-resident fields shown here; full strand data is visible via the SoftBodyViz prototype layer, not this text panel.)");
            try
            {
                if (sys.Length >= 0xC4)
                {
                    var driverBones = new uint[4];
                    for (int i = 0; i < 4; i++) driverBones[i] = BitConverter.ToUInt32(sys, 0xB8 + i * 4);
                    sb.AppendLine($"DriverBones (+0xB8..+0xC4): [0x{driverBones[0]:x8}, 0x{driverBones[1]:x8}, 0x{driverBones[2]:x8}, 0x{driverBones[3]:x8}] (real hair-physics collider bones, per groom.rs)");
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine($"Header field read failed: {ex.Message}");
            }
        }

        private static void DescribeType1(byte[] sys, StringBuilder sb)
        {
            sb.AppendLine("Resolved subtype: Type1 (provisional -- bilateral-symmetric position lattice, bone-weight-record evidence points toward hair-physics simulation anchoring; NOT confirmed as final RAGE class)");
            try
            {
                var r = Rpf9Type1.Decode(sys);
                sb.AppendLine($"Array B (positions+scalar): count={r.ArrayB?.Length ?? 0}  offset=+0x{r.ArrayBOffset:x}");
                sb.AppendLine($"Array C (pairing/remap table): count={r.ArrayCPairA?.Length ?? 0}  offset=+0x{r.ArrayCOffset:x}");
                var diag = Rpf9Type1.Validate(r);
                sb.AppendLine($"Validation: structural ok={diag.StructuralOk}  self-or-mirror-pair fraction={diag.SemanticSelfOrMirrorFraction:P1}");
                sb.AppendLine("Bone-weight records: not shown here (heuristic, requires a caller-supplied candidate bone-hash set from a nearby real Groom resource -- see Rpf9Type1.FindBoneWeightRecords; not a standalone decode from this resource's own bytes).");

                var cov = Rpf9SoftBodyCoverage.CoverType1(sys, r);
                sb.AppendLine($"Payload coverage: {cov.CoveredBytes}/{cov.TotalBytes} bytes ({cov.CoveredFraction:P1}) -- low by design: the bone-weight-record array isn't wired into coverage yet (no confirmed header anchor), see project memory round 9.");
            }
            catch (Exception ex)
            {
                sb.AppendLine($"Decode failed: {ex.Message}");
            }
        }

        private static void DescribeType4(byte[] sys, StringBuilder sb)
        {
            sb.AppendLine("Resolved subtype: Type4 (only 2 real resources exist archive-wide -- structural parsing confirmed 2/2, functional identity still a hypothesis, NOT provable with n=2)");
            try
            {
                var info = Rpf9Type4.Decode(sys);
                sb.AppendLine($"Ptr1Flag (+0x08 -> +0x08): {info.Ptr1Flag}");
                sb.AppendLine($"AuxScalar (+0x28 -> +0x0c): {info.AuxScalar:F3}");
                sb.AppendLine($"RotationAngleDeg: {info.RotationAngleDeg:F2}  RotationAxisConfirmedY: {info.RotationAxisConfirmedY}");
                sb.AppendLine($"MirrorQuadNegative (+0x90): [{string.Join(",", info.MirrorQuadNegative.Select(f => f.ToString("F3")))}]");
                sb.AppendLine($"MirrorQuadPositive (+0xA0): [{string.Join(",", info.MirrorQuadPositive.Select(f => f.ToString("F3")))}]");
                sb.AppendLine($"TrailingIndex (+0x38 -> +0x0c): {info.TrailingIndex}");
                if (info.TailBlock != null)
                    sb.AppendLine($"TailBlock (+0xE0..+0xEC): [{string.Join(",", info.TailBlock.Select(f => f.ToString("F3")))}]");
                // Round 10: Ptr4 is present in BOTH real samples, at a sample-specific slot
                // offset (not a single fixed +0x88) -- see Rpf9Type4.cs for detail. The old
                // fixed-shape hash-triple interpretation didn't generalize to sample B, so the
                // target is now preserved raw instead.
                sb.AppendLine($"Ptr4Present: {info.Ptr4Present}  SlotOffset: +0x{info.Ptr4SlotOffset:x2}");
                if (info.Ptr4RawTail != null)
                    sb.AppendLine($"Ptr4RawTail (unresolved, {info.Ptr4RawTail.Length} bytes): [{string.Join(" ", info.Ptr4RawTail.Select(b => b.ToString("x2")))}]");
            }
            catch (Exception ex)
            {
                sb.AppendLine($"Decode failed: {ex.Message}");
            }
        }
    }
}
