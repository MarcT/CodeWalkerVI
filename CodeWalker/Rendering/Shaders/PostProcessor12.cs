using System;
using SharpDX;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace CodeWalker.Rendering
{
    /// <summary>
    /// D3D12 counterpart of PostProcessor.cs. Unlike the other Shaders/*.cs ports,
    /// this one's actual Render/ProcessLuminance/ProcessBloom/FinalPass/CopyPixels
    /// orchestration is NOT ported here -- every one of those methods reads/writes
    /// GpuTexture/GpuBuffer (D3D11 render-target/UAV-buffer wrappers) and
    /// DeferredScene's SceneColour render target, none of which have a D3D12
    /// counterpart yet. That's real render-target-pipeline work (Phase 4), not a
    /// per-shader CB/PSO port like the other 14 files.
    ///
    /// What IS ported: all 5 compute shaders' PSOs (via a dedicated
    /// RootSignatures.Compute, since compute has a different bind space than the
    /// graphics RootSignatures.Shared), the 2 graphics PSOs (CopyPixelsPS,
    /// FinalPassPS, both using FinalPassVS + UnitQuad12's layout), and the 5
    /// GpuVarsBuffer12 constant buffers with their exact original field layouts
    /// (structs reused from PostProcessor.cs, not redeclared).
    /// </summary>
    public class PostProcessor12 : IDisposable
    {
        public ID3D12PipelineState ReduceTo1DCS { get; private set; }
        public ID3D12PipelineState ReduceTo0DCS { get; private set; }
        public ID3D12PipelineState LumBlendCS { get; private set; }
        public ID3D12PipelineState BloomFilterBPHCS { get; private set; }
        public ID3D12PipelineState BloomFilterVCS { get; private set; }

        public ID3D12PipelineState CopyPixelsPso { get; private set; }
        public ID3D12PipelineState FinalPassPso { get; private set; }

        public GpuVarsBuffer12<PostProcessorReduceCSVars> ReduceCSVars { get; private set; }
        public GpuVarsBuffer12<PostProcessorLumBlendCSVars> LumBlendCSVars { get; private set; }
        public GpuVarsBuffer12<PostProcessorFilterBPHCSVars> FilterBPHCSVars { get; private set; }
        public GpuVarsBuffer12<PostProcessorFilterVCSVars> FilterVCSVars { get; private set; }
        public GpuVarsBuffer12<PostProcessorFinalPSVars> FinalPSVars { get; private set; }

        public float LumBlendSpeed = 1.0f;
        bool EnableBloom = true;
        bool disposed = false;

        public PostProcessor12()
        {
            RootSignatures.EnsureComputeCreated();
            RootSignatures.EnsureCreated();

            byte[] bReduceTo1DCS = PathUtil.ReadAllBytes("Shaders\\PPReduceTo1DCS.cso");
            byte[] bReduceTo0DCS = PathUtil.ReadAllBytes("Shaders\\PPReduceTo0DCS.cso");
            byte[] bLumBlendCS = PathUtil.ReadAllBytes("Shaders\\PPLumBlendCS.cso");
            byte[] bBloomFilterBPHCS = PathUtil.ReadAllBytes("Shaders\\PPBloomFilterBPHCS.cso");
            byte[] bBloomFilterVCS = PathUtil.ReadAllBytes("Shaders\\PPBloomFilterVCS.cso");
            byte[] bCopyPixelsPS = PathUtil.ReadAllBytes("Shaders\\PPCopyPixelsPS.cso");
            byte[] bFinalPassVS = PathUtil.ReadAllBytes("Shaders\\PPFinalPassVS.cso");
            byte[] bFinalPassPS = PathUtil.ReadAllBytes("Shaders\\PPFinalPassPS.cso");

            ReduceTo1DCS = PipelineStates12.CreateComputePso(RootSignatures.Compute, bReduceTo1DCS);
            ReduceTo0DCS = PipelineStates12.CreateComputePso(RootSignatures.Compute, bReduceTo0DCS);
            LumBlendCS = PipelineStates12.CreateComputePso(RootSignatures.Compute, bLumBlendCS);
            BloomFilterBPHCS = PipelineStates12.CreateComputePso(RootSignatures.Compute, bBloomFilterBPHCS);
            BloomFilterVCS = PipelineStates12.CreateComputePso(RootSignatures.Compute, bBloomFilterVCS);

            //Same input layout as UnitQuad12 (POSITION float4 + TEXCOORD float2),
            //the original's FinalPassLayout -- FinalPassQuad draws through it.
            var layout = new InputLayoutDescription(new[]
            {
                new InputElementDescription("POSITION", 0, Format.R32G32B32A32_Float, 0, 0),
                new InputElementDescription("TEXCOORD", 0, Format.R32G32_Float, 16, 0),
            });

            CopyPixelsPso = PipelineStates12.CreatePso(RootSignatures.Shared, bFinalPassVS, bCopyPixelsPS, layout,
                PipelineStates12.RasterizerSolidDblSided, PipelineStates12.BlendDefault, PipelineStates12.DepthDisableAll);
            FinalPassPso = PipelineStates12.CreatePso(RootSignatures.Shared, bFinalPassVS, bFinalPassPS, layout,
                PipelineStates12.RasterizerSolidDblSided, PipelineStates12.BlendDefault, PipelineStates12.DepthDisableAll);

            ReduceCSVars = new GpuVarsBuffer12<PostProcessorReduceCSVars>();
            LumBlendCSVars = new GpuVarsBuffer12<PostProcessorLumBlendCSVars>();
            FilterBPHCSVars = new GpuVarsBuffer12<PostProcessorFilterBPHCSVars>();
            FilterVCSVars = new GpuVarsBuffer12<PostProcessorFilterVCSVars>();
            FinalPSVars = new GpuVarsBuffer12<PostProcessorFinalPSVars>();

            GetSampleWeights(ref FilterVCSVars.Vars.avSampleWeights, 3.0f, 1.25f);
            FilterBPHCSVars.Vars.avSampleWeights = FilterVCSVars.Vars.avSampleWeights;
        }

        //Render/ProcessLuminance/ProcessBloom/FinalPass/CopyPixels (the Dispatch/Draw
        //orchestration) intentionally not ported -- needs GpuTexture12/GpuBuffer12
        //(UAV-capable render-target + structured-buffer wrappers) and DeferredScene12's
        //SceneColour render target, neither of which exist yet. Phase 4 territory.

        static float GaussianDistribution(float x, float y, float rho)
        {
            float g = 1.0f / (float)Math.Sqrt(2.0f * 3.14159265f * rho * rho);
            g *= (float)Math.Exp(-(x * x + y * y) / (2 * rho * rho));
            return g;
        }

        static void GetSampleWeights(ref PostProcessorFilterSampleWeights w, float fDeviation, float fMultiplier)
        {
            float weight = 1.0f * GaussianDistribution(0, 0, fDeviation);
            w.Set(7, new Vector4(weight, weight, weight, 1.0f));

            for (int i = 1; i < 8; i++)
            {
                weight = fMultiplier * GaussianDistribution((float)i, 0, fDeviation);
                w.Set(7 - i, new Vector4(weight, weight, weight, 1.0f));
            }

            for (int i = 8; i < 15; i++)
            {
                w.Set(i, w.Get(14 - i));
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;

            FinalPSVars?.Dispose();
            FilterVCSVars?.Dispose();
            FilterBPHCSVars?.Dispose();
            LumBlendCSVars?.Dispose();
            ReduceCSVars?.Dispose();

            FinalPassPso?.Dispose();
            CopyPixelsPso?.Dispose();

            BloomFilterVCS?.Dispose();
            BloomFilterBPHCS?.Dispose();
            LumBlendCS?.Dispose();
            ReduceTo0DCS?.Dispose();
            ReduceTo1DCS?.Dispose();
        }
    }
}
