using System;
using System.Collections.Generic;
using SharpDX;
using CodeWalker.GameFiles;
using CodeWalker.World;
using Vortice.Direct3D12;

namespace CodeWalker.Rendering
{
    /// <summary>
    /// D3D12 counterpart of WaterShader.cs. WaterShaderVSSceneVars/VSEntityVars/
    /// VSGeomVars/PSSceneVars/PSGeomVars are pure data (defined in WaterShader.cs)
    /// and reused as-is -- not redeclared here.
    ///
    /// Known simplifications (same spirit as BasicShader12):
    ///  - one PSO per vertex layout, default raster/blend/depth state; the
    ///    forward-only PS (WaterPS.cso) is used, WaterPS_Deferred dropped.
    ///  - AnisotropicFilter runtime toggle dropped -- PS s0 is the shared
    ///    static anisotropic-wrap sampler (RootSignatures.cs). VS s0 (the
    ///    original's clamp-U/wrap-V/W point "flow" sampler) has no exact
    ///    static-sampler match either -- the shared VS s0 (point-wrap) is
    ///    used as the closest approximation.
    ///  - SetGeomVars' per-geometry texture lookup (diffuse/bump/foam/flow)
    ///    is stubbed null: RenderableGeometry.RenderableTextures is still the
    ///    D3D11 RenderableTexture[] type: real lookup needs that field ported
    ///    to RenderableTexture12 first (Phase 4's Renderer.cs/RenderableCache
    ///    wiring). SetSceneVars' waterbump/waterbump2/waterfog textures use
    ///    RenderableTexture12 directly (caller-supplied), same as
    ///    SkydomeShader12's SetTextures/RenderMoon pattern.
    ///  - RenderWaterQuad is stubbed: RenderableWaterQuad extends
    ///    RenderableCacheItem&lt;WaterQuad&gt;, whose Load(Device) is D3D11-typed,
    ///    so it isn't ported yet -- deferred to Phase 4 alongside the rest of
    ///    the RenderableCache wiring.
    ///  - shadows not wired in (no Shadowmap12 yet).
    /// </summary>
    public class WaterShader12 : Shader12, IDisposable
    {
        bool disposed = false;

        Dictionary<VertexType, byte[]> vsBytesByType = new Dictionary<VertexType, byte[]>();
        byte[] psBytes;

        GpuVarsBuffer12<WaterShaderVSSceneVars> VSSceneVars;
        GpuVarsBuffer12<WaterShaderVSEntityVars> VSEntityVars;
        GpuVarsBuffer12<WaterShaderVSGeomVars> VSGeomVars;
        GpuVarsBuffer12<WaterShaderPSSceneVars> PSSceneVars;
        GpuVarsBuffer12<WaterShaderPSGeomVars> PSGeomVars;

        public bool AnisotropicFilter = false;
        public WorldRenderMode RenderMode = WorldRenderMode.Default;
        public int RenderVertexColourIndex = 1;
        public int RenderTextureCoordIndex = 1;
        public int RenderTextureSamplerCoord = 1;
        public ShaderParamNames RenderTextureSampler = ShaderParamNames.DiffuseSampler;
        public double CurrentRealTime = 0;
        public float CurrentElapsedTime = 0;
        public bool SpecularEnable = true;
        public bool Deferred = false;

        public RenderableTexture12 waterbump { get; set; }
        public RenderableTexture12 waterbump2 { get; set; }
        public RenderableTexture12 waterfog { get; set; }

        public WaterShader12()
        {
            byte[] vsptbytes = PathUtil.ReadAllBytes("Shaders\\WaterVS_PT.cso");
            byte[] vspctbytes = PathUtil.ReadAllBytes("Shaders\\WaterVS_PCT.cso");
            byte[] vspnctbytes = PathUtil.ReadAllBytes("Shaders\\WaterVS_PNCT.cso");
            byte[] vspnctxbytes = PathUtil.ReadAllBytes("Shaders\\WaterVS_PNCTX.cso");
            psBytes = PathUtil.ReadAllBytes("Shaders\\WaterPS.cso");
            //WaterPS_Deferred.cso dropped -- forward-only, same as BasicShader12.

            vsBytesByType[VertexType.PT] = vsptbytes;
            vsBytesByType[VertexType.PCT] = vspctbytes;
            vsBytesByType[VertexType.Default] = vspnctbytes;
            vsBytesByType[VertexType.DefaultEx] = vspnctxbytes;

            VSSceneVars = new GpuVarsBuffer12<WaterShaderVSSceneVars>();
            VSEntityVars = new GpuVarsBuffer12<WaterShaderVSEntityVars>();
            VSGeomVars = new GpuVarsBuffer12<WaterShaderVSGeomVars>();
            PSSceneVars = new GpuVarsBuffer12<WaterShaderPSSceneVars>();
            PSGeomVars = new GpuVarsBuffer12<WaterShaderPSGeomVars>();

            //ShaderManager.cs's RenderQueued always draws water with rsSolidDblSided/
            //rsWireframeDblSided -- matching that as the default raster mode here
            //(RasterMode is also settable per-pass, like DepthMode, via Shader12's
            //PSO-variant cache, since water2/decal passes switch depth only).
            RasterMode = RasterizerMode.SolidDblSided;
        }

        public override void SetShader(ID3D12GraphicsCommandList commandList)
        {
            //PSO selection happens in SetInputLayout (D3D12 bakes shader+layout+state together).
        }

        public override bool SetInputLayout(ID3D12GraphicsCommandList commandList, VertexType type)
        {
            if (!vsBytesByType.TryGetValue(type, out var vsBytes)) return false;
            var layout = new InputLayoutDescription(VertexTypeGTAV12.GetLayout(type));
            var pso = GetOrCreatePso(type, vsBytes, psBytes, layout);
            commandList.SetPipelineState(pso);
            return true;
        }

        public override void SetSceneVars(ID3D12GraphicsCommandList commandList, Camera camera, Shadowmap shadowmap, ShaderGlobalLights lights)
        {
            uint rendermode = 0;
            uint rendermodeind = 1;

            SpecularEnable = lights.SpecularEnabled;

            switch (RenderMode)
            {
                case WorldRenderMode.VertexNormals: rendermode = 1; break;
                case WorldRenderMode.VertexTangents: rendermode = 2; break;
                case WorldRenderMode.VertexColour: rendermode = 3; rendermodeind = (uint)RenderVertexColourIndex; break;
                case WorldRenderMode.TextureCoord: rendermode = 4; rendermodeind = (uint)RenderTextureCoordIndex; break;
                case WorldRenderMode.SingleTexture: rendermode = 8; break;
            }

            float phspd = 4.0f;
            float phspdi = 1.0f / phspd;
            float phspdh = phspd * 0.5f;
            float t = (float)(CurrentRealTime - (Math.Floor(CurrentRealTime * 0.001) * 1000.0)) * 1.0f;
            float ta = t * 2.0f;
            float tb = ta + (phspdh);
            float t1 = (ta * phspdi - (float)Math.Floor(ta * phspdi)) * phspd;
            float t2 = (tb * phspdi - (float)Math.Floor(tb * phspdi)) * phspd;
            float s1 = ((t1 < phspdh) ? t1 : phspd - t1) * phspdi * 1.0f;
            float s2 = ((t2 < phspdh) ? t2 : phspd - t2) * phspdi * 1.0f;

            float gFlowX = t1 * 0.5f;
            float gFlowY = t2 * 0.5f;
            float gFlowZ = s1;
            float gFlowW = s2;

            Vector2 fogtexMin = new Vector2(-4000.0f, -4000.0f); //aka water quads min/max
            Vector2 fogtexMax = new Vector2(4500.0f, 8000.0f);
            Vector2 fogtexInv = 1.0f / (fogtexMax - fogtexMin);

            bool usewaterbumps = (waterbump?.IsLoaded == true) && (waterbump2?.IsLoaded == true);
            bool usefogtex = waterfog?.IsLoaded == true;

            VSSceneVars.Vars.ViewProj = Matrix.Transpose(camera.ViewProjMatrix);
            VSSceneVars.Vars.WaterVector = Vector4.Zero;
            VSSceneVars.Vars.ScaledTime = t * 0.1f;
            VSSceneVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(0), VSSceneVars.GpuVirtualAddress);

            PSSceneVars.Vars.GlobalLights = lights.Params;
            PSSceneVars.Vars.EnableShadows = 0u; //shadows not wired into D3D12 path yet
            PSSceneVars.Vars.RenderMode = rendermode;
            PSSceneVars.Vars.RenderModeIndex = rendermodeind;
            PSSceneVars.Vars.RenderSamplerCoord = (uint)RenderTextureSamplerCoord;
            PSSceneVars.Vars.EnableWaterbumps = usewaterbumps ? 1u : 0u;
            PSSceneVars.Vars.EnableFogtex = usefogtex ? 1u : 0u;
            PSSceneVars.Vars.gFlowParams = new Vector4(gFlowX, gFlowY, gFlowZ, gFlowW);
            PSSceneVars.Vars.CameraPos = new Vector4(camera.Position, 0.0f);
            PSSceneVars.Vars.WaterFogParams = new Vector4(fogtexMin, fogtexInv.X, fogtexInv.Y);
            PSSceneVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.PsCbv(0), PSSceneVars.GpuVirtualAddress);

            {
                int block = D3D12Core.AllocateTextureTableBlock();
                //every declared table slot must be written every draw -- even ones
                //with no real texture bound here -- or it's left as whatever the
                //physical ring slot last held (see CopyTextureSrvOrDefault).
                FillPsDefaults(block);
                if (usewaterbumps)
                {
                    CopyPs(block, 4, waterbump);
                    CopyPs(block, 5, waterbump2);
                }
                if (usefogtex)
                {
                    CopyPs(block, 6, waterfog);
                }
                commandList.SetGraphicsRootDescriptorTable((uint)RootSignatures.ParamPsSrvTable, D3D12Core.GetPsTextureTableGpuHandle(block));
            }
        }

        public override void SetEntityVars(ID3D12GraphicsCommandList commandList, ref RenderableInst rend)
        {
            VSEntityVars.Vars.CamRel = new Vector4(rend.CamRel, 0.0f);
            VSEntityVars.Vars.Orientation = rend.Orientation;
            VSEntityVars.Vars.Scale = rend.Scale;
            VSEntityVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(2), VSEntityVars.GpuVirtualAddress);
        }

        public override void SetModelVars(ID3D12GraphicsCommandList commandList, RenderableModel model)
        {
        }

        public override void SetGeomVars(ID3D12GraphicsCommandList commandList, RenderableGeometry geom)
        {
            RenderableTexture12 texture = null;
            RenderableTexture12 bumptex = null;
            RenderableTexture12 flowtex = null;
            RenderableTexture12 foamtex = null;

            if ((geom.RenderableTextures12 != null) && (geom.RenderableTextures12.Length > 0) && (RenderMode == WorldRenderMode.Default))
            {
                for (int i = 0; i < geom.RenderableTextures12.Length; i++)
                {
                    var itex = geom.RenderableTextures12[i];
                    var ihash = geom.TextureParamHashes[i];
                    if (itex == null) continue;
                    switch (ihash)
                    {
                        case ShaderParamNames.DiffuseSampler:
                            texture = itex;
                            break;
                        case ShaderParamNames.BumpSampler:
                            bumptex = itex;
                            break;
                        case ShaderParamNames.FlowSampler:
                            flowtex = itex;
                            break;
                        case ShaderParamNames.FoamSampler:
                            foamtex = itex;
                            break;
                        default:
                            if (texture == null) texture = itex;
                            break;
                    }
                }
            }

            bool usediff = texture?.IsLoaded == true;
            bool usebump = bumptex?.IsLoaded == true;
            bool useflow = flowtex?.IsLoaded == true;
            bool usefoam = foamtex?.IsLoaded == true;

            uint shaderMode = 0;
            var shaderFile = geom.DrawableGeom.Shader.FileName;
            switch (shaderFile.Hash)
            {
                case 1529202445://{water_river.sps}
                case 4064804434://{water_riverlod.sps}
                case 2871265627://{water_riverocean.sps}
                case 1507348828://{water_rivershallow.sps}
                case 3945561843://{water_fountain.sps}
                case 4234404348://{water_shallow.sps}
                case 1077877097://{water_poolenv.sps}
                    break;
                case 1471966282://{water_decal.sps} (should this be in decal batch?)
                case 3053856997://{water_riverfoam.sps}
                    shaderMode = 1;
                    break;
                case 3066724854://{water_terrainfoam.sps}
                    shaderMode = 2;
                    break;
                default:
                    break;
            }

            PSGeomVars.Vars.EnableTexture = usediff ? 1u : 0u;
            PSGeomVars.Vars.EnableBumpMap = usebump ? 1u : 0u;
            PSGeomVars.Vars.EnableFoamMap = usefoam ? 1u : 0u;
            PSGeomVars.Vars.ShaderMode = shaderMode;
            PSGeomVars.Vars.SpecularIntensity = SpecularEnable ? 1.0f : 0.0f;
            PSGeomVars.Vars.SpecularFalloff = 1.0f;
            PSGeomVars.Vars.WaveOffset = geom.WaveOffset;
            PSGeomVars.Vars.WaterHeight = geom.WaterHeight;
            PSGeomVars.Vars.WaveMovement = geom.WaveMovement;
            PSGeomVars.Vars.HeightOpacity = geom.HeightOpacity;
            PSGeomVars.Vars.RippleSpeed = geom.RippleSpeed;
            PSGeomVars.Vars.RippleScale = geom.RippleScale;
            PSGeomVars.Vars.RippleBumpiness = geom.RippleBumpiness;
            PSGeomVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.PsCbv(2), PSGeomVars.GpuVirtualAddress);

            VSGeomVars.Vars.EnableFlow = useflow ? 1u : 0u;
            VSGeomVars.Vars.ShaderMode = shaderMode;
            VSGeomVars.Vars.WaterParams = Vector4.Zero;
            VSGeomVars.Vars.RippleSpeed = geom.RippleSpeed;
            VSGeomVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(3), VSGeomVars.GpuVirtualAddress);

            {
                int block = D3D12Core.AllocateTextureTableBlock();
                //every declared table slot must be written every draw -- even ones
                //with no real texture bound here -- or it's left as whatever the
                //physical ring slot last held (see CopyTextureSrvOrDefault).
                FillVsDefaults(block);
                FillPsDefaults(block);
                if (usediff) CopyPs(block, 0, texture);
                if (usebump) CopyPs(block, 2, bumptex);
                if (usefoam) CopyPs(block, 3, foamtex);
                if (useflow) CopyVs(block, 0, flowtex);
                commandList.SetGraphicsRootDescriptorTable((uint)RootSignatures.ParamVsSrvTable, D3D12Core.GetVsTextureTableGpuHandle(block));
                commandList.SetGraphicsRootDescriptorTable((uint)RootSignatures.ParamPsSrvTable, D3D12Core.GetPsTextureTableGpuHandle(block));
            }
        }

        //RenderableWaterQuad extends RenderableCacheItem<WaterQuad>, whose Load(Device)
        //is D3D11-typed -- not ported yet, deferred to Phase 4's RenderableCache wiring.
        public void RenderWaterQuad(ID3D12GraphicsCommandList commandList, RenderableWaterQuad quad)
        {
            throw new NotImplementedException("RenderableWaterQuad not ported to D3D12 yet (Phase 4)");
        }

        private static void CopyVs(int block, int reg, RenderableTexture12 tex)
        {
            var dst = D3D12Core.GetVsTextureTableCpuHandle(block);
            dst.Ptr += (nuint)(reg * D3D12Core.SrvDescriptorSize);
            D3D12Core.CopyTextureSrvOrDefault(dst, tex);
        }

        private static void FillVsDefaults(int block)
        {
            for (int i = 0; i < RootSignatures.VsSrvTableCount; i++) CopyVs(block, i, null);
        }
        private static void FillPsDefaults(int block)
        {
            for (int i = 0; i < RootSignatures.PsSrvTableCount; i++) CopyPs(block, i, null);
        }

        private static void CopyPs(int block, int reg, RenderableTexture12 tex)
        {
            var dst = D3D12Core.GetPsTextureTableCpuHandle(block);
            dst.Ptr += (nuint)(reg * D3D12Core.SrvDescriptorSize);
            D3D12Core.Device.CopyDescriptorsSimple(1, dst, tex.CpuHandle, DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;

            DisposePsoCache();

            VSSceneVars.Dispose();
            VSEntityVars.Dispose();
            VSGeomVars.Dispose();
            PSSceneVars.Dispose();
            PSGeomVars.Dispose();
        }
    }
}
