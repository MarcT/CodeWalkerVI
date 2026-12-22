using System;
using SharpDX;
using CodeWalker.GameFiles;
using CodeWalker.World;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace CodeWalker.Rendering
{
    /// <summary>
    /// D3D12 counterpart of MarkerShader.cs. Simplifications vs the D3D11
    /// version (same spirit as BasicShader12's documented ones, all deferred
    /// to Phase 4):
    ///  - the original's clamp/border-transparent PS sampler isn't among
    ///    RootSignatures.cs's static samplers (anisotropic-wrap/point-wrap/
    ///    comparison only) -- PS s0 (anisotropic-wrap) is used instead, so
    ///    marker icon edges sample wrap instead of clamp-to-transparent
    ///    until a clamp-with-border static sampler is added.
    ///  - raster/blend/depth state is always PipelineStates12's default
    ///    preset (solid/default-blend/depth-enabled), not switched per draw.
    /// </summary>
    public class MarkerShader12 : Shader12, IDisposable
    {
        bool disposed = false;

        ID3D12PipelineState pso;

        GpuVarsBuffer12<MarkerShaderVSSceneVars> VSSceneVars;
        GpuVarsBuffer12<MarkerShaderVSMarkerVars> VSMarkerVars;

        public MarkerShader12()
        {
            byte[] vsbytes = PathUtil.ReadAllBytes("Shaders\\MarkerVS.cso");
            byte[] psbytes = PathUtil.ReadAllBytes("Shaders\\MarkerPS.cso");

            VSSceneVars = new GpuVarsBuffer12<MarkerShaderVSSceneVars>();
            VSMarkerVars = new GpuVarsBuffer12<MarkerShaderVSMarkerVars>();

            var layout = new InputLayoutDescription(new[]
            {
                new InputElementDescription("POSITION", 0, Format.R32G32B32A32_Float, 0, 0),
                new InputElementDescription("TEXCOORD", 0, Format.R32G32_Float, 16, 0),
            });

            pso = PipelineStates12.CreatePso(
                RootSignatures.Shared, vsbytes, psbytes, layout,
                PipelineStates12.RasterizerSolid, PipelineStates12.BlendDefault, PipelineStates12.DepthEnabled);
        }

        public override void SetShader(ID3D12GraphicsCommandList commandList)
        {
            //PSO selection happens in SetInputLayout (D3D12 bakes shader+layout+state together).
        }

        public override bool SetInputLayout(ID3D12GraphicsCommandList commandList, VertexType type)
        {
            //markers always use the one fixed custom layout, regardless of the geometry's own VertexType.
            commandList.SetPipelineState(pso);
            return true;
        }

        public override void SetSceneVars(ID3D12GraphicsCommandList commandList, Camera camera, Shadowmap shadowmap, ShaderGlobalLights lights)
        {
            VSSceneVars.Vars.ViewProj = Matrix.Transpose(camera.ViewProjMatrix);
            VSSceneVars.Vars.ViewInv = Matrix.Transpose(camera.ViewInvMatrix);
            VSSceneVars.Vars.ScreenScale = new Vector4(0.5f / camera.Width, 0.5f / camera.Height, camera.Width, camera.Height);
            VSSceneVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(0), VSSceneVars.GpuVirtualAddress);
        }

        public void SetMarkerVars(ID3D12GraphicsCommandList commandList, Vector3 camrel, Vector2 size, Vector2 offset)
        {
            VSMarkerVars.Vars.CamRel = new Vector4(camrel, 0.0f);
            VSMarkerVars.Vars.Size = size;
            VSMarkerVars.Vars.Offset = offset;
            VSMarkerVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(1), VSMarkerVars.GpuVirtualAddress);
        }

        public void SetTexture(ID3D12GraphicsCommandList commandList, RenderableTexture12 tex)
        {
            int block = D3D12Core.AllocateTextureTableBlock();
            var psBase = D3D12Core.GetPsTextureTableCpuHandle(block);
            //every declared table slot must be written every draw -- even ones
            //with no real texture bound here -- or it's left as whatever the
            //physical ring slot last held (see CopyTextureSrvOrDefault).
            for (int i = 0; i < RootSignatures.PsSrvTableCount; i++)
            {
                var dst = psBase; dst.Ptr += (nuint)(i * D3D12Core.SrvDescriptorSize);
                D3D12Core.CopyTextureSrvOrDefault(dst, (i == 0) ? tex : null);
            }
            commandList.SetGraphicsRootDescriptorTable((uint)RootSignatures.ParamPsSrvTable, D3D12Core.GetPsTextureTableGpuHandle(block));
        }

        public override void SetEntityVars(ID3D12GraphicsCommandList commandList, ref RenderableInst rend)
        {
            //don't use this one
        }
        public override void SetModelVars(ID3D12GraphicsCommandList commandList, RenderableModel model)
        {
            //don't use this
        }
        public override void SetGeomVars(ID3D12GraphicsCommandList commandList, RenderableGeometry geom)
        {
            //don't use this
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;

            pso.Dispose();
            VSSceneVars.Dispose();
            VSMarkerVars.Dispose();
        }
    }
}
