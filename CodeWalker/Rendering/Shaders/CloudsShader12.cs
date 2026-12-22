using System;
using SharpDX;
using CodeWalker.GameFiles;
using CodeWalker.World;
using Vortice.Direct3D12;

namespace CodeWalker.Rendering
{
    /// <summary>
    /// D3D12 counterpart of CloudsShader.cs. One PSO (VertexType.DefaultEx only,
    /// matching the original's single fixed layout). Known, deliberate
    /// simplifications, all deferred to Phase 4's Renderer.cs port:
    ///  - AnisotropicFilter runtime toggle dropped -- PS s0 is a static sampler
    ///    baked to anisotropic-wrap (see RootSignatures.cs); the original's
    ///    plain linear-wrap (non-anisotropic) sampler variant has no equivalent
    ///    among the shared static samplers.
    /// </summary>
    public class CloudsShader12 : Shader12, IDisposable
    {
        bool disposed = false;

        byte[] vsBytes;
        byte[] psBytes;
        ID3D12PipelineState pso;

        GpuVarsBuffer12<CloudsShaderCloudsLocals> CloudsLocalVars;
        GpuVarsBuffer12<CloudsShaderVSSceneVars> VSSceneVars;
        GpuVarsBuffer12<CloudsShaderVSEntityVars> VSEntityVars;
        GpuVarsBuffer12<CloudsShaderVSModelVars> VSModelVars;
        GpuVarsBuffer12<CloudsShaderPSSceneVars> PSSceneVars;

        public bool EnableHDR { get; set; }
        public bool AnisotropicFilter = false;

        public CloudsShader12()
        {
            vsBytes = PathUtil.ReadAllBytes("Shaders\\CloudsVS.cso");
            psBytes = PathUtil.ReadAllBytes("Shaders\\CloudsPS.cso");

            CloudsLocalVars = new GpuVarsBuffer12<CloudsShaderCloudsLocals>();
            VSSceneVars = new GpuVarsBuffer12<CloudsShaderVSSceneVars>();
            VSEntityVars = new GpuVarsBuffer12<CloudsShaderVSEntityVars>();
            VSModelVars = new GpuVarsBuffer12<CloudsShaderVSModelVars>();
            PSSceneVars = new GpuVarsBuffer12<CloudsShaderPSSceneVars>();

            var layout = new InputLayoutDescription(VertexTypeGTAV12.GetLayout(VertexType.DefaultEx, VertexDeclarationTypes.GTAV1));
            pso = PipelineStates12.CreatePso(
                RootSignatures.Shared, vsBytes, psBytes, layout,
                PipelineStates12.RasterizerSolid, PipelineStates12.BlendDefault, PipelineStates12.DepthEnabled);
        }

        public void UpdateCloudsLocals(Clouds clouds, ShaderGlobalLights lights)
        {
            CloudsLocalVars.Vars.gSunDirection = lights.CurrentSunDir;
            CloudsLocalVars.Vars.gSunColor = ((Vector4)lights.Params.LightDirColour).XYZ();
            CloudsLocalVars.Vars.gUVOffset1 = clouds.AnimOverrides.UVOffset1;
            CloudsLocalVars.Vars.gUVOffset2 = clouds.AnimOverrides.UVOffset2;
            CloudsLocalVars.Vars.gUVOffset3 = clouds.AnimOverrides.UVOffset3;
            CloudsLocalVars.Vars.gRescaleUV1 = clouds.AnimOverrides.RescaleUV1;
            CloudsLocalVars.Vars.gRescaleUV2 = clouds.AnimOverrides.RescaleUV2;
            CloudsLocalVars.Vars.gRescaleUV3 = clouds.AnimOverrides.RescaleUV3;
            CloudsLocalVars.Vars.cloudLayerAnimScale1 = clouds.AnimOverrides.cloudLayerAnimScale1;
            CloudsLocalVars.Vars.cloudLayerAnimScale2 = clouds.AnimOverrides.cloudLayerAnimScale2;
            CloudsLocalVars.Vars.cloudLayerAnimScale3 = clouds.AnimOverrides.cloudLayerAnimScale3;
            CloudsLocalVars.Vars.gUVOffsetArr0 = Vector4.Zero;
            CloudsLocalVars.Vars.gUVOffsetArr1 = Vector4.Zero;
        }

        public override void SetShader(ID3D12GraphicsCommandList commandList)
        {
            //PSO selection happens in SetInputLayout (D3D12 bakes shader+layout+state
            //together); nothing stage-specific to bind here beyond that.
        }

        public override bool SetInputLayout(ID3D12GraphicsCommandList commandList, VertexType type)
        {
            if (type != VertexType.DefaultEx) return false;
            commandList.SetPipelineState(pso);
            return true;
        }

        public override void SetSceneVars(ID3D12GraphicsCommandList commandList, Camera camera, Shadowmap shadowmap, ShaderGlobalLights lights)
        {
            CloudsLocalVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(0), CloudsLocalVars.GpuVirtualAddress);
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.PsCbv(0), CloudsLocalVars.GpuVirtualAddress);

            VSSceneVars.Vars.ViewProj = Matrix.Transpose(camera.ViewProjMatrix);
            VSSceneVars.Vars.ViewInv = Matrix.Transpose(camera.ViewInvMatrix);
            VSSceneVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(1), VSSceneVars.GpuVirtualAddress);

            PSSceneVars.Vars.LightDirection = new Vector4(lights.Params.LightDir, 0.0f);
            PSSceneVars.Vars.EnableHDR = EnableHDR ? 1u : 0u;
            PSSceneVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.PsCbv(1), PSSceneVars.GpuVirtualAddress);
        }

        public override void SetEntityVars(ID3D12GraphicsCommandList commandList, ref RenderableInst rend)
        {
            VSEntityVars.Vars.CamRel = new Vector4(rend.CamRel, 0.0f);
            VSEntityVars.Vars.Orientation = rend.Orientation;
            VSEntityVars.Vars.Scale = new Vector4(rend.Scale, 1.0f);
            VSEntityVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(2), VSEntityVars.GpuVirtualAddress);
        }

        public override void SetModelVars(ID3D12GraphicsCommandList commandList, RenderableModel model)
        {
            //currently not used.. (matches original D3D11 CloudsShader, which also
            //leaves VSModelVars/register b3 unbound)
        }

        public override void SetGeomVars(ID3D12GraphicsCommandList commandList, RenderableGeometry geom)
        {
            RenderableTexture12 densitySampler = null, normalSampler = null, detailDensitySampler = null,
                detailNormalSampler = null, detailDensity2Sampler = null, detailNormal2Sampler = null,
                depthMapTexSampler = null;

            if ((geom.RenderableTextures12 != null) && (geom.RenderableTextures12.Length > 0))
            {
                for (int i = 0; i < geom.RenderableTextures12.Length; i++)
                {
                    var itex = geom.RenderableTextures12[i];
                    var ihash = geom.TextureParamHashes[i];
                    if (itex == null) continue;
                    switch (ihash)
                    {
                        case ShaderParamNames.DensitySampler: densitySampler = itex; break;
                        case ShaderParamNames.normalSampler: normalSampler = itex; break;
                        case ShaderParamNames.DetailDensitySampler: detailDensitySampler = itex; break;
                        case ShaderParamNames.DetailNormalSampler: detailNormalSampler = itex; break;
                        case ShaderParamNames.DetailDensity2Sampler: detailDensity2Sampler = itex; break;
                        case ShaderParamNames.DetailNormal2Sampler: detailNormal2Sampler = itex; break;
                        case ShaderParamNames.DepthMapTexSampler: depthMapTexSampler = itex; break;
                    }
                }
            }

            BindTextureTable(commandList, densitySampler, normalSampler, detailDensitySampler,
                detailNormalSampler, detailDensity2Sampler, detailNormal2Sampler, depthMapTexSampler);
        }

        /// <summary>
        /// Copies the active textures' persistent SRV descriptors into one fresh
        /// ring block's PS t0-t6 sub-range, matching the original D3D11
        /// SetPSResource slot numbers 0-6.
        /// </summary>
        private void BindTextureTable(ID3D12GraphicsCommandList commandList,
            RenderableTexture12 density, RenderableTexture12 normal, RenderableTexture12 detailDensity,
            RenderableTexture12 detailNormal, RenderableTexture12 detailDensity2, RenderableTexture12 detailNormal2,
            RenderableTexture12 depthMap)
        {
            int block = D3D12Core.AllocateTextureTableBlock();

            void CopyPs(int reg, RenderableTexture12 tex)
            {
                var dst = D3D12Core.GetPsTextureTableCpuHandle(block);
                dst.Ptr += (nuint)(reg * D3D12Core.SrvDescriptorSize);
                D3D12Core.CopyTextureSrvOrDefault(dst, tex);
            }

            //every declared table slot must be written every draw -- even ones
            //with no real texture bound here -- or it's left as whatever the
            //physical ring slot last held (see CopyTextureSrvOrDefault).
            for (int i = 0; i < RootSignatures.PsSrvTableCount; i++) CopyPs(i, null);

            CopyPs(0, density);
            CopyPs(1, normal);
            CopyPs(2, detailDensity);
            CopyPs(3, detailNormal);
            CopyPs(4, detailDensity2);
            CopyPs(5, detailNormal2);
            CopyPs(6, depthMap);

            commandList.SetGraphicsRootDescriptorTable((uint)RootSignatures.ParamPsSrvTable, D3D12Core.GetPsTextureTableGpuHandle(block));
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;

            pso.Dispose();

            CloudsLocalVars.Dispose();
            VSSceneVars.Dispose();
            VSEntityVars.Dispose();
            VSModelVars.Dispose();
            PSSceneVars.Dispose();
        }
    }
}
