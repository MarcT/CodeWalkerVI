using System;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace CodeWalker.Rendering
{
    /// <summary>
    /// D3D12 counterpart of ShaderManager.cs's fixed-function state-object pool
    /// (rsSolid/rsWireframe/bsDefault/bsAlpha/bsAdd/dsEnabled/dsDisable*). D3D12 has
    /// no loose state objects swapped per draw call -- blend/depth/raster state is
    /// baked into each PSO at creation time. These static description presets exist
    /// so Phase 3's per-shader PSO construction (one PSO per unique vertex layout +
    /// shader pair + state combination) can reuse the same state shapes the D3D11
    /// pool used, without duplicating the state-description boilerplate at each
    /// shader's call site.
    ///
    /// Not wired into ShaderManager yet -- that needs actual compiled shader
    /// bytecode + input layouts from Phase 3 to build real PSOs from.
    /// </summary>
    public static class PipelineStates12
    {
        public static RasterizerDescription RasterizerSolid = new RasterizerDescription
        {
            FillMode = FillMode.Solid,
            CullMode = CullMode.Back,
            FrontCounterClockwise = true,
            DepthBias = 0,
            DepthBiasClamp = 0.0f,
            SlopeScaledDepthBias = 0.0f,
            DepthClipEnable = true,
            MultisampleEnable = true,
            AntialiasedLineEnable = true,
            ForcedSampleCount = 0,
            ConservativeRaster = ConservativeRasterizationMode.Off,
        };

        public static RasterizerDescription RasterizerWireframe = WithFillMode(RasterizerSolid, FillMode.Wireframe, CullMode.Back);
        public static RasterizerDescription RasterizerSolidDblSided = WithFillMode(RasterizerSolid, FillMode.Solid, CullMode.None);
        public static RasterizerDescription RasterizerWireframeDblSided = WithFillMode(RasterizerSolid, FillMode.Wireframe, CullMode.None);

        private static RasterizerDescription WithFillMode(RasterizerDescription baseDesc, FillMode fillMode, CullMode cullMode)
        {
            var d = baseDesc;
            d.FillMode = fillMode;
            d.CullMode = cullMode;
            return d;
        }

        public static BlendDescription BlendDefault = CreateBlendDescription(alphaToCoverage: false, additive: false);
        public static BlendDescription BlendAlpha = CreateBlendDescription(alphaToCoverage: true, additive: false);
        public static BlendDescription BlendAdd = CreateBlendDescription(alphaToCoverage: false, additive: true);

        private static BlendDescription CreateBlendDescription(bool alphaToCoverage, bool additive)
        {
            var d = new BlendDescription
            {
                AlphaToCoverageEnable = alphaToCoverage,
                IndependentBlendEnable = false,
            };
            var rt = new RenderTargetBlendDescription
            {
                BlendEnable = true,
                SourceBlend = Blend.SourceAlpha,
                DestinationBlend = additive ? Blend.One : Blend.InverseSourceAlpha,
                BlendOperation = BlendOperation.Add,
                SourceBlendAlpha = Blend.Zero,
                DestinationBlendAlpha = Blend.One,
                BlendOperationAlpha = BlendOperation.Add,
                RenderTargetWriteMask = ColorWriteEnable.All,
            };
            for (int i = 0; i < 4; i++)
            {
                d.RenderTarget[i] = rt;
            }
            return d;
        }

        public static DepthStencilDescription DepthEnabled = CreateDepthDesc(DepthWriteMask.All, ComparisonFunction.GreaterEqual, true);
        public static DepthStencilDescription DepthDisableWrite = CreateDepthDesc(DepthWriteMask.Zero, ComparisonFunction.GreaterEqual, true);
        public static DepthStencilDescription DepthDisableWriteRev = CreateDepthDesc(DepthWriteMask.Zero, ComparisonFunction.LessEqual, true);
        public static DepthStencilDescription DepthDisableComp = CreateDepthDesc(DepthWriteMask.Zero, ComparisonFunction.Always, true);
        public static DepthStencilDescription DepthDisableAll = CreateDepthDesc(DepthWriteMask.Zero, ComparisonFunction.Always, false);

        private static DepthStencilDescription CreateDepthDesc(DepthWriteMask writeMask, ComparisonFunction compare, bool depthEnable)
        {
            var op = new DepthStencilOperationDescription
            {
                StencilFailOp = StencilOperation.Zero,
                StencilDepthFailOp = StencilOperation.Zero,
                StencilPassOp = StencilOperation.Zero,
                StencilFunc = compare,
            };
            return new DepthStencilDescription
            {
                DepthEnable = depthEnable,
                DepthWriteMask = writeMask,
                DepthFunc = compare,
                StencilEnable = false,
                StencilReadMask = 0,
                StencilWriteMask = 0,
                FrontFace = op,
                BackFace = op,
            };
        }

        /// <summary>Builds a PSO from a root signature, compiled VS/PS bytecode, an input layout, and one of the state presets above.</summary>
        public static ID3D12PipelineState CreatePso(
            ID3D12RootSignature rootSignature,
            byte[] vertexShaderBytecode,
            byte[] pixelShaderBytecode,
            InputLayoutDescription inputLayout,
            RasterizerDescription rasterizerState,
            BlendDescription blendState,
            DepthStencilDescription depthStencilState,
            Format depthStencilFormat = Format.D32_Float,
            Format renderTargetFormat = Format.R8G8B8A8_UNorm, //matches DXManager12's swapchain format -- no HDR/offscreen float target exists yet (DefScene/HDR dropped from the forward-only Phase 4 pass)
            PrimitiveTopologyType topology = PrimitiveTopologyType.Triangle)
        {
            var desc = new GraphicsPipelineStateDescription
            {
                RootSignature = rootSignature,
                VertexShader = vertexShaderBytecode,
                PixelShader = pixelShaderBytecode,
                InputLayout = inputLayout,
                RasterizerState = rasterizerState,
                BlendState = blendState,
                DepthStencilState = depthStencilState,
                SampleMask = uint.MaxValue,
                PrimitiveTopologyType = topology,
                RenderTargetFormats = new[] { renderTargetFormat },
                DepthStencilFormat = depthStencilFormat,
                SampleDescription = new SampleDescription(1, 0),
            };
            try
            {
                return D3D12Core.Device.CreateGraphicsPipelineState(desc);
            }
            catch (Exception ex)
            {
                var debugMsgs = D3D12Core.DrainDebugMessages();
                if (debugMsgs != null)
                {
                    throw new Exception("CreateGraphicsPipelineState failed.\n\nD3D12 debug layer messages:\n" + debugMsgs, ex);
                }
                throw;
            }
        }

        /// <summary>Builds a compute PSO from a root signature and compiled CS bytecode.</summary>
        public static ID3D12PipelineState CreateComputePso(ID3D12RootSignature rootSignature, byte[] computeShaderBytecode)
        {
            var desc = new ComputePipelineStateDescription
            {
                RootSignature = rootSignature,
                ComputeShader = computeShaderBytecode,
            };
            return D3D12Core.Device.CreateComputePipelineState(desc);
        }
    }
}
