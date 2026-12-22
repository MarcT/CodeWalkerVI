using System;
using System.Collections.Generic;
using SharpDX;
using CodeWalker.GameFiles;
using CodeWalker.World;
using Vortice.Direct3D12;

namespace CodeWalker.Rendering
{
    /// <summary>
    /// D3D12 counterpart of ShadowShader.cs. Nothing drives shadow rendering
    /// in the D3D12 path yet (no Shadowmap12, BasicShader12 hardcodes
    /// EnableShadows=0) -- this establishes the CB/PSO/texture pattern for
    /// this shader specifically, deferred wiring is Phase 4's job.
    /// Simplifications vs the D3D11 version, same rationale as BasicShader12:
    ///  - one PSO per vertex layout, always PipelineStates12's default state.
    ///  - texsampler/texsamplerc runtime samplers dropped -- PS s0/VS s0 are
    ///    now static samplers baked into RootSignatures.cs (not an exact
    ///    match: original used point-clamp on VS and linear-wrap on PS: this
    ///    is a known divergence, same as MarkerShader12's).
    /// </summary>
    public class ShadowShader12 : Shader12, IDisposable
    {
        bool disposed = false;

        byte[] psBytes;
        byte[] vsBytes;
        byte[] vsSkinBytes;
        Dictionary<VertexType, ID3D12PipelineState> psos = new Dictionary<VertexType, ID3D12PipelineState>();

        GpuVarsBuffer12<ShadowShaderVSSceneVars> VSSceneVars;
        GpuVarsBuffer12<ShadowShaderVSEntityVars> VSEntityVars;
        GpuVarsBuffer12<ShadowShaderVSModelVars> VSModelVars;
        GpuVarsBuffer12<ShadowShaderGeomVars> GeomVars;
        GpuABuffer12<Matrix3_s> BoneMatrices;
        GpuABuffer12<Vector4> ClothVertices;

        public Vector4 WindVector { get; set; }

        Matrix3_s[] defaultBoneMatrices;
        bool defaultBoneMatricesBound = false;

        static readonly VertexType[] NonSkinTypes = new[]
        {
            VertexType.Default, VertexType.DefaultEx, VertexType.PNCCT, VertexType.PNCCTTTT,
            VertexType.PNCTTTX, VertexType.PNCTTTX_2, VertexType.PNCTTTX_3, VertexType.PNCTTTTX,
            VertexType.PNCTTX, VertexType.PNCCTTX, VertexType.PNCCTTX_2, VertexType.PNCCTTTX,
            VertexType.PNCCTT, VertexType.PNCCTX, VertexType.PNCH2, VertexType.PCCH2H4,
            VertexType.PNCTT, VertexType.PNCTTT,
        };
        static readonly VertexType[] SkinTypes = new[]
        {
            VertexType.PBBNCT, VertexType.PBBNCTX, VertexType.PBBNCTT, VertexType.PBBNCTTT,
            VertexType.PBBNCCT, VertexType.PBBNCCTT, VertexType.PBBNCCTX, VertexType.PBBNCTTX,
            VertexType.PBBNCTTTX, VertexType.PBBNCCTTX,
        };
        static VertexDeclarationTypes DeclTypesFor(VertexType t)
        {
            switch (t)
            {
                case VertexType.PNCH2: return VertexDeclarationTypes.GTAV3;
                case VertexType.PCCH2H4: return VertexDeclarationTypes.GTAV2;
                default: return VertexDeclarationTypes.GTAV1;
            }
        }

        public ShadowShader12()
        {
            vsBytes = PathUtil.ReadAllBytes("Shaders\\ShadowVS.cso");
            vsSkinBytes = PathUtil.ReadAllBytes("Shaders\\ShadowVS_Skin.cso");
            psBytes = PathUtil.ReadAllBytes("Shaders\\ShadowPS.cso");

            VSSceneVars = new GpuVarsBuffer12<ShadowShaderVSSceneVars>();
            VSEntityVars = new GpuVarsBuffer12<ShadowShaderVSEntityVars>();
            VSModelVars = new GpuVarsBuffer12<ShadowShaderVSModelVars>();
            GeomVars = new GpuVarsBuffer12<ShadowShaderGeomVars>();
            BoneMatrices = new GpuABuffer12<Matrix3_s>(255);
            ClothVertices = new GpuABuffer12<Vector4>(254);

            defaultBoneMatrices = new Matrix3_s[255];
            for (int i = 0; i < 255; i++)
            {
                defaultBoneMatrices[i].Row1 = Vector4.UnitX;
                defaultBoneMatrices[i].Row2 = Vector4.UnitY;
                defaultBoneMatrices[i].Row3 = Vector4.UnitZ;
            }

            foreach (var t in NonSkinTypes)
            {
                var layout = new InputLayoutDescription(VertexTypeGTAV12.GetLayout(t, DeclTypesFor(t)));
                psos[t] = PipelineStates12.CreatePso(
                    RootSignatures.Shared, vsBytes, psBytes, layout,
                    PipelineStates12.RasterizerSolid, PipelineStates12.BlendDefault, PipelineStates12.DepthEnabled);
            }
            foreach (var t in SkinTypes)
            {
                var layout = new InputLayoutDescription(VertexTypeGTAV12.GetLayout(t, DeclTypesFor(t)));
                psos[t] = PipelineStates12.CreatePso(
                    RootSignatures.Shared, vsSkinBytes, psBytes, layout,
                    PipelineStates12.RasterizerSolid, PipelineStates12.BlendDefault, PipelineStates12.DepthEnabled);
            }
        }

        public override void SetShader(ID3D12GraphicsCommandList commandList)
        {
            //PSO already binds VS+PS together, selected in SetInputLayout.
        }

        public override bool SetInputLayout(ID3D12GraphicsCommandList commandList, VertexType type)
        {
            if (!psos.TryGetValue(type, out var pso)) return false;
            commandList.SetPipelineState(pso);
            return true;
        }

        public override void SetSceneVars(ID3D12GraphicsCommandList commandList, Camera camera, Shadowmap shadowmap, ShaderGlobalLights lights)
        {
        }
        public void SetSceneVars(ID3D12GraphicsCommandList commandList, Matrix shadowviewproj)
        {
            VSSceneVars.Vars.ViewProj = Matrix.Transpose(shadowviewproj);
            VSSceneVars.Vars.WindVector = WindVector;
            VSSceneVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(0), VSSceneVars.GpuVirtualAddress);
        }

        public override void SetEntityVars(ID3D12GraphicsCommandList commandList, ref RenderableInst rend)
        {
            VSEntityVars.Vars.CamRel = new Vector4(rend.CamRel, 0.0f);
            VSEntityVars.Vars.Orientation = rend.Orientation;
            VSEntityVars.Vars.Scale = rend.Scale;
            VSEntityVars.Vars.HasSkeleton = rend.Renderable.HasSkeleton ? 1u : 0;
            VSEntityVars.Vars.HasTransforms = rend.Renderable.HasTransforms ? 1u : 0;
            VSEntityVars.Vars.TintPaletteIndex = rend.TintPaletteIndex;
            VSEntityVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(1), VSEntityVars.GpuVirtualAddress);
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
            if (model.Owner.Cloth?.Vertices != null)
            {
                SetClothVertices(commandList, model.Owner.Cloth.Vertices);
            }

            if (!model.UseTransform) return;
            VSModelVars.Vars.Transform = Matrix.Transpose(model.Transform);
            VSModelVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(2), VSModelVars.GpuVirtualAddress);
        }

        public override void SetGeomVars(ID3D12GraphicsCommandList commandList, RenderableGeometry geom)
        {
            RenderableTexture12 texture = null;

            if ((geom.RenderableTextures12 != null) && (geom.RenderableTextures12.Length > 0))
            {
                for (int i = 0; i < geom.RenderableTextures12.Length; i++)
                {
                    var itex = geom.RenderableTextures12[i];
                    var ihash = geom.TextureParamHashes[i];
                    switch (ihash)
                    {
                        case ShaderParamNames.DiffuseSampler:
                        case ShaderParamNames.TextureSampler_layer0:
                        case ShaderParamNames.TextureSampler_layer1:
                        case ShaderParamNames.TextureSampler_layer2:
                        case ShaderParamNames.TextureSampler_layer3:
                            texture = itex;
                            break;
                    }
                    if (texture != null) break;
                }

                //fallback: try get first texture (matches ShadowShader.cs's own fallback)
                int index = 0;
                while ((texture == null) && (index < geom.RenderableTextures12.Length))
                {
                    texture = geom.RenderableTextures12[index];
                    index++;
                }
            }

            bool usediff = texture?.IsLoaded == true;

            uint windflag = 0;
            uint tintflag = 0;
            var shaderFile = geom.DrawableGeom.Shader.FileName;
            switch (shaderFile.Hash)
            {
                case 2245870123: //trees_normal_diffspec_tnt.sps
                case 3334613197: //trees_tnt.sps
                case 1229591973://{trees_normal_spec_tnt.sps}
                case 2322653400://{trees.sps}
                case 3192134330://{trees_normal.sps}
                case 1224713457://{trees_normal_spec.sps}
                case 4265705004://{trees_normal_diffspec.sps}
                    windflag = 1;
                    break;
                case 231364109: //weapon_normal_spec_cutout_palette.sps
                case 3294641629://weapon_normal_spec_detail_palette.sps
                case 731050667: //weapon_normal_spec_palette.sps
                    tintflag = 2; //use diffuse sampler alpha for tint lookup! (ignore texture alpha in PS)
                    break;
            }

            GeomVars.Vars.EnableTexture = usediff ? 1u : 0u;
            GeomVars.Vars.EnableTint = tintflag;
            GeomVars.Vars.IsDecal = 0u;
            GeomVars.Vars.EnableWind = windflag;
            GeomVars.Vars.WindOverrideParams = geom.WindOverrideParams;
            GeomVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.PsCbv(0), GeomVars.GpuVirtualAddress);
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(3), GeomVars.GpuVirtualAddress);

            if (usediff)
            {
                BindTextureTable(commandList, texture);
            }

            if (geom.BoneTransforms != null)
            {
                SetBoneMatrices(commandList, geom.BoneTransforms);
                defaultBoneMatricesBound = false;
            }
        }

        private void BindTextureTable(ID3D12GraphicsCommandList commandList, RenderableTexture12 diffuse)
        {
            int block = D3D12Core.AllocateTextureTableBlock();
            var psBase = D3D12Core.GetPsTextureTableCpuHandle(block);
            //every declared table slot must be written every draw -- even ones
            //with no real texture bound here -- or it's left as whatever the
            //physical ring slot last held (see CopyTextureSrvOrDefault).
            for (int i = 0; i < RootSignatures.PsSrvTableCount; i++)
            {
                var dst = psBase; dst.Ptr += (nuint)(i * D3D12Core.SrvDescriptorSize);
                D3D12Core.CopyTextureSrvOrDefault(dst, (i == 0) ? diffuse : null);
            }
            commandList.SetGraphicsRootDescriptorTable((uint)RootSignatures.ParamPsSrvTable, D3D12Core.GetPsTextureTableGpuHandle(block));
        }

        public void SetBoneMatrices(ID3D12GraphicsCommandList commandList, Matrix3_s[] matrices)
        {
            BoneMatrices.Update(matrices);
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(7), BoneMatrices.GpuVirtualAddress);
        }

        public void SetClothVertices(ID3D12GraphicsCommandList commandList, Vector4[] vertices)
        {
            ClothVertices.Update(vertices);
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(8), ClothVertices.GpuVirtualAddress);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;

            foreach (var pso in psos.Values) pso.Dispose();
            psos.Clear();

            VSSceneVars.Dispose();
            VSEntityVars.Dispose();
            VSModelVars.Dispose();
            GeomVars.Dispose();
            BoneMatrices.Dispose();
            ClothVertices.Dispose();
        }
    }
}
