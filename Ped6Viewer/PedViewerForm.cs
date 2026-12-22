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
    /// <summary>GTA6/RPF9 ped + animal skeleton/skinned-mesh viewer -- the
    /// CodeWalker6 counterpart to the real CodeWalker Ped Viewer. Scope,
    /// honestly: this shows the real bind-pose skeleton (a real, verified
    /// stick figure built from CodeWalker.Core's Rpf9Skeleton bind matrices)
    /// and can overlay selected component drawables (hand/head/torso/legs/
    /// feet/... for humans; body/fur/eye/etc for animals). It does NOT pose a
    /// mesh onto a non-bind pose yet -- that needs animation/clip data this
    /// session hasn't researched, so an overlay is shown exactly as stored
    /// (its own bind pose), not deformed -- confirmed this session that GTA6
    /// ped-part meshes are already stored in shared model space matching the
    /// skeleton, so no placement transform is actually needed for static
    /// display (verified: a head mesh's own bbox top matches the real
    /// skeleton's SKEL_Head pivot almost exactly). There is no real D3D11/
    /// textured rendering yet either (GDI+ wireframe only, same as the rest
    /// of this fork's GTA6 viewers) -- a "texture" pick here means picking a
    /// specific real variant resource (e.g. "..._ws00_full" vs
    /// "..._ws01_full"), not applying a texture map.
    ///
    /// Animals are a separate species system from humans, not another human
    /// body type: each animal has its own skeleton fragment (same "ft" tag
    /// and bone-record format as the human ambient_* skeletons, confirmed
    /// this session against real dog/horse/eagle/snake skeletons -- 67 to
    /// 135 bones, all decode cleanly) named after the species itself (e.g.
    /// "crm_dog_shepherdgerman_m_00"), with its body/fur/eye drawables as
    /// SEPARATE "dr" resources elsewhere in the archive, named
    /// "&lt;species&gt;_&lt;part&gt;" (e.g.
    /// "crm_dog_shepherdgerman_m_00_fur_body_short_00") -- confirmed: trying
    /// to pull a main drawable out of the skeleton fragment itself
    /// (Rpf9Fragment.ParseBlocks().MainDrawable) came back null for every
    /// animal tried, while the separately-named "dr" resources are real,
    /// decodable drawables.</summary>
    public class PedViewerForm : Form
    {
        private Button openGameBtn, openArchiveBtn;
        private Label topStatusLabel;
        private RadioButton humanModeRadio, animalModeRadio;
        private RadioButton maleRadio, femaleRadio, kidRadio, infantRadio;
        private ComboBox speciesCombo;
        private ComboBox categoryCombo;
        private ListBox itemList;
        private Button clearOverlaysBtn;
        private WireframeViewport viewport;
        private Label statusLabel;

        private Rpf9Crypto crypto;
        private FileStream pickFs;
        private string archivePath;

        // (BasePos, Row) of each confirmed reference human skeleton fragment
        // (ambient_malebody etc), found once at archive-open time -- same
        // "build once, keep in memory" pattern as Rpf9Explorer/CodeWalker6's
        // own world-index scans.
        private readonly Dictionary<string, (long BasePos, uint Row)> skeletonFragments = new Dictionary<string, (long, uint)>();
        // Every real animal skeleton fragment found the same way, keyed by
        // species name (e.g. "crm_dog_shepherdgerman_m_00").
        private readonly Dictionary<string, (long BasePos, uint Row)> animalSkeletons = new Dictionary<string, (long, uint)>();
        // Every real "dr"-tagged drawable found during the scan, unfiltered --
        // human components are grouped from this by CategoryOf below; an
        // animal's parts are filtered from this by name prefix at selection
        // time (its own species name + "_"), since there's no fixed keyword
        // list for animal part names the way there is for human ones.
        private readonly List<(string Name, long BasePos, uint Row)> allDrItems = new List<(string, long, uint)>();
        // Every real VARIATION (outfit/wardrobe, struct 0xa9d57751) object
        // found during the scan -- see Rpf9Variation.cs for what's decoded
        // and confirmed real. Surfaced here purely additively: no real
        // correlation between a VARIATION object's hash fields and a
        // specific ped body type (male/female) was found this session (a
        // full-archive joaat match against every real "dr" drawable name
        // came back 0 hits), so this list is NOT filtered or labeled by sex
        // -- it's shown honestly as "every outfit variation found", not
        // tied to whichever skeleton/body type is currently selected.
        private readonly List<Rpf9Variation> allVariations = new List<Rpf9Variation>();
        // Every real ITEM (struct 0xf795e8ba) found during the scan, keyed
        // by its own id -- a VARIATION's LinkedItems entries resolve through
        // this (see Rpf9Variation.cs's Rpf9Item doc comment). Confirmed real
        // this session: 89.3% of real VARIATION->ITEM links resolve against
        // a real full-archive scan. No male/female link found here either
        // (re-tried with the CORRECT 64-bit MurmurHash3 asset_id scheme,
        // not the 32-bit joaat used in an earlier failed attempt -- still
        // 0 matches between 11,871 real item texture hashes and 9,146 real
        // drawable names, confirmed negative, not just untried).
        private readonly Dictionary<uint, Rpf9Item> itemsById = new Dictionary<uint, Rpf9Item>();
        private Button variationsBtn;
        private Button softBodyBtn;
        private SoftBodyPanelForm softBodyPanel;
        // Human components grouped by slot category (see CategoryOf), built
        // once after the scan from allDrItems.
        private readonly Dictionary<string, List<(string Name, long BasePos, uint Row)>> itemsByCategory = new Dictionary<string, List<(string, long, uint)>>();

        // Whatever itemList currently shows items from (human category items,
        // or an animal's own parts) -- LoadSelectedItemOverlay reads from
        // this regardless of which mode populated it.
        private List<(string Name, long BasePos, uint Row)> currentItemSource = new List<(string, long, uint)>();

        // Last loaded skeleton, kept so a mesh overlay's bone palette can (in
        // principle) be cross-checked against it later -- not yet used for
        // posing, see the class doc.
        private List<Rpf9Bone> currentSkeleton;

        public PedViewerForm()
        {
            Text = "CodeWalker Ped6 Viewer";
            Width = 1150;
            Height = 780;

            var topPanel = new Panel { Dock = DockStyle.Top, Height = 36 };
            openGameBtn = new Button { Text = "Set game exe...", Left = 8, Top = 6, Width = 130 };
            openGameBtn.Click += (s, e) => PickGameExe();
            openArchiveBtn = new Button { Text = "Open archive...", Left = 146, Top = 6, Width = 130, Enabled = false };
            openArchiveBtn.Click += (s, e) => PickArchive();
            topStatusLabel = new Label { Left = 284, Top = 10, Width = 840, AutoSize = false, Text = "Set the game exe first (needed for Rpf9Crypto)." };
            topPanel.Controls.Add(openGameBtn);
            topPanel.Controls.Add(openArchiveBtn);
            topPanel.Controls.Add(topStatusLabel);

            var split = new SplitContainer { Dock = DockStyle.Fill, SplitterDistance = 280 };
            var leftPanel = new Panel { Dock = DockStyle.Fill };

            humanModeRadio = new RadioButton { Text = "Human", Left = 8, Top = 6, Width = 70, Checked = true, Enabled = false };
            animalModeRadio = new RadioButton { Text = "Animal", Left = 80, Top = 6, Width = 70, Enabled = false };
            humanModeRadio.CheckedChanged += (s, e) => { if (humanModeRadio.Checked) SwitchToHumanMode(); };
            animalModeRadio.CheckedChanged += (s, e) => { if (animalModeRadio.Checked) SwitchToAnimalMode(); };

            var skelLabel = new Label { Left = 8, Top = 30, Width = 256, Text = "Skeleton:" };
            maleRadio = new RadioButton { Text = "Male", Left = 8, Top = 48, Width = 60, Checked = true, Enabled = false };
            femaleRadio = new RadioButton { Text = "Female", Left = 68, Top = 48, Width = 68, Enabled = false };
            kidRadio = new RadioButton { Text = "Kid", Left = 136, Top = 48, Width = 52, Enabled = false };
            infantRadio = new RadioButton { Text = "Infant", Left = 188, Top = 48, Width = 68, Enabled = false };
            foreach (var r in new[] { maleRadio, femaleRadio, kidRadio, infantRadio })
                r.CheckedChanged += (s, e) => { if (((RadioButton)s).Checked && humanModeRadio.Checked) LoadHumanSkeleton(); };

            speciesCombo = new ComboBox { Left = 8, Top = 48, Width = 256, DropDownStyle = ComboBoxStyle.DropDownList, Enabled = false, Visible = false };
            speciesCombo.SelectedIndexChanged += (s, e) => LoadAnimalSpecies();

            catLabel = new Label { Left = 8, Top = 78, Width = 256, Text = "Component slot:" };
            categoryCombo = new ComboBox { Left = 8, Top = 96, Width = 256, DropDownStyle = ComboBoxStyle.DropDownList, Enabled = false };
            categoryCombo.SelectedIndexChanged += (s, e) => PopulateHumanItemList();
            itemList = new ListBox { Left = 8, Top = 124, Width = 256, Height = 470, Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left, Font = new System.Drawing.Font("Consolas", 9) };
            itemList.SelectedIndexChanged += (s, e) => LoadSelectedItemOverlay();
            clearOverlaysBtn = new Button { Text = "Clear overlays", Left = 8, Top = 600, Width = 256, Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
            clearOverlaysBtn.Click += (s, e) => ClearOverlays();
            variationsBtn = new Button { Text = "Outfit variations found...", Left = 8, Top = 630, Width = 256, Anchor = AnchorStyles.Bottom | AnchorStyles.Left, Enabled = false };
            variationsBtn.Click += (s, e) => ShowVariations();
            softBodyBtn = new Button { Text = "Soft-body inspector (round 10)...", Left = 8, Top = 660, Width = 256, Anchor = AnchorStyles.Bottom | AnchorStyles.Left, Enabled = false };
            softBodyBtn.Click += (s, e) => OpenSoftBodyPanel();

            leftPanel.Controls.Add(humanModeRadio);
            leftPanel.Controls.Add(animalModeRadio);
            leftPanel.Controls.Add(skelLabel);
            leftPanel.Controls.Add(maleRadio);
            leftPanel.Controls.Add(femaleRadio);
            leftPanel.Controls.Add(kidRadio);
            leftPanel.Controls.Add(infantRadio);
            leftPanel.Controls.Add(speciesCombo);
            leftPanel.Controls.Add(catLabel);
            leftPanel.Controls.Add(categoryCombo);
            leftPanel.Controls.Add(itemList);
            leftPanel.Controls.Add(clearOverlaysBtn);
            leftPanel.Controls.Add(variationsBtn);
            leftPanel.Controls.Add(softBodyBtn);
            split.Panel1.Controls.Add(leftPanel);

            var rightPanel = new Panel { Dock = DockStyle.Fill };
            viewport = new WireframeViewport { Dock = DockStyle.Fill };
            statusLabel = new Label { Dock = DockStyle.Bottom, Height = 46, Text = "Open a GTA6 archive (packs.rpf) to find the real ped/animal skeletons and components.", AutoSize = false };
            rightPanel.Controls.Add(viewport);
            rightPanel.Controls.Add(statusLabel);
            split.Panel2.Controls.Add(rightPanel);

            Controls.Add(split);
            Controls.Add(topPanel);

            FormClosed += (s, e) => { pickFs?.Dispose(); crypto?.Dispose(); };
        }

        private void SwitchToHumanMode()
        {
            foreach (var r in new[] { maleRadio, femaleRadio, kidRadio, infantRadio }) r.Visible = true;
            speciesCombo.Visible = false;
            catLabelText("Component slot:");
            categoryCombo.Items.Clear();
            foreach (var cat in CategoryRules.Select(r => r.Category).Where(itemsByCategory.ContainsKey))
                categoryCombo.Items.Add(cat);
            categoryCombo.Enabled = categoryCombo.Items.Count > 0;
            if (categoryCombo.Enabled) categoryCombo.SelectedIndex = 0;
            LoadHumanSkeleton();
        }

        private void SwitchToAnimalMode()
        {
            foreach (var r in new[] { maleRadio, femaleRadio, kidRadio, infantRadio }) r.Visible = false;
            speciesCombo.Visible = true;
            catLabelText("Species parts:");
            categoryCombo.Items.Clear();
            categoryCombo.Enabled = false;
            if (speciesCombo.Items.Count > 0 && speciesCombo.SelectedIndex < 0) speciesCombo.SelectedIndex = 0;
            else LoadAnimalSpecies();
        }

        private Label catLabel;
        private void catLabelText(string text) { if (catLabel != null) catLabel.Text = text; }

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
                    topStatusLabel.Text = $"Crypto ready: {Path.GetFileName(dlg.FileName)}. Now open packs.rpf (reference skeletons + components live there).";
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, $"Failed to set up crypto: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void PickArchive()
        {
            using (var dlg = new OpenFileDialog { Filter = "RPF9 archive (*.rpf)|*.rpf|All files (*.*)|*.*", Title = "Select packs.rpf" })
            {
                if (dlg.ShowDialog() != DialogResult.OK) return;
                try
                {
                    pickFs?.Dispose();
                    pickFs = new FileStream(dlg.FileName, FileMode.Open, FileAccess.Read, FileShare.Read);
                    archivePath = dlg.FileName;
                    openGameBtn.Enabled = false;
                    openArchiveBtn.Enabled = false;
                    topStatusLabel.Text = $"Opened {Path.GetFileName(dlg.FileName)}. Scanning the whole archive for skeletons + components (this takes several minutes)...";
                    _ = ScanAsync(dlg.FileName);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, $"Failed to open archive: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private static readonly string[] SkeletonNames = { "ambient_malebody", "ambient_femalebody", "ambient_kidbody", "ambient_infantbody" };

        /// <summary>Real GTA6 animal skeleton fragment names all share one of
        /// these prefixes, confirmed across the ~300 found this session
        /// (crm_dog_*, crb_eagle_*, crr_snake_*, crf_shark_*, cra_frog_*,
        /// cri_chase_tarantula_*, a_c_turkeywild_01, a_c_bat_01...).</summary>
        private static bool LooksLikeAnimalSkeletonName(string name)
        {
            if (name.StartsWith("a_c_")) return true;
            return name.Length >= 4 && name[0] == 'c' && name[1] == 'r' && name[3] == '_';
        }

        // Real GTA6 ped-part name prefixes/substrings seen this session, mapped
        // to a human slot category. Checked in order -- first match wins, so a
        // more specific rule (e.g. "armor") can precede a broader one if ever
        // needed.
        private static readonly (string Category, string[] Keywords)[] CategoryRules =
        {
            ("Hand", new[] { "hand_" }),
            ("Head", new[] { "head_" }),
            ("Hair", new[] { "hair" }),
            ("Eyes", new[] { "eyes", "eyecaps" }),
            ("Armor", new[] { "armor" }),
            ("Torso", new[] { "tshirt", "shirt", "jacket", "hoodie", "dress", "vest", "gilet", "croptop", "tank", "fullbodysport", "fullbodyromper", "fullbodyfigure", "sweater" }),
            ("Legs", new[] { "pants", "shorts", "skirt", "legging" }),
            ("Feet", new[] { "shoes", "feet_", "boots", "sandal", "flipflop" }),
            ("Accessory", new[] { "necklace", "bracelet", "rings", "watch", "belt", "piercing", "masks", "hat", "cap_", "earring", "wrap" }),
        };

        private static string CategoryOf(string name)
        {
            foreach (var (cat, keywords) in CategoryRules)
                if (keywords.Any(k => name.StartsWith(k) || name.Contains(k)))
                    return cat;
            return null; // not a recognized human component -- excluded, not "Other", to keep the list real/clean
        }

        private async Task ScanAsync(string path)
        {
            var (skeletons, animals, drItems, variations, items) = await Task.Run(() => Scan(path));
            skeletonFragments.Clear();
            foreach (var kv in skeletons) skeletonFragments[kv.Key] = kv.Value;
            animalSkeletons.Clear();
            foreach (var kv in animals) animalSkeletons[kv.Key] = kv.Value;
            allDrItems.Clear();
            allDrItems.AddRange(drItems);
            allVariations.Clear();
            allVariations.AddRange(variations);
            itemsById.Clear();
            foreach (var kv in items) itemsById[kv.Key] = kv.Value;
            variationsBtn.Enabled = allVariations.Count > 0;
            softBodyBtn.Enabled = true;

            itemsByCategory.Clear();
            foreach (var it in allDrItems)
            {
                var cat = CategoryOf(it.Name);
                if (cat == null) continue;
                if (!itemsByCategory.TryGetValue(cat, out var list)) itemsByCategory[cat] = list = new List<(string, long, uint)>();
                list.Add(it);
            }

            maleRadio.Enabled = skeletonFragments.ContainsKey("ambient_malebody");
            femaleRadio.Enabled = skeletonFragments.ContainsKey("ambient_femalebody");
            kidRadio.Enabled = skeletonFragments.ContainsKey("ambient_kidbody");
            infantRadio.Enabled = skeletonFragments.ContainsKey("ambient_infantbody");
            humanModeRadio.Enabled = skeletonFragments.Count > 0;
            animalModeRadio.Enabled = animalSkeletons.Count > 0;

            speciesCombo.Items.Clear();
            foreach (var name in animalSkeletons.Keys.OrderBy(n => n)) speciesCombo.Items.Add(name);

            if (humanModeRadio.Enabled) SwitchToHumanMode();
            else if (animalModeRadio.Enabled) { animalModeRadio.Checked = true; SwitchToAnimalMode(); }

            topStatusLabel.Text = $"Found {skeletonFragments.Count}/{SkeletonNames.Length} human skeletons, {animalSkeletons.Count} animal species, {allDrItems.Count} total drawables ({itemsByCategory.Values.Sum(v => v.Count)} categorized as human components).";
        }

        /// <summary>One full, uncapped pass over the archive: every "dr"
        /// drawable's name is kept (not just ones matching a fixed human
        /// keyword list), since an animal's parts are found by matching its
        /// OWN species name as a prefix, not a shared keyword set -- there's
        /// no way to know those prefixes ahead of a category list the way
        /// there is for humans. Confirmed this takes several minutes (same
        /// cost as the earlier full "cluster map" research scan); done once
        /// per archive open, kept in memory after that.</summary>
        private (Dictionary<string, (long, uint)> Skeletons, Dictionary<string, (long, uint)> Animals, List<(string, long, uint)> DrItems, List<Rpf9Variation> Variations, Dictionary<uint, Rpf9Item> Items) Scan(string path)
        {
            var skeletons = new Dictionary<string, (long, uint)>();
            var animals = new Dictionary<string, (long, uint)>();
            var drItems = new List<(string, long, uint)>();
            var variations = new List<Rpf9Variation>();
            var items = new Dictionary<uint, Rpf9Item>();

            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                void Walk(long basePos, int depth)
                {
                    if (depth > 10) return;
                    Rpf9Toc toc;
                    try { toc = Rpf9Toc.Open(crypto, fs, basePos); } catch { return; }
                    if (!toc.HasEntries()) return;
                    foreach (var e in toc.Files())
                    {
                        if (e.Resource.HasValue && e.Unpacked > 0 && e.Unpacked <= 64 * 1024 * 1024)
                        {
                            try
                            {
                                var stored = Rpf9ContentReader.ReadStoredDecrypted(crypto, fs, basePos, e);
                                bool rawDeflate = (e.Flags & Rpf9Toc.FlagRawDeflate) != 0;
                                var blocks = Rpf9Content.InflateBlocks(stored, e.Unpacked, rawDeflate);
                                if (blocks.Count > 0)
                                {
                                    // Full decoded content, not just blocks[0] --
                                    // confirmed this session that checking only
                                    // the first block silently hides real names.
                                    var sysAll = blocks.Aggregate(new List<byte>(), (acc, b) => { acc.AddRange(b); return acc; }).ToArray();

                                    // VARIATION (outfit/wardrobe) objects: these
                                    // resources are unnamed, so they never match
                                    // the "ft"/"dr" name search below -- checked
                                    // here instead, off the same already-decoded
                                    // bytes (no extra archive pass). See
                                    // Rpf9Variation.cs for what's decoded and
                                    // confirmed; no male/female link found (see
                                    // this form's VariationsSummary doc comment).
                                    // ITEM (struct 0xf795e8ba, same 0DRP format as
                                    // VARIATION): what a VARIATION's LinkedItems
                                    // ids resolve to. Decoded off the same already-
                                    // parsed bytes, no extra pass.
                                    try
                                    {
                                        var vmeta = Rpf9Meta.Parse(sysAll);
                                        if (vmeta != null)
                                        {
                                            if (vmeta.Structs.ContainsKey(Rpf9Variation.STRUCT_HASH))
                                                variations.AddRange(Rpf9Variation.ParseAll(vmeta));
                                            if (vmeta.Structs.ContainsKey(Rpf9Item.STRUCT_HASH))
                                                foreach (var it in Rpf9Item.ParseAll(vmeta))
                                                    if (!items.ContainsKey(it.Id)) items[it.Id] = it;
                                        }
                                    }
                                    catch { }

                                    var nameHit = Rpf9Content.FindResourceName(sysAll);
                                    if (nameHit.HasValue)
                                    {
                                        if (nameHit.Value.Tag == "ft")
                                        {
                                            if (SkeletonNames.Contains(nameHit.Value.Name) && !skeletons.ContainsKey(nameHit.Value.Name))
                                                skeletons[nameHit.Value.Name] = (basePos, e.Row);
                                            else if (LooksLikeAnimalSkeletonName(nameHit.Value.Name) && !animals.ContainsKey(nameHit.Value.Name))
                                                animals[nameHit.Value.Name] = (basePos, e.Row);
                                        }
                                        else if (nameHit.Value.Tag == "dr")
                                        {
                                            drItems.Add((nameHit.Value.Name, basePos, e.Row));
                                        }
                                    }
                                }
                            }
                            catch { }
                        }
                        long childAbs = basePos + (long)e.Offset;
                        try { var ct = Rpf9Toc.Open(crypto, fs, childAbs); if (ct.HasEntries()) Walk(childAbs, depth + 1); } catch { }
                    }
                }
                Walk(0, 0);
            }
            return (skeletons, animals, drItems, variations, items);
        }

        private void PopulateHumanItemList()
        {
            var cat = (string)categoryCombo.SelectedItem;
            currentItemSource = cat != null && itemsByCategory.TryGetValue(cat, out var list) ? list : new List<(string, long, uint)>();
            itemList.Items.Clear();
            foreach (var it in currentItemSource) itemList.Items.Add(it.Name);
        }

        private void LoadAnimalSpecies()
        {
            var species = (string)speciesCombo.SelectedItem;
            if (species == null || !animalSkeletons.TryGetValue(species, out var loc)) return;

            LoadSkeletonFrom(species, loc);

            currentItemSource = allDrItems.Where(it => it.Name.StartsWith(species + "_")).ToList();
            itemList.Items.Clear();
            foreach (var it in currentItemSource) itemList.Items.Add(it.Name);

            // Default outfit, applied automatically on load (no button): for
            // an animal that just means every part found for it, since these
            // aren't interchangeable variants of one slot the way human
            // clothing is -- a dog's body+eyes+fur are all meant to show at
            // once, not pick-one-of.
            foreach (var part in currentItemSource) LoadItemOverlay(part);
            statusLabel.Text += $"\n{currentItemSource.Count} part(s) found for this species (body/fur/eye/etc, named \"{species}_...\") -- all loaded by default.";
        }

        /// <summary>Bind-pose pivots include real but non-physical IK/camera
        /// reference markers (e.g. OH_LookTargetReference at y=3, ~3m from the
        /// body -- confirmed this session) that blow out a naive bounding box
        /// and leave the camera framed far too wide. Filtered here by distance
        /// from the root pivot (a real adult skeleton's farthest physical point
        /// -- a raised hand -- is well under 2m from the pelvis/root). Computes
        /// the camera placement directly (center + distance, explicit JumpTo)
        /// rather than routing through SetGeometry's own bbox-from-points path,
        /// to keep this self-contained and easy to verify. Animals can be much
        /// bigger than a human (a horse, a whale) so the physical-reach cutoff
        /// scales with the skeleton's own un-filtered size instead of a fixed
        /// 2 metres.</summary>
        private void FrameOnSkeleton(List<Rpf9Bone> bones)
        {
            var root = bones.FirstOrDefault(b => b.Parent == null && b.Pivot.HasValue);
            var anchor = root != null ? root.Pivot.Value : Vector3.Zero;
            var nonOh = bones.Where(b => b.Pivot.HasValue && !b.Name.StartsWith("OH_")).Select(b => b.Pivot.Value).ToList();
            float roughReach = 2.0f;
            if (nonOh.Count > 0)
            {
                float mnx = nonOh.Min(p => p.X), mxx = nonOh.Max(p => p.X);
                float mny = nonOh.Min(p => p.Y), mxy = nonOh.Max(p => p.Y);
                float mnz = nonOh.Min(p => p.Z), mxz = nonOh.Max(p => p.Z);
                roughReach = Math.Max(2.0f, Math.Max(mxx - mnx, Math.Max(mxy - mny, mxz - mnz)));
            }
            var pts = bones.Where(b => b.Pivot.HasValue && !b.Name.StartsWith("OH_") && Vector3.Distance(b.Pivot.Value, anchor) <= roughReach)
                           .Select(b => b.Pivot.Value).ToList();
            if (pts.Count == 0) pts = bones.Where(b => b.Pivot.HasValue).Select(b => b.Pivot.Value).ToList();
            if (pts.Count == 0) { viewport.JumpToZUp(new Vector3(0, -3, 1), Vector3.Zero); return; }

            var min = pts[0]; var max = pts[0];
            foreach (var p in pts) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
            var center = (min + max) * 0.5f;
            var size = max - min;
            float maxDim = Math.Max(0.5f, Math.Max(size.X, Math.Max(size.Y, size.Z)));
            var camPos = center + new Vector3(0, -maxDim * 1.5f, maxDim * 0.3f);
            viewport.JumpToZUp(camPos, center);
        }

        private void LoadHumanSkeleton()
        {
            string name = femaleRadio.Checked ? "ambient_femalebody"
                        : kidRadio.Checked ? "ambient_kidbody"
                        : infantRadio.Checked ? "ambient_infantbody"
                        : "ambient_malebody";
            if (!skeletonFragments.TryGetValue(name, out var loc))
            {
                statusLabel.Text = $"\"{name}\" wasn't found in this archive.";
                return;
            }
            LoadSkeletonFrom(name, loc);

            // Default outfit, applied automatically on load (no button): the
            // first real item found per slot -- no in-game "default outfit"
            // table has been researched/found yet, this just avoids showing a
            // bare skeleton.
            int loaded = 0;
            foreach (var (cat, _) in CategoryRules)
            {
                if (!itemsByCategory.TryGetValue(cat, out var list) || list.Count == 0) continue;
                LoadItemOverlay(list[0]);
                loaded++;
            }
            statusLabel.Text += $"\n{loaded} default component(s) loaded (first found per slot).";
        }

        private void LoadSkeletonFrom(string name, (long BasePos, uint Row) loc)
        {
            try
            {
                using (var fs = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var toc = Rpf9Toc.Open(crypto, fs, loc.BasePos);
                    var e = toc.Files().First(f => f.Row == loc.Row);
                    var stored = Rpf9ContentReader.ReadStoredDecrypted(crypto, fs, loc.BasePos, e);
                    bool rawDeflate = (e.Flags & Rpf9Toc.FlagRawDeflate) != 0;
                    var blocks = Rpf9Content.InflateBlocks(stored, e.Unpacked, rawDeflate);
                    var sys = blocks.Aggregate(new List<byte>(), (acc, b) => { acc.AddRange(b); return acc; }).ToArray();
                    var bones = Rpf9Skeleton.ScanWithBinds(sys);
                    currentSkeleton = bones;

                    var byIndex = bones.ToDictionary(b => (int)b.Index);
                    var edges = new List<(Vector3, Vector3, Color)>();
                    int withPivot = 0;
                    foreach (var b in bones)
                    {
                        if (!b.Pivot.HasValue) continue;
                        withPivot++;
                        if (b.Parent.HasValue && byIndex.TryGetValue(b.Parent.Value, out var parent) && parent.Pivot.HasValue)
                            edges.Add((parent.Pivot.Value, b.Pivot.Value, Color.LightGreen));
                    }
                    viewport.Edges = edges;
                    FrameOnSkeleton(bones);
                    viewport.Invalidate();
                    statusLabel.Text = $"{name}: {bones.Count} bones, {withPivot} with real bind-pose pivots ({edges.Count} hierarchy lines). WASD/arrows + Q/E to fly, drag to look, wheel to zoom.\n" +
                                        "Stick-figure skeleton only -- pick a component/part on the left to overlay its raw (unposed) mesh.";
                }
            }
            catch (Exception ex)
            {
                statusLabel.Text = $"Failed to load {name}: {ex.Message}";
            }
        }

        private void LoadSelectedItemOverlay()
        {
            int i = itemList.SelectedIndex;
            if (i < 0 || i >= currentItemSource.Count) return;
            LoadItemOverlay(currentItemSource[i]);
        }

        private void ClearOverlays()
        {
            if (currentSkeleton == null) { viewport.SetGeometry(Enumerable.Empty<Vector3>(), new List<(Vector3, Vector3, Color)>()); return; }
            if (humanModeRadio.Checked) LoadHumanSkeleton();
            else if (speciesCombo.SelectedItem is string species && animalSkeletons.TryGetValue(species, out var loc)) LoadSkeletonFrom(species, loc);
        }

        /// <summary>Real category-slot hash -> name, joaat-confirmed against
        /// a full frequency count across all 2,715 real packs.rpf VARIATION
        /// rows and cross-checked against SixNG's peddeco.rs/hairexport.rs/
        /// pedlook.rs source (not guessed from scratch) -- see
        /// project_gta6_ped_metadata.md for how each was found. Categories
        /// not in this table show their raw hash instead of a fabricated
        /// name.</summary>
        private static readonly Dictionary<uint, string> CategoryNames = new Dictionary<uint, string>
        {
            { 0x378ad10c, "head" }, { 0x3817131d, "body upper" }, { 0x44925bfd, "body lower" },
            { 0xea24b45e, "eyes" }, { 0x96edae5c, "teeth" }, { 0xf87ba513, "eyecaps" },
            { 0x83a664e7, "lashes" }, { 0x7c50ad43, "brows" }, { 0x864b03ae, "hair" },
            { 0x44d2709f, "beard" }, { 0xa228cc57, "bodyhair" },
            { 0xd7c6badd, "shoes" }, { 0x1d4c528a, "pants" }, { 0x9925c067, "hats" },
            { 0x777ec6ef, "boots" }, { 0x917311a8, "shorts" }, { 0xe067789f, "dress" },
            { 0x768bc00a, "undies" }, { 0x7b420f92, "socks" }, { 0xeabe0032, "gloves" },
            { 0x1a19ee85, "mustache" }, { 0x129c4311, "stubble" },
            { 0x1b3e549c, "shirts" }, { 0xb7174333, "tshirts" }, { 0x3f50f104, "tanktops" },
            { 0x70d4be6a, "hoodies" }, { 0xb82d0dba, "jackets" }, { 0xa0e3ab7f, "skirts" },
            { 0xb2e7c4a5, "genitals" }, { 0xe42fa6f7, "bracelets" }, { 0x50fa3613, "wigs" },
            { 0x4e347dc1, "basebottoms" }, { 0x34596ce1, "basetops" }, { 0x485ee834, "vests" },
            { 0xe06d30ce, "coats" }, { 0xa997270c, "bras" }, { 0x7505ef42, "masks" },
            { 0x119f1244, "helmets" }, { 0xa0d27180, "backpacks" }, { 0x7fe84e9e, "watches" },
            { 0x7939aa29, "rings" }, { 0x284f1925, "necklaces" }, { 0x1b2ae76c, "piercings" },
            { 0xd49a5421, "shades" }, { 0xaa762282, "specs" },
            { 0x83bc550a, "haircolor" }, // candidate only (gta6-namehash dictionary, not independently confirmed)
            { 0xb7f3eca1, "fingernails" }, // confirmed: joaat match + real texture-hash match to real fingernails* drawables
        };

        private static string CategoryName(uint h) => CategoryNames.TryGetValue(h, out var n) ? n : $"0x{h:x8}";

        /// <summary>Lists every real VARIATION object found, honestly: id,
        /// body scale, and its real linked ITEMs resolved by id (category
        /// name/hash + real texture-hash count) where resolution succeeds
        /// (89.3% of real links, confirmed this session) -- no sex/body-type
        /// label, since no real correlation was found (see allVariations'
        /// and itemsById's doc comments, and Rpf9Variation.cs for what IS
        /// confirmed real: byte layout, field offsets, map/array decode,
        /// all verified against real packs.rpf data).</summary>
        private void ShowVariations()
        {
            var lines = allVariations
                .OrderByDescending(v => v.BodyScale)
                .Select(v =>
                {
                    var parts = v.LinkedItems.Select(li => itemsById.TryGetValue(li.Id, out var it)
                        ? $"[cat={CategoryName(it.Category)},tex={it.TextureHashes.Count}]"
                        : "[unresolved]");
                    return $"id=0x{v.Id:x8}  bodyScale={v.BodyScale:F3}  items=({string.Join(" ", parts)})  propertyTags={v.PropertyTags.Count}  numericProperties={v.NumericProperties.Count}";
                })
                .ToArray();
            var text = lines.Length > 0
                ? string.Join(Environment.NewLine, lines)
                : "(none found)";
            using (var dlg = new Form { Text = $"{allVariations.Count} outfit VARIATION objects found (no confirmed male/female link -- see class doc)", Width = 640, Height = 500 })
            {
                var box = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new System.Drawing.Font("Consolas", 9), Text = text };
                dlg.Controls.Add(box);
                dlg.ShowDialog(this);
            }
        }

        /// <summary>Opens the round-10 soft-body inspection panel as a
        /// separate window (not a docked panel) -- the main ped viewer's
        /// perf/behaviour is completely unaffected unless this is opened,
        /// per the task's "does not degrade normal character viewing
        /// performance" requirement. Reuses this form's already-open
        /// crypto/archivePath and (if loaded) the currently-displayed
        /// skeleton's bones, so the panel never re-does the archive scan or
        /// re-asks for the game exe.</summary>
        private void OpenSoftBodyPanel()
        {
            if (softBodyPanel != null && !softBodyPanel.IsDisposed) { softBodyPanel.Activate(); return; }
            softBodyPanel = new SoftBodyPanelForm(crypto, archivePath, currentSkeleton);
            softBodyPanel.Show(this);
        }

        private void LoadItemOverlay((string Name, long BasePos, uint Row) item)
        {
            try
            {
                using (var fs = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var toc = Rpf9Toc.Open(crypto, fs, item.BasePos);
                    var e = toc.Files().First(f => f.Row == item.Row);
                    var stored = Rpf9ContentReader.ReadStoredDecrypted(crypto, fs, item.BasePos, e);
                    bool rawDeflate = (e.Flags & Rpf9Toc.FlagRawDeflate) != 0;
                    var blocks = Rpf9Content.InflateBlocks(stored, e.Unpacked, rawDeflate, out int consumed);
                    long entryAbs = item.BasePos + (long)e.Offset;
                    var model = Rpf9Drawable.ParseBlocksWithTail(blocks, 0, fs, entryAbs, e.DataStart, consumed);

                    var edges = new List<(Vector3, Vector3, Color)>();
                    bool anySkin = model.Meshes.Any(m => m.JointIndices != null);
                    foreach (var mesh in model.Meshes)
                    {
                        for (int k = 0; k + 2 < mesh.Indices.Length; k += 3)
                        {
                            var a = mesh.Positions[mesh.Indices[k]];
                            var b = mesh.Positions[mesh.Indices[k + 1]];
                            var c = mesh.Positions[mesh.Indices[k + 2]];
                            edges.Add((a, b, Color.LightBlue));
                            edges.Add((b, c, Color.LightBlue));
                            edges.Add((c, a, Color.LightBlue));
                        }
                    }
                    viewport.AppendGeometry(edges);
                    statusLabel.Text = $"{item.Name}: {model.Meshes.Sum(m => m.Positions.Length)} verts overlaid (raw bind pose -- confirmed already correctly placed in shared model space, see class doc).\n" +
                                        (anySkin ? "This mesh carries real skin weights." : "This mesh carries no skin weights (likely a rigid single-bone part).");
                }
            }
            catch (Exception ex)
            {
                statusLabel.Text = $"Failed to load {item.Name}: {ex.Message}";
            }
        }
    }
}
