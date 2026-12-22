using Vortice.Direct3D12;

namespace CodeWalker.Rendering
{
    /// <summary>
    /// A single shared root signature, reused by every graphics PSO in Phase 3
    /// (PostProcessor's compute shaders get their own root signature later --
    /// compute has a different bind space and isn't part of this survey).
    ///
    /// Superset register layout, confirmed by grepping every
    /// SetVSCBuffer/SetPSCBuffer/SetVSResource/SetPSResource/raw Set*Resource
    /// call across all 18 D3D11 Shaders/*.cs files + Shadowmap.cs (not guessed
    /// up front -- an earlier version of this file guessed wrong: it used
    /// ShaderVisibility.All CBVs and one generic t8-t15 texture table, which
    /// doesn't work because D3D11 gives VS and PS *independent* b/t-register
    /// namespaces (VS b0 and PS b0 are different cbuffers), and because the
    /// precompiled .cso shaders expect textures at specific low t-registers
    /// (PS t0, t2-t6, etc.), not an arbitrary contiguous block elsewhere):
    ///   VS: b0-b8 root CBVs, t0-t2 SRV table
    ///   PS: b0-b2 root CBVs, t0-t11 SRV table
    /// Each root CBV/table param is ShaderVisibility.Vertex or .Pixel (not
    /// .All), since D3D12 lets the same register number be reused across
    /// stages as long as visibility differs -- exactly the VS-b0/PS-b0 split
    /// D3D11 gave us for free.
    /// </summary>
    public static class RootSignatures
    {
        public const int VsCbvCount = 9; //b0-b8
        public const int PsCbvCount = 3; //b0-b2
        public const int VsSrvTableCount = 3; //t0-t2
        public const int PsSrvTableCount = 12; //t0-t11

        public const int ParamVsCbvBase = 0;                               //0..8
        public const int ParamPsCbvBase = ParamVsCbvBase + VsCbvCount;     //9..11
        public const int ParamVsSrvTable = ParamPsCbvBase + PsCbvCount;    //12
        public const int ParamPsSrvTable = ParamVsSrvTable + 1;           //13

        /// <summary>Root param index for a VS cbuffer register (b0-b8).</summary>
        public static int VsCbv(int register) => ParamVsCbvBase + register;
        /// <summary>Root param index for a PS cbuffer register (b0-b2).</summary>
        public static int PsCbv(int register) => ParamPsCbvBase + register;

        public static ID3D12RootSignature Shared { get; private set; }

        public static void EnsureCreated()
        {
            if (Shared != null) return;

            var rootParams = new RootParameter1[VsCbvCount + PsCbvCount + 2];
            int p = 0;
            for (uint reg = 0; reg < VsCbvCount; reg++)
            {
                rootParams[p++] = new RootParameter1(RootParameterType.ConstantBufferView, new RootDescriptor1(reg, 0, RootDescriptorFlags.None), ShaderVisibility.Vertex);
            }
            for (uint reg = 0; reg < PsCbvCount; reg++)
            {
                rootParams[p++] = new RootParameter1(RootParameterType.ConstantBufferView, new RootDescriptor1(reg, 0, RootDescriptorFlags.None), ShaderVisibility.Pixel);
            }
            //DescriptorsVolatile (not the default STATIC) -- every shader's BindTextureTables
            //only writes the slots for textures that actually exist on a given mesh (e.g.
            //skips bump/spec/detail when absent), leaving other slots in that ring block
            //holding whatever a previous draw left there. STATIC ranges require every slot
            //to hold a valid descriptor even if unused by the shader; sampling an
            //uninitialized/stale one there is undefined behaviour and can hang the GPU
            //(seen as DXGI_ERROR_DEVICE_HUNG with a "descriptor range has not been
            //initialized" debug-layer message). VOLATILE allows unused slots to be garbage.
            rootParams[p++] = new RootParameter1(
                new RootDescriptorTable1(new[] { new DescriptorRange1(DescriptorRangeType.ShaderResourceView, VsSrvTableCount, 0, 0, 0, DescriptorRangeFlags.DescriptorsVolatile) }),
                ShaderVisibility.Vertex);
            rootParams[p++] = new RootParameter1(
                new RootDescriptorTable1(new[] { new DescriptorRange1(DescriptorRangeType.ShaderResourceView, PsSrvTableCount, 0, 0, 0, DescriptorRangeFlags.DescriptorsVolatile) }),
                ShaderVisibility.Pixel);

            //s0 means different things per-stage in the D3D11 code (VS s0: point-ish
            //tint-palette lookups; PS s0: the main diffuse sampler, toggled at runtime
            //between linear-wrap and anisotropic-wrap by AnisotropicFilter -- static
            //samplers can't change at runtime, so this bakes PS s0 to anisotropic-wrap
            //always; the runtime toggle is a known, accepted simplification for now).
            var staticSamplers = new StaticSamplerDescription[]
            {
                new StaticSamplerDescription
                {
                    Filter = Filter.MinMagMipPoint,
                    AddressU = TextureAddressMode.Wrap,
                    AddressV = TextureAddressMode.Wrap,
                    AddressW = TextureAddressMode.Wrap,
                    ComparisonFunction = ComparisonFunction.Never,
                    MinLOD = 0,
                    MaxLOD = float.MaxValue,
                    ShaderRegister = 0,
                    RegisterSpace = 0,
                    ShaderVisibility = ShaderVisibility.Vertex,
                },
                new StaticSamplerDescription
                {
                    Filter = Filter.Anisotropic,
                    AddressU = TextureAddressMode.Wrap,
                    AddressV = TextureAddressMode.Wrap,
                    AddressW = TextureAddressMode.Wrap,
                    MaxAnisotropy = 8u,
                    ComparisonFunction = ComparisonFunction.Never,
                    MinLOD = 0,
                    MaxLOD = float.MaxValue,
                    ShaderRegister = 0,
                    RegisterSpace = 0,
                    ShaderVisibility = ShaderVisibility.Pixel,
                },
                new StaticSamplerDescription
                {
                    Filter = Filter.ComparisonMinMagMipLinear,
                    AddressU = TextureAddressMode.Clamp,
                    AddressV = TextureAddressMode.Clamp,
                    AddressW = TextureAddressMode.Clamp,
                    ComparisonFunction = ComparisonFunction.LessEqual,
                    MinLOD = 0,
                    MaxLOD = float.MaxValue,
                    ShaderRegister = 1,
                    RegisterSpace = 0,
                    ShaderVisibility = ShaderVisibility.Pixel,
                },
            };

            var desc = new VersionedRootSignatureDescription(new RootSignatureDescription1(
                RootSignatureFlags.AllowInputAssemblerInputLayout,
                rootParams,
                staticSamplers));

            Shared = D3D12Core.Device.CreateRootSignature(desc);
        }

        //Compute root signature for PostProcessor12's 5 compute shaders: each one
        //binds b0 (one CBVars struct), up to 3 input SRVs (t0-t2), and a single
        //output UAV (u0) -- the original D3D11 code reuses this exact shape across
        //all 5 CS programs (see PostProcessor.cs's private Compute() helper).
        public const int ComputeSrvTableCount = 3; //t0-t2
        public const int ParamComputeCbv = 0;
        public const int ParamComputeSrvTable = 1;
        public const int ParamComputeUavTable = 2;

        public static ID3D12RootSignature Compute { get; private set; }

        public static void EnsureComputeCreated()
        {
            if (Compute != null) return;

            var rootParams = new RootParameter1[]
            {
                new RootParameter1(RootParameterType.ConstantBufferView, new RootDescriptor1(0, 0, RootDescriptorFlags.None), ShaderVisibility.All),
                new RootParameter1(
                    new RootDescriptorTable1(new[] { new DescriptorRange1(DescriptorRangeType.ShaderResourceView, ComputeSrvTableCount, 0, 0, 0, DescriptorRangeFlags.None) }),
                    ShaderVisibility.All),
                new RootParameter1(
                    new RootDescriptorTable1(new[] { new DescriptorRange1(DescriptorRangeType.UnorderedAccessView, 1, 0, 0, 0, DescriptorRangeFlags.None) }),
                    ShaderVisibility.All),
            };

            var desc = new VersionedRootSignatureDescription(new RootSignatureDescription1(
                RootSignatureFlags.None,
                rootParams));

            Compute = D3D12Core.Device.CreateRootSignature(desc);
        }

        /// <summary>
        /// Drops both root signatures so the next EnsureCreated/EnsureComputeCreated
        /// rebuilds them against a freshly (re)created D3D12Core.Device -- used by
        /// device-removed recovery, where the old device (and everything bound to
        /// it) is gone.
        /// </summary>
        public static void Reset()
        {
            Shared?.Dispose();
            Shared = null;
            Compute?.Dispose();
            Compute = null;
        }
    }
}
