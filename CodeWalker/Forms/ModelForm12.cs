using CodeWalker.GameFiles;
using CodeWalker.Rendering;
using CodeWalker.Utils;
using CodeWalker.World;
using SharpDX;
using System;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;
using Vortice.Direct3D12;

namespace CodeWalker.Forms
{
    /// <summary>
    /// D3D12 counterpart of ModelForm -- wired into ExploreForm as the model
    /// viewer for Ydr/Ydd/Yft/Ybn/Ypt/Ynv. Only covers the "load one file and
    /// orbit it" path -- no grid, widgets, lights panel, materials editor, or
    /// any of ModelForm's other UI; those all depend on Renderer.cs methods
    /// not ported in this phase.
    /// </summary>
    public partial class ModelForm12 : Form, DXForm12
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

        private YdrFile Ydr = null;
        private YddFile Ydd = null;
        private YftFile Yft = null;
        private YbnFile Ybn = null;
        private YptFile Ypt = null;
        private YnvFile Ynv = null;

        private volatile bool formopen = false;

        public ModelForm12(GameFileCache cache)
        {
            Text = "CodeWalker - D3D12 Model Viewer (checkpoint)";
            Width = 1024;
            Height = 768;
            DoubleBuffered = false;

            gameFileCache = cache ?? GameFileCacheFactory.Create();

            Renderer = new Renderer12(this, gameFileCache);
            camera = Renderer.camera;
            Renderer.controllightdir = !CodeWalker.Properties.Settings.Default.Skydome;
            camera.FollowEntity = camEntity; //set immediately -- InitScene() runs async relative to Show(), and callers may LoadModel() right after Show()

            //Renderer.Init() must run here, not in a Load handler: it internally
            //subscribes DXManager12's own Form.Load handler (which calls InitScene()+
            //starts the render loop), and a handler added during Load dispatch misses
            //that same dispatch's already-captured invocation list -- the render loop
            //would simply never start.
            Renderer.Init();

            Load += ModelForm12_Load;
            MouseDown += ModelForm12_MouseDown;
            MouseUp += ModelForm12_MouseUp;
            MouseMove += ModelForm12_MouseMove;
            MouseWheel += ModelForm12_MouseWheel;
            KeyDown += ModelForm12_KeyDown;
            KeyUp += ModelForm12_KeyUp;
        }

        private void ModelForm12_Load(object sender, EventArgs e)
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
            camera.TargetRotation.X = 0.5f * (float)Math.PI;
            camera.CurrentRotation.X = 0.5f * (float)Math.PI;

            formopen = true;
            new Thread(new ThreadStart(ContentThread)) { IsBackground = true }.Start();

            frametimer.Start();
        }

        public void DeviceLost()
        {
            //DeviceDestroyed() disposes PSOs/root-signature-bound objects against
            //the already-dead device and can itself throw -- ClearAll() must still
            //run afterwards, or stale cache entries stay marked IsLoaded=true while
            //pointing at buffers that no longer exist, and the model silently stops
            //drawing (no crash, just vanishes) once recovery finishes.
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

            if (!Monitor.TryEnter(Renderer.RenderSyncRoot, 50)) return;
            try
            {
                UpdateControlInputs(elapsed);

                Renderer.Update(elapsed, MouseLastPoint.X, MouseLastPoint.Y);

                Renderer.BeginRender(commandList);

                RenderSingleItem();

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
            while (formopen)
            {
                bool pending = Renderer.ContentThreadProc();
                if (!pending) Thread.Sleep(1);
            }
        }

        private void RenderSingleItem()
        {
            if (Ydr?.Loaded ?? false)
            {
                Renderer.RenderDrawable(Ydr.Drawable, null, null);
            }
            else if (Ydd?.Loaded ?? false)
            {
                foreach (var kvp in Ydd.Dict)
                {
                    Renderer.RenderDrawable(kvp.Value, null, null);
                }
            }
            else if ((Yft?.Loaded ?? false) && (Yft.Fragment?.Drawable != null))
            {
                Renderer.RenderDrawable(Yft.Fragment.Drawable, null, null);
            }
            else if (Ypt?.Loaded ?? false)
            {
                if (Ypt.DrawableDict != null)
                {
                    foreach (var kvp in Ypt.DrawableDict)
                    {
                        Renderer.RenderDrawable(kvp.Value, null, null);
                    }
                }
            }
            else if (Ybn?.Loaded ?? false)
            {
                Renderer.RenderCollisionMesh(Ybn.Bounds, null);
            }
            else if (Ynv?.Loaded ?? false)
            {
                Renderer.RenderNavMesh(Ynv);
            }
        }

        private void ClearLoadedFiles()
        {
            Ydr = null;
            Ydd = null;
            Yft = null;
            Ybn = null;
            Ypt = null;
            Ynv = null;
        }

        public void LoadModel(YdrFile ydr)
        {
            if (ydr == null) return;
            ClearLoadedFiles();
            Ydr = ydr;
            MoveCameraToView(ydr.Drawable?.BoundingCenter ?? Vector3.Zero, ydr.Drawable?.BoundingSphereRadius ?? 1.0f);
            Text = "CodeWalker - D3D12 Model Viewer (checkpoint) - " + ydr.Name;
        }
        public void LoadModels(YddFile ydd)
        {
            if (ydd == null) return;
            ClearLoadedFiles();
            Ydd = ydd;
            float maxrad = 0.01f;
            if (ydd.Drawables != null)
            {
                foreach (var d in ydd.Drawables) maxrad = Math.Max(maxrad, d.BoundingSphereRadius);
            }
            MoveCameraToView(Vector3.Zero, maxrad);
            Text = "CodeWalker - D3D12 Model Viewer (checkpoint) - " + ydd.Name;
        }
        public void LoadModel(YftFile yft)
        {
            if (yft == null) return;
            ClearLoadedFiles();
            Yft = yft;
            var dr = yft.Fragment?.Drawable;
            MoveCameraToView(dr?.BoundingCenter ?? Vector3.Zero, dr?.BoundingSphereRadius ?? 1.0f);
            Text = "CodeWalker - D3D12 Model Viewer (checkpoint) - " + yft.Name;
        }
        public void LoadModel(YbnFile ybn)
        {
            if (ybn == null) return;
            ClearLoadedFiles();
            Ybn = ybn;
            if (ybn.Bounds != null)
            {
                MoveCameraToView(ybn.Bounds.SphereCenter, ybn.Bounds.SphereRadius);
            }
            Text = "CodeWalker - D3D12 Model Viewer (checkpoint) - " + ybn.Name;
        }
        public void LoadParticles(YptFile ypt)
        {
            if (ypt == null) return;
            ClearLoadedFiles();
            Ypt = ypt;
            float maxrad = 0.01f;
            if (ypt.DrawableDict != null)
            {
                foreach (var d in ypt.DrawableDict.Values) maxrad = Math.Max(maxrad, d.BoundingSphereRadius);
            }
            MoveCameraToView(Vector3.Zero, maxrad);
            Text = "CodeWalker - D3D12 Model Viewer (checkpoint) - " + ypt.Name;
        }
        public void LoadNavmesh(YnvFile ynv)
        {
            if (ynv == null) return;
            ClearLoadedFiles();
            Ynv = ynv;
            if (ynv.Nav.SectorTree != null)
            {
                var st = ynv.Nav.SectorTree;
                var cen = (st.AABBMin + st.AABBMax).XYZ() * 0.5f;
                var rad = (st.AABBMax - st.AABBMin).XYZ().Length() * 0.5f;
                MoveCameraToView(cen, rad);
            }
            Text = "CodeWalker - D3D12 Model Viewer (checkpoint) - " + ynv.Name;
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

        private void ModelForm12_MouseDown(object sender, MouseEventArgs e)
        {
            switch (e.Button)
            {
                case MouseButtons.Left: MouseLButtonDown = true; break;
                case MouseButtons.Right: MouseRButtonDown = true; break;
            }
            MouseX = e.X;
            MouseY = e.Y;
        }
        private void ModelForm12_MouseUp(object sender, MouseEventArgs e)
        {
            switch (e.Button)
            {
                case MouseButtons.Left: MouseLButtonDown = false; break;
                case MouseButtons.Right: MouseRButtonDown = false; break;
            }
        }
        private void ModelForm12_MouseMove(object sender, MouseEventArgs e)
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
        private void ModelForm12_MouseWheel(object sender, MouseEventArgs e)
        {
            if (e.Delta != 0)
            {
                camera.MouseZoom(e.Delta);
            }
        }
        private void ModelForm12_KeyDown(object sender, KeyEventArgs e)
        {
            Input.KeyDown(e, true);
        }
        private void ModelForm12_KeyUp(object sender, KeyEventArgs e)
        {
            Input.KeyUp(e);
        }
    }
}
