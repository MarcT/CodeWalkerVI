using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using CodeWalker.GameFiles;
using CodeWalker.Properties;
using CodeWalker.World;
using SharpDX;
using Vortice.Direct3D12;

namespace CodeWalker.Rendering
{
    /// <summary>
    /// D3D12 counterpart of Renderer.cs -- only the frame-lifecycle surface
    /// (DeviceCreated/DeviceDestroyed/BuffersResized/Update/BeginRender/
    /// RenderQueued/RenderFinalPass/EndRender/ContentThreadProc) plus the CPU-
    /// only helpers it calls into (UpdateTimeOfDay/UpdateWindVector/
    /// UpdateGlobalLights, reused verbatim -- they're pure math, no D3D types).
    /// Renderer.cs's other ~150 methods (world-entity visibility/LOD culling
    /// that Enqueues into ShaderManager, plus the editor/debug-overlay draw
    /// methods -- RenderMarkers, RenderTransformWidget, RenderSelectionBox,
    /// etc.) are a separate, much larger body of work and aren't ported here.
    /// RenderSkyAndClouds is dropped rather than stubbed -- SkydomeShader12/
    /// CloudsShader12 exist but aren't wired into a Renderer-level call yet.
    /// </summary>
    public class Renderer12
    {
        private DXForm12 Form;
        private GameFileCache gameFileCache;
        private RenderableCache12 renderableCache;
        public RenderableCache12 RenderableCache => renderableCache;

        private DXManager12 dxman;
        public DXManager12 DXMan => dxman;
        private object rendersyncroot = new object();
        public object RenderSyncRoot => rendersyncroot;

        public ShaderManager12 shaders;

        public Camera camera;

        private double currentRealTime = 0;
        private float currentElapsedTime = 0;
        private int framecount = 0;
        private float fcelapsed = 0.0f;
        private int fps = 0;

        private ID3D12GraphicsCommandList commandList;

        public float timeofday = 12.0f;
        public bool controltimeofday = true;
        public bool timerunning = false;
        public float timespeed = 0.5f;//min/sec
        public string weathertype = "";

        private Vector4 currentWindVec = Vector4.Zero;
        private float currentWindTime = 0.0f;

        public bool controllightdir = false; //if not, use timecycle
        public float lightdirx = 2.25f;
        public float lightdiry = 0.65f;

        public Timecycle timecycle = new Timecycle();
        public Weather weather = new Weather();
        public Clouds clouds = new Clouds();

        private ShaderGlobalLights globalLights = new ShaderGlobalLights();
        public bool rendernaturalambientlight = true;
        public bool renderartificialambientlight = true;

        public bool MapViewEnabled = false;
        public bool swaphemisphere = false;

        public bool renderhdtextures = true;
        public bool renderproxies = false;
        public bool waitforchildrentoload = true;
        private List<YtdFile> tryGetRenderableSDtxds = new List<YtdFile>();
        private List<YtdFile> tryGetRenderableHDtxds = new List<YtdFile>();

        public string individualcloudfrag = "contrails";
        public bool renderskydome = Settings.Default.Skydome;
        public bool renderclouds = true;
        public bool rendermoon = true;
        public bool rendercollisionmeshes = Settings.Default.ShowCollisionMeshes;
        public bool renderskeletons = false;
        public bool renderfragwindows = false;
        public bool renderboundsclip = Settings.Default.BoundsDepthClip;

        //Selection/draw-flag filtering (SelectionModelDrawFlags/SelectionGeometryDrawFlags
        //checked by RenderRenderable in the D3D11 original) isn't wired into
        //RenderRenderable here yet -- these fields exist so per-form code that
        //reads/writes them (component hide checkboxes etc) doesn't need its own
        //D3D12-vs-D3D11 branch, but they have no rendering effect yet.
        public DrawableBase SelectedDrawable = null;
        public Dictionary<DrawableBase, bool> SelectionDrawableDrawFlags = new Dictionary<DrawableBase, bool>();
        public Dictionary<DrawableModel, bool> SelectionModelDrawFlags = new Dictionary<DrawableModel, bool>();
        public Dictionary<DrawableGeometry, bool> SelectionGeometryDrawFlags = new Dictionary<DrawableGeometry, bool>();
        public bool SelectionFlagsTestAll = false;

        public List<MapBox> BoundingBoxes = new List<MapBox>();
        public List<MapSphere> BoundingSpheres = new List<MapSphere>();
        public List<MapSphere> HilightSpheres = new List<MapSphere>();
        public List<MapBox> HilightBoxes = new List<MapBox>();
        public List<MapBox> SelectionBoxes = new List<MapBox>();
        public List<MapBox> WhiteBoxes = new List<MapBox>();
        public List<MapSphere> SelectionSpheres = new List<MapSphere>();
        public List<MapSphere> WhiteSpheres = new List<MapSphere>();
        public List<VertexTypePC> SelectionLineVerts = new List<VertexTypePC>();
        public List<VertexTypePC> SelectionTriVerts = new List<VertexTypePC>();

        public Dictionary<uint, YmapEntityDef> HideEntities = new Dictionary<uint, YmapEntityDef>();

        private List<RenderSkeletonItem> renderskeletonlist = new List<RenderSkeletonItem>();
        private List<VertexTypePC> skeletonLineVerts = new List<VertexTypePC>();


        //World-rendering state -- near-verbatim port of the matching fields in
        //Renderer.cs, needed for RenderWorld/RenderArchetype (see their comments
        //below). RenderLodManager/Space/YmapFile visibility logic is pure CPU
        //world-data code with no D3D11 dependency, so it's reused unmodified.
        private RenderLodManager LodManager = new RenderLodManager();
        private List<YmapEntityDef> renderworldentities = new List<YmapEntityDef>();
        private List<RenderableEntity> renderworldrenderables = new List<RenderableEntity>();
        private Dictionary<Archetype, Renderable> ArchetypeRenderables = new Dictionary<Archetype, Renderable>();
        private Dictionary<YmapEntityDef, Renderable> RequiredParents = new Dictionary<YmapEntityDef, Renderable>();
        private List<YmapEntityDef> RenderEntities = new List<YmapEntityDef>();

        public bool ShowScriptedYmaps = true;
        public List<YmapFile> VisibleYmaps = new List<YmapFile>();
        public List<YmapEntityDef> VisibleMlos = new List<YmapEntityDef>();

        public rage__eLodType renderworldMaxLOD = rage__eLodType.LODTYPES_DEPTH_ORPHANHD;
        public float renderworldDetailDistMult = 1.0f;
        public float MapViewDetail = 1.0f;

        public bool rendertimedents = Settings.Default.ShowTimedEntities;
        public bool rendertimedentsalways = false;
        public bool renderinteriors = true;
        public bool renderentities = true;
        public bool rendergrass = false;
        public bool renderlights = true;
        public bool renderlodlights = false;
        public bool renderdistlodlights = false;
        public bool rendercars = false;

        public BoundsShaderMode boundsmode = BoundsShaderMode.None;
        public float renderboundsmaxrad = 20000.0f;
        public float renderboundsmaxdist = 10000.0f;


        public Renderer12(DXForm12 form, GameFileCache cache)
        {
            Form = form;
            gameFileCache = cache ?? GameFileCacheFactory.Create();
            renderableCache = new RenderableCache12();
            dxman = new DXManager12();

            var s = Settings.Default;
            camera = new Camera(s.CameraSmoothing, s.CameraSensitivity, s.CameraFieldOfView);
        }

        public bool Init()
        {
            return dxman.Init(Form);
        }

        public void DeviceCreated(int width, int height)
        {
            shaders = new ShaderManager12(dxman);
            camera.OnWindowResize(width, height);
        }

        public void DeviceDestroyed()
        {
            shaders?.Dispose();
            shaders = null;
        }

        public void BuffersResized(int width, int height)
        {
            lock (rendersyncroot)
            {
                camera.OnWindowResize(width, height);
            }
        }

        public void ReloadShaders()
        {
            shaders?.Dispose();
            shaders = new ShaderManager12(dxman);
        }


        public void Update(float elapsed, int mouseX, int mouseY)
        {
            framecount++;
            fcelapsed += elapsed;
            if (fcelapsed >= 0.5f)
            {
                fps = framecount * 2;
                framecount = 0;
                fcelapsed -= 0.5f;
            }
            if (elapsed > 0.1f) elapsed = 0.1f;
            currentRealTime += elapsed;
            currentElapsedTime = elapsed;

            UpdateTimeOfDay(elapsed);

            weather.Update(elapsed);
            clouds.Update(elapsed);

            UpdateWindVector(elapsed);
            UpdateGlobalLights();

            camera.SetMousePosition(mouseX, mouseY);
            camera.Update(elapsed);
        }


        public void BeginRender(ID3D12GraphicsCommandList cmdList)
        {
            //Must run before anything below records a draw into cmdList, and
            //therefore before any resource it might dispose (evicted geometry/
            //textures) gets referenced by a NEW binding -- the only thing it
            //could possibly dispose is something last referenced by the PREVIOUS
            //frame's command list, which by this point has already been
            //Close()'d/ExecuteCommandList'd (see DXManager12.RenderFrame). Doing
            //this at the end of the frame instead (as EndRender) disposed
            //resources this same frame's own draws had just bound, before this
            //frame's command list was ever Close()'d -- an invalid resource
            //lifetime seen via the D3D12 debug layer as "resource...was deleted
            //prior to closing the command list", which can hang the GPU.
            //
            //Close()'d/ExecuteCommandList'd is NOT the same as GPU-finished,
            //though -- DXManager12's WaitForGpu(frameIndex) (FrameCount==2) only
            //proves frame N-2 is done, so frame N-1's command list can still be
            //executing on the GPU right here. A resource a still-in-flight draw
            //references must not be freed out from under the GPU -- a real
            //use-after-free (crash/corruption), not just a debug-layer warning.
            //
            //A synchronous WaitForAllFrames() right here used to be how eviction
            //(inside RenderThreadSync below) was made safe, but it genuinely
            //blocks the render thread until the GPU catches up -- during a load
            //burst (e.g. switching to a vehicle's hi-detail variant mid-load,
            //which both evicts the old variant AND spikes GPU upload work) that
            //reads exactly like a freeze/hang (severe enough to glitch another
            //app's audio), and "recovers on its own" once the backlog clears,
            //since it's a real wait rather than any kind of error.
            //
            //RenderableCacheLookup12 now defers the actual resource free
            //(pendingReleases, GpuFramesInFlight) instead of relying on a wait
            //here, so eviction no longer needs this at all. keysToInvalidate's
            //unload+reload-in-place still does (it reuses the same item in
            //place, so there's no "old item" to defer freeing separately) --
            //HasPendingDisposals now tracks only that, so this cost is paid
            //only on the rare frames something actually gets invalidated.
            if (renderableCache.HasPendingDisposals) dxman.WaitForAllFrames();
            renderableCache.RenderThreadSync();

            commandList = cmdList;

            shaders.BeginFrame(commandList, currentRealTime, currentElapsedTime);
            shaders.EnsureShaderTextures(gameFileCache, renderableCache);

            SelectionLineVerts.Clear();
            SelectionTriVerts.Clear();
            WhiteBoxes.Clear();
            WhiteSpheres.Clear();
            SelectionBoxes.Clear();
            SelectionSpheres.Clear();
            HilightBoxes.Clear();
            HilightSpheres.Clear();
            BoundingBoxes.Clear();
            BoundingSpheres.Clear();

            renderskeletonlist.Clear();

            HideEntities.Clear();
        }

        public void RenderSkyAndClouds()
        {
            RenderSky();

            RenderClouds();

            dxman.ClearDepth(commandList);
        }

        public void RenderQueued()
        {
            shaders.RenderQueued(commandList, camera, currentWindVec);

            RenderSkeletons();
        }

        public void RenderFinalPass()
        {
            shaders.RenderFinalPass(commandList);
        }

        public void EndRender()
        {
        }

        public bool ContentThreadProc()
        {
            //renderableCache.ContentThreadProc() creates real GPU resources
            //(CreateCommittedResource/CreateShaderResourceView for newly-
            //loaded geometry/textures) on whatever thread calls this -- it was
            //previously synchronized only by a cache-internal lock, with NO
            //coordination against the render thread's command-list recording
            //(which holds rendersyncroot via RenderScene). D3D12 device calls
            //are individually thread-safe, but that doesn't cover every
            //interaction below this call (e.g. RenderThreadSync's resource
            //disposal, descriptor-heap writes happening alongside command-list
            //submission) -- sharing rendersyncroot here removes any window for
            //the render thread and this content-load path to touch the device/
            //descriptor heaps at the same time. If the render thread currently
            //holds the lock, report "still pending" (true) so the caller
            //retries promptly rather than sleeping on an arbitrary skip.
            if (!Monitor.TryEnter(rendersyncroot, 50)) return true;
            bool pending;
            try
            {
                pending = renderableCache.ContentThreadProc();
            }
            finally
            {
                Monitor.Exit(rendersyncroot);
            }

            //callers loop this tightly with no sleep while pending is true (to
            //drain a load burst fast) -- .NET's Monitor isn't fair, so without
            //yielding here the content thread can keep winning the re-lock race
            //against the render thread's RenderScene across many iterations in a
            //row, starving its 50ms TryEnter attempts for the whole burst. That
            //reads as the window freezing during a model load (observed: lasting
            //long enough to glitch audio in another app), not just a dropped
            //frame. Sleep(0) (a prior attempt here) is too weak a fix -- on
            //Windows it only yields to threads of equal/higher priority that are
            //already ready to run, and can be skipped entirely under load,
            //letting the starvation run for the whole burst anyway. Sleep(1)
            //forces a real OS-level yield (effectively a few ms off the thread's
            //timeslice), which actually gives RenderScene a window to acquire
            //the lock -- negligible against per-item load times (file I/O + GPU
            //resource creation).
            if (pending) Thread.Sleep(1);

            return pending;
        }


        public void SetTimeOfDay(float hour)
        {
            timeofday = hour;
            timecycle.SetTime(timeofday);
        }

        public void SetWeatherType(string name)
        {
            if (!Monitor.TryEnter(rendersyncroot, 50)) return;
            weathertype = name;
            weather.SetNextWeather(weathertype);
            Monitor.Exit(rendersyncroot);
        }

        public string GetStatusText()
        {
            int rgc = (shaders != null) ? shaders.RenderedGeometries : 0;
            int crc = renderableCache.LoadedRenderableCount;
            int ctc = renderableCache.LoadedTextureCount;
            long vr = renderableCache.TotalGraphicsMemoryUse;
            string vram = TextUtil.GetBytesReadable(vr);
            return string.Format("Drawn: {0} geom, Loaded: {1} dr, {2} tx, Vram: {3}, Fps: {4}", rgc, crc, ctc, vram, fps);
        }


        public void Invalidate(Bounds bounds) => renderableCache.Invalidate(bounds);
        public void Invalidate(BasePathData path) => renderableCache.Invalidate(path);
        public void Invalidate(YmapGrassInstanceBatch batch) => renderableCache.Invalidate(batch);
        public void Invalidate(YmapLODLight lodlight) => renderableCache.Invalidate(lodlight);


        private void UpdateTimeOfDay(float elapsed)
        {
            if (timerunning)
            {
                float helapsed = elapsed * timespeed / 60.0f;
                timeofday += helapsed;
                while (timeofday >= 24.0f) timeofday -= 24.0f;
                while (timeofday < 0.0f) timeofday += 24.0f;
                timecycle.SetTime(timeofday);
            }
        }

        private void UpdateGlobalLights()
        {
            Vector3 lightdir = Vector3.Zero;
            Color4 lightdircolour = Color4.White;
            Color4 lightdirambcolour = new Color4(0.5f, 0.5f, 0.5f, 1.0f);
            Color4 lightnaturalupcolour = new Color4(0.0f);
            Color4 lightnaturaldowncolour = new Color4(0.0f);
            Color4 lightartificialupcolour = new Color4(0.0f);
            Color4 lightartificialdowncolour = new Color4(0.0f);
            bool hdr = false; //no HDR/DefScene pipeline exists yet -- see class summary
            float hdrint = 1.0f;
            Vector3 sundir = Vector3.Up;
            Vector3 moondir = Vector3.Down;
            Vector3 moonax = Vector3.UnitZ;

            if (controllightdir)
            {
                float cryd = (float)Math.Cos(lightdiry);
                lightdir.X = -(float)Math.Sin(-lightdirx) * cryd;
                lightdir.Y = -(float)Math.Cos(-lightdirx) * cryd;
                lightdir.Z = (float)Math.Sin(lightdiry);
                lightdircolour = Color4.White;
                lightdirambcolour = new Color4(0.5f, 0.5f, 0.5f, 1.0f);
                sundir = lightdir;
                moondir = -lightdir;
            }
            else
            {
                float sunroll = timecycle.sun_roll * (float)Math.PI / 180.0f;
                float moonroll = timecycle.moon_roll * (float)Math.PI / 180.0f;
                float dayval = (0.5f + (timeofday - 6.0f) / 14.0f);
                float nightval = (((timeofday > 12.0f) ? (timeofday - 7.0f) : (timeofday + 17.0f)) / 9.0f);
                float daycyc = (float)Math.PI * dayval;
                float nightcyc = (float)Math.PI * nightval;
                Vector3 sdir = new Vector3((float)Math.Sin(daycyc), -(float)Math.Cos(daycyc), 0.0f);
                Vector3 mdir = new Vector3(-(float)Math.Sin(nightcyc), 0.0f, -(float)Math.Cos(nightcyc));
                Quaternion saxis = Quaternion.RotationYawPitchRoll(0.0f, sunroll, 0.0f);
                Quaternion maxis = Quaternion.RotationYawPitchRoll(0.0f, -moonroll, 0.0f);
                sundir = Vector3.Normalize(saxis.Multiply(sdir));
                moondir = Vector3.Normalize(maxis.Multiply(mdir));
                moonax = Vector3.Normalize(maxis.Multiply(Vector3.UnitY));

                if (swaphemisphere)
                {
                    sundir.Y = -sundir.Y;
                }

                lightdir = sundir;

                if ((timeofday < 5.0f) || (timeofday > 21.0f))
                {
                    lightdir = moondir;
                }

                if (lightdir.Z < 0)
                {
                    lightdir.Z = 0;
                }

                if ((weather != null) && weather.Inited)
                {
                    lightdircolour = (Color4)weather.CurrentValues.lightDirCol;
                    lightdirambcolour = (Color4)weather.CurrentValues.lightDirAmbCol;
                    lightnaturalupcolour = (Color4)weather.CurrentValues.lightNaturalAmbUp;
                    lightnaturaldowncolour = (Color4)weather.CurrentValues.lightNaturalAmbDown;
                    lightartificialupcolour = (Color4)weather.CurrentValues.lightArtificialExtUp;
                    lightartificialdowncolour = (Color4)weather.CurrentValues.lightArtificialExtDown;
                    float lamult = weather.CurrentValues.lightDirAmbIntensityMult;
                    float minmult = hdr ? 0.0f : 0.5f;
                    lightdircolour *= Math.Max(lightdircolour.Alpha, minmult);
                    lightdirambcolour *= lightdirambcolour.Alpha * lamult;

                    lightnaturalupcolour *= lightnaturalupcolour.Alpha * weather.CurrentValues.lightNaturalAmbUpIntensityMult;
                    lightnaturaldowncolour *= lightnaturaldowncolour.Alpha;
                    lightartificialupcolour *= lightartificialupcolour.Alpha;
                    lightartificialdowncolour *= lightartificialdowncolour.Alpha;

                    Color4 maxdirc = new Color4(1.0f);
                    Color4 maxambc = new Color4(0.5f);
                    lightdircolour = Color4.Min(lightdircolour, maxdirc);
                    lightdirambcolour = Color4.Min(lightdirambcolour, maxambc);
                    lightnaturalupcolour = Color4.Min(lightnaturalupcolour, maxambc);
                    lightnaturaldowncolour = Color4.Min(lightnaturaldowncolour, maxambc);
                    lightartificialupcolour = Color4.Min(lightartificialupcolour, maxambc);
                    lightartificialdowncolour = Color4.Min(lightartificialdowncolour, maxambc);
                }
            }

            globalLights.Weather = weather;
            globalLights.HdrEnabled = hdr;
            globalLights.SpecularEnabled = !MapViewEnabled;
            globalLights.HdrIntensity = Math.Max(hdrint, 1.0f);
            globalLights.CurrentSunDir = sundir;
            globalLights.CurrentMoonDir = moondir;
            globalLights.MoonAxis = moonax;
            globalLights.Params.LightDir = lightdir;
            globalLights.Params.LightDirColour = lightdircolour;
            globalLights.Params.LightDirAmbColour = lightdirambcolour;
            globalLights.Params.LightNaturalAmbUp = rendernaturalambientlight ? lightnaturalupcolour : Color4.Black;
            globalLights.Params.LightNaturalAmbDown = rendernaturalambientlight ? lightnaturaldowncolour : Color4.Black;
            globalLights.Params.LightArtificialAmbUp = renderartificialambientlight ? lightartificialupcolour : Color4.Black;
            globalLights.Params.LightArtificialAmbDown = renderartificialambientlight ? lightartificialdowncolour : Color4.Black;

            shaders?.SetGlobalLightParams(globalLights);
        }

        private void UpdateWindVector(float elapsed)
        {
            currentWindTime += elapsed;
            if (currentWindTime >= 200.0f) currentWindTime -= 200.0f;

            float dirval = (float)(currentWindTime * 0.01 * Math.PI);
            float dirval1 = (float)Math.Sin(currentWindTime * 0.100 * Math.PI) * 0.3f;
            float dirval2 = (float)(currentWindTime * 0.333 * Math.PI);
            float dirval3 = (float)(currentWindTime * 0.5 * Math.PI);
            float dirval4 = (float)Math.Sin(currentWindTime * 0.223 * Math.PI) * 0.4f;
            float dirval5 = (float)Math.Sin(currentWindTime * 0.4 * Math.PI) * 5.5f;

            currentWindVec.Z = (float)Math.Sin(dirval) * dirval1 + (float)Math.Cos(dirval2) * dirval4;
            currentWindVec.W = (float)Math.Cos(dirval) * dirval5 + (float)Math.Sin(dirval3) * dirval4;

            float strval = (float)(currentWindTime * 0.1 * Math.PI);
            float strval2 = (float)(currentWindTime * 0.825 * Math.PI);
            float strval3 = (float)(currentWindTime * 0.333 * Math.PI);
            float strval4 = (float)(currentWindTime * 0.666 * Math.PI);
            float strbase = 0.1f * ((float)Math.Sin(strval * 0.5));
            float strbase2 = 0.02f * ((float)Math.Sin(strval2 * 0.1));

            currentWindVec.X = (float)Math.Sin(strval) * strbase + ((float)Math.Cos(strval3) * strbase2);
            currentWindVec.Y = (float)Math.Cos(strval2) * strbase + ((float)Math.Sin(strval4 - strval3) * strbase2);
        }


        //Near-verbatim port of Renderer.cs's RenderVehicle/RenderFragment -- the
        //renderfragwindows glass-line/shattermap debug block is dropped rather
        //than ported (gated behind a flag that defaults false and every current
        //caller leaves false; RenderSelectionLine/RenderSelectionQuad, which it
        //alone needs, don't exist here).
        public void RenderVehicle(Vehicle vehicle, ClipMapEntry animClip = null)
        {
            YftFile yft = vehicle.Yft;
            if ((yft != null) && (yft.Loaded) && (yft.Fragment != null))
            {
                var f = yft.Fragment;
                var txdhash = vehicle.NameHash;

                RenderFragment(null, vehicle.RenderEntity, f, txdhash, animClip);
            }
        }

        public bool RenderFragment(Archetype arch, YmapEntityDef ent, FragType f, uint txdhash = 0, ClipMapEntry animClip = null)
        {
            RenderDrawable(f.Drawable, arch, ent, txdhash, null, null, animClip);

            if (f.DrawableCloth != null) //cloth
            {
                RenderDrawable(f.DrawableCloth, arch, ent, txdhash, null, null, animClip);
            }

            //vehicle wheels...
            if ((f.PhysicsLODGroup != null) && (f.PhysicsLODGroup.PhysicsLOD1 != null))
            {
                var pl1 = f.PhysicsLODGroup.PhysicsLOD1;

                FragDrawable wheel_f = null;
                FragDrawable wheel_r = null;

                if (pl1.Children?.data_items != null)
                {
                    for (int i = 0; i < pl1.Children.data_items.Length; i++)
                    {
                        var pch = pl1.Children.data_items[i];

                        if ((pch.Drawable1 != null) && (pch.Drawable1.AllModels.Length != 0))
                        {
                            switch (pch.BoneTag)
                            {
                                case 27922: //wheel_lf
                                case 26418: //wheel_rf
                                    wheel_f = pch.Drawable1;
                                    break;
                                case 29921: //wheel_lm1
                                case 29922: //wheel_lm2
                                case 29923: //wheel_lm3
                                case 27902: //wheel_lr
                                case 5857:  //wheel_rm1
                                case 5858:  //wheel_rm2
                                case 5859:  //wheel_rm3
                                case 26398: //wheel_rr
                                    wheel_r = pch.Drawable1;
                                    break;
                                default:
                                    RenderDrawable(pch.Drawable1, arch, ent, txdhash, null, null, animClip);
                                    break;
                            }
                        }
                        if ((pch.Drawable2 != null) && (pch.Drawable2.AllModels.Length != 0))
                        {
                            RenderDrawable(pch.Drawable2, arch, ent, txdhash, null, null, animClip);
                        }
                    }

                    if ((wheel_f != null) || (wheel_r != null))
                    {
                        for (int i = 0; i < pl1.Children.data_items.Length; i++)
                        {
                            var pch = pl1.Children.data_items[i];
                            FragDrawable dwbl = pch.Drawable1;
                            FragDrawable dwblcopy = null;
                            switch (pch.BoneTag)
                            {
                                case 27922: //wheel_lf
                                case 26418: //wheel_rf
                                    dwblcopy = wheel_f != null ? wheel_f : wheel_r;
                                    break;
                                case 29921: //wheel_lm1
                                case 29922: //wheel_lm2
                                case 29923: //wheel_lm3
                                case 27902: //wheel_lr
                                case 5857:  //wheel_rm1
                                case 5858:  //wheel_rm2
                                case 5859:  //wheel_rm3
                                case 26398: //wheel_rr
                                    dwblcopy = wheel_r != null ? wheel_r : wheel_f;
                                    break;
                                default:
                                    break;
                            }

                            if (dwblcopy != null)
                            {
                                if (dwbl != null)
                                {
                                    if ((dwbl != dwblcopy) && (dwbl.AllModels.Length == 0))
                                    {
                                        dwbl.Owner = dwblcopy;
                                        dwbl.AllModels = dwblcopy.AllModels;
                                    }

                                    RenderDrawable(dwbl, arch, ent, txdhash);
                                }
                            }
                        }
                    }
                }
            }

            bool isselected = SelectionFlagsTestAll || (f.Drawable == SelectedDrawable);
            if (isselected)
            {
                var darr = f.DrawableArray?.data_items;
                if (darr != null)
                {
                    for (int i = 0; i < darr.Length; i++)
                    {
                        RenderDrawable(darr[i], arch, ent, txdhash, null, null, animClip);
                    }
                }
            }

            return true;
        }

        //Near-verbatim port of Renderer.cs's RenderPed/RenderPedComponent.
        public void RenderPed(Ped ped)
        {
            var vi = ped.Ymt?.VariationInfo;
            if (vi != null)
            {
                for (int i = 0; i < 12; i++)
                {
                    RenderPedComponent(ped, i);
                }
            }
        }

        private void RenderPedComponent(Ped ped, int i)
        {
            var drawable = ped.Drawables[i];
            var texture = ped.Textures[i];
            var cloth = ped.Clothes[i];
            var expr = ped.Expressions[i];

            if (drawable == null) return;

            var td = ped.Ytd?.TextureDict;
            var ac = ped.AnimClip;
            if (ac != null)
            {
                ac.EnableRootMotion = ped.EnableRootMotion;
            }

            var skel = ped.Skeleton;
            if (skel != null)
            {
                if (drawable.Skeleton == null)
                {
                    drawable.Skeleton = skel; //force the drawable to use this skeleton.
                }
                else if (drawable.Skeleton != skel)
                {
                    var dskel = drawable.Skeleton; //put the bones of the fragment into the drawable. drawable's bones in this case seem messed up!
                    if (skel.Bones?.Items != null)
                    {
                        for (int b = 0; b < skel.Bones.Items.Length; b++)
                        {
                            var srcbone = skel.Bones.Items[b];
                            var dstbone = srcbone;
                            if (dskel.BonesMap.TryGetValue(srcbone.Tag, out dstbone))
                            {
                                if (srcbone == dstbone) break; //bone reassignment already done!
                                dskel.Bones.Items[dstbone.Index] = srcbone;
                                dskel.BonesMap[srcbone.Tag] = srcbone;
                            }
                        }
                        dskel.BonesSorted = skel.BonesSorted; //this is pretty hacky. TODO: try and fix all this! animate only the frag skeleton!
                    }
                }
            }

            bool drawFlag = true;
            if (!SelectionDrawableDrawFlags.TryGetValue(drawable, out drawFlag))
            { drawFlag = true; }

            if (drawFlag)
            {
                RenderDrawable(drawable, null, ped.RenderEntity, 0, td, texture, ac, cloth, expr);
            }
        }


        //Renderable/RenderableModel/RenderableGeometry are shared with the D3D11
        //path (extended with Load12()/RenderableTextures12 etc in Phase 3), so
        //this is a near-verbatim port of Renderer.cs's RenderDrawable/
        //RenderRenderable/TryGetRenderable -- only the texture-cache type
        //(RenderableTexture12) and target array (RenderableTextures12/
        //RenderableTexturesHD12) differ. Dropped relative to the D3D11
        //original: collision-mesh/skeleton/light sub-rendering (RenderCollisionMesh/
        //RenderSkeleton/deferred lights aren't ported) and the isselected/
        //SelectionModelDrawFlags/SelectionGeometryDrawFlags filtering (no
        //selection system wired up yet) -- always uses HDModels, unfiltered.
        public bool RenderDrawable(DrawableBase drawable, Archetype arche, YmapEntityDef entity, uint txdHash = 0, TextureDictionary txdExtra = null, Texture diffOverride = null, ClipMapEntry animClip = null, ClothInstance cloth = null, Expression expr = null)
        {
            if (drawable == null) return false;

            Renderable rndbl = TryGetRenderable(arche, drawable, txdHash, txdExtra, diffOverride);
            if (rndbl == null) return false;

            if (animClip != null)
            {
                rndbl.ClipMapEntry = animClip;
                rndbl.ClipDict = animClip.Clip?.Ycd;
                rndbl.HasAnims = true;
            }
            else if ((arche == null) && (rndbl.ClipMapEntry != null))
            {
                rndbl.ClipMapEntry = null;
                rndbl.ClipDict = null;
                rndbl.HasAnims = false;
                rndbl.ResetBoneTransforms();
            }

            rndbl.Cloth = cloth;
            rndbl.Expression = expr;

            return RenderRenderable(rndbl, arche, entity);
        }

        private bool RenderRenderable(Renderable rndbl, Archetype arche, YmapEntityDef entity)
        {
            if (!rndbl.IsLoaded) return false;

            Vector3 camrel = -camera.Position;
            Vector3 position = Vector3.Zero;
            Vector3 scale = Vector3.One;
            Quaternion orientation = Quaternion.Identity;
            uint tintPaletteIndex = 0;
            Vector3 bbmin = (arche != null) ? arche.BBMin : rndbl.Key.BoundingBoxMin;
            Vector3 bbmax = (arche != null) ? arche.BBMax : rndbl.Key.BoundingBoxMax;
            Vector3 bscen = (arche != null) ? arche.BSCenter : rndbl.Key.BoundingCenter;
            float radius = (arche != null) ? arche.BSRadius : rndbl.Key.BoundingSphereRadius;
            float distance = 0;
            bool castshadow = true;

            if (entity != null)
            {
                position = entity.Position;
                scale = entity.Scale;
                orientation = entity.Orientation;
                tintPaletteIndex = entity._CEntityDef.tintValue;
                bbmin = entity.BBMin;
                bbmax = entity.BBMax;
                bscen = entity.BSCenter;
                camrel += position;
                distance = entity.Distance;
                castshadow = (entity.MloParent == null);
            }
            else
            {
                distance = (camrel + bscen).Length();
            }

            if (rndbl.HasAnims)
            {
                rndbl.UpdateAnims(currentRealTime);
            }
            if (rndbl.Cloth != null)
            {
                rndbl.Cloth.Update(currentRealTime);
            }

            bool retval = true;
            if (rndbl.AllTexturesLoaded || !waitforchildrentoload)
            {
                RenderableGeometryInst rginst = new RenderableGeometryInst();
                rginst.Inst.Renderable = rndbl;
                rginst.Inst.CamRel = camrel;
                rginst.Inst.Position = position;
                rginst.Inst.Scale = scale;
                rginst.Inst.Orientation = orientation;
                rginst.Inst.TintPaletteIndex = tintPaletteIndex;
                rginst.Inst.BBMin = bbmin;
                rginst.Inst.BBMax = bbmax;
                rginst.Inst.BSCenter = bscen;
                rginst.Inst.Radius = radius;
                rginst.Inst.Distance = distance;
                rginst.Inst.CastShadow = castshadow;

                RenderableModel[] models = rndbl.HDModels;

                for (int mi = 0; mi < models.Length; mi++)
                {
                    var model = models[mi];

                    if (!RenderIsModelFinalRender(model) && !renderproxies)
                    { continue; } //filter out reflection proxy models...

                    for (int gi = 0; gi < model.Geometries.Length; gi++)
                    {
                        var geom = model.Geometries[gi];
                        var dgeom = geom.DrawableGeom;

                        if (dgeom.UpdateRenderableParameters)
                        {
                            geom.Init(dgeom);
                            dgeom.UpdateRenderableParameters = false;
                        }

                        if (geom.disableRendering)
                        { continue; }

                        rginst.Geom = geom;

                        shaders.Enqueue(ref rginst);
                    }
                }
            }
            else
            {
                retval = false;
            }
            return retval;
        }

        private bool RenderIsModelFinalRender(RenderableModel model)
        {
            if ((model.RenderMaskFlags & 1) == 0)
            {
                return renderproxies;
            }
            return true;
        }

        private Renderable TryGetRenderable(Archetype arche, DrawableBase drawable, uint txdHash = 0, TextureDictionary txdExtra = null, Texture diffOverride = null)
        {
            if (drawable == null) return null;

            MetaHash texDict = txdHash;
            uint clipDict = 0;

            if (arche != null)
            {
                texDict = arche.TextureDict.Hash;
                clipDict = arche.ClipDict.Hash;
            }

            Renderable rndbl = renderableCache.GetRenderable(drawable);
            if (rndbl == null) return null;

            if ((clipDict != 0) && (rndbl.ClipDict == null))
            {
                YcdFile ycd = gameFileCache.GetYcd(clipDict);
                if ((ycd != null) && (ycd.Loaded))
                {
                    rndbl.ClipDict = ycd;
                    MetaHash ahash = arche.Hash;
                    if (ycd.ClipMap.TryGetValue(ahash, out rndbl.ClipMapEntry)) rndbl.HasAnims = true;

                    foreach (var model in rndbl.HDModels)
                    {
                        if (model == null) continue;
                        foreach (var geom in model.Geometries)
                        {
                            if (geom == null) continue;
                            if (geom.globalAnimUVEnable)
                            {
                                uint cmeindex = geom.DrawableGeom.ShaderID + 1u;
                                MetaHash cmehash = ahash + cmeindex;
                                if (ycd.ClipMap.TryGetValue(cmehash, out geom.ClipMapEntryUV)) rndbl.HasAnims = true;
                            }
                        }
                    }
                }
            }

            var extraTexDict = (drawable.Owner as YptFile)?.PtfxList?.TextureDictionary;
            if (extraTexDict == null) extraTexDict = txdExtra;

            bool cacheSD = (rndbl.SDtxds == null);
            bool cacheHD = (renderhdtextures && (rndbl.HDtxds == null));
            if (cacheSD || cacheHD)
            {
                tryGetRenderableSDtxds.Clear();
                tryGetRenderableHDtxds.Clear();
                if (cacheHD && (arche != null))
                {
                    MetaHash hdtxd = gameFileCache.TryGetHDTextureHash(arche._BaseArchetypeDef.assetName);
                    if (hdtxd != arche._BaseArchetypeDef.assetName)
                    {
                        var asshdytd = gameFileCache.GetYtd(hdtxd);
                        if (asshdytd != null)
                        {
                            tryGetRenderableHDtxds.Add(asshdytd);
                        }
                    }
                }
                if (texDict != 0)
                {
                    if (cacheSD)
                    {
                        var txdytd = gameFileCache.GetYtd(texDict);
                        if (txdytd != null)
                        {
                            tryGetRenderableSDtxds.Add(txdytd);
                        }
                    }
                    if (cacheHD)
                    {
                        MetaHash hdtxd = gameFileCache.TryGetHDTextureHash(texDict);
                        if (hdtxd != texDict)
                        {
                            var txdhdytd = gameFileCache.GetYtd(hdtxd);
                            if (txdhdytd != null)
                            {
                                tryGetRenderableHDtxds.Add(txdhdytd);
                            }
                        }
                    }
                    MetaHash ptxdname = gameFileCache.TryGetParentYtdHash(texDict);
                    while (ptxdname != 0)
                    {
                        if (cacheSD)
                        {
                            var pytd = gameFileCache.GetYtd(ptxdname);
                            if (pytd != null)
                            {
                                tryGetRenderableSDtxds.Add(pytd);
                            }
                        }
                        if (cacheHD)
                        {
                            MetaHash phdtxdname = gameFileCache.TryGetHDTextureHash(ptxdname);
                            if (phdtxdname != ptxdname)
                            {
                                var phdytd = gameFileCache.GetYtd(phdtxdname);
                                if (phdytd != null)
                                {
                                    tryGetRenderableHDtxds.Add(phdytd);
                                }
                            }
                        }
                        ptxdname = gameFileCache.TryGetParentYtdHash(ptxdname);
                    }
                }
                if (cacheSD) rndbl.SDtxds = tryGetRenderableSDtxds.ToArray();
                if (cacheHD) rndbl.HDtxds = tryGetRenderableHDtxds.ToArray();
            }


            bool alltexsloaded = true;

            for (int mi = 0; mi < rndbl.AllModels.Length; mi++)
            {
                var model = rndbl.AllModels[mi];

                if (!RenderIsModelFinalRender(model) && !renderproxies)
                {
                    continue;
                }

                foreach (var geom in model.Geometries)
                {
                    if (geom.Textures == null) continue;

                    for (int i = 0; i < geom.Textures.Length; i++)
                    {
                        if (diffOverride != null)
                        {
                            var texParamHash = (i < geom.TextureParamHashes?.Length) ? geom.TextureParamHashes[i] : 0;
                            if (texParamHash == ShaderParamNames.DiffuseSampler)
                            {
                                geom.Textures[i] = diffOverride;
                            }
                        }

                        var tex = geom.Textures[i];
                        var ttex = tex as Texture;
                        Texture dtex = null;
                        RenderableTexture12 rdtex = null;
                        if ((tex != null) && (ttex == null))
                        {
                            if (extraTexDict != null)
                            {
                                dtex = extraTexDict.Lookup(tex.NameHash);
                            }

                            if (dtex == null)
                            {
                                bool waitingforload = false;
                                if (rndbl.SDtxds != null)
                                {
                                    for (int j = 0; j < rndbl.SDtxds.Length; j++)
                                    {
                                        var txd = rndbl.SDtxds[j];
                                        if (txd.Loaded)
                                        {
                                            dtex = txd.TextureDict?.Lookup(tex.NameHash);
                                        }
                                        else
                                        {
                                            txd = gameFileCache.GetYtd(txd.Key.Hash);
                                            waitingforload = true;
                                        }
                                        if (dtex != null) break;
                                    }

                                    if (waitingforload)
                                    {
                                        alltexsloaded = false;
                                    }
                                }

                                if ((dtex == null) && (!waitingforload))
                                {
                                    var ytd2 = gameFileCache.TryGetTextureDictForTexture(tex.NameHash);
                                    if (ytd2 != null)
                                    {
                                        if (ytd2.Loaded)
                                        {
                                            if (ytd2.TextureDict != null)
                                            {
                                                dtex = ytd2.TextureDict.Lookup(tex.NameHash);
                                            }
                                        }
                                        else
                                        {
                                            alltexsloaded = false;
                                        }
                                    }

                                    if ((dtex == null) && (ytd2 == null))
                                    {
                                        if (drawable.ShaderGroup?.TextureDictionary != null)
                                        {
                                            dtex = drawable.ShaderGroup.TextureDictionary.Lookup(tex.NameHash);
                                        }
                                    }
                                }
                            }

                            if (dtex != null)
                            {
                                geom.Textures[i] = dtex;
                                ttex = dtex;
                            }
                        }

                        if (ttex != null)
                        {
                            rdtex = renderableCache.GetRenderableTexture(ttex);
                        }

                        geom.RenderableTextures12[i] = rdtex;


                        RenderableTexture12 rhdtex = null;
                        if (renderhdtextures)
                        {
                            Texture hdtex = geom.TexturesHD[i];
                            if (hdtex == null)
                            {
                                if (rndbl.HDtxds != null)
                                {
                                    for (int j = 0; j < rndbl.HDtxds.Length; j++)
                                    {
                                        var txd = rndbl.HDtxds[j];
                                        if (txd.Loaded)
                                        {
                                            hdtex = txd.TextureDict?.Lookup(tex.NameHash);
                                        }
                                        else
                                        {
                                            txd = gameFileCache.GetYtd(txd.Key.Hash);
                                        }
                                        if (hdtex != null) break;
                                    }
                                }
                                if (hdtex != null)
                                {
                                    geom.TexturesHD[i] = hdtex;
                                }
                            }
                            if (hdtex != null)
                            {
                                rhdtex = renderableCache.GetRenderableTexture(hdtex);
                            }
                        }
                        geom.RenderableTexturesHD12[i] = rhdtex;
                    }
                }
            }

            rndbl.AllTexturesLoaded = alltexsloaded;

            return rndbl;
        }


        //Near-verbatim port of Renderer.cs's RenderWorld and the handful of
        //private helpers it calls -- the first-cut "stream and draw static ymap
        //entities" path for WorldForm12. Skipped relative to the D3D11 original
        //(all gated behind flags that default off above, so these are
        //deliberately no-ops rather than missing code): car generators, grass
        //instancing, distant/LOD lights, water, collision-mesh/path/navmesh/
        //scenario/popzone/heightmap/watermap/audio-zone debug overlays, and
        //MapView 2D-mode camera adjustment (MapViewEnabled stays false here).
        public void RenderWorld(Dictionary<MetaHash, YmapFile> renderworldVisibleYmapDict, IEnumerable<Entity> spaceEnts)
        {
            renderworldentities.Clear();
            renderworldrenderables.Clear();
            VisibleYmaps.Clear();
            VisibleMlos.Clear();
            ArchetypeRenderables.Clear();
            RequiredParents.Clear();
            RenderEntities.Clear();

            foreach (var ymap in renderworldVisibleYmapDict.Values)
            {
                if (!RenderWorldYmapIsVisible(ymap)) continue;
                VisibleYmaps.Add(ymap);
            }
            RenderWorldAdjustMapViewCamera();


            LodManager.MaxLOD = renderworldMaxLOD;
            LodManager.LodDistMult = renderworldDetailDistMult;
            LodManager.MapViewEnabled = MapViewEnabled;
            LodManager.MapViewDist = camera.OrthographicSize / MapViewDetail;
            LodManager.ShowScriptedYmaps = ShowScriptedYmaps;
            LodManager.LODLightsEnabled = renderlodlights;
            LodManager.HDLightsEnabled = renderlights;
            LodManager.Update(renderworldVisibleYmapDict, camera, currentElapsedTime);

            foreach (var updatelodlights in LodManager.UpdateLodLights)
            {
                renderableCache.InvalidateImmediate(updatelodlights);
            }


            var ents = LodManager.VisibleLeaves;

            for (int i = 0; i < ents.Count; i++)
            {
                var ent = ents[i];

                if (!RenderIsEntityFinalRender(ent))
                { continue; }

                if (ent.IsMlo)
                {
                    if (renderinteriors && (ent.MloInstance != null)) //render Mlo child entities...
                    {
                        VisibleMlos.Add(ent);
                        renderworldentities.Add(ent);//collisions rendering needs this
                        RenderWorldAddInteriorEntities(ent);
                    }
                }
                else
                {
                    var rndbl = GetArchetypeRenderable(ent.Archetype);
                    ent.LodManagerRenderable = rndbl;
                    if (rndbl != null)
                    {
                        RenderEntities.Add(ent);
                    }

                    var pent = ent.Parent;
                    if (waitforchildrentoload && (pent != null))
                    {
                        if (!RequiredParents.ContainsKey(pent))
                        {
                            bool allok = true;
                            var pcnode = pent.LodManagerChildren?.First;
                            while (pcnode != null)
                            {
                                var pcent = pcnode.Value;
                                var pcrndbl = (pcent == ent) ? rndbl : GetArchetypeRenderable(pcent.Archetype);
                                pcent.LodManagerRenderable = pcrndbl;
                                pcnode = pcnode.Next;
                                allok = allok && (pcrndbl != null);
                            }
                            if (!allok)
                            {
                                rndbl = GetArchetypeRenderable(pent.Archetype);
                                pent.LodManagerRenderable = rndbl;
                                if (rndbl != null)
                                {
                                    RenderEntities.Add(pent);
                                }
                            }
                            RequiredParents[pent] = rndbl;
                        }
                    }
                }
            }


            if (spaceEnts != null)
            {
                foreach (var ae in spaceEnts) //used by active space entities (eg "bullets")
                {
                    if (ae.EntityDef == null) continue; //nothing to render...
                    ae.EntityDef.Distance = (ae.EntityDef.Position - camera.Position).Length();
                    renderworldentities.Add(ae.EntityDef);
                }
            }


            if (renderentities)
            {
                for (int i = 0; i < renderworldentities.Count; i++)
                {
                    var ent = renderworldentities[i];
                    var rndbl = GetArchetypeRenderable(ent.Archetype);
                    ent.LodManagerRenderable = rndbl;
                    if (rndbl != null)
                    {
                        RenderEntities.Add(ent);
                    }
                }

                for (int i = 0; i < RenderEntities.Count; i++)
                {
                    var ent = RenderEntities[i];

                    var rndbl = ent.LodManagerRenderable as Renderable;

                    if (rndbl != null)
                    {
                        if (HideEntities.ContainsKey(ent.EntityHash)) continue; //don't render hidden entities!

                        RenderArchetype(ent.Archetype, ent, rndbl, false);
                    }
                }
            }


            for (int i = 0; i < ents.Count; i++) //make sure to remove the renderable references to avoid hogging memory
            {
                var ent = ents[i];
                ent.LodManagerRenderable = null;
            }
            foreach (var ent in RequiredParents.Keys)
            {
                var pcnode = ent.LodManagerChildren?.First;
                while (pcnode != null)
                {
                    var pcent = pcnode.Value;
                    pcent.LodManagerRenderable = null;
                    pcnode = pcnode.Next;
                }
            }


            RenderWorldYmapExtras();
        }

        private bool RenderWorldYmapIsVisible(YmapFile ymap)
        {
            if (!ShowScriptedYmaps)
            {
                if ((ymap._CMapData.flags & 1) > 0)
                    return false;
            }

            if (!ymap.HasChanged)//don't cull edited project ymaps, because extents may not have been updated!
            {
                var eemin = ymap._CMapData.entitiesExtentsMin;
                var eemax = ymap._CMapData.entitiesExtentsMax;
                bool visible;
                if (MapViewEnabled)
                {
                    visible = camera.ViewFrustum.ContainsAABBNoFrontClipNoOpt(ref eemin, ref eemax);
                }
                else
                {
                    visible = camera.ViewFrustum.ContainsAABBNoClipNoOpt(ref eemin, ref eemax);
                }
                if (!visible)
                {
                    return false;
                }
            }

            return true;
        }
        private void RenderWorldAddInteriorEntities(YmapEntityDef ent)
        {
            var cancull = !camera.IsMapView && !camera.IsOrthographic;
            if (ent?.MloInstance?.Entities != null)
            {
                for (int j = 0; j < ent.MloInstance.Entities.Length; j++)
                {
                    var intent = ent.MloInstance.Entities[j];
                    if (intent?.Archetype == null) continue;
                    if (!RenderIsEntityFinalRender(intent)) continue;

                    intent.IsVisible = true;

                    if (cancull && !camera.ViewFrustum.ContainsAABBNoClip(ref intent.BBCenter, ref intent.BBExtent))
                    {
                        continue;
                    }

                    renderworldentities.Add(intent);
                }
            }
            if (ent?.MloInstance?.EntitySets != null)
            {
                for (int e = 0; e < ent.MloInstance.EntitySets.Length; e++)
                {
                    var entityset = ent.MloInstance.EntitySets[e];
                    if ((entityset == null) || (!entityset.VisibleOrForced)) continue;

                    var entities = entityset.Entities;
                    if (entities == null) continue;
                    for (int i = 0; i < entities.Count; i++)
                    {
                        var intent = entities[i];
                        if (intent?.Archetype == null) continue;
                        if (!RenderIsEntityFinalRender(intent)) continue;

                        intent.IsVisible = true;

                        if (cancull && !camera.ViewFrustum.ContainsAABBNoClip(ref intent.BBCenter, ref intent.BBExtent))
                        {
                            continue;
                        }

                        renderworldentities.Add(intent);
                    }
                }
            }
        }
        private void RenderWorldAdjustMapViewCamera()
        {
            if (MapViewEnabled)
            {
                float maxZ = float.MinValue;
                float cvwidth = camera.OrthographicSize * camera.AspectRatio * 0.5f;
                float cvheight = camera.OrthographicSize * 0.5f;
                float cvwmin = camera.Position.X - cvwidth;
                float cvwmax = camera.Position.X + cvwidth;
                float cvhmin = camera.Position.Y - cvheight;
                float cvhmax = camera.Position.Y + cvheight;

                for (int y = 0; y < VisibleYmaps.Count; y++)
                {
                    var ymap = VisibleYmaps[y];
                    if (ymap.AllEntities != null)
                    {
                        for (int i = 0; i < ymap.AllEntities.Length; i++)
                        {
                            var ent = ymap.AllEntities[i];
                            if ((ent.Position.Z < 1000.0f) && (ent.BSRadius < 500.0f))
                            {
                                if ((ent.BBMax.X > cvwmin) && (ent.BBMin.X < cvwmax) && (ent.BBMax.Y > cvhmin) && (ent.BBMin.Y < cvhmax))
                                {
                                    maxZ = Math.Max(maxZ, ent.BBMax.Z + 50.0f);
                                }
                            }
                        }
                    }
                }

                if (maxZ == float.MinValue) maxZ = 1000.0f;
                camera.Position.Z = Math.Min(maxZ, 1000.0f);
                camera.ViewFrustum.Position = camera.Position;
            }
        }
        private void RenderWorldYmapExtras()
        {
            //car generators/grass/distant-lod-lights/lod-lights are all gated
            //behind flags that default false above -- nothing to render yet.
        }

        private bool RenderIsEntityFinalRender(YmapEntityDef ent)
        {
            var arch = ent.Archetype;
            if (arch == null) return false;

            bool isshadowproxy = false;
            bool isreflproxy = false;
            uint archflags = arch._BaseArchetypeDef.flags;
            if (arch.Type == MetaName.CTimeArchetypeDef)
            {
                if (!(rendertimedents && (rendertimedentsalways || arch.IsActive(timeofday)))) return false;
            }
            if ((archflags & 2048) > 0)
            {
                isshadowproxy = true;
            }

            switch (ent._CEntityDef.flags)
            {
                case 135790592: //prewater proxy (golf course)
                case 135790593: //water refl proxy? (mike house)
                case 672661504: //vb_ca_prop_tree_reflprox_2
                case 536870912: //vb_05_emissive_mirroronly
                case 35127296:  //tunnel refl proxy?
                case 39321602:  //mlo reflection?
                    isreflproxy = true; break;
            }
            if (isshadowproxy || isreflproxy)
            {
                return renderproxies;
            }
            return true;
        }

        private Renderable GetArchetypeRenderable(Archetype arch)
        {
            if (arch == null) return null;

            Renderable rndbl = null;
            if (!ArchetypeRenderables.TryGetValue(arch, out rndbl))
            {
                var drawable = gameFileCache.TryGetDrawable(arch);
                rndbl = TryGetRenderable(arch, drawable);
                ArchetypeRenderables[arch] = rndbl;
            }
            if ((rndbl != null) && rndbl.IsLoaded && (rndbl.AllTexturesLoaded || !waitforchildrentoload))
            {
                return rndbl;
            }
            return null;
        }

        //Near-verbatim port of Renderer.cs's RenderArchetype -- drops the
        //BoundsShaderMode.Sphere/Box debug-bounds bucketing (BoundingSpheres/
        //BoundingBoxes exist but RenderBounds isn't wired to drain them from
        //this call path yet) and the fragment-cloth-drawable follow-up handling
        //(FragDrawable.OwnerFragment.DrawableCloth) -- both lower priority than
        //getting static world geometry on screen first.
        public bool RenderArchetype(Archetype arche, YmapEntityDef entity, Renderable rndbl = null, bool cull = true, ClipMapEntry animClip = null)
        {
            if (arche == null) return false;

            Vector3 entpos = (entity != null) ? entity.Position : Vector3.Zero;
            Vector3 camrel = entpos - camera.Position;

            Vector3 bscent = camrel;
            if (entity != null)
            {
                bscent += entity.BSCenter;
            }
            else
            {
                bscent += arche.BSCenter;
            }

            float bsrad = arche.BSRadius;
            if (cull)
            {
                if (!camera.ViewFrustum.ContainsSphereNoClipNoOpt(ref bscent, bsrad))
                {
                    return true; //culled - not visible; don't render, but pretend we did for LOD purposes..
                }
            }

            bool res = false;
            if (rndbl == null)
            {
                var drawable = gameFileCache.TryGetDrawable(arche);
                rndbl = TryGetRenderable(arche, drawable);
            }

            if (rndbl != null)
            {
                if (animClip != null)
                {
                    rndbl.ClipMapEntry = animClip;
                    rndbl.ClipDict = animClip.Clip?.Ycd;
                    rndbl.HasAnims = true;
                }

                res = RenderRenderable(rndbl, arche, entity);
            }

            return res;
        }


        //Near-verbatim port of Renderer.cs's RenderSky/RenderClouds/RenderSkyAndClouds
        //-- only context->commandList, RenderableTexture->RenderableTexture12, and
        //dropping shader.UnbindResources(commandList) calls (meaningless under D3D12's
        //descriptor-table model -- see ShaderManager12's class summary) differ.
        private void RenderSky()
        {
            if (MapViewEnabled) return;
            if (!renderskydome) return;
            if (!weather.Inited) return;

            var shader = shaders.Skydome;
            shader.UpdateSkyLocals(weather, globalLights);

            DrawableBase skydomeydr = null;
            YddFile skydomeydd = gameFileCache.GetYdd(2640562617); //skydome hash
            if ((skydomeydd != null) && (skydomeydd.Loaded) && (skydomeydd.Dict != null))
            {
                skydomeydr = skydomeydd.Dict.Values.FirstOrDefault();
            }

            Texture starfield = null;
            Texture moon = null;
            YtdFile skydomeytd = gameFileCache.GetYtd(2640562617); //skydome hash
            if ((skydomeytd != null) && (skydomeytd.Loaded) && (skydomeytd.TextureDict != null) && (skydomeytd.TextureDict.Dict != null))
            {
                skydomeytd.TextureDict.Dict.TryGetValue(1064311147, out starfield); //starfield hash

                if (rendermoon)
                {
                    skydomeytd.TextureDict.Dict.TryGetValue(234339206, out moon); //moon-new hash
                }
            }

            Renderable sdrnd = null;
            if (skydomeydr != null)
            {
                sdrnd = renderableCache.GetRenderable(skydomeydr);
            }

            RenderableTexture12 sftex = null;
            if (starfield != null)
            {
                sftex = renderableCache.GetRenderableTexture(starfield);
            }

            RenderableTexture12 moontex = null;
            if (moon != null)
            {
                moontex = renderableCache.GetRenderableTexture(moon);
            }

            if ((sdrnd != null) && (sdrnd.IsLoaded) && (sftex != null) && (sftex.IsLoaded))
            {
                shader.DepthMode = DepthStencilMode.DisableAll;
                shader.RasterMode = RasterizerMode.Solid;

                RenderableInst rinst = new RenderableInst();
                rinst.Position = Vector3.Zero;
                rinst.CamRel = Vector3.Zero;
                rinst.Distance = 0.0f;
                rinst.BBMin = skydomeydr.BoundingBoxMin;
                rinst.BBMax = skydomeydr.BoundingBoxMax;
                rinst.BSCenter = Vector3.Zero;
                rinst.Radius = skydomeydr.BoundingSphereRadius;
                rinst.Orientation = Quaternion.Identity;
                rinst.Scale = Vector3.One;
                rinst.TintPaletteIndex = 0;
                rinst.CastShadow = false;
                rinst.Renderable = sdrnd;
                shader.SetShader(commandList);
                shader.SetInputLayout(commandList, VertexType.PTT);
                shader.SetSceneVars(commandList, camera, null, globalLights);
                shader.SetEntityVars(commandList, ref rinst);

                RenderableModel rmod = ((sdrnd.HDModels != null) && (sdrnd.HDModels.Length > 0)) ? sdrnd.HDModels[0] : null;
                RenderableGeometry rgeom = ((rmod != null) && (rmod.Geometries != null) && (rmod.Geometries.Length > 0)) ? rmod.Geometries[0] : null;

                if ((rgeom != null) && (rgeom.VertexType == VertexType.PTT))
                {
                    shader.SetModelVars(commandList, rmod);
                    shader.SetTextures(commandList, sftex);

                    rgeom.Render12(commandList);
                }

                shader.RenderSun(commandList, camera, weather, globalLights);

                if ((rendermoon) && (moontex != null) && (moontex.IsLoaded))
                {
                    shader.RenderMoon(commandList, camera, weather, globalLights, moontex);
                }
            }
        }

        private void RenderClouds()
        {
            if (MapViewEnabled) return;
            if (!renderclouds) return;
            if (!renderskydome) return;
            if (!weather.Inited) return;
            if (!clouds.Inited) return;

            var shader = shaders.Clouds;

            shader.DepthMode = DepthStencilMode.DisableAll;
            shader.RasterMode = RasterizerMode.Solid;
            shader.BlendMode = BlendMode12.Default;

            shader.SetShader(commandList);
            shader.UpdateCloudsLocals(clouds, globalLights);
            shader.SetSceneVars(commandList, camera, null, globalLights);

            var vtype = (VertexType)0;

            if (!string.IsNullOrEmpty(individualcloudfrag))
            {
                //render one cloud fragment.

                CloudHatFrag frag = clouds.HatManager.FindFrag(individualcloudfrag);
                if (frag == null) return;

                for (int i = 0; i < frag.Layers.Length; i++)
                {
                    CloudHatFragLayer layer = frag.Layers[i];
                    uint dhash = JenkHash.GenHash(layer.Filename.ToLowerInvariant());
                    Archetype arch = gameFileCache.GetArchetype(dhash);
                    if (arch == null)
                    { continue; }

                    if (Math.Max(camera.Position.Z, 0.0f) < layer.HeightTigger) continue;

                    var drw = gameFileCache.TryGetDrawable(arch);
                    var rnd = TryGetRenderable(arch, drw);

                    if ((rnd == null) || (rnd.IsLoaded == false) || (rnd.AllTexturesLoaded == false))
                    { continue; }

                    RenderableInst rinst = new RenderableInst();
                    rinst.Position = frag.Position;
                    rinst.CamRel = Vector3.Zero;
                    rinst.Distance = rinst.CamRel.Length();
                    rinst.BBMin = arch.BBMin;
                    rinst.BBMax = arch.BBMax;
                    rinst.BSCenter = frag.Position;
                    rinst.Radius = arch.BSRadius;
                    rinst.Orientation = Quaternion.Identity;
                    rinst.Scale = frag.Scale;
                    rinst.TintPaletteIndex = 0;
                    rinst.CastShadow = false;
                    rinst.Renderable = rnd;

                    shader.SetEntityVars(commandList, ref rinst);

                    for (int mi = 0; mi < rnd.HDModels.Length; mi++)
                    {
                        var model = rnd.HDModels[mi];

                        for (int gi = 0; gi < model.Geometries.Length; gi++)
                        {
                            var geom = model.Geometries[gi];

                            if (geom.VertexType != vtype)
                            {
                                vtype = geom.VertexType;
                                shader.SetInputLayout(commandList, vtype);
                            }

                            shader.SetGeomVars(commandList, geom);

                            geom.Render12(commandList);
                        }
                    }
                }
            }
        }


        //Near-verbatim port of Renderer.cs's RenderSkeletons/RenderLines -- draws
        //debug bone lines/axis stars for renderskeletonlist, populated by
        //RenderSkeleton() which RenderRenderable would call (not wired in here yet,
        //see class summary) -- this is reachable but a no-op until that's added.
        public void RenderSkeleton(Renderable renderable, YmapEntityDef entity)
        {
            RenderSkeletonItem item = new RenderSkeletonItem();
            item.Renderable = renderable;
            item.Entity = entity;
            renderskeletonlist.Add(item);
        }

        private void RenderSkeletons()
        {
            if (!renderskeletons) return;
            if (renderskeletonlist.Count == 0) return;

            skeletonLineVerts.Clear();

            const uint cred = 4278190335;
            const uint cgrn = 4278255360;
            const uint cblu = 4294901760;
            VertexTypePC vr = new VertexTypePC();
            VertexTypePC vg = new VertexTypePC();
            VertexTypePC vb = new VertexTypePC();
            vr.Colour = cred;
            vg.Colour = cgrn;
            vb.Colour = cblu;

            foreach (var item in renderskeletonlist)
            {
                YmapEntityDef entity = item.Entity;
                DrawableBase drawable = item.Renderable.Key;
                Skeleton skeleton = drawable?.Skeleton;
                if (skeleton == null) continue;

                Vector3 campos = camera.Position - (entity?.Position ?? Vector3.Zero);

                var pinds = skeleton.ParentIndices;
                var bones = skeleton.Bones?.Items;
                if ((pinds == null) || (bones == null)) continue;

                int cnt = Math.Min(pinds.Length, bones.Length);
                for (int i = 0; i < cnt; i++)
                {
                    var bone = bones[i];
                    var pbone = bone.Parent;

                    Vector3 lbeg = Vector3.Zero;
                    Vector3 lend = bone.AnimTranslation;

                    float starsize = (bone.AnimTransform.TranslationVector - campos).Length() * 0.011f;
                    Vector3[] starverts0 = { Vector3.UnitX * starsize, Vector3.UnitY * starsize, Vector3.UnitZ * starsize };
                    Vector3[] starverts1 = { Vector3.UnitX * -starsize, Vector3.UnitY * -starsize, Vector3.UnitZ * -starsize };
                    for (int j = 0; j < 3; j++) starverts0[j] = bone.AnimTransform.MultiplyW(starverts0[j]);
                    for (int j = 0; j < 3; j++) starverts1[j] = bone.AnimTransform.MultiplyW(starverts1[j]);

                    if (pbone != null)
                    {
                        lbeg = pbone.AnimTransform.MultiplyW(lbeg);
                        lend = pbone.AnimTransform.MultiplyW(lend);
                    }

                    if (entity != null)
                    {
                        lbeg = entity.Position + entity.Orientation.Multiply(lbeg * entity.Scale);
                        lend = entity.Position + entity.Orientation.Multiply(lend * entity.Scale);

                        for (int j = 0; j < 3; j++) starverts0[j] = entity.Position + entity.Orientation.Multiply(starverts0[j] * entity.Scale);
                        for (int j = 0; j < 3; j++) starverts1[j] = entity.Position + entity.Orientation.Multiply(starverts1[j] * entity.Scale);
                    }

                    vr.Position = starverts0[0]; skeletonLineVerts.Add(vr);
                    vr.Position = starverts1[0]; skeletonLineVerts.Add(vr);
                    vg.Position = starverts0[1]; skeletonLineVerts.Add(vg);
                    vg.Position = starverts1[1]; skeletonLineVerts.Add(vg);
                    vb.Position = starverts0[2]; skeletonLineVerts.Add(vb);
                    vb.Position = starverts1[2]; skeletonLineVerts.Add(vb);

                    if (pbone != null)
                    {
                        vg.Position = lbeg;
                        vb.Position = lend;
                        skeletonLineVerts.Add(vg);
                        skeletonLineVerts.Add(vb);
                    }
                }
            }

            if (skeletonLineVerts.Count > 0)
            {
                RenderLines(skeletonLineVerts, DepthStencilMode.DisableAll);
            }
        }

        public void RenderLines(List<VertexTypePC> linelist, DepthStencilMode dsmode = DepthStencilMode.Enabled)
        {
            shaders.Paths.DepthMode = dsmode;
            shaders.Paths.RenderLines(commandList, linelist, camera, shaders.GlobalLights);
        }


        //Near-verbatim port of Renderer.cs's RenderSelectionGeometry/RenderBounds.
        public void RenderSelectionGeometry(MapSelectionMode mode)
        {
            bool clip = true;
            switch (mode)
            {
                case MapSelectionMode.NavMesh:
                case MapSelectionMode.WaterQuad:
                case MapSelectionMode.CalmingQuad:
                case MapSelectionMode.WaveQuad:
                case MapSelectionMode.MloInstance:
                    clip = false;
                    break;
            }

            var pshader = shaders.Paths;
            pshader.DepthMode = clip ? DepthStencilMode.Enabled : DepthStencilMode.DisableAll;
            if (SelectionTriVerts.Count > 0)
            {
                pshader.RenderTriangles(commandList, SelectionTriVerts, camera, shaders.GlobalLights);
            }
            if (SelectionLineVerts.Count > 0)
            {
                pshader.RenderLines(commandList, SelectionLineVerts, camera, shaders.GlobalLights);
            }

            Vector3 coloursel = new Vector3(0, 1, 0) * globalLights.HdrIntensity * 5.0f;
            Vector3 colourwht = new Vector3(1, 1, 1) * globalLights.HdrIntensity * 10.0f;
            var shader = shaders.Bounds;
            shader.DepthMode = pshader.DepthMode;

            if ((WhiteBoxes.Count > 0) || (SelectionBoxes.Count > 0))
            {
                shader.SetMode(BoundsShaderMode.Box);
                shader.SetShader(commandList);
                shader.SetInputLayout(commandList, VertexType.Default);
                shader.SetSceneVars(commandList, camera, null, globalLights);
                shader.SetColourVars(commandList, new Vector4(coloursel, 1));
                for (int i = 0; i < SelectionBoxes.Count; i++)
                {
                    MapBox mb = SelectionBoxes[i];
                    shader.SetBoxVars(commandList, mb.CamRelPos, mb.BBMin, mb.BBMax, mb.Orientation, mb.Scale);
                    shader.DrawBox(commandList);
                }
                shader.SetColourVars(commandList, new Vector4(colourwht, 1));
                for (int i = 0; i < WhiteBoxes.Count; i++)
                {
                    MapBox mb = WhiteBoxes[i];
                    shader.SetBoxVars(commandList, mb.CamRelPos, mb.BBMin, mb.BBMax, mb.Orientation, mb.Scale);
                    shader.DrawBox(commandList);
                }
            }

            if ((WhiteSpheres.Count > 0) || (SelectionSpheres.Count > 0))
            {
                shader.SetMode(BoundsShaderMode.Sphere);
                shader.SetShader(commandList);
                shader.SetInputLayout(commandList, VertexType.Default);
                shader.SetSceneVars(commandList, camera, null, globalLights);
                shader.SetColourVars(commandList, new Vector4(coloursel, 1));
                for (int i = 0; i < SelectionSpheres.Count; i++)
                {
                    MapSphere ms = SelectionSpheres[i];
                    shader.SetSphereVars(commandList, ms.CamRelPos, ms.Radius);
                    shader.DrawSphere(commandList);
                }
                shader.SetColourVars(commandList, new Vector4(colourwht, 1));
                for (int i = 0; i < WhiteSpheres.Count; i++)
                {
                    MapSphere ms = WhiteSpheres[i];
                    shader.SetSphereVars(commandList, ms.CamRelPos, ms.Radius);
                    shader.DrawSphere(commandList);
                }
            }
        }

        /// <summary>Near-verbatim port of Renderer.cs's RenderCollisionMesh.</summary>
        public void RenderCollisionMesh(Bounds bounds, YmapEntityDef entity)
        {
            Vector3 position;
            Vector3 scale;
            Quaternion orientation;
            if (entity != null)
            {
                position = entity.Position;
                scale = entity.Scale;
                orientation = entity.Orientation;
            }
            else
            {
                position = Vector3.Zero;
                scale = Vector3.One;
                orientation = Quaternion.Identity;
            }

            RenderableBoundComposite rndbc = renderableCache.GetRenderableBoundComp(bounds);
            if ((rndbc != null) && rndbc.IsLoaded)
            {
                RenderableBoundGeometryInst rbginst = new RenderableBoundGeometryInst();
                rbginst.Inst.Renderable = rndbc;
                if (rndbc.Geometries != null)
                {
                    foreach (var geom in rndbc.Geometries)
                    {
                        if (geom == null) continue;
                        rbginst.Geom = geom;

                        var pos = position;
                        var ori = orientation;
                        var sca = scale;
                        if (geom.Bound is BoundGeometry bgeom)
                        {
                            var rmat = bgeom.Transform;
                            sca = scale * rmat.ScaleVector;
                            pos = position + orientation.Multiply(rmat.TranslationVector);
                            rmat.TranslationVector = Vector3.Zero;
                            ori = orientation * Quaternion.RotationMatrix(rmat);
                        }
                        rbginst.Inst.Position = pos + ori.Multiply(geom.CenterGeom * sca);
                        rbginst.Inst.Orientation = ori;
                        rbginst.Inst.Scale = sca;
                        rbginst.Inst.CamRel = rbginst.Inst.Position - camera.Position;
                        shaders.Enqueue(ref rbginst);
                    }
                }
            }
        }

        /// <summary>Near-verbatim port of Renderer.cs's RenderNavMesh.</summary>
        public void RenderNavMesh(YnvFile ynv)
        {
            RenderablePathBatch rnd = renderableCache.GetRenderablePathBatch(ynv);
            if ((rnd != null) && (rnd.IsLoaded))
            {
                shaders.Enqueue(rnd);
            }
        }

        public void RenderBounds(MapSelectionMode mode)
        {
            bool clip = renderboundsclip;

            switch (mode)
            {
                case MapSelectionMode.WaterQuad:
                case MapSelectionMode.CalmingQuad:
                case MapSelectionMode.WaveQuad:
                case MapSelectionMode.MloInstance:
                    clip = false;
                    break;
            }

            Vector3 colour = new Vector3(0, 0, 1) * globalLights.HdrIntensity;
            Vector3 colourhi = new Vector3(0, 1, 1) * globalLights.HdrIntensity;

            var shader = shaders.Bounds;
            shader.DepthMode = clip ? DepthStencilMode.Enabled : DepthStencilMode.DisableAll;

            if ((BoundingBoxes.Count > 0) || (HilightBoxes.Count > 0))
            {
                shader.SetMode(BoundsShaderMode.Box);
                shader.SetShader(commandList);
                shader.SetInputLayout(commandList, VertexType.Default);
                shader.SetSceneVars(commandList, camera, null, globalLights);
                shader.SetColourVars(commandList, new Vector4(colour, 1));

                for (int i = 0; i < BoundingBoxes.Count; i++)
                {
                    MapBox mb = BoundingBoxes[i];
                    shader.SetBoxVars(commandList, mb.CamRelPos, mb.BBMin, mb.BBMax, mb.Orientation, mb.Scale);
                    shader.DrawBox(commandList);
                }
                shader.SetColourVars(commandList, new Vector4(colourhi, 1));
                for (int i = 0; i < HilightBoxes.Count; i++)
                {
                    MapBox mb = HilightBoxes[i];
                    shader.SetBoxVars(commandList, mb.CamRelPos, mb.BBMin, mb.BBMax, mb.Orientation, mb.Scale);
                    shader.DrawBox(commandList);
                }
            }

            if ((BoundingSpheres.Count > 0) || (HilightSpheres.Count > 0))
            {
                shader.SetMode(BoundsShaderMode.Sphere);
                shader.SetShader(commandList);
                shader.SetInputLayout(commandList, VertexType.Default);
                shader.SetSceneVars(commandList, camera, null, globalLights);
                shader.SetColourVars(commandList, new Vector4(colour, 1));

                for (int i = 0; i < BoundingSpheres.Count; i++)
                {
                    MapSphere ms = BoundingSpheres[i];
                    shader.SetSphereVars(commandList, ms.CamRelPos, ms.Radius);
                    shader.DrawSphere(commandList);
                }
                shader.SetColourVars(commandList, new Vector4(colourhi, 1));
                for (int i = 0; i < HilightSpheres.Count; i++)
                {
                    MapSphere ms = HilightSpheres[i];
                    shader.SetSphereVars(commandList, ms.CamRelPos, ms.Radius);
                    shader.DrawSphere(commandList);
                }
            }
        }
    }
}
