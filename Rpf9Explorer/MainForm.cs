using CodeWalker.GameFiles;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using SharpDX;

namespace Rpf9Explorer
{
    public class MainForm : Form
    {
        private TreeView tree;
        private RichTextBox infoBox;
        private Button openGameBtn;
        private Button openArchiveBtn;
        private Button scanFolderBtn;
        private Label statusLabel;
        private WireframeViewport viewport;
        private Button exportObjBtn, importObjBtn;
        private Rpf9Collision selectedCollision;
        private Rpf9DrawableModel selectedModel;
        private Rpf9WorldFile selectedWorldFile;

        private Rpf9Crypto crypto;
        private readonly Dictionary<string, FileStream> streams = new Dictionary<string, FileStream>(StringComparer.OrdinalIgnoreCase);
        private string gameExePath;
        private string openArchivePath;

        /// <summary>One open FileStream per physical .rpf, cached -- a folder scan can have
        /// many top-level roots (separate files), unlike the single-archive case this was
        /// originally written for, where one stream served the whole tree (nested archives
        /// live at an offset inside the same physical file, not a separate one).</summary>
        private FileStream GetStream(string archivePath)
        {
            if (streams.TryGetValue(archivePath, out var s)) return s;
            s = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            streams[archivePath] = s;
            return s;
        }

        public MainForm()
        {
            Text = "RPF9 Explorer";
            Width = 1100;
            Height = 750;

            // Best-effort name coverage boost: merge the gta6-namehash project's resolved
            // dictionaries if this checkout has them next to the repo root. dictionary.json
            // first (bulk, lower confidence), confirmed.json second so it wins on conflicts.
            //
            // gta6-durtyfree/names.json is a different, independent source: real GTA6
            // datamined name lists (DurtyFree/gta-vi-data-dumps' DrawableList.ini,
            // FragmentList.ini, animDicts.json -- 280,766 real asset/anim-dict names, no
            // hashes given in that repo), joaat-hashed here (not trusted from the source).
            // These are real extracted game strings, not guesses, so a hash match is a
            // genuine name with the same residual 32-bit-collision caveat every other
            // hash-based entry in this dictionary already carries. Loaded last (lowest
            // trust among the three, since it hasn't been individually cross-checked
            // against this project's own archive the way the hand-verified entries in
            // Rpf9Hashes.Known have) so dictionary.json/confirmed.json still win on conflicts.
            try
            {
                var repoRoot = @"C:\project\rpfextract\gta6-namehash";
                var durtyFree = @"C:\project\rpfextract\gta6-durtyfree\names.json";
                Rpf9HashDict.MergeJsonFiles(
                    durtyFree,
                    Path.Combine(repoRoot, "dictionary.json"),
                    Path.Combine(repoRoot, "confirmed.json"));
            }
            catch { /* best-effort only -- built-in names still work without this */ }

            var topPanel = new Panel { Dock = DockStyle.Top, Height = 36 };
            openGameBtn = new Button { Text = "Set game exe...", Left = 8, Top = 6, Width = 130 };
            openGameBtn.Click += (s, e) => PickGameExe();
            openArchiveBtn = new Button { Text = "Open archive...", Left = 146, Top = 6, Width = 130, Enabled = false };
            openArchiveBtn.Click += (s, e) => PickArchive();
            scanFolderBtn = new Button { Text = "Scan folder...", Left = 284, Top = 6, Width = 110, Enabled = false };
            scanFolderBtn.Click += (s, e) => ScanFolder();
            var textureViewerBtn = new Button { Text = "Texture viewer...", Left = 402, Top = 6, Width = 120 };
            textureViewerBtn.Click += (s, e) => new TextureViewerForm().Show();
            statusLabel = new Label { Left = 530, Top = 10, Width = 550, AutoSize = false, Text = "Set the game exe first (needed for Rpf9Crypto)." };
            topPanel.Controls.Add(openGameBtn);
            topPanel.Controls.Add(openArchiveBtn);
            topPanel.Controls.Add(scanFolderBtn);
            topPanel.Controls.Add(textureViewerBtn);
            topPanel.Controls.Add(statusLabel);

            var split = new SplitContainer { Dock = DockStyle.Fill, SplitterDistance = 380 };
            tree = new TreeView { Dock = DockStyle.Fill };
            tree.BeforeExpand += Tree_BeforeExpand;
            tree.AfterSelect += Tree_AfterSelect;
            tree.NodeMouseDoubleClick += Tree_NodeMouseDoubleClick;
            split.Panel1.Controls.Add(tree);

            var rightSplit = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 260 };
            infoBox = new RichTextBox { Dock = DockStyle.Fill, Font = new System.Drawing.Font("Consolas", 9), ReadOnly = true, WordWrap = false };
            rightSplit.Panel1.Controls.Add(infoBox);

            var viewportPanel = new Panel { Dock = DockStyle.Fill };
            viewport = new WireframeViewport { Dock = DockStyle.Fill };
            var objBtnPanel = new Panel { Dock = DockStyle.Bottom, Height = 32 };
            exportObjBtn = new Button { Text = "Export OBJ...", Left = 8, Top = 4, Width = 120, Enabled = false };
            exportObjBtn.Click += (s, e) => ExportObj();
            importObjBtn = new Button { Text = "Import OBJ...", Left = 136, Top = 4, Width = 120, Enabled = false };
            importObjBtn.Click += (s, e) => ImportObj();
            objBtnPanel.Controls.Add(exportObjBtn);
            objBtnPanel.Controls.Add(importObjBtn);
            viewportPanel.Controls.Add(viewport);
            viewportPanel.Controls.Add(objBtnPanel);
            rightSplit.Panel2.Controls.Add(viewportPanel);

            split.Panel2.Controls.Add(rightSplit);

            Controls.Add(split);
            Controls.Add(topPanel);
        }

        private void PickGameExe()
        {
            using (var dlg = new OpenFileDialog { Filter = "Game executable (*.exe)|*.exe", Title = "Select the GTA6 game exe" })
            {
                if (dlg.ShowDialog() != DialogResult.OK) return;
                try
                {
                    crypto?.Dispose();
                    crypto = new Rpf9Crypto(dlg.FileName);
                    gameExePath = dlg.FileName;
                    openArchiveBtn.Enabled = true;
                    scanFolderBtn.Enabled = true;
                    statusLabel.Text = $"Crypto ready: {Path.GetFileName(dlg.FileName)}. Now open an archive or scan a folder.";
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, $"Failed to set up crypto: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void PickArchive()
        {
            using (var dlg = new OpenFileDialog { Filter = "RPF9 archive (*.rpf)|*.rpf|All files (*.*)|*.*", Title = "Select an RPF9 archive" })
            {
                if (dlg.ShowDialog() != DialogResult.OK) return;
                try
                {
                    var root = Rpf9TreeRoot.OpenRoot(crypto, GetStream(dlg.FileName), dlg.FileName);

                    tree.Nodes.Clear();
                    var rootNode = MakeTreeNode(root);
                    tree.Nodes.Add(rootNode);
                    rootNode.Expand();
                    openArchivePath = dlg.FileName;
                    statusLabel.Text = $"Opened {Path.GetFileName(dlg.FileName)}: {root.Toc.Files().Count} entries at root.";
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, $"Failed to open archive: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void ScanFolder()
        {
            using (var dlg = new FolderBrowserDialog { Description = "Select the GTA6 install folder (or any folder containing .rpf files) -- every .rpf found underneath becomes its own tree root, opened lazily on expand." })
            {
                if (dlg.ShowDialog() != DialogResult.OK) return;
                string[] files;
                try
                {
                    files = Directory.GetFiles(dlg.SelectedPath, "*.rpf", SearchOption.AllDirectories);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, $"Failed to scan folder: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);

                tree.Nodes.Clear();
                foreach (var path in files)
                {
                    var rel = Path.GetRelativePath(dlg.SelectedPath, path);
                    var n = new Rpf9Node { Archive = path, IsLazyRoot = true, DisplayName = rel };
                    var tn = new TreeNode(rel) { Tag = n };
                    tn.Nodes.Add(new TreeNode("...")); // lazy-expand placeholder: opens the .rpf's TOC only when expanded
                    tree.Nodes.Add(tn);
                }
                openArchivePath = null;
                statusLabel.Text = $"Found {files.Length} .rpf file(s) under {dlg.SelectedPath}. Expand one to open it.";
            }
        }

        private TreeNode MakeTreeNode(Rpf9Node n)
        {
            var label = n.DisplayName;
            if (n.Entry != null)
            {
                string tag = n.Entry.Resource.HasValue ? $" res={n.Entry.Resource.Value.ResourceType}" : "";
                string nh = n.Entry.NameHash.HasValue ? $" nh={n.Entry.NameHash.Value:x8}" : "";
                label += $"  [stored={n.Entry.Stored} unpacked={n.Entry.Unpacked}{tag}{nh}]";
            }
            var tn = new TreeNode(label) { Tag = n };
            if (n.IsFolder) tn.Nodes.Add(new TreeNode("...")); // lazy-expand placeholder
            return tn;
        }

        private void Tree_BeforeExpand(object sender, TreeViewCancelEventArgs e)
        {
            var node = e.Node;
            if (node.Nodes.Count == 1 && node.Nodes[0].Text == "...")
            {
                var n = (Rpf9Node)node.Tag;
                if (n.IsLazyRoot && n.Toc == null)
                {
                    try
                    {
                        var root = Rpf9TreeRoot.OpenRoot(crypto, GetStream(n.Archive), n.Archive);
                        n.Toc = root.Toc;
                        n.IsLazyRoot = false;
                    }
                    catch (Exception ex)
                    {
                        node.Nodes.Clear();
                        node.Nodes.Add(new TreeNode($"(failed to open: {ex.Message})"));
                        e.Cancel = false;
                        return;
                    }
                }
                node.Nodes.Clear();
                foreach (var child in n.GetChildren(crypto, GetStream(n.Archive)))
                {
                    node.Nodes.Add(MakeTreeNode(child));
                }
                if (node.Nodes.Count == 0) node.Nodes.Add(new TreeNode("(empty)"));
            }
        }

        private void Tree_AfterSelect(object sender, TreeViewEventArgs e)
        {
            var n = e.Node.Tag as Rpf9Node;
            if (n == null) return;
            ShowEntry(n);
        }

        /// <summary>Double-click opens a dedicated viewer window for a known file type
        /// (model or collision bound) -- the same idea as double-clicking a recognized
        /// file in CodeWalker's main RPF Explorer. Folders/archives just expand/collapse
        /// (TreeView's own default double-click behavior), so this only acts on a leaf.</summary>
        private void Tree_NodeMouseDoubleClick(object sender, TreeNodeMouseClickEventArgs e)
        {
            var n = e.Node.Tag as Rpf9Node;
            if (n == null || n.Entry == null || n.IsFolder) return;

            Rpf9DecodedEntry decoded;
            try
            {
                decoded = Rpf9EntryDecode.Decode(crypto, GetStream(n.Archive), n.Parent.BasePos, n.Entry);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Failed to decode entry: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            if (!Rpf9EntryDecode.HasViewableContent(decoded))
            {
                string reason = decoded.DecodeError != null ? decoded.DecodeError.Message
                    : decoded.WorldFile != null ? "this is a world file (entities/archetypes) -- use CodeWalker6 (separate app) to see it resolved and streamed, not a single drawable/bound"
                    : decoded.SoftBodyText != null ? "this is soft-body data -- see the info panel's dump, no 3D viewer for this type yet"
                    : decoded.Fragment != null ? "this is fragment physics data (rigid-body archetype, breakable groups, collision) -- see the info panel's dump, no 3D viewer for this type yet"
                    : "no model or collision bound was found in this entry -- see the info panel for a hex dump";
                MessageBox.Show(this, reason, "Nothing to view", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var viewerForm = new Rpf9ViewerForm(e.Node.Text, decoded);
            viewerForm.Show(this);
        }

        private void ShowEntry(Rpf9Node n)
        {
            var sb = new StringBuilder();
            if (n.Entry == null)
            {
                sb.AppendLine($"Root archive: {n.Archive}");
                sb.AppendLine($"Entries: {n.Toc.Files().Count}");
                infoBox.Text = sb.ToString();
                return;
            }

            selectedCollision = null;
            selectedModel = null;
            selectedWorldFile = null;
            viewport.SetGeometry(Enumerable.Empty<Vector3>(), new System.Collections.Generic.List<(Vector3, Vector3, System.Drawing.Color)>());
            exportObjBtn.Enabled = false;
            importObjBtn.Enabled = false;

            var e = n.Entry;
            sb.AppendLine($"Row: {e.Row}");
            sb.AppendLine($"Offset (within parent TOC base): 0x{e.Offset:x}");
            sb.AppendLine($"Stored: {e.Stored}   Unpacked: {e.Unpacked}");
            sb.AppendLine($"Flags: 0x{e.Flags:x}");
            if (e.NameHash.HasValue) sb.AppendLine($"NameHash: 0x{e.NameHash.Value:x8}");
            if (e.Resource.HasValue) sb.AppendLine($"Resource: Q=0x{e.Resource.Value.Q:x} Type={e.Resource.Value.ResourceType}");
            if (e.Crypto != null) sb.AppendLine($"Crypto: KeyId={e.Crypto.KeyId} Kind={e.Crypto.Kind}");
            sb.AppendLine(n.IsFolder ? "(nested archive -- see tree)" : "(leaf entry)");

            if (!n.IsFolder)
            {
                try
                {
                    var stored = Rpf9ContentReader.ReadStoredDecrypted(crypto, GetStream(n.Archive), n.Parent.BasePos, e);
                    bool rawDeflate = (e.Flags & Rpf9Toc.FlagRawDeflate) != 0;
                    var blocks = Rpf9Content.InflateBlocks(stored, e.Unpacked, rawDeflate, out int consumed);
                    sb.AppendLine();
                    sb.AppendLine($"Decoded {blocks.Count} chunk(s): [{string.Join(", ", blocks.Select(b => b.Length))}]");
                    if (blocks.Count > 0)
                    {
                        var name = Rpf9Content.FindResourceName(blocks[0]);
                        if (name.HasValue) sb.AppendLine($"Embedded name: \"{name.Value.Name}\" ({name.Value.Tag})");

                        bool isBound = false;
                        try { isBound = Rpf9Bounds.IsBound(blocks[0]); } catch { }
                        if (isBound)
                        {
                            try
                            {
                                var col = Rpf9Bounds.Decode(blocks[0]);
                                if (col != null)
                                {
                                    selectedCollision = col;
                                    sb.AppendLine();
                                    sb.AppendLine($"Collision bound: triangles={col.Stats.Triangles} boxes={col.Stats.Boxes} spheres={col.Stats.Spheres} capsules={col.Stats.Capsules} cylinders={col.Stats.Cylinders} children={col.Stats.Children} materials={col.ByMaterial.Count}");
                                    ShowCollisionInViewport(col);
                                    exportObjBtn.Enabled = true;
                                    importObjBtn.Enabled = true;
                                }
                            }
                            catch (Exception bex) { sb.AppendLine($"Bound decode failed: {bex.Message}"); }
                        }
                        else
                        {
                            try
                            {
                                long entryAbs = Rpf9ContentReader.EntryAbsolute(n.Parent.BasePos, e);
                                var model = Rpf9Drawable.ParseBlocksWithTail(blocks, 0, GetStream(n.Archive), entryAbs, e.DataStart, consumed);
                                selectedModel = model;
                                int totalVerts = model.Meshes.Sum(m => m.Positions.Length);
                                int totalTris = model.Meshes.Sum(m => m.Indices.Length / 3);
                                sb.AppendLine();
                                sb.AppendLine($"Drawable: \"{model.Name}\", {model.Meshes.Count} mesh(es), {totalVerts} verts, {totalTris} tris, {model.Materials.Count} materials");
                                ShowModelInViewport(model);
                                exportObjBtn.Enabled = true;
                                importObjBtn.Enabled = true;
                            }
                            catch { /* not a drawable -- try world-file last */ }

                            if (selectedModel == null)
                            {
                                try
                                {
                                    var world = Rpf9World.ReadFile(blocks[0]);
                                    if (world != null)
                                    {
                                        selectedWorldFile = world;
                                        sb.AppendLine();
                                        sb.AppendLine($"World file: NameHash=0x{world.NameHash:x8} ParentHash=0x{world.ParentHash:x8} entities={world.Entities.Count} archetypes={world.Archetypes.Count}");
                                        sb.AppendLine("Use CodeWalker6 (separate app) to see the whole resolved, streamed world, not just this one file.");
                                    }
                                }
                                catch { /* not a world file either -- leave hex dump as the only view */ }
                            }
                        }

                        if (e.Resource.HasValue && e.Resource.Value.ResourceType == 88)
                        {
                            try { sb.Append(SoftBodyInspect.Describe(blocks[0], e.Resource.Value.ResourceType)); }
                            catch (Exception sbex) { sb.AppendLine(); sb.AppendLine($"Soft-body inspection failed: {sbex.Message}"); }
                        }

                        if (e.Resource.HasValue && e.Resource.Value.ResourceType == 3 && blocks.Count >= 2)
                        {
                            try
                            {
                                var frag = Rpf9Fragment.ParseBlocks(blocks);
                                sb.AppendLine();
                                sb.AppendLine($"Fragment physics: archetype=\"{frag.Archetype.Name}\" mass={frag.Archetype.Mass:F1} groups={frag.Groups.Count} children={frag.Children.Count} rotationLimits={frag.RotationLimits.Count} translationLimits={frag.TranslationLimits.Count}");
                                sb.AppendLine($"  Centre of gravity: {frag.CentreOfGravity}   Bounding sphere: centre=({frag.BoundingSphere.X:F2},{frag.BoundingSphere.Y:F2},{frag.BoundingSphere.Z:F2}) r={frag.BoundingSphere.W:F2}");
                                foreach (var g in frag.Groups)
                                {
                                    var flagNames = Rpf9Fragment.GroupFlags.Where(f => (frag.Groups[g.Index].Flags[f.Word] & (1u << f.Bit)) != 0).Select(f => f.Name + (f.Confirmed ? "" : "?"));
                                    sb.AppendLine($"  Group {g.Index}: bone={g.Bone} parent={(g.Parent.HasValue ? g.Parent.Value.ToString() : "-")} children=[{g.FirstChild}..{g.ChildEnd}) mass={g.Mass:F2} strength={g.Strength:F1} flags=[{string.Join(",", flagNames)}]");
                                }
                                int withFullGeom = frag.Children.Count(c => c.FullBound != null);
                                sb.AppendLine($"  {withFullGeom}/{frag.Children.Count} children have full collision geometry decoded (vs. just the bound summary header)");
                            }
                            catch (Exception fex) { sb.AppendLine(); sb.AppendLine($"Fragment physics decode failed: {fex.Message}"); }
                        }

                        sb.AppendLine();
                        sb.AppendLine("First chunk hex dump (first 512 bytes):");
                        sb.AppendLine(HexDump(blocks[0], 512));
                    }
                }
                catch (Exception ex)
                {
                    sb.AppendLine();
                    sb.AppendLine($"Decode failed: {ex.Message}");
                }
            }

            infoBox.Text = sb.ToString();
        }

        private void ShowCollisionInViewport(Rpf9Collision col)
        {
            var points = new System.Collections.Generic.List<Vector3>();
            var edges = new System.Collections.Generic.List<(Vector3, Vector3, System.Drawing.Color)>();
            foreach (var mat in col.ByMaterial.Values)
            {
                points.AddRange(mat.Positions);
                for (int i = 0; i + 2 < mat.Indices.Count; i += 3)
                {
                    var a = mat.Positions[(int)mat.Indices[i]];
                    var b = mat.Positions[(int)mat.Indices[i + 1]];
                    var c = mat.Positions[(int)mat.Indices[i + 2]];
                    edges.Add((a, b, System.Drawing.Color.LightGreen));
                    edges.Add((b, c, System.Drawing.Color.LightGreen));
                    edges.Add((c, a, System.Drawing.Color.LightGreen));
                }
            }
            foreach (var prim in col.Primitives)
            {
                points.Add(prim.A); points.Add(prim.B);
                edges.Add((prim.A, prim.B, System.Drawing.Color.Orange));
            }
            viewport.SetGeometry(points, edges);
        }

        private void ShowModelInViewport(Rpf9DrawableModel model)
        {
            var points = new System.Collections.Generic.List<Vector3>();
            var edges = new System.Collections.Generic.List<(Vector3, Vector3, System.Drawing.Color)>();
            foreach (var mesh in model.Meshes)
            {
                points.AddRange(mesh.Positions);
                for (int i = 0; i + 2 < mesh.Indices.Length; i += 3)
                {
                    var a = mesh.Positions[mesh.Indices[i]];
                    var b = mesh.Positions[mesh.Indices[i + 1]];
                    var c = mesh.Positions[mesh.Indices[i + 2]];
                    edges.Add((a, b, System.Drawing.Color.LightBlue));
                    edges.Add((b, c, System.Drawing.Color.LightBlue));
                    edges.Add((c, a, System.Drawing.Color.LightBlue));
                }
            }
            viewport.SetGeometry(points, edges);
        }

        private void ExportObj()
        {
            if (selectedCollision == null && selectedModel == null) return;
            using (var dlg = new SaveFileDialog { Filter = "Wavefront OBJ (*.obj)|*.obj", FileName = selectedModel != null ? $"{selectedModel.Name ?? "model"}.obj" : "bound.obj" })
            {
                if (dlg.ShowDialog() != DialogResult.OK) return;
                if (selectedModel != null) ObjExport.ExportDrawable(selectedModel, dlg.FileName);
                else ObjExport.ExportCollision(selectedCollision, dlg.FileName);
                MessageBox.Show(this, "Exported. Open in Blender via File > Import > Wavefront (.obj).", "Export OBJ", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private void ImportObj()
        {
            using (var dlg = new OpenFileDialog { Filter = "Wavefront OBJ (*.obj)|*.obj" })
            {
                if (dlg.ShowDialog() != DialogResult.OK) return;
                var parsed = ObjExport.Import(dlg.FileName);
                var points = parsed.Positions;
                var edges = new System.Collections.Generic.List<(Vector3, Vector3, System.Drawing.Color)>();
                for (int i = 0; i + 2 < parsed.Indices.Count; i += 3)
                {
                    var a = parsed.Positions[(int)parsed.Indices[i]];
                    var b = parsed.Positions[(int)parsed.Indices[i + 1]];
                    var c = parsed.Positions[(int)parsed.Indices[i + 2]];
                    edges.Add((a, b, System.Drawing.Color.Cyan));
                    edges.Add((b, c, System.Drawing.Color.Cyan));
                    edges.Add((c, a, System.Drawing.Color.Cyan));
                }
                viewport.SetGeometry(points, edges);
                MessageBox.Show(this, $"Imported {parsed.Positions.Count} vertices, {parsed.Indices.Count / 3} triangles -- shown in the viewport.\n\nNote: writing this back into the actual RPF9 bound resource isn't implemented yet (that needs a resource encoder; this session only built decoders). This is inspect-only for now.", "Import OBJ", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private static string HexDump(byte[] data, int max)
        {
            var sb = new StringBuilder();
            int n = Math.Min(data.Length, max);
            for (int i = 0; i < n; i += 16)
            {
                sb.Append($"{i:x6}  ");
                int lineLen = Math.Min(16, n - i);
                for (int j = 0; j < 16; j++) sb.Append(j < lineLen ? $"{data[i + j]:x2} " : "   ");
                sb.Append(" ");
                for (int j = 0; j < lineLen; j++)
                {
                    byte b = data[i + j];
                    sb.Append(b >= 0x20 && b < 0x7f ? (char)b : '.');
                }
                sb.AppendLine();
            }
            return sb.ToString();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            foreach (var s in streams.Values) s.Dispose();
            crypto?.Dispose();
        }
    }
}
