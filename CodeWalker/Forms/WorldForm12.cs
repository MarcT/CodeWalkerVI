using CodeWalker.GameFiles;
using CodeWalker.Properties;
using CodeWalker.Rendering;
using CodeWalker.Utils;
using CodeWalker.World;
using SharpDX;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;
using Vortice.Direct3D12;

namespace CodeWalker.Forms
{
    /// <summary>
    /// D3D12 counterpart of WorldForm -- a standalone checkpoint form (not
    /// wired into any menu yet, same approach as VehicleForm12/PedsForm12) to
    /// validate Renderer12.RenderWorld against real streamed-world content.
    /// Only covers "stream and free-fly through the static world" -- no
    /// editing UI, selection/markers/widgets, mouse hit-testing, project/
    /// cutscene systems, water/collision/path/navmesh/scenario overlays, map
    /// view, or ped/vehicle control modes; those all depend on WorldForm's
    /// WinForms designer surface and ~7000 lines of editor logic, not on
    /// anything D3D-version-specific. This is intentionally the smallest slice
    /// that proves world streaming + entity rendering work under D3D12.
    /// </summary>
    public partial class WorldForm12 : Form, DXForm12
    {
        public Form Form => this;

        private Renderer12 Renderer;
        private GameFileCache gameFileCache;
        private Space space = new Space();

        private Camera camera;
        private Entity camEntity = new Entity();
        private InputManager Input = new InputManager();
        private Stopwatch frametimer = new Stopwatch();

        private bool MouseLButtonDown = false;
        private int MouseX, MouseY;
        private System.Drawing.Point MouseLastPoint;

        private Dictionary<MetaHash, YmapFile> renderworldVisibleYmapDict = new Dictionary<MetaHash, YmapFile>();

        private volatile bool formopen = false;

        public WorldForm12()
        {
            Text = "CodeWalker - D3D12 World Viewer (checkpoint)";
            Width = 1280;
            Height = 800;
            DoubleBuffered = false;

            gameFileCache = GameFileCacheFactory.Create();

            Renderer = new Renderer12(this, gameFileCache);
            camera = Renderer.camera;
            camera.FollowEntity = camEntity;

            Renderer.controllightdir = !Settings.Default.Skydome;
            Renderer.rendercollisionmeshes = false;
            Renderer.renderclouds = false;
            Renderer.rendermoon = false;
            Renderer.renderskeletons = false;
            Renderer.SelectionFlagsTestAll = true;

            //renderworldMaxLOD is a sentinel, not a quality cap: ORPHANHD
            //(Renderer12's own default) means "no filter -- let LodManager pick
            //detail by distance naturally", the same as D3D11's WorldForm.
            //Anything else forces EVERY visible entity to that tier regardless
            //of distance (tried LODTYPES_DEPTH_SLOD1 here as a GPU-load
            //mitigation -- wrong fix, it drew LODs even up close). Left at the
            //default.
            //
            //renderworldDetailDistMult (-> LodManager.LodDistMult) is the real
            //lever: it scales each entity's own baked lodDist threshold, so a
            //smaller value makes the SAME distance-based LOD switching happen
            //much closer in -- real LOD coarsening, not an arbitrary cutoff.
            //A full-altitude city view at the default 1.0x pushed enough HD/
            //orphanHD draws in one frame to trip a real GPU driver TDR (not
            //just our app -- the whole desktop froze/beeped). 0.15 caps how
            //far full detail reaches as a safety margin for this checkpoint;
            //raise it later once there's a cheaper way to validate load.
            Renderer.renderworldDetailDistMult = 0.15f;

            Renderer.Init();

            Load += WorldForm12_Load;
            MouseDown += WorldForm12_MouseDown;
            MouseUp += WorldForm12_MouseUp;
            MouseMove += WorldForm12_MouseMove;
            MouseWheel += WorldForm12_MouseWheel;
            KeyDown += WorldForm12_KeyDown;
            KeyUp += WorldForm12_KeyUp;
        }

        private void WorldForm12_Load(object sender, EventArgs e)
        {
            Input.Init();
        }

        public void InitScene()
        {
            int width = ClientSize.Width;
            int height = ClientSize.Height;

            Renderer.DeviceCreated(width, height);

            camera.FollowEntity = camEntity;
            //(0,0,0) is underground (sea level is ~0, ground nearby is higher) --
            //start above downtown Los Santos instead so there's something to see.
            camera.FollowEntity.Position = new Vector3(0.0f, 0.0f, 250.0f);
            camera.FollowEntity.Orientation = Quaternion.LookAtLH(Vector3.Zero, Vector3.Up, Vector3.ForwardLH);
            camera.TargetDistance = 20.0f;
            camera.CurrentDistance = 20.0f;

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

            //drains completed async content loads into .Loaded=true, same
            //reason as VehicleForm12/PedsForm12's matching call.
            gameFileCache.BeginFrame();

            if (!Monitor.TryEnter(Renderer.RenderSyncRoot, 50)) return;
            try
            {
                UpdateControlInputs(elapsed);

                space.Update(elapsed);

                Renderer.Update(elapsed, MouseLastPoint.X, MouseLastPoint.Y);

                Renderer.BeginRender(commandList);

                Renderer.RenderSkyAndClouds();

                Renderer.SelectedDrawable = null;

                //no time-of-day/weather ymap filtering in this checkpoint --
                //always pass hour=-1/weather=0 (matches the filter checkboxes
                //being off in WorldForm.cs).
                renderworldVisibleYmapDict.Clear();
                if (space.Inited)
                {
                    space.GetVisibleYmaps(camera, -1, new MetaHash(0), renderworldVisibleYmapDict);
                    Renderer.RenderWorld(renderworldVisibleYmapDict, space.TemporaryEntities);
                }

                Renderer.RenderQueued();

                Renderer.RenderFinalPass();

                Renderer.EndRender();

                //D3D12's debug layer is already enabled (D3D12Core.EnsureInitialised)
                //with a drain helper that was only wired into PSO-creation
                //diagnostics -- hooking it in here too so a validation warning
                //(e.g. a resource freed while a command list still references it)
                //surfaces BEFORE the driver actually kills the device, instead of
                //us only ever seeing the aftermath (an opaque crash/hang).
                var dbgmsg = D3D12Core.DrainDebugMessages();
                if (!string.IsNullOrEmpty(dbgmsg))
                {
                    LogError("D3D12 VALIDATION: " + dbgmsg);
                }
            }
            catch (Exception ex)
            {
                //uncaught exceptions here were killing the render thread
                //silently (no dialog, app just stops updating) -- surface
                //them via the title instead, same as ContentThread's LogError.
                var dbgmsg2 = D3D12Core.DrainDebugMessages();
                LogError((string.IsNullOrEmpty(dbgmsg2) ? "" : "D3D12 VALIDATION: " + dbgmsg2 + " || ") + ex.ToString());
            }
            finally
            {
                Monitor.Exit(Renderer.RenderSyncRoot);
            }
        }

        public bool ConfirmQuit() => true;


        private void ContentThread()
        {
            //mirrors WorldForm.cs's ContentThread -- scans/inits this form's
            //dedicated GameFileCache (default flags, same as WorldForm.cs --
            //unlike VehicleForm12/PedsForm12 it doesn't disable archetype
            //loading, since the whole point here is rendering world archetypes),
            //then LoadWorld()'s minimal subset: timecycle/weather/clouds/space.
            try
            {
                GTA5Keys.LoadFromPath(GTAFolder.CurrentGTAFolder, GTAFolder.IsGen9, Settings.Default.Key);
            }
            catch (Exception ex)
            {
                try { BeginInvoke(new Action(() => Text = "CodeWalker - D3D12 World Viewer (checkpoint) - Keys not found: " + ex.Message)); }
                catch { }
                return;
            }

            gameFileCache.Init(UpdateStatus, LogError);

            if (!formopen || IsDisposed) return;

            try
            {
                Renderer.timecycle.Init(gameFileCache, UpdateStatus);
                Renderer.timecycle.SetTime(Renderer.timeofday);
                Renderer.weather.Init(gameFileCache, UpdateStatus, Renderer.timecycle);
                Renderer.clouds.Init(gameFileCache, UpdateStatus, Renderer.weather);
                space.Init(gameFileCache, UpdateStatus);
            }
            catch (Exception ex)
            {
                LogError("Error loading world: " + ex.Message);
            }

            if (!formopen || IsDisposed) return;

            //pumps GameFileCache's own request queue -- separate from
            //Renderer.ContentThreadProc below (see VehicleForm12's matching note).
            //An uncaught exception on either loop kills the whole process by
            //default (.NET terminates the app on any unhandled background-
            //thread exception) -- this is what looked like a silent hang/
            //crash before this try/catch was added; now it surfaces via the
            //title bar like RenderScene's catch does.
            new Thread(() =>
            {
                while (formopen)
                {
                    try
                    {
                        bool pending = gameFileCache.ContentThreadProc();
                        if (!pending) Thread.Sleep(1);
                    }
                    catch (Exception ex)
                    {
                        var dbgmsg3 = D3D12Core.DrainDebugMessages();
                        LogError("GameFileCache content thread: " + (string.IsNullOrEmpty(dbgmsg3) ? "" : "D3D12 VALIDATION: " + dbgmsg3 + " || ") + ex.ToString());
                        Thread.Sleep(1);
                    }
                }
            })
            { IsBackground = true }.Start();

            while (formopen)
            {
                try
                {
                    bool pending = Renderer.ContentThreadProc();
                    if (!pending) Thread.Sleep(1);
                }
                catch (Exception ex)
                {
                    var dbgmsg4 = D3D12Core.DrainDebugMessages();
                    LogError("Renderer content thread: " + (string.IsNullOrEmpty(dbgmsg4) ? "" : "D3D12 VALIDATION: " + dbgmsg4 + " || ") + ex.ToString());
                    Thread.Sleep(1);
                }
            }
        }

        private void UpdateStatus(string text)
        {
            try { if (InvokeRequired) BeginInvoke(new Action(() => Text = "CodeWalker - D3D12 World Viewer (checkpoint) - " + text)); }
            catch { }
        }
        private void LogError(string text)
        {
            //title bar, not MessageBox -- see VehicleForm12.LogError's note
            //(a modal dialog on a screen the user can't see looks like a hang).
            try { BeginInvoke(new Action(() => Text = "CodeWalker - D3D12 World Viewer (checkpoint) - ERROR: " + text)); }
            catch { }
        }

        private void UpdateControlInputs(float elapsed)
        {
            if (elapsed > 0.1f) elapsed = 0.1f;

            float moveSpeed = 50.0f;

            Input.Update();

            if (Input.ShiftPressed) moveSpeed *= 5.0f;
            if (Input.CtrlPressed) moveSpeed *= 0.2f;

            Vector3 movevec = Input.KeyboardMoveVec(false);
            movevec *= elapsed * moveSpeed * Math.Min(camera.TargetDistance, 20.0f);

            Vector3 movewvec = camera.ViewInvQuaternion.Multiply(movevec);
            camEntity.Position += movewvec;
        }

        private void WorldForm12_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) MouseLButtonDown = true;
            MouseX = e.X;
            MouseY = e.Y;
        }
        private void WorldForm12_MouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) MouseLButtonDown = false;
        }
        private void WorldForm12_MouseMove(object sender, MouseEventArgs e)
        {
            int dx = e.X - MouseX;
            int dy = e.Y - MouseY;

            if (MouseLButtonDown)
            {
                camera.MouseRotate(dx, dy);
            }

            MouseX = e.X;
            MouseY = e.Y;
            MouseLastPoint = e.Location;
        }
        private void WorldForm12_MouseWheel(object sender, MouseEventArgs e)
        {
            if (e.Delta != 0)
            {
                camera.MouseZoom(e.Delta);
            }
        }
        private void WorldForm12_KeyDown(object sender, KeyEventArgs e)
        {
            Input.KeyDown(e, true);
        }
        private void WorldForm12_KeyUp(object sender, KeyEventArgs e)
        {
            Input.KeyUp(e);
        }
    }
}
