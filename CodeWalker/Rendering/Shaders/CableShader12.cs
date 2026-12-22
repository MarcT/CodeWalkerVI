using System;
using System.Collections.Generic;
using SharpDX;
using CodeWalker.GameFiles;
using CodeWalker.World;
using Vortice.Direct3D12;

namespace CodeWalker.Rendering
{
    /// <summary>
    /// D3D12 counterpart of CableShader.cs. CableShaderVSSceneVars/VSEntityVars/
    /// VSModelVars/VSGeomVars/PSSceneVars/PSGeomVars are pure data and reused
    /// unchanged from the original CableShader.cs in this namespace.
    /// Deferred/dropped, mirroring BasicShader12's documented simplifications:
    ///  - deferred-rendering pixel shader variant (CablePS_Deferred) dropped;
    ///    only the forward (CablePS) variant is used.
    ///  - AnisotropicFilter runtime toggle dropped -- PS s0 is a static
    ///    sampler baked to anisotropic-wrap (see RootSignatures.cs).
    ///  - shadows not wired in (no Shadowmap12 yet).
    /// </summary>
    public class CableShader12 : Shader12, IDisposable
    {
        bool disposed = false;

        ID3D12PipelineState pso;

        GpuVarsBuffer12<CableShaderVSSceneVars> VSSceneVars;
        GpuVarsBuffer12<CableShaderVSEntityVars> VSEntityVars;
        GpuVarsBuffer12<CableShaderVSModelVars> VSModelVars;
        GpuVarsBuffer12<CableShaderVSGeomVars> VSGeomVars;
        GpuVarsBuffer12<CableShaderPSSceneVars> PSSceneVars;
        GpuVarsBuffer12<CableShaderPSGeomVars> PSGeomVars;

        public WorldRenderMode RenderMode = WorldRenderMode.Default;
        public int RenderVertexColourIndex = 1;
        public int RenderTextureCoordIndex = 1;
        public int RenderTextureSamplerCoord = 1;
        public ShaderParamNames RenderTextureSampler = ShaderParamNames.DiffuseSampler;
        public bool Deferred = false;

        public CableShader12()
        {
            byte[] vsBytes = PathUtil.ReadAllBytes("Shaders\\CableVS.cso");
            byte[] psBytes = PathUtil.ReadAllBytes("Shaders\\CablePS.cso");
            //CablePS_Deferred.cso not loaded -- deferred rendering not ported.

            VSSceneVars = new GpuVarsBuffer12<CableShaderVSSceneVars>();
            VSEntityVars = new GpuVarsBuffer12<CableShaderVSEntityVars>();
            VSModelVars = new GpuVarsBuffer12<CableShaderVSModelVars>();
            VSGeomVars = new GpuVarsBuffer12<CableShaderVSGeomVars>();
            PSSceneVars = new GpuVarsBuffer12<CableShaderPSSceneVars>();
            PSGeomVars = new GpuVarsBuffer12<CableShaderPSGeomVars>();

            //supported layout - requires Position, Normal, Colour, Texcoord
            var layout = new InputLayoutDescription(VertexTypeGTAV12.GetLayout(VertexType.Default, VertexDeclarationTypes.GTAV1));
            pso = PipelineStates12.CreatePso(
                RootSignatures.Shared, vsBytes, psBytes, layout,
                PipelineStates12.RasterizerSolid, PipelineStates12.BlendDefault, PipelineStates12.DepthEnabled);
        }

        public override void SetShader(ID3D12GraphicsCommandList commandList)
        {
            //PSO selection happens in SetInputLayout; nothing stage-specific to bind here.
        }

        public override bool SetInputLayout(ID3D12GraphicsCommandList commandList, VertexType type)
        {
            if (type != VertexType.Default) return false;
            commandList.SetPipelineState(pso);
            return true;
        }

        public override void SetSceneVars(ID3D12GraphicsCommandList commandList, Camera camera, Shadowmap shadowmap, ShaderGlobalLights lights)
        {
            uint rendermode = 0;
            uint rendermodeind = 1;

            switch (RenderMode)
            {
                case WorldRenderMode.VertexNormals: rendermode = 1; break;
                case WorldRenderMode.VertexTangents: rendermode = 2; break;
                case WorldRenderMode.VertexColour: rendermode = 3; rendermodeind = (uint)RenderVertexColourIndex; break;
                case WorldRenderMode.TextureCoord: rendermode = 4; rendermodeind = (uint)RenderTextureCoordIndex; break;
                case WorldRenderMode.SingleTexture: rendermode = 8; break;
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
            VSEntityVars.Vars.IsInstanced = 0;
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
            RenderableTexture12 texture = null;

            if ((geom.RenderableTextures12 != null) && (geom.RenderableTextures12.Length > 0))
            {
                if (RenderMode == WorldRenderMode.Default)
                {
                    for (int i = 0; i < geom.RenderableTextures12.Length; i++)
                    {
                        var itex = geom.RenderableTextures12[i];
                        var ihash = geom.TextureParamHashes[i];
                        switch (ihash)
                        {
                            case ShaderParamNames.DiffuseSampler:
                                texture = itex;
                                break;
                        }
                    }
                }
                else if (RenderMode == WorldRenderMode.SingleTexture)
                {
                    for (int i = 0; i < geom.RenderableTextures12.Length; i++)
                    {
                        var itex = geom.RenderableTextures12[i];
                        var ihash = geom.TextureParamHashes[i];
                        if (ihash == RenderTextureSampler)
                        {
                            texture = itex;
                            break;
                        }
                    }
                }
            }

            bool usediff = texture?.IsLoaded == true;

            PSGeomVars.Vars.EnableTexture = usediff ? 1u : 0u;
            PSGeomVars.Vars.EnableTint = 0u;
            PSGeomVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.PsCbv(2), PSGeomVars.GpuVirtualAddress);

            VSGeomVars.Vars.EnableTint = 0u;
            VSGeomVars.Vars.TintYVal = 0u;
            VSGeomVars.Vars.IsDecal = 0u;
            VSGeomVars.Vars.EnableWind = 0u;
            VSGeomVars.Vars.WindOverrideParams = Vector4.Zero;
            VSGeomVars.Vars.globalAnimUV0 = Vector4.Zero;
            VSGeomVars.Vars.globalAnimUV1 = Vector4.Zero;
            VSGeomVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(4), VSGeomVars.GpuVirtualAddress);

            BindTextureTables(commandList, texture);
        }

        /// <summary>
        /// Copies the diffuse texture's persistent SRV descriptor into one fresh
        /// ring block at PS t0, matching the original D3D11 SetPSResource(context, 0).
        /// </summary>
        private void BindTextureTables(ID3D12GraphicsCommandList commandList, RenderableTexture12 diffuse)
        {
            int block = D3D12Core.AllocateTextureTableBlock();

            //every declared table slot must be written every draw -- even ones
            //with no real texture bound here -- or it's left as whatever the
            //physical ring slot last held (see CopyTextureSrvOrDefault).
            var vsBase = D3D12Core.GetVsTextureTableCpuHandle(block);
            for (int i = 0; i < RootSignatures.VsSrvTableCount; i++)
            {
                var dst = vsBase; dst.Ptr += (nuint)(i * D3D12Core.SrvDescriptorSize);
                D3D12Core.CopyTextureSrvOrDefault(dst, null);
            }
            var psBase = D3D12Core.GetPsTextureTableCpuHandle(block);
            for (int i = 0; i < RootSignatures.PsSrvTableCount; i++)
            {
                var dst = psBase; dst.Ptr += (nuint)(i * D3D12Core.SrvDescriptorSize);
                D3D12Core.CopyTextureSrvOrDefault(dst, (i == 0) ? diffuse : null);
            }

            commandList.SetGraphicsRootDescriptorTable((uint)RootSignatures.ParamVsSrvTable, D3D12Core.GetVsTextureTableGpuHandle(block));
            commandList.SetGraphicsRootDescriptorTable((uint)RootSignatures.ParamPsSrvTable, D3D12Core.GetPsTextureTableGpuHandle(block));
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;

            pso.Dispose();

            VSSceneVars.Dispose();
            VSEntityVars.Dispose();
            VSModelVars.Dispose();
            VSGeomVars.Dispose();
            PSSceneVars.Dispose();
            PSGeomVars.Dispose();
        }
    }
}
