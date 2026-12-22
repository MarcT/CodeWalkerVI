using System;
using SharpDX;
using CodeWalker.GameFiles;
using CodeWalker.World;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace CodeWalker.Rendering
{
    /// <summary>
    /// D3D12 counterpart of DistantLightsShader.cs. Same deliberate
    /// simplifications as BasicShader12 (single default PSO state preset,
    /// no raster/blend/depth combinatorics -- the original uses additive
    /// blend + depth-write-disabled for this pass via ShaderManager, which
    /// isn't wired up yet).
    ///
    /// RenderBatch (the actual draw call) is stubbed: it depends on
    /// RenderableDistantLODLights/UnitQuad, neither ported yet (Renderable.cs
    /// is still D3D11-only). PS t0's custom clamp/linear/transparent-border
    /// sampler has no equivalent among RootSignatures.cs's static samplers
    /// (closest is PS s0, anisotropic-wrap) -- texture binding is stubbed
    /// alongside RenderBatch for the same reason, not separately resolvable.
    /// </summary>
    //DistantLightsShaderVSSceneVars is defined in DistantLightsShader.cs (pure data,
    //no D3D11 types) and reused here as-is.

    public class DistantLightsShader12 : Shader12, IDisposable
    {
        bool disposed = false;

        ID3D12PipelineState pso;
        GpuVarsBuffer12<DistantLightsShaderVSSceneVars> VSSceneVars;

        public DistantLightsShader12()
        {
            byte[] vsBytes = PathUtil.ReadAllBytes("Shaders\\DistantLightsVS.cso");
            byte[] psBytes = PathUtil.ReadAllBytes("Shaders\\DistantLightsPS.cso");

            //custom quad layout, not one of VertexTypeGTAV12's GTA vertex types --
            //position is a float4, not float3, matching the original's manual InputLayout.
            var layout = new InputLayoutDescription(new[]
            {
                new InputElementDescription("POSITION", 0, Format.R32G32B32A32_Float, 0, 0),
                new InputElementDescription("TEXCOORD", 0, Format.R32G32_Float, 16, 0),
            });

            //ShaderManager.cs's RenderQueued always draws distant LOD lights with
            //rsSolidDblSided/bsAdd/dsDisableWrite (additive blending, no depth write) --
            //matching that here rather than the solid/default/enabled default.
            pso = PipelineStates12.CreatePso(
                RootSignatures.Shared, vsBytes, psBytes, layout,
                PipelineStates12.RasterizerSolidDblSided, PipelineStates12.BlendAdd, PipelineStates12.DepthDisableWrite);

            VSSceneVars = new GpuVarsBuffer12<DistantLightsShaderVSSceneVars>();
        }

        public override void SetShader(ID3D12GraphicsCommandList commandList)
        {
            commandList.SetPipelineState(pso);
        }
        public override bool SetInputLayout(ID3D12GraphicsCommandList commandList, VertexType type)
        {
            return true; //single fixed layout, already baked into the one PSO
        }
        public override void SetSceneVars(ID3D12GraphicsCommandList commandList, Camera camera, Shadowmap shadowmap, ShaderGlobalLights lights)
        {
            VSSceneVars.Vars.ViewProj = Matrix.Transpose(camera.ViewProjMatrix);
            VSSceneVars.Vars.ViewInv = Matrix.Transpose(camera.ViewInvMatrix);
            VSSceneVars.Vars.CamPos = camera.Position;
            VSSceneVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(0), VSSceneVars.GpuVirtualAddress);
        }
        public override void SetEntityVars(ID3D12GraphicsCommandList commandList, ref RenderableInst rend) { }
        public override void SetModelVars(ID3D12GraphicsCommandList commandList, RenderableModel model) { }
        public override void SetGeomVars(ID3D12GraphicsCommandList commandList, RenderableGeometry geom) { }

        /// <summary>
        /// Not yet functional -- depends on RenderableDistantLODLights.InstanceBuffer
        /// (VS t0 structured-buffer SRV) and .Texture/UnitQuad, none ported from
        /// Renderable.cs yet. Revisit once Phase 4 ports those.
        /// </summary>
        public void RenderBatch(ID3D12GraphicsCommandList commandList, object lights)
        {
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;

            VSSceneVars.Dispose();
            pso.Dispose();
        }
    }
}
