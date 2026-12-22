using CodeWalker.GameFiles;
using CodeWalker.Properties;
using CodeWalker.Rendering;
using CodeWalker.Utils;
using CodeWalker.World;
using SharpDX;
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Vortice.Direct3D12;

namespace CodeWalker.Forms
{
    /// <summary>
    /// D3D12 counterpart of VehicleForm -- a standalone checkpoint form (not
    /// wired into any menu yet, same approach as ModelForm12) to validate
    /// Renderer12.RenderVehicle/RenderSkyAndClouds/RenderSelectionGeometry
    /// against a real vehicle asset. Only covers the "load one vehicle and
    /// orbit it" path -- no UI panel, livery/extras pickers, or conv-roof
    /// animation controls; those all depend on VehicleForm's WinForms designer
    /// surface, not on anything D3D-version-specific.
    /// </summary>
    public partial class VehicleForm12 : Form, DXForm12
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

        private Vehicle SelectedVehicle = new Vehicle();
        private string pendingVehicleName = null;
        private readonly object loadSyncRoot = new object();
        private int loadRequestVersion = 0;

        private volatile bool formopen = false;

        private bool toolsPanelResizing = false;
        private int toolsPanelResizeStartX = 0;
        private int toolsPanelResizeStartLeft = 0;
        private int toolsPanelResizeStartRight = 0;

        public VehicleForm12()
        {
            InitializeComponent();

            Text = "CodeWalker - D3D12 Vehicle Viewer (checkpoint)";
            DoubleBuffered = false;

            //Vehicle.Init() needs VehiclesInitDict, populated only by
            //GameFileCache.InitVehicles() -- which only runs if LoadVehicles is set
            //before Init() runs. The cache ExploreForm.GetFileCache() hands out never
            //sets that, so (matching VehicleForm.cs) this form gets its own dedicated
            //cache rather than sharing ExploreForm's, and scans it on the content
            //thread below rather than assuming it's already loaded.
            gameFileCache = GameFileCacheFactory.Create();

            Renderer = new Renderer12(this, gameFileCache);
            camera = Renderer.camera;
            camera.FollowEntity = camEntity;

            Renderer.controllightdir = !Settings.Default.Skydome;
            Renderer.rendercollisionmeshes = false;
            Renderer.renderclouds = false;
            Renderer.rendermoon = false;
            Renderer.renderskeletons = false;
            Renderer.renderfragwindows = false;
            Renderer.SelectionFlagsTestAll = true;

            //Renderer.Init() must run here, not in a Load handler -- see ModelForm12's
            //constructor comment for why.
            Renderer.Init();

            Load += VehicleForm12_Load;
            MouseDown += VehicleForm12_MouseDown;
            MouseUp += VehicleForm12_MouseUp;
            MouseMove += VehicleForm12_MouseMove;
            MouseWheel += VehicleForm12_MouseWheel;
            KeyDown += VehicleForm12_KeyDown;
            KeyUp += VehicleForm12_KeyUp;
        }

        private void VehicleForm12_Load(object sender, EventArgs e)
        {
            Input.Init();

            //match the checkbox states to the renderer defaults set in the
            //constructor, instead of the checkbox defaults baked into the designer.
            ControlLightDirCheckBox.Checked = Renderer.controllightdir;
            ShowCollisionMeshesCheckBox.Checked = Renderer.rendercollisionmeshes;
            SkydomeCheckBox.Checked = Renderer.renderskydome;
            SkeletonsCheckBox.Checked = Renderer.renderskeletons;
            RenderModeComboBox.SelectedIndex = 0;
        }

        public void InitScene()
        {
            int width = ClientSize.Width;
            int height = ClientSize.Height;

            Renderer.DeviceCreated(width, height);

            camera.FollowEntity = camEntity;
            camera.FollowEntity.Position = Vector3.Zero;
            camera.FollowEntity.Orientation = Quaternion.LookAtLH(Vector3.Zero, Vector3.Up, Vector3.ForwardLH);
            camera.TargetDistance = 5.0f;
            camera.CurrentDistance = 5.0f;
            camera.TargetRotation.Y = 0.2f;
            camera.CurrentRotation.Y = 0.2f;
            camera.TargetRotation.X = 0.5f * (float)Math.PI;
            camera.CurrentRotation.X = 0.5f * (float)Math.PI;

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

            //drains completed async content loads (GetYft/GetYcd/etc.) into
            //.Loaded=true -- without this, Vehicle.Init()'s busy-wait loop for
            //Yft.Loaded never sees it flip and spins forever.
            gameFileCache.BeginFrame();

            if (!Monitor.TryEnter(Renderer.RenderSyncRoot, 50)) return;
            try
            {
                UpdateControlInputs(elapsed);

                Renderer.Update(elapsed, MouseLastPoint.X, MouseLastPoint.Y);

                Renderer.BeginRender(commandList);

                Renderer.RenderSkyAndClouds();

                Renderer.SelectedDrawable = null;

                Renderer.RenderVehicle(SelectedVehicle);

                Renderer.RenderQueued();

                Renderer.RenderSelectionGeometry(MapSelectionMode.Entity);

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
            //mirrors VehicleForm.cs's ContentThread -- scans/inits this form's
            //dedicated GameFileCache (with vehicle data enabled) before falling
            //into the normal per-frame ContentThreadProc pump.
            try
            {
                GTA5Keys.LoadFromPath(GTAFolder.CurrentGTAFolder, GTAFolder.IsGen9, Settings.Default.Key);
            }
            catch (Exception ex)
            {
                try { BeginInvoke(new Action(() => Text = "CodeWalker - D3D12 Vehicle Viewer (checkpoint) - Keys not found: " + ex.Message)); }
                catch { }
                return;
            }

            gameFileCache.EnableDlc = true;
            gameFileCache.EnableMods = true;
            gameFileCache.LoadPeds = false;
            gameFileCache.LoadVehicles = true;
            gameFileCache.LoadArchetypes = false;
            gameFileCache.BuildExtendedJenkIndex = false;
            gameFileCache.DoFullStringIndex = true;
            gameFileCache.Init(UpdateStatus, LogError);

            //the scan above can take a while on a full install; the form (and its
            //underlying HWND) may already be gone by the time it finishes, and
            //BeginInvoke on a disposed control throws synchronously on this thread
            //-- uncaught, that's an unhandled exception on a non-UI thread, which
            //kills the whole process silently (no JIT-debug dialog, no message).
            if (!formopen || IsDisposed) return;

            //pumps GameFileCache's own request queue (loads the actual Yft/Ytd/etc.
            //bytes and sets .Loaded=true) -- separate from Renderer.ContentThreadProc
            //below (which loads Renderable geometry/GPU resources from already-loaded
            //game files). Must be running before LoadVehicleNow()'s busy-wait on
            //Yft.Loaded, or that wait spins forever with nothing ever loading it
            //(mirrors VehicleForm.cs's two-loop ContentThread split).
            new Thread(() =>
            {
                while (formopen)
                {
                    bool pending = gameFileCache.ContentThreadProc();
                    if (!pending) Thread.Sleep(1);
                }
            })
            { IsBackground = true }.Start();

            UpdateGlobalVehiclesUI();

            if (pendingVehicleName != null)
            {
                LoadVehicleNow(pendingVehicleName, true);
            }

            while (formopen)
            {
                bool pending = Renderer.ContentThreadProc();
                if (!pending) Thread.Sleep(1);
            }
        }

        private void UpdateStatus(string text)
        {
            try { if (InvokeRequired) BeginInvoke(new Action(() => Text = "CodeWalker - D3D12 Vehicle Viewer (checkpoint) - " + text)); }
            catch { }
        }
        private void LogError(string text)
        {
            //title bar, not MessageBox -- see the diagnostic block in
            //ContentThread() for why (modal dialog landing on an unseen
            //monitor blocks the UI thread, looking like a hang).
            try { BeginInvoke(new Action(() => Text = "CodeWalker - D3D12 Vehicle Viewer (checkpoint) - ERROR: " + text)); }
            catch { }
        }

        /// <summary>
        /// Called from the UI thread (menu click). Only ever queues the name --
        /// the actual Vehicle.Init() runs on the background content thread (see
        /// ContentThread()/LoadVehicleNow()), since it busy-waits internally
        /// (while (!Yft.Loaded) Thread.Sleep(1)) and running that wait directly
        /// on the UI thread freezes the whole window until it resolves.
        /// </summary>
        public void LoadVehicle(string name, bool hidet = true)
        {
            if (string.IsNullOrEmpty(name)) return;
            pendingVehicleName = name;

            //rapid model/checkbox changes (e.g. toggling High Detail right after
            //picking a model) can fire this before the previous load finishes --
            //without a version guard, two threads calling SelectedVehicle.Init()
            //concurrently race on the same object, and whichever finishes last
            //(not necessarily the latest request) wins, leaving a partial/stale
            //load that only a manual reselect fixes.
            int myVersion = Interlocked.Increment(ref loadRequestVersion);

            if (gameFileCache.VehiclesInitDict != null)
            {
                //cache scan already finished (ContentThread() has moved on to its
                //ContentThreadProc loop) -- load directly on a fresh background
                //thread instead of blocking this UI-thread call.
                new Thread(() => LoadVehicleNow(name, hidet, myVersion)) { IsBackground = true }.Start();
            }
            //else: ContentThread() will pick up pendingVehicleName once its scan completes.
        }

        private void LoadVehicleNow(string name, bool hidet, int myVersion = 0)
        {
            lock (loadSyncRoot)
            {
                if (myVersion != 0 && myVersion != loadRequestVersion) return; //superseded while waiting for the lock

                SelectedVehicle.Init(name, gameFileCache, hidet);

                if (myVersion != 0 && myVersion != loadRequestVersion) return; //superseded while loading -- discard stale result
            }

            var dr = SelectedVehicle.Yft?.Fragment?.Drawable;
            Vector3 pos = dr?.BoundingCenter ?? Vector3.Zero;
            float rad = dr?.BoundingSphereRadius ?? 1.0f;
            string title = "CodeWalker - D3D12 Vehicle Viewer (checkpoint) - " + SelectedVehicle.DisplayName;

            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (IsDisposed) return;
                    MoveCameraToView(pos, rad);
                    Text = title;
                    VehicleMakeLabel.Text = SelectedVehicle.DisplayMake;
                    VehicleNameLabel.Text = SelectedVehicle.DisplayName;
                }));
            }
            catch { }
        }

        private void MoveCameraToView(Vector3 pos, float rad)
        {
            rad = Math.Max(0.01f, rad);
            camera.FollowEntity.Position = pos;
            camera.TargetDistance = rad * 1.6f;
            camera.CurrentDistance = rad * 1.6f;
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

        private void VehicleForm12_MouseDown(object sender, MouseEventArgs e)
        {
            switch (e.Button)
            {
                case MouseButtons.Left: MouseLButtonDown = true; break;
                case MouseButtons.Right: MouseRButtonDown = true; break;
            }
            MouseX = e.X;
            MouseY = e.Y;
        }
        private void VehicleForm12_MouseUp(object sender, MouseEventArgs e)
        {
            switch (e.Button)
            {
                case MouseButtons.Left: MouseLButtonDown = false; break;
                case MouseButtons.Right: MouseRButtonDown = false; break;
            }
        }
        private void VehicleForm12_MouseMove(object sender, MouseEventArgs e)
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
        private void VehicleForm12_MouseWheel(object sender, MouseEventArgs e)
        {
            if (e.Delta != 0)
            {
                camera.MouseZoom(e.Delta);
            }
        }
        private void VehicleForm12_KeyDown(object sender, KeyEventArgs e)
        {
            Input.KeyDown(e, true);
        }
        private void VehicleForm12_KeyUp(object sender, KeyEventArgs e)
        {
            Input.KeyUp(e);
        }

        /// <summary>
        /// Populates the vehicle picker once the dedicated cache's vehicle scan
        /// completes -- mirrors VehicleForm.cs's UpdateGlobalVehiclesUI(). Selecting
        /// index 0 fires VehicleModelComboBox_TextChanged, which loads it.
        /// </summary>
        private void UpdateGlobalVehiclesUI()
        {
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(UpdateGlobalVehiclesUI)); } catch { }
                return;
            }

            VehicleModelComboBox.Items.Clear();

            var vehicles = gameFileCache.VehiclesInitDict?.Values.ToList();
            if (vehicles == null) return;
            vehicles.Sort((a, b) => a.modelName.CompareTo(b.modelName));

            foreach (var vehicle in vehicles)
            {
                VehicleModelComboBox.Items.Add(vehicle.modelName);
            }

            if (vehicles.Count > 0)
            {
                int index = string.IsNullOrEmpty(pendingVehicleName) ? 0 :
                    Math.Max(0, vehicles.FindIndex(v => string.Equals(v.modelName, pendingVehicleName, StringComparison.OrdinalIgnoreCase)));
                VehicleModelComboBox.SelectedIndex = index;
            }
        }

        private void LoadVehicleFromUI()
        {
            if (gameFileCache.VehiclesInitDict == null) return; //cache scan not done yet
            var name = VehicleModelComboBox.Text;
            if (string.IsNullOrEmpty(name)) return;
            LoadVehicle(name, VehicleHighDetailCheckBox.Checked);
        }

        private void StatsUpdateTimer_Tick(object sender, EventArgs e)
        {
            StatsLabel.Text = Renderer.GetStatusText();
        }

        private void ToolsPanelShowButton_Click(object sender, EventArgs e)
        {
            ToolsPanel.Visible = true;
        }

        private void ToolsPanelHideButton_Click(object sender, EventArgs e)
        {
            ToolsPanel.Visible = false;
        }

        private void ToolsDragPanel_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                toolsPanelResizing = true;
                toolsPanelResizeStartX = e.X + ToolsPanel.Left + ToolsDragPanel.Left;
                toolsPanelResizeStartLeft = ToolsPanel.Left;
                toolsPanelResizeStartRight = ToolsPanel.Right;
            }
        }

        private void ToolsDragPanel_MouseUp(object sender, MouseEventArgs e)
        {
            toolsPanelResizing = false;
        }

        private void ToolsDragPanel_MouseMove(object sender, MouseEventArgs e)
        {
            if (toolsPanelResizing)
            {
                int rx = e.X + ToolsPanel.Left + ToolsDragPanel.Left;
                int dx = rx - toolsPanelResizeStartX;
                ToolsPanel.Width = toolsPanelResizeStartRight - toolsPanelResizeStartLeft + dx;
            }
        }

        private void VehicleModelComboBox_TextChanged(object sender, EventArgs e)
        {
            LoadVehicleFromUI();
        }

        private void VehicleHighDetailCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            LoadVehicleFromUI();
        }

        private void SkydomeCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            Renderer.renderskydome = SkydomeCheckBox.Checked;
        }

        private void ControlLightDirCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            Renderer.controllightdir = ControlLightDirCheckBox.Checked;
        }

        private void ShowCollisionMeshesCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            Renderer.rendercollisionmeshes = ShowCollisionMeshesCheckBox.Checked;
        }

        private void SkeletonsCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            Renderer.renderskeletons = SkeletonsCheckBox.Checked;
        }

        private void RenderModeComboBox_SelectedIndexChanged(object sender, EventArgs e)
        {
            switch (RenderModeComboBox.Text)
            {
                default:
                case "Default":
                    Renderer.shaders.RenderMode = WorldRenderMode.Default;
                    break;
                case "Single texture":
                    Renderer.shaders.RenderMode = WorldRenderMode.SingleTexture;
                    break;
                case "Vertex normals":
                    Renderer.shaders.RenderMode = WorldRenderMode.VertexNormals;
                    break;
                case "Vertex tangents":
                    Renderer.shaders.RenderMode = WorldRenderMode.VertexTangents;
                    break;
                case "Vertex colour 1":
                    Renderer.shaders.RenderMode = WorldRenderMode.VertexColour;
                    Renderer.shaders.RenderVertexColourIndex = 1;
                    break;
                case "Vertex colour 2":
                    Renderer.shaders.RenderMode = WorldRenderMode.VertexColour;
                    Renderer.shaders.RenderVertexColourIndex = 2;
                    break;
                case "Texture coord 1":
                    Renderer.shaders.RenderMode = WorldRenderMode.TextureCoord;
                    Renderer.shaders.RenderTextureCoordIndex = 1;
                    break;
                case "Texture coord 2":
                    Renderer.shaders.RenderMode = WorldRenderMode.TextureCoord;
                    Renderer.shaders.RenderTextureCoordIndex = 2;
                    break;
                case "Texture coord 3":
                    Renderer.shaders.RenderMode = WorldRenderMode.TextureCoord;
                    Renderer.shaders.RenderTextureCoordIndex = 3;
                    break;
            }
        }
    }
}
