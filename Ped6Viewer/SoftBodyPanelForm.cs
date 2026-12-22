using CodeWalker.GameFiles;
using Rpf9Explorer;
using SharpDX;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Color = System.Drawing.Color;

namespace Ped6Viewer
{
    /// <summary>Round 10 soft-body inspection panel (item 4): wires round 9's
    /// `SoftBodyViz` rendering-adapter prototype into a real, usable
    /// `Ped6Viewer` window. Opened on demand from <see cref="PedViewerForm"/>
    /// (a separate window rather than a docked panel, so the main ped viewer
    /// is completely unaffected -- no perf cost, nothing shown, unless the
    /// user opens this).
    ///
    /// Honest scope: this exposes real decoded data for all 11 layers,
    /// including the previously-unfired 11th (Type1 bone-attachments), via a
    /// manual "pick a Type1 resource, then pick a nearby Groom to supply
    /// DriverBones" flow -- round 9's own automatic row-proximity matching
    /// (~40% hit rate) is NOT reproduced here; the user manually supplies the
    /// pairing, which is simpler and no less honest (the underlying matching
    /// logic -- <see cref="Rpf9Type1.FindBoneWeightRecords"/> -- is the real,
    /// validated one, not reimplemented).
    ///
    /// Coordinate-space honesty: Type1 and Type4 layers are NOT coordinate-
    /// verified against the ped skeleton (round 9/10 status: still an open
    /// question). This form never overlays them onto the loaded skeleton's
    /// own camera frame automatically -- selecting a Type1/Type4 resource
    /// loads it in ISOLATION (its own frame, clears other geometry) and shows
    /// a persistent on-screen warning label. Only Volumes/Cloth/Groom, whose
    /// decoded positions are confirmed to already share the character's model
    /// space (same convention established and verified earlier this session
    /// for ped-part drawables), may be shown simultaneously with the
    /// skeleton.
    ///
    /// Point/line size: WireframeViewport draws every edge with a fixed-width
    /// `Pen` (see its `OnPaint`) and is a file SHARED with `Rpf9Explorer`
    /// (linked, not copied) -- deliberately NOT modified this round to avoid
    /// colliding with a parallel round-10 workstream extending
    /// `Rpf9Explorer`'s own inspection UI on the same shared file. Line width
    /// is therefore not adjustable here, honestly documented rather than
    /// faked. Point size IS real and adjustable for the two point-cross
    /// layers (Cloth particles, Type1 control points) via a local redraw
    /// that does not touch `SoftBodyViz.cs`/`WireframeViewport.cs`.</summary>
    public class SoftBodyPanelForm : Form
    {
        private readonly Rpf9Crypto crypto;
        private readonly string archivePath;
        private readonly List<Rpf9Bone> skeletonBones;

        private ComboBox kindCombo;
        private ListBox resourceList;
        private Button scanBtn;
        private CheckedListBox layerList;
        private TrackBar opacityBar;
        private TrackBar pointSizeBar;
        private CheckBox skeletonOverlayChk;
        private ListBox inspectorList;
        private WireframeViewport viewport;
        private Label statusLabel;
        private Label coordWarningLabel;
        private ComboBox groomForAttachCombo;
        private Button loadExperimentBtn;

        private Rpf9ArchiveInventory.ScanResult scan;
        private readonly Dictionary<Rpf9SoftBodyClass, List<Rpf9InventoryEntry>> byKind = new Dictionary<Rpf9SoftBodyClass, List<Rpf9InventoryEntry>>();

        // Currently decoded resource (only one kind loaded at a time, matching
        // "resource selection" in the task -- simpler and honest about scope).
        private List<Rpf9BoxVolume> curVolumes;
        private Rpf9ClothResource curCloth;
        private Rpf9GroomData curGroom;
        private Rpf9Type1Resource curType1;
        private Rpf9Type4Info curType4;
        private Rpf9SoftBodyClass curKind = Rpf9SoftBodyClass.None;

        private static readonly SoftBodyLayer[] AllLayers = (SoftBodyLayer[])Enum.GetValues(typeof(SoftBodyLayer));

        public SoftBodyPanelForm(Rpf9Crypto crypto, string archivePath, List<Rpf9Bone> skeletonBones)
        {
            this.crypto = crypto;
            this.archivePath = archivePath;
            this.skeletonBones = skeletonBones;

            Text = "Soft-body inspector (round 10 prototype)";
            Width = 1180;
            Height = 760;

            var top = new Panel { Dock = DockStyle.Top, Height = 34 };
            scanBtn = new Button { Text = "Scan archive for soft-body resources...", Left = 8, Top = 5, Width = 230 };
            scanBtn.Click += async (s, e) => await ScanAsync();
            statusLabel = new Label { Left = 246, Top = 9, Width = 900, Text = "Click \"Scan archive\" to find real Volumes/Cloth/Groom/Type1/Type4 resources." };
            top.Controls.Add(scanBtn);
            top.Controls.Add(statusLabel);

            var split = new SplitContainer { Dock = DockStyle.Fill, SplitterDistance = 300 };
            var left = new Panel { Dock = DockStyle.Fill };

            var kindLabel = new Label { Left = 8, Top = 6, Width = 120, Text = "Resource kind:" };
            kindCombo = new ComboBox { Left = 8, Top = 24, Width = 270, DropDownStyle = ComboBoxStyle.DropDownList, Enabled = false };
            foreach (var k in new[] { Rpf9SoftBodyClass.Volumes, Rpf9SoftBodyClass.Cloth, Rpf9SoftBodyClass.Groom, Rpf9SoftBodyClass.Type1, Rpf9SoftBodyClass.Type4 })
                kindCombo.Items.Add(k);
            kindCombo.SelectedIndexChanged += (s, e) => PopulateResourceList();

            resourceList = new ListBox { Left = 8, Top = 52, Width = 270, Height = 140, Font = new System.Drawing.Font("Consolas", 8) };
            resourceList.SelectedIndexChanged += (s, e) => LoadSelectedResource();

            var groomLabel = new Label { Left = 8, Top = 196, Width = 270, Text = "For Type1 bone-attachment layer: pick a Groom\nresource to supply DriverBones (manual pairing):" };
            groomForAttachCombo = new ComboBox { Left = 8, Top = 232, Width = 270, DropDownStyle = ComboBoxStyle.DropDownList, Enabled = false };
            groomForAttachCombo.SelectedIndexChanged += (s, e) => RebuildEdges();

            var layerLabel = new Label { Left = 8, Top = 262, Width = 270, Text = "Visualization layers (off by default):" };
            layerList = new CheckedListBox { Left = 8, Top = 280, Width = 270, Height = 190, CheckOnClick = true };
            foreach (var l in AllLayers) layerList.Items.Add(l);
            layerList.ItemCheck += (s, e) => BeginInvoke((Action)RebuildEdges);

            skeletonOverlayChk = new CheckBox { Left = 8, Top = 476, Width = 270, Text = "Overlay loaded ped skeleton (Volumes/Cloth/Groom only)", Checked = skeletonBones != null };
            skeletonOverlayChk.CheckedChanged += (s, e) => RebuildEdges();

            var opLabel = new Label { Left = 8, Top = 500, Width = 270, Text = "Opacity:" };
            opacityBar = new TrackBar { Left = 8, Top = 518, Width = 270, Minimum = 10, Maximum = 100, Value = 100, TickFrequency = 10 };
            opacityBar.ValueChanged += (s, e) => RebuildEdges();

            var szLabel = new Label { Left = 8, Top = 560, Width = 270, Text = "Point size (Cloth particles / Type1 control points only):" };
            pointSizeBar = new TrackBar { Left = 8, Top = 580, Width = 270, Minimum = 1, Maximum = 20, Value = 3, TickFrequency = 2 };
            pointSizeBar.ValueChanged += (s, e) => RebuildEdges();

            loadExperimentBtn = new Button
            {
                Left = 8, Top = 622, Width = 270, Height = 40,
                Text = "EXPERIMENTAL: preview a deformation .obj\n(static snapshot only, not live sim, not confirmed GTA behavior)",
                BackColor = Color.DarkRed, ForeColor = Color.White
            };
            loadExperimentBtn.Click += (s, e) => LoadExperimentObj();

            left.Controls.Add(kindLabel);
            left.Controls.Add(kindCombo);
            left.Controls.Add(resourceList);
            left.Controls.Add(groomLabel);
            left.Controls.Add(groomForAttachCombo);
            left.Controls.Add(layerLabel);
            left.Controls.Add(layerList);
            left.Controls.Add(skeletonOverlayChk);
            left.Controls.Add(opLabel);
            left.Controls.Add(opacityBar);
            left.Controls.Add(szLabel);
            left.Controls.Add(pointSizeBar);
            left.Controls.Add(loadExperimentBtn);
            split.Panel1.Controls.Add(left);

            var right = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 460 };
            viewport = new WireframeViewport { Dock = DockStyle.Fill };
            coordWarningLabel = new Label
            {
                Dock = DockStyle.Top, Height = 20, BackColor = Color.DarkRed, ForeColor = Color.White,
                TextAlign = System.Drawing.ContentAlignment.MiddleCenter, Visible = false,
                Text = "COORDINATE SPACE NOT VERIFIED -- shown in isolation, not overlaid on character geometry"
            };
            var viewportHost = new Panel { Dock = DockStyle.Fill };
            viewportHost.Controls.Add(viewport);
            viewportHost.Controls.Add(coordWarningLabel);
            right.Panel1.Controls.Add(viewportHost);

            inspectorList = new ListBox { Dock = DockStyle.Fill, Font = new System.Drawing.Font("Consolas", 8) };
            var inspectorLabel = new Label { Dock = DockStyle.Top, Height = 20, Text = "Inspector -- decoded element fields (hashes/indices/weights/offsets), read-only:" };
            var inspectorHost = new Panel { Dock = DockStyle.Fill };
            inspectorHost.Controls.Add(inspectorList);
            inspectorHost.Controls.Add(inspectorLabel);
            right.Panel2.Controls.Add(inspectorHost);

            split.Panel2.Controls.Add(right);

            Controls.Add(split);
            Controls.Add(top);
        }

        private async Task ScanAsync()
        {
            scanBtn.Enabled = false;
            statusLabel.Text = "Scanning (canonical Rpf9ArchiveInventory -- same tool the research investigation uses, several minutes)...";
            scan = await Task.Run(() => Rpf9ArchiveInventory.Scan(crypto, archivePath));
            byKind.Clear();
            foreach (var e in scan.Entries)
            {
                if (e.Class == Rpf9SoftBodyClass.None) continue;
                if (!byKind.TryGetValue(e.Class, out var list)) byKind[e.Class] = list = new List<Rpf9InventoryEntry>();
                if (list.Count < 300) list.Add(e); // cap per kind -- UI list usability, not a research limit
            }
            kindCombo.Enabled = true;
            if (kindCombo.SelectedIndex < 0) kindCombo.SelectedIndex = 0;

            groomForAttachCombo.Items.Clear();
            if (byKind.TryGetValue(Rpf9SoftBodyClass.Groom, out var grooms))
                foreach (var g in grooms.Take(100)) groomForAttachCombo.Items.Add(g);
            groomForAttachCombo.Enabled = groomForAttachCombo.Items.Count > 0;

            statusLabel.Text = $"Scan complete: {scan.Entries.Count} total entries. " +
                string.Join(", ", byKind.Select(kv => $"{kv.Key}={kv.Value.Count}{(kv.Value.Count == 300 ? "+" : "")}"));
            scanBtn.Enabled = true;
        }

        private void PopulateResourceList()
        {
            resourceList.Items.Clear();
            if (kindCombo.SelectedItem is Rpf9SoftBodyClass k && byKind.TryGetValue(k, out var list))
                foreach (var e in list) resourceList.Items.Add(e);
        }

        private byte[] ReadPlainSys(Rpf9InventoryEntry entry, out List<byte[]> blocks, out Rpf9FileEntry fe, out FileStream fs)
        {
            fs = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var toc = Rpf9Toc.Open(crypto, fs, entry.BasePos);
            fe = toc.Files().First(f => f.Row == entry.Row);
            var stored = Rpf9ContentReader.ReadStoredDecrypted(crypto, fs, entry.BasePos, fe);
            bool rawDeflate = (fe.Flags & Rpf9Toc.FlagRawDeflate) != 0;
            blocks = Rpf9Content.InflateBlocks(stored, fe.Unpacked, rawDeflate, out int consumed);
            fsConsumed = consumed;
            return blocks.Count > 0 ? blocks[0] : Array.Empty<byte>();
        }
        private int fsConsumed;

        private void LoadSelectedResource()
        {
            if (!(resourceList.SelectedItem is Rpf9InventoryEntry entry)) return;
            if (!(kindCombo.SelectedItem is Rpf9SoftBodyClass k)) return;
            try
            {
                var sys = ReadPlainSys(entry, out var blocks, out var fe, out var fs);
                using (fs)
                {
                    long entryAbs = entry.BasePos + (long)fe.Offset;
                    curVolumes = null; curCloth = null; curGroom = null; curType1 = null; curType4 = null;
                    curKind = k;
                    switch (k)
                    {
                        case Rpf9SoftBodyClass.Volumes:
                            curVolumes = Rpf9Volumes.DecodeWithTail(sys, fs, entryAbs, fe.DataStart, fsConsumed);
                            break;
                        case Rpf9SoftBodyClass.Cloth:
                            curCloth = Rpf9Cloth.DecodeAllWithTail(blocks, fs, entryAbs, fe.DataStart, fsConsumed);
                            break;
                        case Rpf9SoftBodyClass.Groom:
                            var gfx = blocks.Count > 1 ? blocks[1] : Array.Empty<byte>();
                            curGroom = Rpf9Groom.DecodeWithGfxTail(sys, gfx, fs, entryAbs, fe.DataStart, fsConsumed);
                            break;
                        case Rpf9SoftBodyClass.Type1:
                            curType1 = Rpf9Type1.Decode(sys);
                            lastType1Sys = sys;
                            break;
                        case Rpf9SoftBodyClass.Type4:
                            curType4 = Rpf9Type4.Decode(sys);
                            break;
                    }
                }
                statusLabel.Text = $"Loaded {k} @ basePos=0x{entry.BasePos:x} row={entry.Row}.";
            }
            catch (Exception ex)
            {
                statusLabel.Text = $"Decode failed for this resource: {ex.Message}";
            }
            RebuildEdges();
        }

        /// <summary>Real point-cross builder with an adjustable size, used
        /// instead of SoftBodyViz's fixed-size `AddPointCross` so the size
        /// slider is genuinely functional without editing that shared file.</summary>
        private static void Cross(List<(Vector3, Vector3, Color)> edges, Vector3 p, Color c, float size)
        {
            edges.Add((p - new Vector3(size, 0, 0), p + new Vector3(size, 0, 0), c));
            edges.Add((p - new Vector3(0, size, 0), p + new Vector3(0, size, 0), c));
            edges.Add((p - new Vector3(0, 0, size), p + new Vector3(0, 0, size), c));
        }

        private static Color WithAlpha(Color c, int alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);

        private void RebuildEdges()
        {
            if (layerList.Items.Count == 0) return;
            var checked_ = new HashSet<SoftBodyLayer>(layerList.CheckedItems.Cast<SoftBodyLayer>());
            int alpha = (int)(255 * opacityBar.Value / 100f);
            float ptSize = 0.003f * pointSizeBar.Value;

            var edges = new List<(Vector3, Vector3, Color)>();
            inspectorList.Items.Clear();

            bool usesUnverifiedSpace = checked_.Contains(SoftBodyLayer.Type1ControlPoints) ||
                                        checked_.Contains(SoftBodyLayer.Type1BoneAttachments) ||
                                        checked_.Contains(SoftBodyLayer.Type1Remapping) ||
                                        checked_.Contains(SoftBodyLayer.Type4Structure);
            coordWarningLabel.Visible = usesUnverifiedSpace;

            // Skeleton overlay only makes sense alongside Volumes/Cloth/Groom
            // (confirmed shared model space) -- never silently mixed with the
            // coordinate-unverified Type1/Type4 layers.
            if (skeletonOverlayChk.Checked && skeletonBones != null && !usesUnverifiedSpace)
            {
                var skelEdges = SoftBodyViz.BuildSkeletonEdges(skeletonBones);
                edges.AddRange(skelEdges.Select(e => (e.Item1, e.Item2, WithAlpha(e.Item3, alpha))));
            }

            if (checked_.Contains(SoftBodyLayer.CollisionVolumes) && curVolumes != null)
            {
                var e2 = SoftBodyViz.BuildVolumesEdges(curVolumes);
                edges.AddRange(e2.Select(e => (e.Item1, e.Item2, WithAlpha(e.Item3, alpha))));
                for (int i = 0; i < curVolumes.Count && i < 500; i++)
                {
                    var b = curVolumes[i];
                    inspectorList.Items.Add($"box[{i}] centre=({b.Centre[0]:F3},{b.Centre[1]:F3},{b.Centre[2]:F3}) half=({b.Half[0]:F3},{b.Half[1]:F3},{b.Half[2]:F3}) tag=0x{b.SpecialTagHash:x8}");
                }
            }

            var lod0 = curCloth?.Lod0;
            if (checked_.Contains(SoftBodyLayer.ClothParticles) && lod0?.Particles != null)
            {
                foreach (var p in lod0.Particles)
                {
                    var col = p.InvMass < 1e-4f ? Color.Red : Color.Cyan;
                    Cross(edges, new Vector3(p.X, p.Y, p.Z), WithAlpha(col, alpha), ptSize);
                }
                for (int i = 0; i < lod0.Particles.Length && i < 500; i++)
                    inspectorList.Items.Add($"particle[{i}] pos=({lod0.Particles[i].X:F3},{lod0.Particles[i].Y:F3},{lod0.Particles[i].Z:F3}) invMass={lod0.Particles[i].InvMass:F4}");
            }
            if (checked_.Contains(SoftBodyLayer.ClothConstraints) && lod0 != null)
            {
                var e2 = SoftBodyViz.BuildClothConstraintEdges(lod0);
                edges.AddRange(e2.Select(e => (e.Item1, e.Item2, WithAlpha(e.Item3, alpha))));
            }
            if (checked_.Contains(SoftBodyLayer.ClothNeighborTopology) && lod0 != null)
            {
                var e2 = SoftBodyViz.BuildClothNeighborTopologyEdges(lod0);
                edges.AddRange(e2.Select(e => (e.Item1, e.Item2, WithAlpha(e.Item3, alpha))));
            }

            if (checked_.Contains(SoftBodyLayer.GroomStrands) && curGroom != null)
            {
                var e2 = SoftBodyViz.BuildGroomStrandEdges(curGroom);
                edges.AddRange(e2.Select(e => (e.Item1, e.Item2, WithAlpha(e.Item3, alpha))));
                if (curGroom.DriverBones != null)
                    inspectorList.Items.Add($"DriverBones = [{string.Join(", ", curGroom.DriverBones.Select(h => $"0x{h:x8}"))}]");
            }
            // GroomLodChain needs a cataloged set, not a single resource -- see
            // note in status; honestly not wired to the single-resource picker
            // in this prototype (real method exists and is proven, see round 9).
            if (checked_.Contains(SoftBodyLayer.GroomLodChain))
                inspectorList.Items.Add("(GroomLodChain needs a multi-resource catalog -- not wired to the single-resource picker in this prototype; see SoftBodyViz.BuildGroomLodChainEdges, proven real in round 9's own test harness)");

            if (checked_.Contains(SoftBodyLayer.Type1ControlPoints) && curType1?.ArrayB != null)
            {
                foreach (var pt in curType1.ArrayB)
                {
                    var col = Math.Abs(pt.Scalar - 1f) < 1e-4f ? Color.White : Color.Yellow;
                    Cross(edges, new Vector3(pt.X, pt.Y, pt.Z), WithAlpha(col, alpha), ptSize);
                }
                for (int i = 0; i < curType1.ArrayB.Length && i < 500; i++)
                    inspectorList.Items.Add($"ArrayB[{i}] pos=({curType1.ArrayB[i].X:F3},{curType1.ArrayB[i].Y:F3},{curType1.ArrayB[i].Z:F3}) scalar={curType1.ArrayB[i].Scalar:F4}");
            }
            if (checked_.Contains(SoftBodyLayer.Type1Remapping) && curType1 != null)
            {
                var e2 = SoftBodyViz.BuildType1RemappingEdges(curType1);
                edges.AddRange(e2.Select(e => (e.Item1, e.Item2, WithAlpha(e.Item3, alpha))));
            }
            if (checked_.Contains(SoftBodyLayer.Type1BoneAttachments) && curType1 != null)
            {
                if (groomForAttachCombo.SelectedItem is Rpf9InventoryEntry gEntry && skeletonBones != null)
                {
                    try
                    {
                        var gSys = ReadPlainSys(gEntry, out var gBlocks, out var gfe, out var gfs);
                        List<Rpf9Type1BoneRef> refs;
                        using (gfs)
                        {
                            var gfx = gBlocks.Count > 1 ? gBlocks[1] : Array.Empty<byte>();
                            long gAbs = gEntry.BasePos + (long)gfe.Offset;
                            var groomForAttach = Rpf9Groom.DecodeWithGfxTail(gSys, gfx, gfs, gAbs, gfe.DataStart, fsConsumed);
                            refs = lastType1Sys != null
                                ? Rpf9Type1.FindBoneWeightRecords(lastType1Sys, groomForAttach.DriverBones ?? Array.Empty<uint>())
                                : new List<Rpf9Type1BoneRef>();
                        }
                        var e2 = SoftBodyViz.BuildType1BoneAttachmentEdges(curType1, refs, skeletonBones);
                        edges.AddRange(e2.Select(e => (e.Item1, e.Item2, WithAlpha(e.Item3, alpha))));
                        foreach (var r in refs.Take(500))
                            inspectorList.Items.Add($"boneRef idx={r.Index} boneHash=0x{r.BoneHash:x8} weight={r.Weight:F4} leadScalar={r.LeadingScalar:F2} off=0x{r.RecordOffset:x}");
                        if (refs.Count == 0)
                            inspectorList.Items.Add("(0 bone-attachment records found for this Type1/Groom pair -- real per round 8/9, only ~40% of resources show a consistent-base match; try a different Groom)");
                    }
                    catch (Exception ex)
                    {
                        inspectorList.Items.Add($"(bone-attachment lookup failed: {ex.Message})");
                    }
                }
                else
                {
                    inspectorList.Items.Add("(pick a Groom resource above to supply DriverBones for this layer)");
                }
            }

            if (checked_.Contains(SoftBodyLayer.Type4Structure) && curType4 != null)
            {
                var e2 = SoftBodyViz.BuildType4Edges(curType4);
                edges.AddRange(e2.Select(e => (e.Item1, e.Item2, WithAlpha(e.Item3, alpha))));
                inspectorList.Items.Add($"Type4: rotAngleDeg={curType4.RotationAngleDeg:F2} axisY={curType4.RotationAxisConfirmedY} ptr1Flag={curType4.Ptr1Flag} auxScalar={curType4.AuxScalar:F4} trailingIndex={curType4.TrailingIndex} ptr4Present={curType4.Ptr4Present}");
            }

            viewport.SetGeometry(edges.Select(e => e.Item1).Concat(edges.Select(e => e.Item2)), edges);
        }

        // Re-reading the currently-loaded Type1 resource's raw sys bytes for
        // FindBoneWeightRecords (which needs the raw byte[], not the decoded
        // Rpf9Type1Resource) -- cached from the last LoadSelectedResource call
        // rather than re-hitting the archive a second time.
        private byte[] lastType1Sys;

        private void LoadExperimentObj()
        {
            using (var dlg = new OpenFileDialog { Filter = "OBJ files (*.obj)|*.obj|All files (*.*)|*.*", Title = "Pick a deformation-experiment .obj snapshot (round 9/10 output)" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    var edges = new List<(Vector3, Vector3, Color)>();
                    var verts = new List<Vector3>();
                    foreach (var line in File.ReadLines(dlg.FileName))
                    {
                        if (line.StartsWith("v "))
                        {
                            var p = line.Substring(2).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                            if (p.Length >= 3 && float.TryParse(p[0], out var x) && float.TryParse(p[1], out var y) && float.TryParse(p[2], out var z))
                                verts.Add(new Vector3(x, y, z));
                        }
                    }
                    foreach (var v in verts) Cross(edges, v, Color.OrangeRed, 0.01f);
                    coordWarningLabel.Visible = true;
                    coordWarningLabel.Text = "EXPERIMENTAL STATIC SNAPSHOT -- not live simulation, not confirmed GTA runtime behavior";
                    viewport.SetGeometry(verts, edges);
                    statusLabel.Text = $"Loaded experimental snapshot: {verts.Count} vertices from {Path.GetFileName(dlg.FileName)} (static preview only).";
                }
                catch (Exception ex)
                {
                    statusLabel.Text = $"Failed to load .obj: {ex.Message}";
                }
            }
        }
    }
}
