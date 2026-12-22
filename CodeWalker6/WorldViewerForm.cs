using CodeWalker;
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
using WireframeViewport = Rpf9Explorer.WireframeViewport;

namespace CodeWalker6
{
    /// <summary>GTA6/RPF9 world viewer -- the CodeWalker6 counterpart to the
    /// real CodeWalker.exe's WorldForm. Opens with its own game-exe/archive
    /// pickers (so it stands alone, same as every other CodeWalker*.exe), then
    /// streams the resolved world in progressively once an archive is picked.
    ///
    /// Mirrors the real CodeWalker's streaming architecture, not just its
    /// one-time-index pattern: the real pipeline (Space.GetVisibleYmaps ->
    /// GameFileCache's request queue -> WorldForm.ContentThread) never
    /// blocks on resolving/decoding the whole world before showing
    /// something. Here: every world file's cheap data (entities, positions,
    /// the real CMapData streaming-extents box) is read up front -- that
    /// part genuinely is cheap, just scalar field reads off bytes already in
    /// memory -- but the EXPENSIVE part (decoding each entity's actual
    /// drawable mesh) is deferred into a priority queue ordered by distance
    /// from an initial camera position, drained in small batches by a
    /// background timer, so the viewport starts showing nearby geometry
    /// almost immediately and fills in the rest progressively instead of
    /// blocking on the entire archive up front.
    ///
    /// Keeps a slice of the real CodeWalker WorldForm's feature set that
    /// still makes sense here: an entity list (placement browsing -- click
    /// one to recenter the camera on it; no move/edit, since there's no
    /// RPF9 world-file ENCODER yet, only a decoder) and WASD+mouse fly
    /// navigation instead of the plain orbit view used elsewhere.</summary>
    public class WorldViewerForm : Form
    {
        private Button openGameBtn, openArchiveBtn;
        private Label topStatusLabel;
        private WireframeViewport viewport;
        private ListBox entityList;
        private Label statusLabel;
        private System.Windows.Forms.Timer drainTimer;

        private Rpf9Crypto crypto;
        private FileStream pickFs;
        private string archivePath;
        private FileStream streamFs;
        private readonly Dictionary<long, Rpf9Toc> tocCache = new Dictionary<long, Rpf9Toc>();

        // Built once, right when an archive is opened -- mirrors the real
        // CodeWalker's own GameFileCache.InitMapDicts(), which builds
        // YmapDict once at startup (eager, in-memory, no per-view rescan, no
        // disk cache). GTA5's YmapDict is cheap to build because .ymap
        // entries carry real names in their RPF directory listing; RPF9 has
        // no such per-asset names (TOC NameHash is pack-level only --
        // confirmed against real data), so this one has to decode content to
        // find embedded names, but the *pattern* -- scan once at open, keep
        // in memory -- is the same real one, not a SixNG-style disk cache.
        private Dictionary<uint, (long BasePos, uint Row)> worldNameIndex;
        private List<(long BasePos, uint Row)> worldFileLocations;

        private class PendingEntity
        {
            public uint ArchetypeHash;
            public Vector3 Pos;
            public Vector3 Scale;
            public Quaternion Rotation;
            public bool Decoded;
        }
        private List<PendingEntity> pending = new List<PendingEntity>();

        private class PlacedEntity
        {
            public uint ArchetypeHash;
            public Vector3 Pos;
            public Vector3 Scale;
            public Vector3[] Positions; // world-space, already transformed
            public uint[] Indices;
        }
        private List<PlacedEntity> placed = new List<PlacedEntity>();

        private int totalEntities, unresolved, decodeFailed, worldFilesRead;
        private const int BatchPerTick = 15;

        public WorldViewerForm()
        {
            Text = "CodeWalker6 - World Viewer";
            Width = 1100;
            Height = 750;

            var topPanel = new Panel { Dock = DockStyle.Top, Height = 36 };
            openGameBtn = new Button { Text = "Set game exe...", Left = 8, Top = 6, Width = 130 };
            openGameBtn.Click += (s, e) => PickGameExe();
            openArchiveBtn = new Button { Text = "Open archive...", Left = 146, Top = 6, Width = 130, Enabled = false };
            openArchiveBtn.Click += (s, e) => PickArchive();
            topStatusLabel = new Label { Left = 284, Top = 10, Width = 780, AutoSize = false, Text = "Set the game exe first (needed for Rpf9Crypto)." };
            topPanel.Controls.Add(openGameBtn);
            topPanel.Controls.Add(openArchiveBtn);
            topPanel.Controls.Add(topStatusLabel);

            var split = new SplitContainer { Dock = DockStyle.Fill, SplitterDistance = 280 };
            entityList = new ListBox { Dock = DockStyle.Fill, Font = new System.Drawing.Font("Consolas", 9) };
            entityList.SelectedIndexChanged += (s, e) => FocusSelectedEntity();
            split.Panel1.Controls.Add(entityList);

            var rightPanel = new Panel { Dock = DockStyle.Fill };
            viewport = new WireframeViewport { Dock = DockStyle.Fill };
            statusLabel = new Label { Dock = DockStyle.Bottom, Height = 46, Text = "Open a GTA6 archive (e.g. levels.rpf) to start streaming the world.", AutoSize = false };
            rightPanel.Controls.Add(viewport);
            rightPanel.Controls.Add(statusLabel);
            split.Panel2.Controls.Add(rightPanel);

            Controls.Add(split);
            Controls.Add(topPanel);

            FormClosed += (s, e) => { drainTimer?.Stop(); streamFs?.Dispose(); pickFs?.Dispose(); crypto?.Dispose(); };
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
                    openArchiveBtn.Enabled = true;
                    topStatusLabel.Text = $"Crypto ready: {Path.GetFileName(dlg.FileName)}. Now open an archive.";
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
                    pickFs?.Dispose();
                    pickFs = new FileStream(dlg.FileName, FileMode.Open, FileAccess.Read, FileShare.Read);
                    archivePath = dlg.FileName;
                    openGameBtn.Enabled = false;
                    openArchiveBtn.Enabled = false;
                    topStatusLabel.Text = $"Opened {Path.GetFileName(dlg.FileName)}. Building world index (one-time scan)...";
                    _ = BuildWorldIndexAndStreamAsync(dlg.FileName);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, $"Failed to open archive: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private async Task BuildWorldIndexAndStreamAsync(string path)
        {
            using (var scanFs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var (index, worldFiles) = await Task.Run(() => ScanForWorldIndex(scanFs));
                worldNameIndex = index;
                worldFileLocations = worldFiles;
                topStatusLabel.Text = $"World index ready: {index.Count} named entries, {worldFiles.Count} world files found.";
            }
            await StartStreamingAsync();
        }

        private (Dictionary<uint, (long, uint)> Index, List<(long, uint)> WorldFiles) ScanForWorldIndex(FileStream scanFs)
        {
            var index = new Dictionary<uint, (long, uint)>();
            var worldFiles = new List<(long, uint)>();

            void Scan(long basePos, int depth)
            {
                if (depth > 6) return;
                Rpf9Toc toc;
                try { toc = Rpf9Toc.Open(crypto, scanFs, basePos); } catch { return; }
                if (!toc.HasEntries()) return;
                foreach (var e in toc.Files())
                {
                    // TOC NameHash is NOT a per-asset model-name hash -- confirmed
                    // against real data: present only on root/pack-level entries,
                    // so it can't be what a world entity's Archetype hash resolves
                    // against. The real per-asset name is the embedded content
                    // label found by Rpf9Content.FindResourceName -- confirmed by
                    // matching real world archetype hashes against
                    // joaat(embedded name). Index by that.
                    if (e.Resource.HasValue && e.Unpacked > 0 && e.Unpacked <= 8 * 1024 * 1024)
                    {
                        try
                        {
                            var stored = ReadStored(scanFs, crypto, basePos, e);
                            bool rawDeflate = (e.Flags & Rpf9Toc.FlagRawDeflate) != 0;
                            var blocks = Rpf9Content.InflateBlocks(stored, e.Unpacked, rawDeflate);
                            if (blocks.Count > 0)
                            {
                                var nameHit = Rpf9Content.FindResourceName(blocks[0]);
                                if (nameHit.HasValue)
                                {
                                    void Index(string n)
                                    {
                                        uint h = Rpf9Hashes.Joaat(n);
                                        if (!index.ContainsKey(h)) index[h] = (basePos, e.Row);
                                    }
                                    Index(nameHit.Value.Name);
                                    int dot = nameHit.Value.Name.LastIndexOf('.');
                                    if (dot > 0) Index(nameHit.Value.Name.Substring(0, dot));
                                }
                                if (Rpf9Meta.IsMeta(blocks[0]))
                                {
                                    var wf = Rpf9World.ReadFile(blocks[0]);
                                    if (wf != null && wf.Entities.Count > 0) worldFiles.Add((basePos, e.Row));
                                }
                            }
                        }
                        catch { }
                    }

                    long childAbs = basePos + (long)e.Offset;
                    try
                    {
                        var childToc = Rpf9Toc.Open(crypto, scanFs, childAbs);
                        if (childToc.HasEntries()) Scan(childAbs, depth + 1);
                    }
                    catch { }
                }
            }
            Scan(0, 0);
            return (index, worldFiles);
        }

        private async Task StartStreamingAsync()
        {
            streamFs = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);

            // Cheap pass: read every world file's entities (position/rotation/scale
            // only -- no drawable decode yet). This is the part that's genuinely
            // inexpensive (scalar reads off bytes already decompressed for the
            // IsMeta/FindResourceName check the index scan already did once),
            // unlike resolving+decoding every entity's actual mesh up front.
            pending = await Task.Run(ReadAllEntitiesCheaply);
            SetStatus($"Read {worldFilesRead} world files, {pending.Count} entities (of {totalEntities} total; {unresolved} have no archetype match in the index). Streaming nearest first...");

            if (pending.Count > 0)
            {
                // Real GameFileCache has an actual player/camera position to stream
                // around from frame one; we don't, so the best real-data proxy is
                // the centroid of the very first world file's own entities -- same
                // idea as "spawn roughly where the first loaded map area is".
                var first = pending.Take(200).Aggregate(Vector3.Zero, (acc, p) => acc + p.Pos) / Math.Min(200, pending.Count);
                viewport.JumpTo(first + new Vector3(0, -40, 20), first);
            }

            drainTimer = new System.Windows.Forms.Timer { Interval = 50 };
            drainTimer.Tick += (s, e) => _ = DrainBatchAsync();
            drainTimer.Start();
        }

        private bool draining;
        private async Task DrainBatchAsync()
        {
            if (draining) return;
            draining = true;
            try
            {
                var camPos = viewport.CameraPosition;
                // Re-prioritize toward the current camera position every tick --
                // cheap (just a partial sort over what's left) and is what makes
                // flying toward new territory stream that territory in first,
                // mirroring Space.GetVisibleYmaps being re-queried as the camera
                // moves rather than computed once.
                var batch = await Task.Run(() =>
                {
                    var undecoded = pending.Where(p => !p.Decoded).ToList();
                    if (undecoded.Count == 0) return undecoded;
                    return undecoded.OrderBy(p => Vector3.DistanceSquared(p.Pos, camPos)).Take(BatchPerTick).ToList();
                });
                if (batch.Count == 0)
                {
                    drainTimer.Stop();
                    SetStatus($"Streaming complete. World files: {worldFileLocations.Count}   Entities: {totalEntities}   Rendered: {placed.Count}   Not in index: {unresolved}   Failed to decode: {decodeFailed}\n" +
                              "Real rotation+scale applied (confirmed real data). WASD/arrows + Q/E to fly, drag to look, wheel to zoom.");
                    return;
                }

                var newPlaced = await Task.Run(() => DecodeBatch(batch));
                foreach (var p in newPlaced) p.Entity.Decoded = true;
                placed.AddRange(newPlaced.Select(p => p.Result).Where(r => r != null));

                var newEdges = new List<(Vector3, Vector3, Color)>();
                foreach (var p in newPlaced)
                {
                    if (p.Result == null) continue;
                    var r = p.Result;
                    for (int i = 0; i + 2 < r.Indices.Length; i += 3)
                    {
                        var a = r.Positions[r.Indices[i]];
                        var b = r.Positions[r.Indices[i + 1]];
                        var c = r.Positions[r.Indices[i + 2]];
                        newEdges.Add((a, b, Color.LightBlue));
                        newEdges.Add((b, c, Color.LightBlue));
                        newEdges.Add((c, a, Color.LightBlue));
                    }
                    entityList.Items.Add($"0x{r.ArchetypeHash:x8}  pos=({r.Pos.X:f1},{r.Pos.Y:f1},{r.Pos.Z:f1})  verts={r.Positions.Length}");
                }
                if (newEdges.Count > 0) viewport.AppendGeometry(newEdges);

                int remaining = pending.Count(p => !p.Decoded);
                SetStatus($"Streaming... rendered {placed.Count}/{pending.Count} entities ({remaining} queued). Failed: {decodeFailed}\n" +
                          "Real rotation+scale applied. WASD/arrows + Q/E to fly, drag to look, wheel to zoom.");
            }
            finally { draining = false; }
        }

        private void SetStatus(string text)
        {
            if (InvokeRequired) { Invoke(new Action(() => statusLabel.Text = text)); return; }
            statusLabel.Text = text;
        }

        private static byte[] ReadStored(FileStream fs, Rpf9Crypto crypto, long basePos, Rpf9FileEntry e)
        {
            fs.Position = basePos + (long)e.Offset;
            byte[] storedFull = new byte[e.Stored];
            int got = 0;
            while (got < storedFull.Length) { int r = fs.Read(storedFull, got, storedFull.Length - got); if (r == 0) break; got += r; }
            byte[] stored = new byte[storedFull.Length - e.DataStart];
            Array.Copy(storedFull, e.DataStart, stored, 0, stored.Length);
            if (e.Crypto != null) crypto.StreamDecrypt(e.Crypto.KeyId, e.Crypto.Iv, stored);
            return stored;
        }

        /// <summary>Re-derives a real Rpf9FileEntry from an indexed (BasePos, Row)
        /// pair -- cheap (TOC metadata only, no content decode), cached per
        /// basePos within this form's own session so entries sharing an archive
        /// don't each re-open/re-parse the same TOC.</summary>
        private Rpf9FileEntry ResolveEntry(FileStream fs, long basePos, uint row)
        {
            if (!tocCache.TryGetValue(basePos, out var toc))
            {
                toc = Rpf9Toc.Open(crypto, fs, basePos);
                tocCache[basePos] = toc;
            }
            return toc.Files()[(int)row];
        }

        private List<PendingEntity> ReadAllEntitiesCheaply()
        {
            var result = new List<PendingEntity>();
            foreach (var (wfBase, wfRow) in worldFileLocations)
            {
                Rpf9WorldFile wf;
                try
                {
                    var wfEntry = ResolveEntry(streamFs, wfBase, wfRow);
                    var stored = ReadStored(streamFs, crypto, wfBase, wfEntry);
                    bool rawDeflate = (wfEntry.Flags & Rpf9Toc.FlagRawDeflate) != 0;
                    var plain = Rpf9Content.Inflate(stored, wfEntry.Unpacked, rawDeflate);
                    wf = Rpf9World.ReadFile(plain);
                }
                catch { continue; }
                if (wf == null) continue;
                worldFilesRead++;

                foreach (var ent in wf.Entities)
                {
                    totalEntities++;
                    if (!worldNameIndex.ContainsKey(ent.Archetype)) { unresolved++; continue; }
                    result.Add(new PendingEntity
                    {
                        ArchetypeHash = ent.Archetype,
                        Pos = new Vector3(ent.Pos[0], ent.Pos[1], ent.Pos[2]),
                        Scale = new Vector3(
                            ent.Scale[0] == 0 ? 1f : ent.Scale[0],
                            ent.Scale[1] == 0 ? 1f : ent.Scale[1],
                            ent.Scale[2] == 0 ? 1f : ent.Scale[2]),
                        Rotation = new Quaternion(ent.Rotation[0], ent.Rotation[1], ent.Rotation[2], ent.Rotation[3]),
                    });
                }
            }
            return result;
        }

        private List<(PendingEntity Entity, PlacedEntity Result)> DecodeBatch(List<PendingEntity> batch)
        {
            var outp = new List<(PendingEntity, PlacedEntity)>();
            foreach (var pe in batch)
            {
                PlacedEntity firstMesh = null;
                try
                {
                    var hit = worldNameIndex[pe.ArchetypeHash];
                    var hitEntry = ResolveEntry(streamFs, hit.BasePos, hit.Row);
                    var hitStored = ReadStored(streamFs, crypto, hit.BasePos, hitEntry);
                    bool hitRaw = (hitEntry.Flags & Rpf9Toc.FlagRawDeflate) != 0;
                    var blocks = Rpf9Content.InflateBlocks(hitStored, hitEntry.Unpacked, hitRaw, out int consumed);
                    long entryAbs = hit.BasePos + (long)hitEntry.Offset;
                    var model = Rpf9Drawable.ParseBlocksWithTail(blocks, 0, streamFs, entryAbs, hitEntry.DataStart, consumed);
                    foreach (var mesh in model.Meshes)
                    {
                        if (mesh.Positions.Length == 0) continue;
                        var placedMesh = new PlacedEntity
                        {
                            ArchetypeHash = pe.ArchetypeHash,
                            Pos = pe.Pos,
                            Scale = pe.Scale,
                            Positions = mesh.Positions.Select(p => pe.Rotation.Multiply(p * pe.Scale) + pe.Pos).ToArray(),
                            Indices = mesh.Indices,
                        };
                        if (firstMesh == null) firstMesh = placedMesh; else outp.Add((pe, placedMesh));
                    }
                }
                catch { decodeFailed++; }
                outp.Add((pe, firstMesh));
            }
            return outp;
        }

        private void FocusSelectedEntity()
        {
            int i = entityList.SelectedIndex;
            if (i < 0 || i >= placed.Count) return;
            var p = placed[i];
            viewport.JumpTo(p.Pos + new Vector3(0, -10, 5), p.Pos);
        }
    }
}
