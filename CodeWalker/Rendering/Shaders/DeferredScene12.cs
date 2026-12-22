using System;
using System.Collections.Generic;
using SharpDX;
using CodeWalker.World;
using Vortice.Direct3D12;

namespace CodeWalker.Rendering
{
    /// <summary>
    /// D3D12 counterpart of DeferredScene.cs. DeferredLightVSVars/PSVars/InstVars
    /// and DeferredSSAAPSVars are pure data (defined in DeferredScene.cs) and
    /// reused as-is -- not redeclared here.
    ///
    /// DeferredScene is a coordinator, not a per-object Shader12 -- it doesn't
    /// extend Shader12, same as the D3D11 original doesn't extend Shader.
    ///
    /// Ported fully: directional-light fullscreen pass (DirLightVS/PS, uses
    /// UnitQuad12 -- self-contained, same geometry SkydomeShader12 already
    /// ported) and the SSAA final pass (PPFinalPassVS/PPSSAAPS, also UnitQuad12).
    ///
    /// Stubbed: the GBuffers/SceneColour render targets are GpuMultiTexture/
    /// GpuTexture (D3D11-typed render-target wrappers), not ported -- there is
    /// no D3D12 deferred render-target pipeline yet (Phase 4). So instead of
    /// reading GBuffers.DepthSRV/.SRVs directly, BindGBuffers below takes the
    /// G-buffer SRV CpuDescriptorHandles as explicit parameters for the caller
    /// to supply once that pipeline exists. Clear/ClearDepth/SetGBuffers/
    /// SetSceneColour/OnWindowResize/DisposeBuffers are all dropped entirely
    /// for the same reason.
    ///
    /// The LodLights (UnitSphere/LightCone/UnitCapsule shapes, instanced via
    /// RenderableLODLights' structured point/spot/caps buffers) and per-entity
    /// RenderableLightInst passes are stubbed: their shapes (UnitSphere12/
    /// LightCone12/UnitCapsule12) and their Renderable.cs source types
    /// (RenderableLODLights/RenderableLightInst) aren't ported. Their VS/PS
    /// bytecode is still loaded here (so the file list + CB registers are
    /// established) but no PSO is built for them since their vertex layout
    /// comes from those unported shape classes.
    /// </summary>
    public class DeferredScene12 : IDisposable
    {
        bool disposed = false;

        ID3D12PipelineState dirLightPso;
        ID3D12PipelineState finalSsaaPso;

        byte[] lodLightVsBytes, lodLightPsBytes, lodLightMsPsBytes;
        byte[] lightVsBytes, lightPsBytes, lightMsPsBytes;

        GpuVarsBuffer12<DeferredLightVSVars> LightVSVars;
        GpuVarsBuffer12<DeferredLightPSVars> LightPSVars;
        GpuVarsBuffer12<DeferredLightInstVars> LightInstVars;
        GpuVarsBuffer12<DeferredSSAAPSVars> SSAAPSVars;

        UnitQuad12 lightQuad;

        public int SSAASampleCount = 1;
        public int MSAASampleCount = 4;

        public DeferredScene12()
        {
            byte[] bDirLightVS = PathUtil.ReadAllBytes("Shaders\\DirLightVS.cso");
            byte[] bDirLightPS = PathUtil.ReadAllBytes("Shaders\\DirLightPS.cso");
            byte[] bFinalVS = PathUtil.ReadAllBytes("Shaders\\PPFinalPassVS.cso");
            byte[] bSSAAPS = PathUtil.ReadAllBytes("Shaders\\PPSSAAPS.cso");

            lodLightVsBytes = PathUtil.ReadAllBytes("Shaders\\LodLightsVS.cso");
            lodLightPsBytes = PathUtil.ReadAllBytes("Shaders\\LodLightsPS.cso");
            lodLightMsPsBytes = PathUtil.ReadAllBytes("Shaders\\LodLightsPS_MS.cso");
            lightVsBytes = PathUtil.ReadAllBytes("Shaders\\LightVS.cso");
            lightPsBytes = PathUtil.ReadAllBytes("Shaders\\LightPS.cso");
            lightMsPsBytes = PathUtil.ReadAllBytes("Shaders\\LightPS_MS.cso");
            //DirLightPS_MS not used -- a single DirLightPso below always targets
            //a non-MSAA scene colour target, matching the forward (non-deferred-MSAA)
            //path; revisit once the real G-buffer/MSAA render-target pipeline exists.

            LightVSVars = new GpuVarsBuffer12<DeferredLightVSVars>();
            LightPSVars = new GpuVarsBuffer12<DeferredLightPSVars>();
            LightInstVars = new GpuVarsBuffer12<DeferredLightInstVars>();
            SSAAPSVars = new GpuVarsBuffer12<DeferredSSAAPSVars>();

            lightQuad = new UnitQuad12(true);

            var quadLayout = new InputLayoutDescription(lightQuad.GetLayout());

            dirLightPso = PipelineStates12.CreatePso(RootSignatures.Shared, bDirLightVS, bDirLightPS, quadLayout,
                PipelineStates12.RasterizerSolid, PipelineStates12.BlendDefault, PipelineStates12.DepthEnabled);

            finalSsaaPso = PipelineStates12.CreatePso(RootSignatures.Shared, bFinalVS, bSSAAPS, quadLayout,
                PipelineStates12.RasterizerSolid, PipelineStates12.BlendDefault, PipelineStates12.DepthEnabled);
        }

        /// <summary>
        /// Full-screen directional light pass (sun/moon). depthSrv/gbufferSrvs
        /// must be supplied by the caller -- GBuffers (GpuMultiTexture) isn't
        /// ported, so there's no real G-buffer source yet.
        /// </summary>
        public void RenderDirLight(ID3D12GraphicsCommandList commandList, Camera camera, Shadowmap globalShadows, ShaderGlobalLights globalLights,
            CpuDescriptorHandle depthSrv, CpuDescriptorHandle[] gbufferSrvs)
        {
            commandList.SetPipelineState(dirLightPso);

            LightVSVars.Vars.ViewProj = Matrix.Identity;
            LightVSVars.Vars.CameraPos = Vector4.Zero;
            LightVSVars.Vars.LightType = 0;
            LightVSVars.Vars.IsLOD = 0;
            LightVSVars.Vars.Pad0 = 0;
            LightVSVars.Vars.Pad1 = 0;
            LightVSVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(0), LightVSVars.GpuVirtualAddress);

            LightPSVars.Vars.GlobalLights = globalLights.Params;
            LightPSVars.Vars.ViewProjInv = Matrix.Transpose(camera.ViewProjInvMatrix);
            LightPSVars.Vars.CameraPos = Vector4.Zero;
            LightPSVars.Vars.EnableShadows = (globalShadows != null) ? 1u : 0u;
            LightPSVars.Vars.RenderMode = 0;
            LightPSVars.Vars.RenderModeIndex = 1;
            LightPSVars.Vars.RenderSamplerCoord = 0;
            LightPSVars.Vars.LightType = 0;
            LightPSVars.Vars.IsLOD = 0;
            LightPSVars.Vars.SampleCount = (uint)MSAASampleCount;
            LightPSVars.Vars.SampleMult = 1.0f / MSAASampleCount;
            LightPSVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.PsCbv(0), LightPSVars.GpuVirtualAddress);

            BindGBuffers(commandList, depthSrv, gbufferSrvs);

            //globalShadows.SetFinalRenderResources(...) -- Shadowmap has no D3D12
            //port/texture-table-slot wiring yet, dropped here (Phase 4).

            lightQuad.Draw(commandList);
        }

        /// <summary>Copies the depth SRV to PS t0 and up to 4 G-buffer SRVs to PS t2-t5, matching the original's register layout.</summary>
        public void BindGBuffers(ID3D12GraphicsCommandList commandList, CpuDescriptorHandle depthSrv, CpuDescriptorHandle[] gbufferSrvs)
        {
            int block = D3D12Core.AllocateTextureTableBlock();
            var psBase = D3D12Core.GetPsTextureTableCpuHandle(block);
            uint handleInc = D3D12Core.Device.GetDescriptorHandleIncrementSize(DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView);

            //every declared table slot must be written every draw -- even ones
            //with no real texture bound here -- or it's left as whatever the
            //physical ring slot last held (see D3D12Core.CopyTextureSrvOrDefault).
            for (int i = 0; i < RootSignatures.PsSrvTableCount; i++)
            {
                var dst = psBase; dst.Ptr += (nuint)(i * handleInc);
                D3D12Core.Device.CopyDescriptorsSimple(1, dst, D3D12Core.NullSrvCpuHandle, DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView);
            }

            D3D12Core.Device.CopyDescriptorsSimple(1, psBase, depthSrv, DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView);
            if (gbufferSrvs != null)
            {
                for (int i = 0; i < gbufferSrvs.Length && i < 4; i++)
                {
                    var dst = psBase;
                    dst.Ptr += (nuint)((2 + i) * handleInc);
                    D3D12Core.Device.CopyDescriptorsSimple(1, dst, gbufferSrvs[i], DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView);
                }
            }
            commandList.SetGraphicsRootDescriptorTable((uint)RootSignatures.ParamPsSrvTable, D3D12Core.GetPsTextureTableGpuHandle(block));
        }

        //RenderLights(lodlights) and RenderLights(RenderableLightInst) from the
        //original are not ported: they need UnitSphere12/LightCone12/
        //UnitCapsule12 (unported light-shape geometry) and RenderableLODLights/
        //RenderableLightInst (unported Renderable.cs types) for their instance
        //data. lodLight*/light* VS/PS bytecode is loaded above so the CB
        //register layout (VS b0/b1, PS b0/b2) is established, but no PSO is
        //built since the vertex layout depends on those unported shapes.

        public void SSAAPass(ID3D12GraphicsCommandList commandList, CpuDescriptorHandle sceneColourSrv)
        {
            commandList.SetPipelineState(finalSsaaPso);

            int block = D3D12Core.AllocateTextureTableBlock();
            var psBase = D3D12Core.GetPsTextureTableCpuHandle(block);
            uint handleInc = D3D12Core.Device.GetDescriptorHandleIncrementSize(DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView);
            //every declared table slot must be written every draw -- see
            //BindGBuffers' matching comment.
            for (int i = 1; i < RootSignatures.PsSrvTableCount; i++)
            {
                var d = psBase; d.Ptr += (nuint)(i * handleInc);
                D3D12Core.Device.CopyDescriptorsSimple(1, d, D3D12Core.NullSrvCpuHandle, DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView);
            }
            D3D12Core.Device.CopyDescriptorsSimple(1, psBase, sceneColourSrv, DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView);
            commandList.SetGraphicsRootDescriptorTable((uint)RootSignatures.ParamPsSrvTable, D3D12Core.GetPsTextureTableGpuHandle(block));

            SSAAPSVars.Vars.SampleCount = (uint)SSAASampleCount;
            SSAAPSVars.Vars.SampleMult = 1.0f / (SSAASampleCount * SSAASampleCount);
            SSAAPSVars.Vars.TexelSizeX = 0; //Width/Height come from GBuffers/SceneColour sizing, not ported -- caller must set via a future overload once that pipeline exists.
            SSAAPSVars.Vars.TexelSizeY = 0;
            SSAAPSVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.PsCbv(0), SSAAPSVars.GpuVirtualAddress);

            lightQuad.Draw(commandList);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;

            dirLightPso?.Dispose();
            finalSsaaPso?.Dispose();

            lightQuad?.Dispose();

            LightVSVars?.Dispose();
            LightPSVars?.Dispose();
            LightInstVars?.Dispose();
            SSAAPSVars?.Dispose();
        }
    }
}
