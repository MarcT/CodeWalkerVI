using CodeWalker.GameFiles;
using CodeWalker.Properties;
using CodeWalker.Rendering;
using CodeWalker.Utils;
using CodeWalker.World;
using SharpDX;
using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Vortice.Direct3D12;

namespace CodeWalker.Forms
{
    /// <summary>
    /// D3D12 counterpart of PedsForm -- wired into Program.cs's "peds" mode.
    /// Loads a ped with its default component set and orbits it like
    /// PedsForm, plus a ped-name/component/anim picker panel built in code
    /// (no WinForms designer surface here -- this isn't edited in Visual
    /// Studio's designer). Debug-only panels from PedsForm (model/texture
    /// tree views, grid, render-mode combo, HDR/shadow checkboxes) are not
    /// ported -- those are dev tools, not picker UI.
    /// </summary>
    public partial class PedsForm12 : Form, DXForm12
    {
        public Form Form => this;

        private Renderer12 Renderer;
        private GameFileCache gameFileCache;

        private Camera camera;
        private Entity camEntity = new Entity();
        private InputManager Input = new InputManager();
        private Stopwatch frametimer = new Stopwatch();

        private bool MouseLButtonDown = false;
        private bool MouseRButtonDown = false;
        private int MouseX, MouseY;
        private System.Drawing.Point MouseLastPoint;

        private Ped SelectedPed = new Ped();
        private string pendingPedName = null;

        private volatile bool formopen = false;
        private volatile bool suppressComboEvents = false;

        private ComboBox PedNameComboBox;
        private ComboBox[] ComponentComboBoxes;
        private ComboBox ClipDictComboBox;
        private ComboBox ClipComboBox;
        private CheckBox EnableRootMotionCheckBox;
        private CheckBox ControlLightDirCheckBox;

        private static readonly string[] ComponentLabels =
        {
            "Head", "Berd", "Hair", "Uppr", "Lowr", "Hand", "Feet", "Teef", "Accs", "Task", "Decl", "Jbib"
        };

        private class ComponentComboItem
        {
            public MCPVDrawblData DrawableData { get; set; }
            public int AlternativeIndex { get; set; }
            public int TextureIndex { get; set; }
            public ComponentComboItem(MCPVDrawblData drawableData, int altIndex = 0, int textureIndex = -1)
            {
                DrawableData = drawableData;
                AlternativeIndex = altIndex;
                TextureIndex = textureIndex;
            }
            public override string ToString()
            {
                if (DrawableData == null) return TextureIndex.ToString();
                var itemname = DrawableData.GetDrawableName(AlternativeIndex);
                if (DrawableData.TexData?.Length > 0) return itemname + " + " + DrawableData.GetTextureSuffix(TextureIndex);
                return itemname;
            }
            public string DrawableName => DrawableData?.GetDrawableName(AlternativeIndex) ?? "error";
            public string TextureName => DrawableData?.GetTextureName(TextureIndex);
        }

        public PedsForm12()
        {
            Text = "CodeWalker - D3D12 Peds Viewer (checkpoint)";
            Width = 1024;
            Height = 768;
            DoubleBuffered = false;

            BuildPickerPanel();

            //Ped.Init() needs PedsInitDict, populated only by
            //GameFileCache.InitPeds() -- which only runs if LoadPeds is set
            //before Init() runs (mirrors VehicleForm12's VehiclesInitDict note).
            //This form gets its own dedicated cache rather than sharing
            //ExploreForm's, and scans it on the content thread below.
            gameFileCache = GameFileCacheFactory.Create();

            Renderer = new Renderer12(this, gameFileCache);
            camera = Renderer.camera;
            camera.FollowEntity = camEntity;

            Renderer.controllightdir = true; //matches ControlLightDirCheckBox's default -- this form loads no timecycle, so manual light is the useful default
            Renderer.rendercollisionmeshes = false;
            Renderer.renderclouds = false;
            Renderer.rendermoon = false;
            Renderer.renderskeletons = false;
            Renderer.SelectionFlagsTestAll = true;
            Renderer.swaphemisphere = true;

            Renderer.Init();

            Load += PedsForm12_Load;
            MouseDown += PedsForm12_MouseDown;
            MouseUp += PedsForm12_MouseUp;
            MouseMove += PedsForm12_MouseMove;
            MouseWheel += PedsForm12_MouseWheel;
            KeyDown += PedsForm12_KeyDown;
            KeyUp += PedsForm12_KeyUp;
        }

        /// <summary>
        /// Builds the ped-name/component/anim picker panel in code and docks
        /// it on the right -- PedsForm's equivalent panel comes from its
        /// WinForms .Designer.cs, which isn't practical to hand-write here.
        /// </summary>
        private void BuildPickerPanel()
        {
            var panel = new Panel
            {
                Dock = DockStyle.Right,
                Width = 220,
                AutoScroll = true,
                BackColor = SystemColors.Control,
            };

            int y = 8;
            const int rowH = 26;
            const int labelW = 40;
            const int comboX = 50;
            const int comboW = 160;

            Label AddLabel(string text)
            {
                var lbl = new Label { Text = text, Location = new System.Drawing.Point(8, y + 3), Size = new System.Drawing.Size(labelW, 16) };
                panel.Controls.Add(lbl);
                return lbl;
            }
            ComboBox AddCombo(ComboBoxStyle style = ComboBoxStyle.DropDown)
            {
                var cb = new ComboBox
                {
                    Location = new System.Drawing.Point(comboX, y),
                    Size = new System.Drawing.Size(comboW, 21),
                    DropDownStyle = style,
                    AutoCompleteSource = AutoCompleteSource.ListItems,
                    AutoCompleteMode = AutoCompleteMode.SuggestAppend,
                };
                panel.Controls.Add(cb);
                y += rowH;
                return cb;
            }

            AddLabel("Ped");
            PedNameComboBox = AddCombo();
            PedNameComboBox.SelectedIndexChanged += PedNameComboBox_SelectedIndexChanged;

            y += 6;

            ComponentComboBoxes = new ComboBox[12];
            for (int i = 0; i < 12; i++)
            {
                AddLabel(ComponentLabels[i]);
                var cb = AddCombo(ComboBoxStyle.DropDownList);
                cb.Tag = i;
                cb.SelectedIndexChanged += ComponentComboBox_SelectedIndexChanged;
                ComponentComboBoxes[i] = cb;
            }

            y += 6;

            AddLabel("ClipDic");
            ClipDictComboBox = AddCombo();
            ClipDictComboBox.AutoCompleteSource = AutoCompleteSource.CustomSource;
            ClipDictComboBox.TextChanged += ClipDictComboBox_TextChanged;

            AddLabel("Clip");
            ClipComboBox = AddCombo();
            ClipComboBox.TextChanged += ClipComboBox_TextChanged;

            y += 6;
            EnableRootMotionCheckBox = new CheckBox { Text = "Root motion", Location = new System.Drawing.Point(8, y), Size = new System.Drawing.Size(comboX + comboW - 8, 20) };
            EnableRootMotionCheckBox.CheckedChanged += EnableRootMotionCheckBox_CheckedChanged;
            panel.Controls.Add(EnableRootMotionCheckBox);

            y += 24;
            ControlLightDirCheckBox = new CheckBox { Text = "Control light (right-drag)", Location = new System.Drawing.Point(8, y), Size = new System.Drawing.Size(comboX + comboW - 8, 20), Checked = true };
            ControlLightDirCheckBox.CheckedChanged += (s, e) => Renderer.controllightdir = ControlLightDirCheckBox.Checked;
            panel.Controls.Add(ControlLightDirCheckBox);

            Controls.Add(panel);
        }

        private void PedsForm12_Load(object sender, EventArgs e)
        {
            Input.Init();
        }

        public void InitScene()
        {
            int width = ClientSize.Width;
            int height = ClientSize.Height;

            Renderer.DeviceCreated(width, height);

            camera.FollowEntity = camEntity;
            camera.FollowEntity.Position = Vector3.Zero;
            camera.FollowEntity.Orientation = Quaternion.LookAtLH(Vector3.Zero, Vector3.Up, Vector3.ForwardLH);
            camera.TargetDistance = 2.0f;
            camera.CurrentDistance = 2.0f;
            camera.TargetRotation.Y = 0.2f;
            camera.CurrentRotation.Y = 0.2f;
            camera.TargetRotation.X = 1.0f * (float)Math.PI;
            camera.CurrentRotation.X = 1.0f * (float)Math.PI;

            formopen = true;
            new Thread(new ThreadStart(ContentThread)) { IsBackground = true }.Start();

            frametimer.Start();
        }

        public void DeviceLost()
        {
            try { Renderer.DeviceDestroyed(); } catch { }
            Renderer.RenderableCache.ClearAll();
        }
        public void DeviceRestored()
        {
            Renderer.DeviceCreated(ClientSize.Width, ClientSize.Height);
        }

        public void CleanupScene()
        {
            formopen = false;
            Renderer.DeviceDestroyed();
        }

        public void BuffersResized(int w, int h)
        {
            Renderer.BuffersResized(w, h);
        }

        public void RenderScene(ID3D12GraphicsCommandList commandList)
        {
            float elapsed = (float)frametimer.Elapsed.TotalSeconds;
            frametimer.Restart();

            //drains completed async content loads into .Loaded=true -- without
            //this, Ped.Init()/SetComponentDrawable()'s busy-wait loops never see
            //their target flip (see VehicleForm12.RenderScene's matching note).
            gameFileCache.BeginFrame();

            if (!Monitor.TryEnter(Renderer.RenderSyncRoot, 50)) return;
            try
            {
                UpdateControlInputs(elapsed);

                Renderer.Update(elapsed, MouseLastPoint.X, MouseLastPoint.Y);

                Renderer.BeginRender(commandList);

                Renderer.RenderSkyAndClouds();

                Renderer.SelectedDrawable = null;

                Renderer.RenderPed(SelectedPed);

                Renderer.RenderQueued();

                Renderer.RenderFinalPass();

                Renderer.EndRender();
            }
            finally
            {
                Monitor.Exit(Renderer.RenderSyncRoot);
            }
        }

        public bool ConfirmQuit() => true;


        private void ContentThread()
        {
            //mirrors PedsForm.cs's ContentThread -- scans/inits this form's
            //dedicated GameFileCache (with ped data enabled) before falling
            //into the normal per-frame ContentThreadProc pump.
            try
            {
                GTA5Keys.LoadFromPath(GTAFolder.CurrentGTAFolder, GTAFolder.IsGen9, Settings.Default.Key);
            }
            catch (Exception ex)
            {
                try { BeginInvoke(new Action(() => Text = "CodeWalker - D3D12 Peds Viewer (checkpoint) - Keys not found: " + ex.Message)); }
                catch { }
                return;
            }

            gameFileCache.EnableDlc = true;
            gameFileCache.EnableMods = true;
            gameFileCache.LoadPeds = true;
            gameFileCache.LoadVehicles = false;
            gameFileCache.LoadArchetypes = false;
            gameFileCache.BuildExtendedJenkIndex = false;
            gameFileCache.DoFullStringIndex = true;
            gameFileCache.Init(UpdateStatus, LogError);

            if (!formopen || IsDisposed) return;

            UpdatePedNameComboBox();

            //pumps GameFileCache's own request queue (loads the actual Ydd/Ytd/
            //Ycd/etc. bytes and sets .Loaded=true) -- separate from
            //Renderer.ContentThreadProc below (see VehicleForm12's matching note).
            new Thread(() =>
            {
                while (formopen)
                {
                    bool pending = gameFileCache.ContentThreadProc();
                    if (!pending) Thread.Sleep(1);
                }
            })
            { IsBackground = true }.Start();

            if (pendingPedName != null)
            {
                LoadPedNow(pendingPedName);
            }

            while (formopen)
            {
                bool pending = Renderer.ContentThreadProc();
                if (!pending) Thread.Sleep(1);
            }
        }

        private void UpdatePedNameComboBox()
        {
            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (IsDisposed) return;
                    var peds = gameFileCache.PedsInitDict.Values.ToList();
                    peds.Sort((a, b) => a.Name.CompareTo(b.Name));
                    suppressComboEvents = true;
                    try
                    {
                        PedNameComboBox.Items.Clear();
                        foreach (var ped in peds) PedNameComboBox.Items.Add(ped.Name);
                    }
                    finally { suppressComboEvents = false; }
                    if (peds.Count > 0)
                    {
                        var want = pendingPedName ?? "A_F_Y_Beach_01";
                        var ind = PedNameComboBox.FindStringExact(want);
                        PedNameComboBox.SelectedIndex = Math.Max(ind, 0); //fires PedNameComboBox_SelectedIndexChanged -> LoadPed
                    }
                }));
            }
            catch { }
        }

        private void UpdateStatus(string text)
        {
            try { if (InvokeRequired) BeginInvoke(new Action(() => Text = "CodeWalker - D3D12 Peds Viewer (checkpoint) - " + text)); }
            catch { }
        }
        private void LogError(string text)
        {
            //title bar, not MessageBox -- see VehicleForm12.LogError's note
            //(a modal dialog on a screen the user can't see looks like a hang).
            try { BeginInvoke(new Action(() => Text = "CodeWalker - D3D12 Peds Viewer (checkpoint) - ERROR: " + text)); }
            catch { }
        }

        /// <summary>
        /// Called from the UI thread (combo box selection). Only ever queues
        /// the name -- the actual Ped.Init()/SetComponentDrawable() calls run
        /// on the background content thread (see ContentThread()/LoadPedNow()),
        /// since they busy-wait internally and running that wait directly on
        /// the UI thread freezes the whole window until it resolves (see
        /// VehicleForm12.LoadVehicle's matching note).
        /// </summary>
        public void LoadPed(string name)
        {
            if (string.IsNullOrEmpty(name)) return;
            pendingPedName = name;

            if (gameFileCache.PedsInitDict != null)
            {
                new Thread(() => LoadPedNow(name)) { IsBackground = true }.Start();
            }
            //else: ContentThread() will pick up pendingPedName once its scan completes.
        }

        private void LoadPedNow(string name)
        {
            SelectedPed.Init(name, gameFileCache);

            var vi = SelectedPed.Ymt?.VariationInfo;
            if (vi != null)
            {
                for (int i = 0; i < 12; i++)
                {
                    SetDefaultComponent(i, vi);
                }
            }

            var dr = SelectedPed.Yft?.Fragment?.Drawable;
            Vector3 pos = dr?.BoundingCenter ?? Vector3.Zero;
            float rad = dr?.BoundingSphereRadius ?? 1.0f;
            string title = "CodeWalker - D3D12 Peds Viewer (checkpoint) - " + SelectedPed.Name;
            string clipdict = SelectedPed.InitData?.ClipDictionaryName ?? "";

            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (IsDisposed) return;
                    MoveCameraToView(pos, rad);
                    Text = title;

                    //component drawables were already set above on this
                    //background thread -- just reflect that pick in each
                    //combo without re-triggering SetComponentDrawable (that'd
                    //re-run the same blocking work synchronously on the UI
                    //thread for no reason).
                    suppressComboEvents = true;
                    try
                    {
                        for (int i = 0; i < 12; i++)
                        {
                            PopulateCompCombo(ComponentComboBoxes[i], vi?.GetComponentData(i));
                        }
                    }
                    finally { suppressComboEvents = false; }

                    ClipDictComboBox.Text = clipdict; //triggers LoadClipDict -- Ycd is already loaded via Init() above so its busy-wait resolves instantly
                    ClipComboBox.Text = "idle";
                    EnableRootMotionCheckBox.Checked = SelectedPed.EnableRootMotion;
                }));
            }
            catch { }
        }

        /// <summary>
        /// Picks the same default (first drawable, alt 0, tex 0) that PedsForm's
        /// component combo boxes land on via their SelectedIndex=1 default (see
        /// PedsForm.PopulateCompCombo).
        /// </summary>
        private void SetDefaultComponent(int index, MCPedVariationInfo vi)
        {
            var compData = vi?.GetComponentData(index);
            var item = compData?.DrawblData3?.Length > 0 ? compData.DrawblData3[0] : null;
            if (item == null) return;

            string name = item.GetDrawableName(0);
            if (item.TexData == null || item.TexData.Length == 0) return; //no texture variant to pick -- skip rather than pass a null tex name down

            string tex = item.GetTextureName(0);
            SelectedPed.SetComponentDrawable(index, name, tex, gameFileCache);
        }

        private void PopulateCompCombo(ComboBox c, MCPVComponentData compData)
        {
            c.Items.Clear();
            c.Items.Add("");
            if (compData?.DrawblData3 == null)
            {
                c.SelectedIndex = 0;
                return;
            }
            foreach (var item in compData.DrawblData3)
            {
                for (int alt = 0; alt <= item.NumAlternatives; alt++)
                {
                    if (item.TexData?.Length > 0)
                    {
                        for (int tex = 0; tex < item.TexData.Length; tex++)
                        {
                            c.Items.Add(new ComponentComboItem(item, alt, tex));
                        }
                    }
                    else
                    {
                        c.Items.Add(new ComponentComboItem(item));
                    }
                }
            }
            c.SelectedIndex = (compData.DrawblData3.Length > 0) ? 1 : 0;
        }

        /// <summary>
        /// User changed one component combo -- apply just that one component
        /// off the UI thread (SetComponentDrawable busy-waits on content
        /// loads internally, same reasoning as LoadPed above).
        /// </summary>
        private void SetComponentDrawable(int index, object comboObj)
        {
            var comboItem = comboObj as ComponentComboItem;
            var name = comboItem?.DrawableName;
            var tex = comboItem?.TextureName;

            new Thread(() => SelectedPed.SetComponentDrawable(index, name, tex, gameFileCache)) { IsBackground = true }.Start();
        }

        private void LoadClipDict(string name)
        {
            //Ycd is normally already loaded (Ped.Init() loads the ped's own
            //clip dictionary) -- this only does real waiting if the user
            //picks a different dictionary than the ped's default.
            new Thread(() =>
            {
                var ycdhash = JenkHash.GenHash(name.ToLowerInvariant());
                var ycd = gameFileCache.GetYcd(ycdhash);
                while ((ycd != null) && (!ycd.Loaded) && formopen)
                {
                    Thread.Sleep(1);
                    ycd = gameFileCache.GetYcd(ycdhash);
                }

                SelectedPed.Ycd = ycd;

                var items = new System.Collections.Generic.List<string>();
                if (ycd?.ClipMapEntries != null)
                {
                    foreach (var cme in ycd.ClipMapEntries)
                    {
                        if (cme.Clip != null) items.Add(cme.Clip.ShortName);
                    }
                    items.Sort();
                }

                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (IsDisposed) return;
                        suppressComboEvents = true;
                        try
                        {
                            ClipComboBox.Items.Clear();
                            ClipComboBox.Items.Add("");
                            foreach (var item in items) ClipComboBox.Items.Add(item);
                        }
                        finally { suppressComboEvents = false; }
                        if (ycd == null) SelectedPed.AnimClip = null;
                    }));
                }
                catch { }
            })
            { IsBackground = true }.Start();
        }

        private void SelectClip(string name)
        {
            MetaHash cliphash = JenkHash.GenHash(name);
            ClipMapEntry cme = null;
            SelectedPed.Ycd?.ClipMap?.TryGetValue(cliphash, out cme);
            SelectedPed.AnimClip = cme;
        }

        private void MoveCameraToView(Vector3 pos, float rad)
        {
            //ped Yft/Fragment bounding is the skeleton rig's bound, not the
            //actual rendered component drawables -- reports much larger than
            //the character itself, hence the extra 0.1 scale-down (matches
            //PedsForm.cs's MoveCameraToView exactly; VehicleForm12's own
            //version doesn't need this since a vehicle's Yft bound IS its
            //rendered body).
            rad = Math.Max(0.01f, rad * 0.1f);
            camera.FollowEntity.Position = pos;
            camera.TargetDistance = rad * 1.2f;
            camera.CurrentDistance = rad * 1.2f;
            camera.UpdateProj = true;
        }


        private void UpdateControlInputs(float elapsed)
        {
            if (elapsed > 0.1f) elapsed = 0.1f;

            float moveSpeed = 2.0f;

            Input.Update();

            if (Input.ShiftPressed) moveSpeed *= 5.0f;
            if (Input.CtrlPressed) moveSpeed *= 0.2f;

            Vector3 movevec = Input.KeyboardMoveVec(false);
            movevec *= elapsed * moveSpeed * Math.Min(camera.TargetDistance, 50.0f);

            Vector3 movewvec = camera.ViewInvQuaternion.Multiply(movevec);
            camEntity.Position += movewvec;
        }

        private void PedNameComboBox_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (suppressComboEvents) return;
            LoadPed(PedNameComboBox.Text);
        }

        private void ComponentComboBox_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (suppressComboEvents) return;
            var cb = (ComboBox)sender;
            SetComponentDrawable((int)cb.Tag, cb.SelectedItem);
        }

        private void ClipDictComboBox_TextChanged(object sender, EventArgs e)
        {
            if (suppressComboEvents) return;
            LoadClipDict(ClipDictComboBox.Text);
        }

        private void ClipComboBox_TextChanged(object sender, EventArgs e)
        {
            if (suppressComboEvents) return;
            SelectClip(ClipComboBox.Text);
        }

        private void EnableRootMotionCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            if (suppressComboEvents) return;
            SelectedPed.EnableRootMotion = EnableRootMotionCheckBox.Checked;
        }

        private void PedsForm12_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) MouseLButtonDown = true;
            if (e.Button == MouseButtons.Right) MouseRButtonDown = true;
            MouseX = e.X;
            MouseY = e.Y;
        }
        private void PedsForm12_MouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) MouseLButtonDown = false;
            if (e.Button == MouseButtons.Right) MouseRButtonDown = false;
        }
        private void PedsForm12_MouseMove(object sender, MouseEventArgs e)
        {
            int dx = e.X - MouseX;
            int dy = e.Y - MouseY;

            if (MouseLButtonDown)
            {
                camera.MouseRotate(dx, dy);
            }
            if (MouseRButtonDown && Renderer.controllightdir)
            {
                Renderer.lightdirx += (dx * camera.Sensitivity);
                Renderer.lightdiry += (dy * camera.Sensitivity);
            }

            MouseX = e.X;
            MouseY = e.Y;
            MouseLastPoint = e.Location;
        }
        private void PedsForm12_MouseWheel(object sender, MouseEventArgs e)
        {
            if (e.Delta != 0)
            {
                camera.MouseZoom(e.Delta);
            }
        }
        private void PedsForm12_KeyDown(object sender, KeyEventArgs e)
        {
            Input.KeyDown(e, true);
        }
        private void PedsForm12_KeyUp(object sender, KeyEventArgs e)
        {
            Input.KeyUp(e);
        }
    }
}
