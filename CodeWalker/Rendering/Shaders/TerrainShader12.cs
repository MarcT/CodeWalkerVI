using System;
using System.Collections.Generic;
using SharpDX;
using CodeWalker.GameFiles;
using CodeWalker.World;
using Vortice.Direct3D12;

namespace CodeWalker.Rendering
{
    /// <summary>
    /// D3D12 counterpart of TerrainShader.cs. Same deliberate simplifications
    /// as BasicShader12 (single default PSO state preset per vertex layout,
    /// no raster/blend/depth combinatorics; deferred-rendering PS variant
    /// dropped -- only the forward TerrainPS.cso is used; AnisotropicFilter
    /// runtime toggle dropped, PS s0 is RootSignatures.cs's static
    /// anisotropic-wrap sampler; shadows not wired in).
    ///
    /// TerrainShaderVSSceneVars/VSEntityVars/VSModelVars/VSGeomVars/
    /// PSSceneVars/PSGeomVars structs are pure data (no D3D11 types) and
    /// reused as-is from TerrainShader.cs in the same namespace.
    /// </summary>
    public class TerrainShader12 : Shader12, IDisposable
    {
        bool disposed = false;

        byte[] psBytes;
        Dictionary<VertexType, byte[]> vsBytesByType = new Dictionary<VertexType, byte[]>();
        Dictionary<VertexType, ID3D12PipelineState> psos = new Dictionary<VertexType, ID3D12PipelineState>();
        VertexType currentLayout;

        GpuVarsBuffer12<TerrainShaderVSSceneVars> VSSceneVars;
        GpuVarsBuffer12<TerrainShaderVSEntityVars> VSEntityVars;
        GpuVarsBuffer12<TerrainShaderVSModelVars> VSModelVars;
        GpuVarsBuffer12<TerrainShaderVSGeomVars> VSGeomVars;
        GpuVarsBuffer12<TerrainShaderPSSceneVars> PSSceneVars;
        GpuVarsBuffer12<TerrainShaderPSGeomVars> PSGeomVars;

        public bool AnisotropicFilter = false;
        public WorldRenderMode RenderMode = WorldRenderMode.Default;
        public int RenderVertexColourIndex = 1;
        public int RenderTextureCoordIndex = 1;
        public int RenderTextureSamplerCoord = 1;
        public ShaderParamNames RenderTextureSampler = ShaderParamNames.DiffuseSampler;
        public bool Deferred = false;

        //D3D11's TerrainShader loads a distinct VS per vertex-layout "shape".
        //Mirrored here 1:1 since the .cso bytecode itself is unchanged.
        static readonly (VertexType[] types, string cso)[] VsGroups = new[]
        {
            (new[]{ VertexType.PNCCT }, "TerrainVS_PNCCT.cso"),
            (new[]{ VertexType.PNCCTT }, "TerrainVS_PNCCTT.cso"),
            (new[]{ VertexType.PNCCTTX }, "TerrainVS_PNCCTTX.cso"),
            (new[]{ VertexType.PNCCTTTX }, "TerrainVS_PNCCTTTX.cso"),
            (new[]{ VertexType.PNCCTX }, "TerrainVS_PNCCTX.cso"),
            (new[]{ VertexType.PNCTTTX_3 }, "TerrainVS_PNCTTTX.cso"),
            (new[]{ VertexType.PNCTTX }, "TerrainVS_PNCTTX.cso"),
            (new[]{ VertexType.PNCCTTX_2 }, "TerrainVS_PNCCTTX.cso"),
        };

        public TerrainShader12()
        {
            psBytes = PathUtil.ReadAllBytes("Shaders\\TerrainPS.cso");
            //TerrainPS_Deferred.cso dropped -- deferred rendering not ported, see
            //class doc comment.

            foreach (var (types, cso) in VsGroups)
            {
                byte[] bytes = PathUtil.ReadAllBytes("Shaders\\" + cso);
                foreach (var t in types)
                {
                    vsBytesByType[t] = bytes;
                }
            }

            VSSceneVars = new GpuVarsBuffer12<TerrainShaderVSSceneVars>();
            VSEntityVars = new GpuVarsBuffer12<TerrainShaderVSEntityVars>();
            VSModelVars = new GpuVarsBuffer12<TerrainShaderVSModelVars>();
            VSGeomVars = new GpuVarsBuffer12<TerrainShaderVSGeomVars>();
            PSSceneVars = new GpuVarsBuffer12<TerrainShaderPSSceneVars>();
            PSGeomVars = new GpuVarsBuffer12<TerrainShaderPSGeomVars>();

            foreach (var kvp in vsBytesByType)
            {
                var type = kvp.Key;
                if (psos.ContainsKey(type)) continue;
                var layout = new InputLayoutDescription(VertexTypeGTAV12.GetLayout(type, VertexDeclarationTypes.GTAV1));
                psos[type] = PipelineStates12.CreatePso(
                    RootSignatures.Shared, kvp.Value, psBytes, layout,
                    PipelineStates12.RasterizerSolid, PipelineStates12.BlendDefault, PipelineStates12.DepthEnabled);
            }
        }

        public override void SetShader(ID3D12GraphicsCommandList commandList)
        {
            //PSO selection happens in SetInputLayout (D3D12 bakes shader+layout+state
            //together); nothing stage-specific to bind here beyond that.
        }

        public override bool SetInputLayout(ID3D12GraphicsCommandList commandList, VertexType type)
        {
            if (!psos.TryGetValue(type, out var pso)) return false;
            commandList.SetPipelineState(pso);
            currentLayout = type;
            return true;
        }

        public override void SetSceneVars(ID3D12GraphicsCommandList commandList, Camera camera, Shadowmap shadowmap, ShaderGlobalLights lights)
        {
            uint rendermode = 0;
            uint rendermodeind = 1;

            switch (RenderMode)
            {
                case WorldRenderMode.VertexNormals:
                    rendermode = 1;
                    break;
                case WorldRenderMode.VertexTangents:
                    rendermode = 2;
                    break;
                case WorldRenderMode.VertexColour:
                    rendermode = 3;
                    rendermodeind = (uint)RenderVertexColourIndex;
                    break;
                case WorldRenderMode.TextureCoord:
                    rendermode = 4;
                    rendermodeind = (uint)RenderTextureCoordIndex;
                    break;
                case WorldRenderMode.SingleTexture:
                    switch (RenderTextureSampler)
                    {
                        case ShaderParamNames.DiffuseSampler:
                            rendermode = 5;
                            break;
                        case ShaderParamNames.BumpSampler:
                            rendermode = 6;
                            break;
                        case ShaderParamNames.SpecSampler:
                            rendermode = 7;
                            break;
                        default:
                            rendermode = 8;
                            break;
                    }
                    break;
            }

            VSSceneVars.Vars.ViewProj = Matrix.Transpose(camera.ViewProjMatrix);
            VSSceneVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(0), VSSceneVars.GpuVirtualAddress);

            PSSceneVars.Vars.GlobalLights = lights.Params;
            PSSceneVars.Vars.EnableShadows = 0u; //shadows not wired into D3D12 path yet
            PSSceneVars.Vars.RenderMode = rendermode;
            PSSceneVars.Vars.RenderModeIndex = rendermodeind;
            PSSceneVars.Vars.RenderSamplerCoord = (uint)RenderTextureSamplerCoord;
            PSSceneVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.PsCbv(0), PSSceneVars.GpuVirtualAddress);
        }

        public override void SetEntityVars(ID3D12GraphicsCommandList commandList, ref RenderableInst rend)
        {
            VSEntityVars.Vars.CamRel = new Vector4(rend.CamRel, 0.0f);
            VSEntityVars.Vars.Orientation = rend.Orientation;
            VSEntityVars.Vars.Scale = rend.Scale;
            VSEntityVars.Vars.HasSkeleton = rend.Renderable.HasSkeleton ? 1u : 0;
            VSEntityVars.Vars.HasTransforms = rend.Renderable.HasTransforms ? 1u : 0;
            VSEntityVars.Vars.TintPaletteIndex = rend.TintPaletteIndex;
            VSEntityVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(2), VSEntityVars.GpuVirtualAddress);
        }

        public override void SetModelVars(ID3D12GraphicsCommandList commandList, RenderableModel model)
        {
            if (!model.UseTransform) return;
            VSModelVars.Vars.Transform = Matrix.Transpose(model.Transform);
            VSModelVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(3), VSModelVars.GpuVirtualAddress);
        }

        public override void SetGeomVars(ID3D12GraphicsCommandList commandList, RenderableGeometry geom)
        {
            RenderableTexture12 texture0 = null, texture1 = null, texture2 = null, texture3 = null, texture4 = null;
            RenderableTexture12 texturemask = null, tintpal = null;
            RenderableTexture12 normals0 = null, normals1 = null, normals2 = null, normals3 = null, normals4 = null;
            float tntpalind = 0.0f;
            bool usevc = true;

            if ((geom.RenderableTextures12 != null) && (geom.RenderableTextures12.Length > 0))
            {
                for (int i = 0; i < geom.RenderableTextures12.Length; i++)
                {
                    var itex = geom.RenderableTextures12[i];
                    if (geom.HDTextureEnable && (geom.RenderableTexturesHD12 != null))
                    {
                        var hdtex = geom.RenderableTexturesHD12[i];
                        if ((hdtex != null) && hdtex.IsLoaded)
                        {
                            itex = hdtex;
                        }
                    }
                    var ihash = geom.TextureParamHashes[i];
                    switch (ihash)
                    {
                        case ShaderParamNames.DiffuseSampler:
                            texture0 = itex;
                            break;
                        case ShaderParamNames.TextureSampler_layer0:
                            texture1 = itex;
                            break;
                        case ShaderParamNames.TextureSampler_layer1:
                            texture2 = itex;
                            break;
                        case ShaderParamNames.TextureSampler_layer2:
                            texture3 = itex;
                            break;
                        case ShaderParamNames.TextureSampler_layer3:
                            texture4 = itex;
                            break;
                        case ShaderParamNames.BumpSampler:
                            normals0 = itex;
                            break;
                        case ShaderParamNames.BumpSampler_layer0:
                            normals1 = itex;
                            break;
                        case ShaderParamNames.BumpSampler_layer1:
                            normals2 = itex;
                            break;
                        case ShaderParamNames.BumpSampler_layer2:
                            normals3 = itex;
                            break;
                        case ShaderParamNames.BumpSampler_layer3:
                            normals4 = itex;
                            break;
                        case ShaderParamNames.lookupSampler:
                            texturemask = itex;
                            break;
                        case ShaderParamNames.TintPaletteSampler:
                            tintpal = itex;
                            if ((tintpal != null) && (tintpal.Height > 0))
                            {
                                //slightly dodgy but vsentvarsdata should have the correct value in it...
                                tntpalind = (VSEntityVars.Vars.TintPaletteIndex + 0.5f) / tintpal.Height;
                            }
                            break;
                    }
                }
            }

            bool usediff0 = texture0?.IsLoaded == true;
            bool usediff1 = texture1?.IsLoaded == true;
            bool usediff2 = texture2?.IsLoaded == true;
            bool usediff3 = texture3?.IsLoaded == true;
            bool usediff4 = texture4?.IsLoaded == true;
            bool usemask = texturemask?.IsLoaded == true;
            bool usetint = tintpal?.IsLoaded == true;
            bool usenm = (normals0?.IsLoaded == true) || (normals1?.IsLoaded == true);

            float bumpiness = 1.0f;
            if (usenm)
            {
                bumpiness = geom.bumpiness;
            }

            PSGeomVars.Vars.EnableTexture0 = usediff0 ? 1u : 0u;
            PSGeomVars.Vars.EnableTexture1 = usediff1 ? 1u : 0u;
            PSGeomVars.Vars.EnableTexture2 = usediff2 ? 1u : 0u;
            PSGeomVars.Vars.EnableTexture3 = usediff3 ? 1u : 0u;
            PSGeomVars.Vars.EnableTexture4 = usediff4 ? 1u : 0u;
            PSGeomVars.Vars.EnableTextureMask = usemask ? 1u : 0u;
            PSGeomVars.Vars.EnableNormalMap = usenm ? 1u : 0u;
            PSGeomVars.Vars.ShaderName = geom.DrawableGeom.Shader.Name.Hash;
            PSGeomVars.Vars.EnableTint = usetint ? 1u : 0u;
            PSGeomVars.Vars.EnableVertexColour = usevc ? 1u : 0u;
            PSGeomVars.Vars.bumpiness = bumpiness;
            PSGeomVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.PsCbv(2), PSGeomVars.GpuVirtualAddress);

            VSGeomVars.Vars.EnableTint = usetint ? 1u : 0u;
            VSGeomVars.Vars.TintYVal = tntpalind;
            VSGeomVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(4), VSGeomVars.GpuVirtualAddress);

            BindTextureTables(commandList, texture0, texture1, texture2, texture3, texture4,
                texturemask, tintpal, normals0, normals1, normals2, normals3, normals4);
        }

        /// <summary>
        /// Copies the active textures' persistent SRV descriptors into one fresh
        /// ring block and binds both table root params. PS texture register mapping
        /// matches the original D3D11 SetPSResource slot numbers exactly: diffuse0=0,
        /// diffuse1=2, diffuse2=3, diffuse3=4, diffuse4=5, mask=6, normals0-4=7..11.
        /// VS uses t0 for the tint palette lookup (SetVSResource(0) in the original).
        /// </summary>
        private void BindTextureTables(ID3D12GraphicsCommandList commandList,
            RenderableTexture12 texture0, RenderableTexture12 texture1, RenderableTexture12 texture2,
            RenderableTexture12 texture3, RenderableTexture12 texture4, RenderableTexture12 texturemask,
            RenderableTexture12 tintpal, RenderableTexture12 normals0, RenderableTexture12 normals1,
            RenderableTexture12 normals2, RenderableTexture12 normals3, RenderableTexture12 normals4)
        {
            int block = D3D12Core.AllocateTextureTableBlock();

            void CopyVs(int reg, RenderableTexture12 tex)
            {
                var dst = D3D12Core.GetVsTextureTableCpuHandle(block);
                dst.Ptr += (nuint)(reg * D3D12Core.SrvDescriptorSize);
                D3D12Core.CopyTextureSrvOrDefault(dst, tex);
            }
            void CopyPs(int reg, RenderableTexture12 tex)
            {
                var dst = D3D12Core.GetPsTextureTableCpuHandle(block);
                dst.Ptr += (nuint)(reg * D3D12Core.SrvDescriptorSize);
                D3D12Core.CopyTextureSrvOrDefault(dst, tex);
            }

            //every declared table slot must be written every draw -- even ones
            //with no real texture bound here -- or it's left as whatever the
            //physical ring slot last held (see CopyTextureSrvOrDefault).
            for (int i = 0; i < RootSignatures.VsSrvTableCount; i++) CopyVs(i, null);
            for (int i = 0; i < RootSignatures.PsSrvTableCount; i++) CopyPs(i, null);

            CopyVs(0, tintpal);
            CopyPs(0, texture0);
            CopyPs(2, texture1);
            CopyPs(3, texture2);
            CopyPs(4, texture3);
            CopyPs(5, texture4);
            CopyPs(6, texturemask);
            CopyPs(7, normals0);
            CopyPs(8, normals1);
            CopyPs(9, normals2);
            CopyPs(10, normals3);
            CopyPs(11, normals4);

            commandList.SetGraphicsRootDescriptorTable((uint)RootSignatures.ParamVsSrvTable, D3D12Core.GetVsTextureTableGpuHandle(block));
            commandList.SetGraphicsRootDescriptorTable((uint)RootSignatures.ParamPsSrvTable, D3D12Core.GetPsTextureTableGpuHandle(block));
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;

            foreach (var pso in psos.Values) pso.Dispose();
            psos.Clear();

            VSSceneVars.Dispose();
            VSEntityVars.Dispose();
            VSModelVars.Dispose();
            VSGeomVars.Dispose();
            PSSceneVars.Dispose();
            PSGeomVars.Dispose();
        }
    }
}
