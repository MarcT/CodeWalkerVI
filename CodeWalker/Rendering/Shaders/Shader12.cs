using System;
using System.Collections.Generic;
using Vortice.Direct3D12;
using CodeWalker.GameFiles;
using CodeWalker.World;

namespace CodeWalker.Rendering
{
    /// <summary>Mirrors ShaderManager.cs's bsDefault/bsAlpha/bsAdd blend-state pool (no D3D11 enum existed for these -- RasterizerMode/DepthStencilMode already did, in ShaderManager.cs).</summary>
    public enum BlendMode12
    {
        Default = 1,
        Alpha = 2,
        Add = 3,
    }

    /// <summary>
    /// D3D12 counterpart of Shader.cs. UnbindResources has no D3D12 equivalent
    /// (meaningless under the descriptor-table/root-descriptor binding model)
    /// and is dropped rather than ported, per the migration plan.
    ///
    /// D3D12 bakes raster/blend/depth state into the PSO rather than setting it
    /// on the context per draw call, unlike D3D11's ShaderManager which swapped
    /// rsSolid/rsWireframe/bsDefault/bsAlpha/bsAdd/dsEnabled/dsDisable* per pass.
    /// ShaderManager12 reproduces that per-pass switching by setting
    /// RasterMode/BlendMode/DepthMode on a shader BEFORE calling SetInputLayout,
    /// which looks up (or lazily builds) the PSO variant for that
    /// (VertexType, RasterMode, BlendMode, DepthMode) combination via
    /// GetOrCreatePso. The real combinatorics are bounded -- ShaderManager.cs's
    /// RenderQueued only ever uses a handful of combos per shader, not a full
    /// cross product -- so this stays small in practice.
    /// </summary>
    public abstract class Shader12
    {
        public RasterizerMode RasterMode = RasterizerMode.Solid;
        public BlendMode12 BlendMode = BlendMode12.Default;
        public DepthStencilMode DepthMode = DepthStencilMode.Enabled;

        readonly Dictionary<(VertexType, RasterizerMode, BlendMode12, DepthStencilMode), ID3D12PipelineState> psoCache = new();

        protected static RasterizerDescription RasterDesc(RasterizerMode m) => m switch
        {
            RasterizerMode.Wireframe => PipelineStates12.RasterizerWireframe,
            RasterizerMode.SolidDblSided => PipelineStates12.RasterizerSolidDblSided,
            RasterizerMode.WireframeDblSided => PipelineStates12.RasterizerWireframeDblSided,
            _ => PipelineStates12.RasterizerSolid,
        };
        protected static BlendDescription BlendDesc(BlendMode12 m) => m switch
        {
            BlendMode12.Alpha => PipelineStates12.BlendAlpha,
            BlendMode12.Add => PipelineStates12.BlendAdd,
            _ => PipelineStates12.BlendDefault,
        };
        protected static DepthStencilDescription DepthDesc(DepthStencilMode m) => m switch
        {
            DepthStencilMode.DisableWrite => PipelineStates12.DepthDisableWrite,
            DepthStencilMode.DisableComp => PipelineStates12.DepthDisableComp,
            DepthStencilMode.DisableAll => PipelineStates12.DepthDisableAll,
            _ => PipelineStates12.DepthEnabled,
        };

        /// <summary>Looks up (or lazily builds and caches) the PSO for the current RasterMode/BlendMode/DepthMode plus the given vertex type.</summary>
        protected ID3D12PipelineState GetOrCreatePso(VertexType type, byte[] vsBytes, byte[] psBytes, InputLayoutDescription layout,
            PrimitiveTopologyType topology = PrimitiveTopologyType.Triangle)
        {
            var key = (type, RasterMode, BlendMode, DepthMode);
            if (psoCache.TryGetValue(key, out var pso)) return pso;
            pso = PipelineStates12.CreatePso(RootSignatures.Shared, vsBytes, psBytes, layout,
                RasterDesc(RasterMode), BlendDesc(BlendMode), DepthDesc(DepthMode), topology: topology);
            psoCache[key] = pso;
            return pso;
        }

        protected void DisposePsoCache()
        {
            foreach (var pso in psoCache.Values) pso.Dispose();
            psoCache.Clear();
        }

        public abstract void SetShader(ID3D12GraphicsCommandList commandList);
        public abstract bool SetInputLayout(ID3D12GraphicsCommandList commandList, VertexType type);
        public abstract void SetSceneVars(ID3D12GraphicsCommandList commandList, Camera camera, Shadowmap shadowmap, ShaderGlobalLights lights);
        public abstract void SetEntityVars(ID3D12GraphicsCommandList commandList, ref RenderableInst rend);
        public abstract void SetModelVars(ID3D12GraphicsCommandList commandList, RenderableModel model);
        public abstract void SetGeomVars(ID3D12GraphicsCommandList commandList, RenderableGeometry geom);
    }
}
