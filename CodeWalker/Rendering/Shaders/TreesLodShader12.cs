using System;
using System.Collections.Generic;
using SharpDX;
using CodeWalker.GameFiles;
using CodeWalker.World;
using Vortice.Direct3D12;

namespace CodeWalker.Rendering
{
    /// <summary>
    /// D3D12 counterpart of TreesLodShader.cs. Same deliberate simplifications
    /// as BasicShader12 (single default PSO state preset, no raster/blend/depth
    /// combinatorics). Deferred-rendering pixel shader variant (TreesLodPS_Deferred)
    /// dropped, matching BasicShader12's precedent.
    ///
    /// Per-geometry diffuse texture lookup is stubbed: RenderableGeometry.
    /// RenderableTextures is still the D3D11 RenderableTexture[] type -- real
    /// lookup needs that ported to RenderableTexture12 first (Phase 4).
    /// </summary>
    public class TreesLodShader12 : Shader12, IDisposable
    {
        bool disposed = false;

        Dictionary<VertexType, ID3D12PipelineState> psos = new Dictionary<VertexType, ID3D12PipelineState>();

        GpuVarsBuffer12<TreesLodShaderVSSceneVars> VSSceneVars;
        GpuVarsBuffer12<TreesLodShaderVSEntityVars> VSEntityVars;
        GpuVarsBuffer12<TreesLodShaderVSModelVars> VSModelVars;
        GpuVarsBuffer12<TreesLodShaderVSGeometryVars> VSGeomVars;
        GpuVarsBuffer12<TreesLodShaderPSSceneVars> PSSceneVars;
        GpuVarsBuffer12<TreesLodShaderPSEntityVars> PSEntityVars;

        public bool Deferred = false; //TreesLodPS_Deferred variant not ported, field kept for callers

        public TreesLodShader12()
        {
            byte[] vsbytes = PathUtil.ReadAllBytes("Shaders\\TreesLodVS.cso");
            byte[] psbytes = PathUtil.ReadAllBytes("Shaders\\TreesLodPS.cso");

            VSSceneVars = new GpuVarsBuffer12<TreesLodShaderVSSceneVars>();
            VSEntityVars = new GpuVarsBuffer12<TreesLodShaderVSEntityVars>();
            VSModelVars = new GpuVarsBuffer12<TreesLodShaderVSModelVars>();
            VSGeomVars = new GpuVarsBuffer12<TreesLodShaderVSGeometryVars>();
            PSSceneVars = new GpuVarsBuffer12<TreesLodShaderPSSceneVars>();
            PSEntityVars = new GpuVarsBuffer12<TreesLodShaderPSEntityVars>();

            var layout = new InputLayoutDescription(VertexTypeGTAV12.GetLayout(VertexType.PNCCTTTT, VertexDeclarationTypes.GTAV1));
            //ShaderManager.cs's RenderQueued always draws TreesLod batches with
            //rsSolidDblSided/rsWireframeDblSided (never single-sided) -- matching that
            //here rather than the solid default other shaders use.
            psos[VertexType.PNCCTTTT] = PipelineStates12.CreatePso(
                RootSignatures.Shared, vsbytes, psbytes, layout,
                PipelineStates12.RasterizerSolidDblSided, PipelineStates12.BlendDefault, PipelineStates12.DepthEnabled);
        }

        public override void SetShader(ID3D12GraphicsCommandList commandList)
        {
            //PSO selection happens in SetInputLayout.
        }

        public override bool SetInputLayout(ID3D12GraphicsCommandList commandList, VertexType type)
        {
            if (!psos.TryGetValue(type, out var pso)) return false;
            commandList.SetPipelineState(pso);
            return true;
        }

        public override void SetSceneVars(ID3D12GraphicsCommandList commandList, Camera camera, Shadowmap shadowmap, ShaderGlobalLights lights)
        {
            VSSceneVars.Vars.ViewProj = Matrix.Transpose(camera.ViewProjMatrix);
            VSSceneVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(0), VSSceneVars.GpuVirtualAddress);

            PSSceneVars.Vars.GlobalLights = lights.Params;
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
            VSEntityVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(1), VSEntityVars.GpuVirtualAddress);
        }

        public override void SetModelVars(ID3D12GraphicsCommandList commandList, RenderableModel model)
        {
            if (!model.UseTransform) return;
            VSModelVars.Vars.Transform = Matrix.Transpose(model.Transform);
            VSModelVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(2), VSModelVars.GpuVirtualAddress);
        }

        public override void SetGeomVars(ID3D12GraphicsCommandList commandList, RenderableGeometry geom)
        {
            var shader = geom.DrawableGeom.Shader;
            if (shader.Name.Hash == 1874959840)
            {
                int nparams = 0;
                ShaderParameter[] sparams = null;
                MetaName[] hashes = null;
                if (shader.ParametersList != null)
                {
                    nparams = shader.ParametersList.Hashes.Length;
                    hashes = shader.ParametersList.Hashes;
                    sparams = shader.ParametersList.Parameters;
                }

                for (int i = 0; i < nparams; i++)
                {
                    var h = (ShaderParamNames)shader.ParametersList.Hashes[i];
                    switch (h)
                    {
                        case ShaderParamNames.AlphaTest: VSGeomVars.Vars.AlphaTest = (Vector4)sparams[i].Data; break;
                        case ShaderParamNames.AlphaScale: VSGeomVars.Vars.AlphaScale = (Vector4)sparams[i].Data; break;
                        case ShaderParamNames.UseTreeNormals: VSGeomVars.Vars.UseTreeNormals = (Vector4)sparams[i].Data; break;
                        case ShaderParamNames.treeLod2Normal: VSGeomVars.Vars.treeLod2Normal = (Vector4)sparams[i].Data; break;
                        case ShaderParamNames.treeLod2Params: VSGeomVars.Vars.treeLod2Params = (Vector4)sparams[i].Data; break;
                    }
                }
            }
            else
            {
                VSGeomVars.Vars.AlphaTest = Vector4.Zero;
                VSGeomVars.Vars.AlphaScale = Vector4.Zero;
                VSGeomVars.Vars.UseTreeNormals = Vector4.Zero;
                VSGeomVars.Vars.treeLod2Normal = Vector4.Zero;
                VSGeomVars.Vars.treeLod2Params = Vector4.Zero;
            }

            VSGeomVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(3), VSGeomVars.GpuVirtualAddress);

            RenderableTexture12 texture = null;
            if ((geom.RenderableTextures12 != null) && (geom.RenderableTextures12.Length > 0))
            {
                for (int i = 0; i < geom.RenderableTextures12.Length; i++)
                {
                    var itex = geom.RenderableTextures12[i];
                    if (itex == null) continue;
                    switch (geom.TextureParamHashes[i])
                    {
                        case ShaderParamNames.DiffuseSampler:
                            texture = itex;
                            break;
                    }
                    if (texture != null) break;
                }

                //fallback: try get first loaded texture, same as the original's
                //while-loop that walks RenderableTextures until it finds one with
                //a valid Texture2D/ShaderResourceView.
                int index = 0;
                while (((texture == null) || !texture.IsLoaded) && (index < geom.RenderableTextures12.Length))
                {
                    texture = geom.RenderableTextures12[index];
                    index++;
                }
            }

            bool usediff = texture?.IsLoaded == true;

            PSEntityVars.Vars.EnableTexture = usediff ? 1u : 0u;
            PSEntityVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.PsCbv(1), PSEntityVars.GpuVirtualAddress);

            {
                int block = D3D12Core.AllocateTextureTableBlock();
                var psBase = D3D12Core.GetPsTextureTableCpuHandle(block);
                //every declared table slot must be written every draw -- even ones
                //with no real texture bound here -- or it's left as whatever the
                //physical ring slot last held (see CopyTextureSrvOrDefault).
                for (int i = 0; i < RootSignatures.PsSrvTableCount; i++)
                {
                    var dst = psBase; dst.Ptr += (nuint)(i * D3D12Core.SrvDescriptorSize);
                    D3D12Core.CopyTextureSrvOrDefault(dst, (i == 0 && usediff) ? texture : null);
                }
                commandList.SetGraphicsRootDescriptorTable((uint)RootSignatures.ParamPsSrvTable, D3D12Core.GetPsTextureTableGpuHandle(block));
            }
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
            VSGeomVars.Dispose();
            PSSceneVars.Dispose();
            PSEntityVars.Dispose();
        }
    }
}
