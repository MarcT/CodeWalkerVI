using System;
using System.Collections.Generic;
using SharpDX;
using CodeWalker.GameFiles;
using CodeWalker.World;
using Vortice.Direct3D12;

namespace CodeWalker.Rendering
{
    /// <summary>
    /// D3D12 counterpart of BasicShader.cs -- the first real Shader12
    /// implementation, validating the pattern the remaining 17 shader files
    /// will follow. Known, deliberate simplifications vs the D3D11 version
    /// (all deferred to Phase 4's Renderer.cs port, which is what actually
    /// needs to resolve them):
    ///  - one PSO per vertex layout, always using PipelineStates12's default
    ///    (solid/default-blend/depth-enabled) state -- the real raster/blend/
    ///    depth combinatorics ShaderManager used to switch per draw call are
    ///    not modelled yet.
    ///  - deferred-rendering pixel shader variant (basicpsdef) dropped; only
    ///    the forward (basicps) variant is used.
    ///  - AnisotropicFilter runtime toggle dropped -- PS s0 is a static
    ///    sampler baked to anisotropic-wrap (see RootSignatures.cs).
    ///  - grass instancing (SetInstanceVars) and collision-bound debug
    ///    geometry (RenderBoundGeom, UnitCube/Sphere/Capsule/Cylinder) are not
    ///    ported -- not on the core per-geometry draw path this validates.
    ///  - shadows not wired in (no Shadowmap12 yet).
    /// </summary>
    public class BasicShader12 : Shader12, IDisposable
    {
        bool disposed = false;

        byte[] psBytes;
        Dictionary<VertexType, byte[]> vsBytesByType = new Dictionary<VertexType, byte[]>();
        VertexType currentLayout;

        GpuVarsBuffer12<BasicShaderVSSceneVars> VSSceneVars;
        GpuVarsBuffer12<BasicShaderVSEntityVars> VSEntityVars;
        GpuVarsBuffer12<BasicShaderVSModelVars> VSModelVars;
        GpuVarsBuffer12<BasicShaderVSGeomVars> VSGeomVars;
        GpuVarsBuffer12<BasicShaderPSSceneVars> PSSceneVars;
        GpuVarsBuffer12<BasicShaderPSGeomVars> PSGeomVars;
        GpuABuffer12<Matrix3_s> BoneMatrices;

        public bool DecalMode = false;
        public float AlphaScale = 1.0f;
        public Vector4 WindVector = Vector4.Zero;
        public bool AnisotropicFilter = false; //dropped -- PS s0 is a static sampler, see class summary
        public WorldRenderMode RenderMode = WorldRenderMode.Default;
        public int RenderVertexColourIndex = 1;
        public int RenderTextureCoordIndex = 1;
        public int RenderTextureSamplerCoord = 1;
        public ShaderParamNames RenderTextureSampler = ShaderParamNames.DiffuseSampler;
        public bool SpecularEnable = true;

        Matrix3_s[] defaultBoneMatrices;
        bool defaultBoneMatricesBound = false;

        //D3D11's BasicShader loads a distinct VS per vertex-layout "shape" (e.g. one
        //VS covers Default+PNCH2, another covers PNCTT, etc). Mirrored here 1:1 since
        //the .cso bytecode itself is unchanged.
        static readonly (VertexType[] types, string cso)[] VsGroups = new[]
        {
            (new[]{ VertexType.Default, VertexType.PNCH2 }, "BasicVS_PNCT.cso"),
            (new[]{ VertexType.PNCTT }, "BasicVS_PNCTT.cso"),
            (new[]{ VertexType.PNCTTT }, "BasicVS_PNCTTT.cso"),
            (new[]{ VertexType.PNCCT }, "BasicVS_PNCCT.cso"),
            (new[]{ VertexType.PNCCTT }, "BasicVS_PNCCTT.cso"),
            (new[]{ VertexType.PNCCTTTT }, "BasicVS_PNCCTTT.cso"),
            (new[]{ VertexType.DefaultEx, VertexType.PCCH2H4 }, "BasicVS_PNCTX.cso"),
            (new[]{ VertexType.PNCCTX }, "BasicVS_PNCCTX.cso"),
            (new[]{ VertexType.PNCTTX }, "BasicVS_PNCTTX.cso"),
            (new[]{ VertexType.PNCCTTX, VertexType.PNCCTTX_2 }, "BasicVS_PNCCTTX.cso"),
            (new[]{ VertexType.PNCTTTX, VertexType.PNCTTTX_2, VertexType.PNCTTTX_3, VertexType.PNCTTTTX }, "BasicVS_PNCTTTX.cso"),
            (new[]{ VertexType.PNCCTTTX }, "BasicVS_PNCCTTTX.cso"),
            (new[]{ VertexType.PBBNCT }, "BasicVS_PBBNCT.cso"),
            (new[]{ VertexType.PBBNCTT }, "BasicVS_PBBNCTT.cso"),
            (new[]{ VertexType.PBBNCTTT }, "BasicVS_PBBNCTTT.cso"),
            (new[]{ VertexType.PBBNCCT, VertexType.PBBNCCTT }, "BasicVS_PBBNCCT.cso"),
            (new[]{ VertexType.PBBNCTX }, "BasicVS_PBBNCTX.cso"),
            (new[]{ VertexType.PBBNCCTX }, "BasicVS_PBBNCCTX.cso"),
            (new[]{ VertexType.PBBNCTTX, VertexType.PBBNCTTTX }, "BasicVS_PBBNCTTX.cso"),
            (new[]{ VertexType.PBBNCCTTX }, "BasicVS_PBBNCCTTX.cso"),
        };
        //which VertexDeclarationTypes to use for layout-building per vertex type
        //(mirrors the handful of non-default cases in BasicShader.cs's layouts.Add calls).
        static VertexDeclarationTypes DeclTypesFor(VertexType t)
        {
            switch (t)
            {
                case VertexType.PNCH2: return VertexDeclarationTypes.GTAV3;
                case VertexType.PCCH2H4: return VertexDeclarationTypes.GTAV2;
                default: return VertexDeclarationTypes.GTAV1;
            }
        }

        public BasicShader12()
        {
            psBytes = PathUtil.ReadAllBytes("Shaders\\BasicPS.cso");

            foreach (var (types, cso) in VsGroups)
            {
                byte[] bytes = PathUtil.ReadAllBytes("Shaders\\" + cso);
                foreach (var t in types)
                {
                    vsBytesByType[t] = bytes;
                }
            }

            VSSceneVars = new GpuVarsBuffer12<BasicShaderVSSceneVars>();
            VSEntityVars = new GpuVarsBuffer12<BasicShaderVSEntityVars>();
            VSModelVars = new GpuVarsBuffer12<BasicShaderVSModelVars>();
            VSGeomVars = new GpuVarsBuffer12<BasicShaderVSGeomVars>();
            PSSceneVars = new GpuVarsBuffer12<BasicShaderPSSceneVars>();
            PSGeomVars = new GpuVarsBuffer12<BasicShaderPSGeomVars>();
            BoneMatrices = new GpuABuffer12<Matrix3_s>(255);

            defaultBoneMatrices = new Matrix3_s[255];
            for (int i = 0; i < 255; i++)
            {
                defaultBoneMatrices[i].Row1 = Vector4.UnitX;
                defaultBoneMatrices[i].Row2 = Vector4.UnitY;
                defaultBoneMatrices[i].Row3 = Vector4.UnitZ;
            }

        }

        public override void SetShader(ID3D12GraphicsCommandList commandList)
        {
            //PSO selection happens in SetInputLayout (D3D12 bakes shader+layout+state
            //together); nothing stage-specific to bind here beyond that.
        }

        public override bool SetInputLayout(ID3D12GraphicsCommandList commandList, VertexType type)
        {
            if (!vsBytesByType.TryGetValue(type, out var vsBytes)) return false;
            var layout = new InputLayoutDescription(VertexTypeGTAV12.GetLayout(type, DeclTypesFor(type)));
            var pso = GetOrCreatePso(type, vsBytes, psBytes, layout);
            commandList.SetPipelineState(pso);
            currentLayout = type;
            return true;
        }

        public override void SetSceneVars(ID3D12GraphicsCommandList commandList, Camera camera, Shadowmap shadowmap, ShaderGlobalLights lights)
        {
            uint rendermode = 0;
            uint rendermodeind = 1;

            SpecularEnable = lights.SpecularEnabled;

            switch (RenderMode)
            {
                case WorldRenderMode.VertexNormals: rendermode = 1; break;
                case WorldRenderMode.VertexTangents: rendermode = 2; break;
                case WorldRenderMode.VertexColour: rendermode = 3; rendermodeind = (uint)RenderVertexColourIndex; break;
                case WorldRenderMode.TextureCoord: rendermode = 4; rendermodeind = (uint)RenderTextureCoordIndex; break;
                case WorldRenderMode.SingleTexture: rendermode = 8; break;
            }

            VSSceneVars.Vars.ViewProj = Matrix.Transpose(camera.ViewProjMatrix);
            VSSceneVars.Vars.WindVector = WindVector;
            VSSceneVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(0), VSSceneVars.GpuVirtualAddress);

            PSSceneVars.Vars.GlobalLights = lights.Params;
            PSSceneVars.Vars.EnableShadows = 0u; //shadows not wired into D3D12 path yet
            PSSceneVars.Vars.RenderMode = rendermode;
            PSSceneVars.Vars.RenderModeIndex = rendermodeind;
            PSSceneVars.Vars.RenderSamplerCoord = (uint)RenderTextureSamplerCoord;
            PSSceneVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.PsCbv(0), PSSceneVars.GpuVirtualAddress);
        }

        public override void SetEntityVars(ID3D12GraphicsCommandList commandList, ref RenderableInst rend)
        {
            VSEntityVars.Vars.CamRel = new Vector4(rend.CamRel, 0.0f);
            VSEntityVars.Vars.Orientation = rend.Orientation;
            VSEntityVars.Vars.Scale = rend.Scale;
            VSEntityVars.Vars.HasSkeleton = rend.Renderable.HasSkeleton ? 1u : 0;
            VSEntityVars.Vars.HasTransforms = rend.Renderable.HasTransforms ? 1u : 0;
            VSEntityVars.Vars.TintPaletteIndex = rend.TintPaletteIndex;
            VSEntityVars.Vars.IsInstanced = 0;
            VSEntityVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(2), VSEntityVars.GpuVirtualAddress);
        }

        public override void SetModelVars(ID3D12GraphicsCommandList commandList, RenderableModel model)
        {
            if ((model.Owner.Skeleton?.BoneTransforms != null) && (model.Owner.Skeleton.BoneTransforms.Length > 0))
            {
                SetBoneMatrices(commandList, model.Owner.Skeleton.BoneTransforms);
                defaultBoneMatricesBound = false;
            }
            else if (!defaultBoneMatricesBound)
            {
                SetBoneMatrices(commandList, defaultBoneMatrices);
                defaultBoneMatricesBound = true;
            }

            if (!model.UseTransform) return;
            VSModelVars.Vars.Transform = Matrix.Transpose(model.Transform);
            VSModelVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(3), VSModelVars.GpuVirtualAddress);
        }

        public void SetBoneMatrices(ID3D12GraphicsCommandList commandList, Matrix3_s[] matrices)
        {
            BoneMatrices.Update(matrices);
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(7), BoneMatrices.GpuVirtualAddress);
        }

        public override void SetGeomVars(ID3D12GraphicsCommandList commandList, RenderableGeometry geom)
        {
            RenderableTexture12 texture = null, texture2 = null, tintpal = null, bumptex = null, spectex = null, detltex = null;
            bool isdistmap = false;
            float tntpalind = 0.0f;

            if ((geom.RenderableTextures12 != null) && (geom.RenderableTextures12.Length > 0) && (RenderMode == WorldRenderMode.Default))
            {
                for (int i = 0; i < geom.RenderableTextures12.Length; i++)
                {
                    var itex = geom.RenderableTextures12[i];
                    var ihash = geom.TextureParamHashes[i];
                    if (itex == null) continue;
                    switch (ihash)
                    {
                        case ShaderParamNames.DiffuseSampler:
                        case ShaderParamNames.PlateBgSampler: texture = itex; break;
                        case ShaderParamNames.BumpSampler:
                        case ShaderParamNames.PlateBgBumpSampler: bumptex = itex; break;
                        case ShaderParamNames.SpecSampler: spectex = itex; break;
                        case ShaderParamNames.DetailSampler: detltex = itex; break;
                        case ShaderParamNames.TintPaletteSampler:
                        case ShaderParamNames.TextureSamplerDiffPal:
                            tintpal = itex;
                            break;
                        case ShaderParamNames.distanceMapSampler: texture = itex; isdistmap = true; break;
                        case ShaderParamNames.DiffuseSampler2:
                        case ShaderParamNames.DiffuseExtraSampler: texture2 = itex; break;
                        default:
                            if (texture == null) texture = itex;
                            break;
                    }
                }
            }

            bool usediff = texture?.IsLoaded == true;
            bool usediff2 = texture2?.IsLoaded == true;
            bool usebump = bumptex?.IsLoaded == true;
            bool usespec = spectex?.IsLoaded == true;
            bool usedetl = detltex?.IsLoaded == true;
            bool usetint = tintpal?.IsLoaded == true;
            uint tintflag = usetint ? 1u : 0u;

            PSGeomVars.Vars.EnableTexture = (usediff ? 1u : 0u) + (usediff2 ? 2u : 0u);
            PSGeomVars.Vars.EnableTint = tintflag;
            PSGeomVars.Vars.EnableNormalMap = usebump ? 1u : 0u;
            PSGeomVars.Vars.EnableSpecMap = usespec ? 1u : 0u;
            PSGeomVars.Vars.EnableDetailMap = usedetl ? 1u : 0u;
            PSGeomVars.Vars.IsDecal = DecalMode ? 1u : 0u;
            PSGeomVars.Vars.IsEmissive = geom.IsEmissive ? 1u : 0u;
            PSGeomVars.Vars.IsDistMap = isdistmap ? 1u : 0u;
            PSGeomVars.Vars.bumpiness = geom.bumpiness;
            PSGeomVars.Vars.AlphaScale = isdistmap ? 1.0f : AlphaScale;
            PSGeomVars.Vars.HardAlphaBlend = 0.0f;
            PSGeomVars.Vars.useTessellation = 0.0f;
            PSGeomVars.Vars.detailSettings = geom.detailSettings;
            PSGeomVars.Vars.specMapIntMask = geom.specMapIntMask;
            PSGeomVars.Vars.specularIntensityMult = SpecularEnable ? geom.specularIntensityMult : 0.0f;
            PSGeomVars.Vars.specularFalloffMult = geom.specularFalloffMult;
            PSGeomVars.Vars.specularFresnel = geom.specularFresnel;
            PSGeomVars.Vars.wetnessMultiplier = geom.wetnessMultiplier;
            PSGeomVars.Vars.SpecOnly = geom.SpecOnly ? 1u : 0u;
            PSGeomVars.Vars.TextureAlphaMask = Vector4.Zero;
            PSGeomVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.PsCbv(2), PSGeomVars.GpuVirtualAddress);

            VSGeomVars.Vars.EnableTint = tintflag;
            VSGeomVars.Vars.TintYVal = tntpalind;
            VSGeomVars.Vars.IsDecal = DecalMode ? 1u : 0u;
            VSGeomVars.Vars.EnableWind = geom.EnableWind ? 1u : 0u;
            VSGeomVars.Vars.WindOverrideParams = geom.WindOverrideParams;
            VSGeomVars.Vars.globalAnimUV0 = geom.globalAnimUV0;
            VSGeomVars.Vars.globalAnimUV1 = geom.globalAnimUV1;
            VSGeomVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(4), VSGeomVars.GpuVirtualAddress);

            BindTextureTables(commandList, texture, bumptex, spectex, detltex, texture2, tintpal, usetint);

            if (geom.BoneTransforms != null)
            {
                SetBoneMatrices(commandList, geom.BoneTransforms);
                defaultBoneMatricesBound = false;
            }
        }

        /// <summary>
        /// Copies the active textures' persistent SRV descriptors into one fresh
        /// ring block (VS t0-t2 sub-range + PS t0-t11 sub-range), then binds both
        /// table root params. PS texture register mapping matches the original
        /// D3D11 SetPSResource slot numbers: diffuse=0, bump=2, spec=3, detail=4,
        /// diffuse2=5, tint=6. VS uses t0 for the tint palette lookup.
        /// </summary>
        private void BindTextureTables(ID3D12GraphicsCommandList commandList,
            RenderableTexture12 diffuse, RenderableTexture12 bump, RenderableTexture12 spec,
            RenderableTexture12 detail, RenderableTexture12 diffuse2, RenderableTexture12 tint, bool bindTintToPs)
        {
            int block = D3D12Core.AllocateTextureTableBlock();

            void CopyVs(int reg, RenderableTexture12 tex)
            {
                var dst = D3D12Core.GetVsTextureTableCpuHandle(block);
                dst.Ptr += (nuint)(reg * D3D12Core.SrvDescriptorSize);
                D3D12Core.CopyTextureSrvOrDefault(dst, tex);
            }
            void CopyPs(int reg, RenderableTexture12 tex)
            {
                var dst = D3D12Core.GetPsTextureTableCpuHandle(block);
                dst.Ptr += (nuint)(reg * D3D12Core.SrvDescriptorSize);
                D3D12Core.CopyTextureSrvOrDefault(dst, tex);
            }

            //every declared table slot must be written every draw -- even ones
            //with no real texture bound here -- or it's left as whatever the
            //physical ring slot last held (see CopyTextureSrvOrDefault).
            for (int i = 0; i < RootSignatures.VsSrvTableCount; i++) CopyVs(i, null);
            for (int i = 0; i < RootSignatures.PsSrvTableCount; i++) CopyPs(i, null);

            CopyVs(0, tint);
            CopyPs(0, diffuse);
            CopyPs(2, bump);
            CopyPs(3, spec);
            CopyPs(4, detail);
            CopyPs(5, diffuse2);
            if (bindTintToPs) CopyPs(6, tint);

            commandList.SetGraphicsRootDescriptorTable((uint)RootSignatures.ParamVsSrvTable, D3D12Core.GetVsTextureTableGpuHandle(block));
            commandList.SetGraphicsRootDescriptorTable((uint)RootSignatures.ParamPsSrvTable, D3D12Core.GetPsTextureTableGpuHandle(block));
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;

            DisposePsoCache();

            VSSceneVars.Dispose();
            VSEntityVars.Dispose();
            VSModelVars.Dispose();
            VSGeomVars.Dispose();
            PSSceneVars.Dispose();
            PSGeomVars.Dispose();
            BoneMatrices.Dispose();
        }
    }
}
