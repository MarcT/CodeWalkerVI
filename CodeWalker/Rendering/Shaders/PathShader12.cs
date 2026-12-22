using System;
using System.Collections.Generic;
using SharpDX;
using CodeWalker.GameFiles;
using CodeWalker.World;
using Vortice.Direct3D12;

namespace CodeWalker.Rendering
{
    /// <summary>
    /// D3D12 counterpart of PathShader.cs. Known, deliberate simplifications:
    ///  - PSO combinatorics (raster/blend/depth, per-topology variants) are
    ///    deferred to Phase 4, same as BasicShader12 -- one default PSO only.
    ///  - RenderBatches (box/triangle/line drawing from RenderablePathBatch)
    ///    is stubbed: RenderablePathBatch is still D3D11-typed (SharpDX
    ///    Buffer/VertexBufferBinding, GpuSBuffer&lt;Vector4&gt;) and hasn't been
    ///    ported, and its box-drawing path also depends on UnitCube, not
    ///    ported either -- both are Phase 4 territory (Renderer.cs wiring).
    ///  - RenderTriangles/RenderLines (the dynamic-vertex selection-poly path)
    ///    are stubbed: the original binds its vertex buffer as a VS
    ///    StructuredBuffer SRV via GpuCBuffer&lt;T&gt;.SetVSResource(context, 0),
    ///    but RootSignatures.cs's shared signature has no root-SRV param for
    ///    raw structured buffers (only the two Texture2D descriptor tables) --
    ///    needs a root signature change to support, not just a per-file port.
    /// Only the shader's own CB/PSO plumbing (SetShader/SetInputLayout/
    /// SetSceneVars) is fully ported here, since that's this file's actual job;
    /// SetEntityVars/SetModelVars/SetGeomVars are no-ops in the original too.
    /// </summary>
    public class PathShader12 : Shader12, IDisposable
    {
        bool disposed = false;

        byte[] vsBytes;
        byte[] psBytes;
        byte[] boxVsBytes;
        byte[] boxPsBytes;
        byte[] dynVsBytes;

        ID3D12PipelineState pso;

        GpuVarsBuffer12<PathShaderVSSceneVars> VSSceneVars;

        bool UseDynamicVerts = false;
        GpuCBuffer12<VertexTypePC> vertices; //for selection polys/lines -- not yet wired, see class doc comment

        public PathShader12()
        {
            boxVsBytes = PathUtil.ReadAllBytes("Shaders\\PathBoxVS.cso");
            boxPsBytes = PathUtil.ReadAllBytes("Shaders\\PathBoxPS.cso");
            dynVsBytes = PathUtil.ReadAllBytes("Shaders\\PathDynVS.cso");
            vsBytes = PathUtil.ReadAllBytes("Shaders\\PathVS.cso");
            psBytes = PathUtil.ReadAllBytes("Shaders\\PathPS.cso");

            VSSceneVars = new GpuVarsBuffer12<PathShaderVSSceneVars>();

            vertices = new GpuCBuffer12<VertexTypePC>(1000); //should be more than needed, mirrors original

            var layout = new InputLayoutDescription(VertexTypeGTAV12.GetLayout(VertexType.PC));
            pso = PipelineStates12.CreatePso(
                RootSignatures.Shared, vsBytes, psBytes, layout,
                PipelineStates12.RasterizerSolid, PipelineStates12.BlendDefault, PipelineStates12.DepthEnabled);
        }

        public override void SetShader(ID3D12GraphicsCommandList commandList)
        {
            commandList.SetPipelineState(pso);
        }

        public override bool SetInputLayout(ID3D12GraphicsCommandList commandList, VertexType type)
        {
            //input layout is baked into the PSO; nothing dynamic to set here.
            return true;
        }

        public override void SetSceneVars(ID3D12GraphicsCommandList commandList, Camera camera, Shadowmap shadowmap, ShaderGlobalLights lights)
        {
            VSSceneVars.Vars.ViewProj = Matrix.Transpose(camera.ViewProjMatrix);
            VSSceneVars.Vars.CameraPos = new Vector4(camera.Position, 0.0f);
            VSSceneVars.Vars.LightColour = new Vector4(1.0f, 1.0f, 1.0f, lights.HdrIntensity * 2.0f);
            VSSceneVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(0), VSSceneVars.GpuVirtualAddress);
        }

        public override void SetEntityVars(ID3D12GraphicsCommandList commandList, ref RenderableInst rend)
        {
            //don't use this one -- matches original
        }
        public override void SetModelVars(ID3D12GraphicsCommandList commandList, RenderableModel model)
        {
            //don't use this -- matches original
        }
        public override void SetGeomVars(ID3D12GraphicsCommandList commandList, RenderableGeometry geom)
        {
            //don't use this -- matches original
        }

        public void RenderBatches(ID3D12GraphicsCommandList commandList, List<RenderablePathBatch> batches, Camera camera, ShaderGlobalLights lights)
        {
            //stubbed -- RenderablePathBatch (VB/IB, node SRV) and UnitCube are still
            //D3D11-typed and not ported; see class doc comment.
        }

        public void RenderTriangles(ID3D12GraphicsCommandList commandList, List<VertexTypePC> verts, Camera camera, ShaderGlobalLights lights)
        {
            //stubbed -- needs a root-SRV slot for GpuCBuffer12<T> structured-buffer
            //binding that RootSignatures.cs doesn't have yet; see class doc comment.
        }

        public void RenderLines(ID3D12GraphicsCommandList commandList, List<VertexTypePC> verts, Camera camera, ShaderGlobalLights lights)
        {
            //stubbed -- same reason as RenderTriangles.
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;

            VSSceneVars.Dispose();
            vertices.Dispose();
            pso.Dispose();
        }
    }
}
