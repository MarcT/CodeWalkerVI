using System.Collections.Generic;
using SharpDX;
using Vortice.Direct3D12;
using CodeWalker.GameFiles;
using CodeWalker.World;

namespace CodeWalker.Rendering
{
    /// <summary>
    /// D3D12 counterpart of ShaderManager.cs. ShaderKey/ShaderRenderBucket/
    /// ShaderBatch/ShaderGlobalLights/ShaderGlobalLightParams are pure data
    /// (defined in ShaderManager.cs) and reused as-is -- not redeclared here.
    ///
    /// Known simplifications (forward-rendering only, matching every *Shader12
    /// class's own "shadows/deferred not wired in" stance):
    ///  - no DeferredScene12/PostProcessor12 orchestration, no Shadowmap12 --
    ///    HDR/deferred-lights/shadow passes are dropped entirely rather than
    ///    stubbed. RenderLights/RenderLODLights (per-entity + LOD point/spot/
    ///    cap lights, which only ever render through DefScene.RenderLights in
    ///    the D3D11 original) are therefore not drawn either -- only
    ///    RenderDistLODLights (billboarded distant lights, drawn directly via
    ///    DistLights shader, no DefScene dependency) is.
    ///  - raster/blend/depth state switching (D3D11's per-draw
    ///    context.OutputMerger.BlendState = .../Rasterizer.State = ...) is
    ///    replaced by setting RasterMode/BlendMode/DepthMode on each Shader12
    ///    before it draws, which Shader12.GetOrCreatePso resolves to a cached
    ///    PSO lazily -- see Shader12.cs's class summary.
    ///  - wireframe toggle not wired in (always solid) -- same scope decision
    ///    as every individual Shader12 port this session deferred it.
    /// </summary>
    public class ShaderManager12
    {
        private int GeometryCount;
        public int RenderedGeometries;

        public BasicShader12 Basic { get; set; }
        public CableShader12 Cable { get; set; }
        public WaterShader12 Water { get; set; }
        public TerrainShader12 Terrain { get; set; }
        public TreesLodShader12 TreesLod { get; set; }
        public MarkerShader12 Marker { get; set; }
        public BoundsShader12 Bounds { get; set; }
        public DistantLightsShader12 DistLights { get; set; }
        public PathShader12 Paths { get; set; }
        public WidgetShader12 Widgets { get; set; }
        public SkydomeShader12 Skydome { get; set; }
        public CloudsShader12 Clouds { get; set; }

        public List<ShaderRenderBucket> RenderBuckets = new List<ShaderRenderBucket>();
        public List<RenderableBoundGeometryInst> RenderBoundGeoms = new List<RenderableBoundGeometryInst>();
        public List<RenderableInstanceBatchInst> RenderInstBatches = new List<RenderableInstanceBatchInst>();
        public List<RenderableDistantLODLights> RenderDistLODLights = new List<RenderableDistantLODLights>();
        public List<RenderablePathBatch> RenderPathBatches = new List<RenderablePathBatch>();
        public List<RenderableWaterQuad> RenderWaterQuads = new List<RenderableWaterQuad>();

        public bool AnisotropicFiltering = true;
        public WorldRenderMode RenderMode = WorldRenderMode.Default;
        public int RenderVertexColourIndex = 1;
        public int RenderTextureCoordIndex = 1;
        public int RenderTextureSamplerCoord = 1;
        public ShaderParamNames RenderTextureSampler = ShaderParamNames.DiffuseSampler;
        public double CurrentRealTime = 0;
        public float CurrentElapsedTime = 0;

        private Camera Camera;
        public ShaderGlobalLights GlobalLights = new ShaderGlobalLights();
        public bool PathsDepthClip = true;

        private DXManager12 DXMan;
        private GameFileCache GameFileCache;
        private RenderableCache12 RenderableCache;

        private bool disposed = false;


        public ShaderManager12(DXManager12 dxman)
        {
            DXMan = dxman;

            Basic = new BasicShader12();
            Cable = new CableShader12();
            Water = new WaterShader12();
            Terrain = new TerrainShader12();
            TreesLod = new TreesLodShader12();
            Marker = new MarkerShader12();
            Bounds = new BoundsShader12();
            DistLights = new DistantLightsShader12();
            Paths = new PathShader12();
            Widgets = new WidgetShader12();
            Skydome = new SkydomeShader12();
            Clouds = new CloudsShader12();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;

            Clouds.Dispose();
            Skydome.Dispose();
            Widgets.Dispose();
            Paths.Dispose();
            DistLights.Dispose();
            Bounds.Dispose();
            Marker.Dispose();
            Terrain.Dispose();
            TreesLod.Dispose();
            Basic.Dispose();
            Cable.Dispose();
            Water.Dispose();
        }

        public void SetGlobalLightParams(ShaderGlobalLights lights)
        {
            GlobalLights.CurrentSunDir = lights.CurrentSunDir;
            GlobalLights.CurrentMoonDir = lights.CurrentMoonDir;
            GlobalLights.HdrEnabled = lights.HdrEnabled;
            GlobalLights.HdrIntensity = lights.HdrIntensity;
            GlobalLights.SpecularEnabled = lights.SpecularEnabled;
            GlobalLights.Weather = lights.Weather;
            GlobalLights.Params = lights.Params;
        }

        public void BeginFrame(ID3D12GraphicsCommandList commandList, double currentRealTime, float elapsedTime)
        {
            if (disposed) return;

            CurrentRealTime = currentRealTime;
            CurrentElapsedTime = elapsedTime;

            foreach (var bucket in RenderBuckets)
            {
                bucket.Clear();
            }

            RenderBoundGeoms.Clear();
            RenderInstBatches.Clear();
            RenderDistLODLights.Clear();
            RenderPathBatches.Clear();
            RenderWaterQuads.Clear();

            //DXManager12.RenderFrame already bound + cleared the backbuffer/depth target
            //before calling into RenderScene -- nothing to do here (no DefScene/HDR to
            //clear or select between, per this class's forward-only simplification).
        }

        public void EnsureShaderTextures(GameFileCache gameFileCache, RenderableCache12 renderableCache)
        {
            if (!gameFileCache.IsInited) return;

            GameFileCache = gameFileCache;
            RenderableCache = renderableCache;

            uint graphics = 3154743001; //JenkHash.GenHash("graphics");
            uint waterbump = 2826194296; //JenkHash.GenHash("waterbump");
            uint waterbump2 = 209023451; //JenkHash.GenHash("waterbump2");
            uint waterfog = 4047019542;
            Water.waterbump = EnsureTexture(graphics, waterbump);
            Water.waterbump2 = EnsureTexture(graphics, waterbump2);
            Water.waterfog = EnsureTexture(graphics, waterfog);
        }

        private RenderableTexture12 EnsureTexture(uint texDict, uint texName)
        {
            YtdFile ytd = GameFileCache.GetYtd(texDict);
            if ((ytd != null) && (ytd.Loaded) && (ytd.TextureDict != null))
            {
                var dtex = ytd.TextureDict.Lookup(texName);
                return RenderableCache.GetRenderableTexture(dtex);
            }
            return null;
        }


        public void RenderQueued(ID3D12GraphicsCommandList commandList, Camera camera, Vector4 wind)
        {
            GeometryCount = 0;
            Camera = camera;

            SetShaderRenderModeParams();

            Basic.WindVector = wind;
            Water.CurrentRealTime = CurrentRealTime;
            Water.CurrentElapsedTime = CurrentElapsedTime;

            for (int i = 0; i < RenderBuckets.Count; i++)
            {
                RenderBuckets[i].GroupBatches();
            }

            for (int i = 0; i < RenderBuckets.Count; i++) //"solid" objects pass
            {
                var bucket = RenderBuckets[i];

                if (bucket.TerrainBatches.Count > 0)
                {
                    Terrain.RasterMode = RasterizerMode.Solid;
                    Terrain.BlendMode = BlendMode12.Default;
                    Terrain.DepthMode = DepthStencilMode.Enabled;
                    RenderGeometryBatches(commandList, bucket.TerrainBatches, Terrain);
                }
                if (bucket.BasicBatches.Count > 0)
                {
                    Basic.RasterMode = RasterizerMode.Solid;
                    Basic.BlendMode = BlendMode12.Default;
                    Basic.DepthMode = DepthStencilMode.Enabled;
                    RenderGeometryBatches(commandList, bucket.BasicBatches, Basic);
                }
                if (bucket.TreesLodBatches.Count > 0)
                {
                    RenderGeometryBatches(commandList, bucket.TreesLodBatches, TreesLod);
                }
                if (bucket.CutoutBatches.Count > 0)
                {
                    Basic.RasterMode = RasterizerMode.SolidDblSided;
                    Basic.BlendMode = BlendMode12.Default;
                    Basic.DepthMode = DepthStencilMode.Enabled;
                    RenderGeometryBatches(commandList, bucket.CutoutBatches, Basic);
                }
                if (bucket.ClothBatches.Count > 0)
                {
                    Basic.RasterMode = RasterizerMode.SolidDblSided;
                    Basic.BlendMode = BlendMode12.Default;
                    Basic.DepthMode = DepthStencilMode.Enabled;
                    RenderGeometryBatches(commandList, bucket.ClothBatches, Basic);
                }
                if (bucket.CableBatches.Count > 0)
                {
                    Cable.RasterMode = RasterizerMode.Solid;
                    RenderGeometryBatches(commandList, bucket.CableBatches, Cable);
                }
                if (bucket.DecalBatches.Count > 0)
                {
                    Basic.RasterMode = RasterizerMode.Solid;
                    Basic.BlendMode = BlendMode12.Default;
                    Basic.DepthMode = DepthStencilMode.DisableWrite;
                    Basic.DecalMode = true;
                    RenderGeometryBatches(commandList, bucket.DecalBatches, Basic);
                    Basic.DecalMode = false;
                }
            }


            //grass-instanced pass (RenderInstBatches) skipped -- BasicShader12's
            //SetInstanceVars isn't ported yet (grass instance SRV binding), per
            //its own class-summary scope note.

            if (RenderWaterQuads.Count > 0) //render water quads
            {
                Water.RasterMode = RasterizerMode.SolidDblSided;
                Water.BlendMode = BlendMode12.Default;
                Water.DepthMode = DepthStencilMode.Enabled;
                Water.SetShader(commandList);
                Water.SetSceneVars(commandList, Camera, null, GlobalLights);
                for (int i = 0; i < RenderWaterQuads.Count; i++)
                {
                    Water.RenderWaterQuad(commandList, RenderWaterQuads[i]);
                }
            }
            for (int i = 0; i < RenderBuckets.Count; i++) //main water geoms pass
            {
                var bucket = RenderBuckets[i];
                if (bucket.WaterBatches.Count > 0)
                {
                    Water.RasterMode = RasterizerMode.SolidDblSided;
                    Water.BlendMode = BlendMode12.Default;
                    Water.DepthMode = DepthStencilMode.Enabled;
                    RenderGeometryBatches(commandList, bucket.WaterBatches, Water);
                }
            }
            for (int i = 0; i < RenderBuckets.Count; i++) //water decals pass
            {
                var bucket = RenderBuckets[i];
                if (bucket.Water2Batches.Count > 0)
                {
                    Water.RasterMode = RasterizerMode.SolidDblSided;
                    Water.BlendMode = BlendMode12.Default;
                    Water.DepthMode = DepthStencilMode.DisableWrite;
                    RenderGeometryBatches(commandList, bucket.Water2Batches, Water);
                }
            }


            Basic.DecalMode = true;
            for (int i = 0; i < RenderBuckets.Count; i++) //alphablended and glass pass
            {
                var bucket = RenderBuckets[i];

                if (bucket.AlphaBatches.Count > 0)
                {
                    Basic.RasterMode = RasterizerMode.Solid;
                    Basic.BlendMode = BlendMode12.Default;
                    Basic.DepthMode = DepthStencilMode.Enabled;
                    RenderGeometryBatches(commandList, bucket.AlphaBatches, Basic);
                }
                if (bucket.GlassBatches.Count > 0)
                {
                    RenderGeometryBatches(commandList, bucket.GlassBatches, Basic);
                }
            }
            Basic.DecalMode = false;


            if (RenderDistLODLights.Count > 0) //distant LOD lights pass
            {
                //DistantLightsShader12's PSO is built once with SolidDblSided/Add/
                //DisableWrite baked in already (no per-pass switching needed -- see
                //DistantLightsShader12.cs), matching RenderQueued's single combo here.
                DistLights.SetShader(commandList);
                DistLights.SetSceneVars(commandList, Camera, null, GlobalLights);
                for (int i = 0; i < RenderDistLODLights.Count; i++)
                {
                    DistLights.RenderBatch(commandList, RenderDistLODLights[i]);
                }
            }


            //collision-meshes pass (RenderBoundGeoms) skipped -- BasicShader12's
            //RenderBoundGeom isn't ported yet (debug collision-wireframe overlay),
            //per its own class-summary scope note.


            if (RenderPathBatches.Count > 0) //paths pass
            {
                Paths.RasterMode = RasterizerMode.Solid;
                Paths.BlendMode = BlendMode12.Default;
                Paths.DepthMode = PathsDepthClip ? DepthStencilMode.DisableWrite : DepthStencilMode.DisableAll;
                Paths.RenderBatches(commandList, RenderPathBatches, camera, GlobalLights);
            }

            RenderedGeometries = GeometryCount;
        }

        public void RenderFinalPass(ID3D12GraphicsCommandList commandList)
        {
            //no HDR/DefScene composite pass to run -- see class summary.
        }


        private void RenderGeometryBatches(ID3D12GraphicsCommandList commandList, List<ShaderBatch> batches, Shader12 shader)
        {
            shader.SetShader(commandList);
            shader.SetSceneVars(commandList, Camera, null, GlobalLights);
            foreach (var batch in batches)
            {
                RenderGeometryBatch(commandList, batch.Geometries, shader);
            }
        }
        private void RenderGeometryBatch(ID3D12GraphicsCommandList commandList, List<RenderableGeometryInst> batch, Shader12 shader)
        {
            GeometryCount += batch.Count;

            RenderableModel model = null;

            VertexType vtyp = 0;
            bool vtypok = false;
            for (int i = 0; i < batch.Count; i++)
            {
                var geom = batch[i];
                var gmodel = geom.Geom.Owner;
                shader.SetEntityVars(commandList, ref geom.Inst);

                if (gmodel != model)
                {
                    model = gmodel;
                    shader.SetModelVars(commandList, model);
                }
                if (geom.Geom.VertexType != vtyp)
                {
                    vtyp = geom.Geom.VertexType;
                    vtypok = shader.SetInputLayout(commandList, vtyp);
                }
                if (vtypok)
                {
                    shader.SetGeomVars(commandList, geom.Geom);
                    geom.Geom.Render12(commandList);
                }
            }
        }

        public void Enqueue(ref RenderableGeometryInst geom)
        {
            var shader = geom.Geom.DrawableGeom.Shader;

            var b = (shader != null) ? shader.RenderBucket : 0;

            var bucket = EnsureRenderBucket(b);

            ShaderBatch batch = null;
            ShaderKey key = new ShaderKey();
            key.ShaderName = (shader != null) ? shader.Name : new MetaHash(0);
            key.ShaderFile = (shader != null) ? shader.FileName : new MetaHash(0);

            if (!bucket.Batches.TryGetValue(key, out batch))
            {
                batch = new ShaderBatch(key);
                bucket.Batches.Add(key, batch);
            }

            batch.Geometries.Add(geom);
        }
        public void Enqueue(ref RenderableBoundGeometryInst geom)
        {
            RenderBoundGeoms.Add(geom);
        }
        public void Enqueue(ref RenderableInstanceBatchInst batch)
        {
            RenderInstBatches.Add(batch);
        }
        public void Enqueue(RenderableDistantLODLights lights)
        {
            RenderDistLODLights.Add(lights);
        }
        public void Enqueue(RenderablePathBatch paths)
        {
            RenderPathBatches.Add(paths);
        }
        public void Enqueue(RenderableWaterQuad waterquad)
        {
            RenderWaterQuads.Add(waterquad);
        }


        public ShaderRenderBucket EnsureRenderBucket(int index)
        {
            ShaderRenderBucket bucket = null;
            while (index >= RenderBuckets.Count)
            {
                RenderBuckets.Add(new ShaderRenderBucket(RenderBuckets.Count));
            }
            if (index < RenderBuckets.Count)
            {
                bucket = RenderBuckets[index];
            }
            return bucket;
        }


        private void SetShaderRenderModeParams()
        {
            Basic.RenderMode = RenderMode;
            Basic.RenderVertexColourIndex = RenderVertexColourIndex;
            Basic.RenderTextureCoordIndex = RenderTextureCoordIndex;
            Basic.RenderTextureSamplerCoord = RenderTextureSamplerCoord;
            Basic.RenderTextureSampler = RenderTextureSampler;
            Basic.AnisotropicFilter = AnisotropicFiltering;
            Water.RenderMode = RenderMode;
            Water.RenderVertexColourIndex = RenderVertexColourIndex;
            Water.RenderTextureCoordIndex = RenderTextureCoordIndex;
            Water.RenderTextureSamplerCoord = RenderTextureSamplerCoord;
            Water.RenderTextureSampler = RenderTextureSampler;
            Water.AnisotropicFilter = AnisotropicFiltering;
            Terrain.RenderMode = RenderMode;
            Terrain.RenderVertexColourIndex = RenderVertexColourIndex;
            Terrain.RenderTextureCoordIndex = RenderTextureCoordIndex;
            Terrain.RenderTextureSamplerCoord = RenderTextureSamplerCoord;
            Terrain.RenderTextureSampler = RenderTextureSampler;
            Terrain.AnisotropicFilter = AnisotropicFiltering;
        }
    }
}
