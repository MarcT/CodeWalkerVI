using System;
using SharpDX;
using CodeWalker.GameFiles;
using CodeWalker.World;
using Vortice.Direct3D;
using Vortice.Direct3D12;

namespace CodeWalker.Rendering
{
    /// <summary>
    /// D3D12 counterpart of BoundsShader.cs. Ports the CB/PSO plumbing for both
    /// draw modes; DrawSphere (no vertex/index buffer -- SV_VertexID-generated
    /// geometry) is fully ported, but DrawBox needs UnitCube's own VB/IB, which
    /// hasn't been ported to D3D12 yet (no UnitCube12) -- stubbed with a comment,
    /// deferred to Phase 4 alongside the rest of the collision-bound debug-draw path.
    /// </summary>
    public class BoundsShader12 : Shader12, IDisposable
    {
        bool disposed = false;

        BoundsShaderMode mode = BoundsShaderMode.Sphere;

        byte[] spherevsBytes, boxvsBytes, psBytes;
        ID3D12PipelineState spherePso, boxPso;

        GpuVarsBuffer12<BoundingSphereVSSceneVars> VSSphereSceneVars;
        GpuVarsBuffer12<BoundingSphereVSSphereVars> VSSphereVars;
        GpuVarsBuffer12<BoundingBoxVSSceneVars> VSBoxSceneVars;
        GpuVarsBuffer12<BoundingBoxVSBoxVars> VSBoxVars;
        GpuVarsBuffer12<BoundsPSColourVars> PSColourVars;

        int SegmentCount = 64;
        int VertexCount = 65;

        public BoundsShader12()
        {
            spherevsBytes = PathUtil.ReadAllBytes("Shaders\\BoundingSphereVS.cso");
            boxvsBytes = PathUtil.ReadAllBytes("Shaders\\BoundingBoxVS.cso");
            psBytes = PathUtil.ReadAllBytes("Shaders\\BoundsPS.cso");

            VSSphereSceneVars = new GpuVarsBuffer12<BoundingSphereVSSceneVars>();
            VSSphereVars = new GpuVarsBuffer12<BoundingSphereVSSphereVars>();
            VSBoxSceneVars = new GpuVarsBuffer12<BoundingBoxVSSceneVars>();
            VSBoxVars = new GpuVarsBuffer12<BoundingBoxVSBoxVars>();
            PSColourVars = new GpuVarsBuffer12<BoundsPSColourVars>();

            //sphere: no vertex buffer at all, VS generates geometry from SV_VertexID.
            var emptyLayout = new InputLayoutDescription(Array.Empty<InputElementDescription>());
            spherePso = PipelineStates12.CreatePso(
                RootSignatures.Shared, spherevsBytes, psBytes, emptyLayout,
                PipelineStates12.RasterizerSolid, PipelineStates12.BlendDefault, PipelineStates12.DepthEnabled,
                topology: PrimitiveTopologyType.Line);

            //box: matches UnitCube's non-normals layout (single POSITION, R32G32B32A32_Float).
            var boxLayout = new InputLayoutDescription(new[]
            {
                new InputElementDescription("POSITION", 0, Vortice.DXGI.Format.R32G32B32A32_Float, 0, 0),
            });
            boxPso = PipelineStates12.CreatePso(
                RootSignatures.Shared, boxvsBytes, psBytes, boxLayout,
                PipelineStates12.RasterizerSolid, PipelineStates12.BlendDefault, PipelineStates12.DepthEnabled,
                topology: PrimitiveTopologyType.Line);
        }

        public void SetMode(BoundsShaderMode m)
        {
            mode = m;
        }

        public override void SetShader(ID3D12GraphicsCommandList commandList)
        {
            //PSO selection happens in SetInputLayout, matching BasicShader12's pattern.
        }

        public override bool SetInputLayout(ID3D12GraphicsCommandList commandList, VertexType type)
        {
            commandList.SetPipelineState(mode == BoundsShaderMode.Box ? boxPso : spherePso);
            return true;
        }

        public override void SetSceneVars(ID3D12GraphicsCommandList commandList, Camera camera, Shadowmap shadowmap, ShaderGlobalLights lights)
        {
            switch (mode)
            {
                default:
                case BoundsShaderMode.Sphere:
                    VSSphereSceneVars.Vars.ViewProj = Matrix.Transpose(camera.ViewProjMatrix);
                    VSSphereSceneVars.Vars.ViewInv = Matrix.Transpose(camera.ViewInvMatrix);
                    VSSphereSceneVars.Vars.SegmentCount = (float)SegmentCount;
                    VSSphereSceneVars.Vars.VertexCount = (float)VertexCount;
                    VSSphereSceneVars.Update();
                    commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(0), VSSphereSceneVars.GpuVirtualAddress);
                    break;
                case BoundsShaderMode.Box:
                    VSBoxSceneVars.Vars.ViewProj = Matrix.Transpose(camera.ViewProjMatrix);
                    VSBoxSceneVars.Update();
                    commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(0), VSBoxSceneVars.GpuVirtualAddress);
                    break;
            }
        }

        public void SetSphereVars(ID3D12GraphicsCommandList commandList, Vector3 center, float radius)
        {
            VSSphereVars.Vars.Center = center;
            VSSphereVars.Vars.Radius = radius;
            VSSphereVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(1), VSSphereVars.GpuVirtualAddress);
        }

        public void SetBoxVars(ID3D12GraphicsCommandList commandList, Vector3 camrel, Vector3 bbmin, Vector3 bbmax, Quaternion orientation, Vector3 scale)
        {
            VSBoxVars.Vars.Orientation = orientation;
            VSBoxVars.Vars.BBMin = new Vector4(bbmin, 0.0f);
            VSBoxVars.Vars.BBRng = new Vector4(bbmax - bbmin, 0.0f);
            VSBoxVars.Vars.CamRel = camrel;
            VSBoxVars.Vars.Scale = scale;
            VSBoxVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(1), VSBoxVars.GpuVirtualAddress);
        }

        public void SetColourVars(ID3D12GraphicsCommandList commandList, Vector4 colour)
        {
            PSColourVars.Vars.Colour = colour;
            PSColourVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.PsCbv(0), PSColourVars.GpuVirtualAddress);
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

        public void DrawSphere(ID3D12GraphicsCommandList commandList)
        {
            commandList.IASetPrimitiveTopology(PrimitiveTopology.LineStrip);
            commandList.DrawInstanced((uint)VertexCount, 1, 0, 0);
        }

        public void DrawBox(ID3D12GraphicsCommandList commandList)
        {
            //needs UnitCube12 (vertex/index buffer), not ported yet -- Phase 4.
            throw new NotImplementedException("BoundsShader12.DrawBox needs UnitCube12, not ported yet.");
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;

            VSSphereSceneVars.Dispose();
            VSSphereVars.Dispose();
            VSBoxSceneVars.Dispose();
            VSBoxVars.Dispose();
            PSColourVars.Dispose();

            spherePso.Dispose();
            boxPso.Dispose();
        }
    }
}
