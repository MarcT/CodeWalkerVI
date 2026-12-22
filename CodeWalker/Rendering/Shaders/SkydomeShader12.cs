using System;
using SharpDX;
using CodeWalker.GameFiles;
using CodeWalker.World;
using Vortice.Direct3D12;

namespace CodeWalker.Rendering
{
    /// <summary>
    /// D3D12 counterpart of SkydomeShader.cs. SkydomeShaderVSSceneVars/
    /// VSEntityVars/VSModelVars/PSSceneVars/VSSunMoonVars/PSSunMoonVars/
    /// SkySystemLocals are pure data (defined in SkydomeShader.cs) and reused
    /// as-is -- not redeclared here.
    ///
    /// Sun/moon geometry (UnitDisc/UnitQuad) is self-contained, so it's ported
    /// too (UnitDisc12/UnitQuad12), unlike most other shaders' draw methods
    /// which stub out on unported Renderable.cs types.
    ///
    /// Known simplification: the original's PS sampler (linear-wrap,
    /// comparison Always, 1x aniso) has no exact match among RootSignatures.cs's
    /// static samplers; PS s0 (anisotropic-wrap) is used as the closest
    /// approximation (same wrap addressing).
    /// </summary>
    public class SkydomeShader12 : Shader12, IDisposable
    {
        bool disposed = false;

        ID3D12PipelineState skyPso;
        ID3D12PipelineState sunPso;
        ID3D12PipelineState moonPso;

        GpuVarsBuffer12<SkydomeShaderSkySystemLocals> SkyLocalVars;
        GpuVarsBuffer12<SkydomeShaderVSSceneVars> VSSceneVars;
        GpuVarsBuffer12<SkydomeShaderVSEntityVars> VSEntityVars;
        GpuVarsBuffer12<SkydomeShaderVSModelVars> VSModelVars;
        GpuVarsBuffer12<SkydomeShaderPSSceneVars> PSSceneVars;

        GpuVarsBuffer12<SkydomeShaderVSSunMoonVars> VSSunMoonVars;
        GpuVarsBuffer12<SkydomeShaderPSSunMoonVars> PSSunMoonVars;

        UnitDisc12 sundisc;
        UnitQuad12 moonquad;

        public bool EnableHDR { get; set; }

        public SkydomeShader12()
        {
            byte[] skyvsbytes = PathUtil.ReadAllBytes("Shaders\\SkydomeVS.cso");
            byte[] skypsbytes = PathUtil.ReadAllBytes("Shaders\\SkydomePS.cso");
            byte[] sunvsbytes = PathUtil.ReadAllBytes("Shaders\\SkySunVS.cso");
            byte[] sunpsbytes = PathUtil.ReadAllBytes("Shaders\\SkySunPS.cso");
            byte[] moonvsbytes = PathUtil.ReadAllBytes("Shaders\\SkyMoonVS.cso");
            byte[] moonpsbytes = PathUtil.ReadAllBytes("Shaders\\SkyMoonPS.cso");

            SkyLocalVars = new GpuVarsBuffer12<SkydomeShaderSkySystemLocals>();
            VSSceneVars = new GpuVarsBuffer12<SkydomeShaderVSSceneVars>();
            VSEntityVars = new GpuVarsBuffer12<SkydomeShaderVSEntityVars>();
            VSModelVars = new GpuVarsBuffer12<SkydomeShaderVSModelVars>();
            PSSceneVars = new GpuVarsBuffer12<SkydomeShaderPSSceneVars>();

            VSSunMoonVars = new GpuVarsBuffer12<SkydomeShaderVSSunMoonVars>();
            PSSunMoonVars = new GpuVarsBuffer12<SkydomeShaderPSSunMoonVars>();

            sundisc = new UnitDisc12(30, true);
            moonquad = new UnitQuad12(true);

            var skyLayout = new InputLayoutDescription(VertexTypeGTAV12.GetLayout(VertexType.PTT, VertexDeclarationTypes.GTAV1));
            skyPso = PipelineStates12.CreatePso(RootSignatures.Shared, skyvsbytes, skypsbytes, skyLayout,
                PipelineStates12.RasterizerSolid, PipelineStates12.BlendDefault, PipelineStates12.DepthEnabled);

            var sunLayout = new InputLayoutDescription(sundisc.GetLayout());
            sunPso = PipelineStates12.CreatePso(RootSignatures.Shared, sunvsbytes, sunpsbytes, sunLayout,
                PipelineStates12.RasterizerSolid, PipelineStates12.BlendDefault, PipelineStates12.DepthEnabled);

            var moonLayout = new InputLayoutDescription(moonquad.GetLayout());
            moonPso = PipelineStates12.CreatePso(RootSignatures.Shared, moonvsbytes, moonpsbytes, moonLayout,
                PipelineStates12.RasterizerSolid, PipelineStates12.BlendDefault, PipelineStates12.DepthEnabled);
        }

        public override void SetShader(ID3D12GraphicsCommandList commandList)
        {
            //PSO selection happens in SetInputLayout (D3D12 bakes shader+layout+state together).
        }

        public override bool SetInputLayout(ID3D12GraphicsCommandList commandList, VertexType type)
        {
            if (type != VertexType.PTT)
            {
                return false;
            }
            commandList.SetPipelineState(skyPso);
            return true;
        }

        public void UpdateSkyLocals(Weather weather, ShaderGlobalLights lights)
        {
            var wv = weather.CurrentValues;

            float skyhdr = EnableHDR ? wv.skyHdr : Math.Min(wv.skyHdr, 1.8f);
            float sunhdr = EnableHDR ? wv.skySunHdr : Math.Min(wv.skySunHdr, 4.8f); //NO HDR - turn it down!!!
            float scathdr = EnableHDR ? wv.skySunScatterInten : Math.Min(wv.skySunScatterInten, 1.8f);
            Vector3 suncolhdr = wv.skySunCol * sunhdr;
            Vector4 azecol = wv.skyAzimuthEastCol;
            Vector4 azwcol = wv.skyAzimuthWestCol;
            Vector4 aztcol = wv.skyAzimuthTransitionCol;
            Vector4 zencol = wv.skyZenithCol;
            Vector4 zetcol = wv.skyZenithTransitionCol;
            Vector4 plncol = wv.skyPlane;

            SkyLocalVars.Vars.azimuthEastColor = azecol;
            SkyLocalVars.Vars.azimuthWestColor = azwcol;
            SkyLocalVars.Vars.azimuthTransitionColor = aztcol.XYZ();
            SkyLocalVars.Vars.azimuthTransitionPosition = wv.skyAzimuthTransition;
            SkyLocalVars.Vars.zenithColor = zencol;
            SkyLocalVars.Vars.zenithTransitionColor = zetcol;
            SkyLocalVars.Vars.zenithConstants = wv.skyZenithTransition;
            SkyLocalVars.Vars.skyPlaneColor = plncol;
            SkyLocalVars.Vars.skyPlaneParams = Vector4.Zero;
            SkyLocalVars.Vars.hdrIntensity = skyhdr;
            SkyLocalVars.Vars.sunColor = wv.skySunCol;
            SkyLocalVars.Vars.sunColorHdr = new Vector4(suncolhdr, sunhdr);
            SkyLocalVars.Vars.sunDiscColorHdr = new Vector4(wv.skySunDiscCol, wv.skySunDiscSize);
            SkyLocalVars.Vars.sunConstants.X = wv.skySunMie.X * wv.skySunMie.Y; //mie phase
            SkyLocalVars.Vars.sunConstants.Y = wv.skySunMie.Y;
            SkyLocalVars.Vars.sunConstants.Z = 0.00003f * wv.skySunInfluenceRadius;
            SkyLocalVars.Vars.sunConstants.W = wv.skySunMie.Z;
            SkyLocalVars.Vars.sunDirection = new Vector4(-lights.CurrentSunDir, 0);
            SkyLocalVars.Vars.sunPosition = new Vector4(-lights.CurrentSunDir, 0); //not used
            SkyLocalVars.Vars.cloudBaseMinusMidColour = Vector4.Zero;
            SkyLocalVars.Vars.cloudMidColour = Vector4.Zero;
            SkyLocalVars.Vars.cloudShadowMinusBaseColourTimesShadowStrength = Vector4.Zero;
            SkyLocalVars.Vars.cloudDetailConstants = Vector4.Zero;
            SkyLocalVars.Vars.cloudConstants1 = Vector4.Zero;
            SkyLocalVars.Vars.cloudConstants2 = Vector4.Zero;
            SkyLocalVars.Vars.smallCloudConstants = Vector4.Zero;
            SkyLocalVars.Vars.smallCloudColorHdr = Vector4.Zero;
            SkyLocalVars.Vars.effectsConstants = Vector4.Zero;
            SkyLocalVars.Vars.horizonLevel = 0;
            SkyLocalVars.Vars.speedConstants = Vector3.Zero;
            SkyLocalVars.Vars.starfieldIntensity = wv.skyStarsIten * 5.0f;
            SkyLocalVars.Vars.moonDirection = wv.moonDirection;
            SkyLocalVars.Vars.moonPosition = Vector3.Zero;
            SkyLocalVars.Vars.moonIntensity = wv.skyMoonIten;
            SkyLocalVars.Vars.lunarCycle = Vector4.Zero;
            SkyLocalVars.Vars.moonColor = wv.skyMoonCol;
            SkyLocalVars.Vars.noiseFrequency = 0;
            SkyLocalVars.Vars.noiseScale = 0;
            SkyLocalVars.Vars.noiseThreshold = 0;
            SkyLocalVars.Vars.noiseSoftness = 0;
            SkyLocalVars.Vars.noiseDensityOffset = 0;
            SkyLocalVars.Vars.noisePhase = Vector4.Zero;
        }

        public override void SetSceneVars(ID3D12GraphicsCommandList commandList, Camera camera, Shadowmap shadowmap, ShaderGlobalLights lights)
        {
            SkyLocalVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(0), SkyLocalVars.GpuVirtualAddress);
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.PsCbv(0), SkyLocalVars.GpuVirtualAddress);

            VSSceneVars.Vars.ViewProj = Matrix.Transpose(camera.ViewProjMatrix);
            VSSceneVars.Vars.ViewInv = Matrix.Transpose(camera.ViewInvMatrix);
            VSSceneVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(1), VSSceneVars.GpuVirtualAddress);

            PSSceneVars.Vars.LightDirection = new Vector4(lights.Params.LightDir, 0.0f);
            PSSceneVars.Vars.EnableHDR = EnableHDR ? 1u : 0u;
            PSSceneVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.PsCbv(1), PSSceneVars.GpuVirtualAddress);
        }

        public override void SetEntityVars(ID3D12GraphicsCommandList commandList, ref RenderableInst rend)
        {
            VSEntityVars.Vars.CamRel = new Vector4(rend.CamRel, 0.0f);
            VSEntityVars.Vars.Orientation = rend.Orientation;
            VSEntityVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(2), VSEntityVars.GpuVirtualAddress);
        }

        public override void SetModelVars(ID3D12GraphicsCommandList commandList, RenderableModel model)
        {
            if (!model.UseTransform) return;
            VSModelVars.Vars.Transform = Matrix.Transpose(model.Transform);
            VSModelVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(3), VSModelVars.GpuVirtualAddress);
        }

        public override void SetGeomVars(ID3D12GraphicsCommandList commandList, RenderableGeometry geom)
        {
            //don't use this version
        }

        public void SetTextures(ID3D12GraphicsCommandList commandList, RenderableTexture12 starfield)
        {
            int block = D3D12Core.AllocateTextureTableBlock();
            var psBase = D3D12Core.GetPsTextureTableCpuHandle(block);
            //every declared table slot must be written every draw -- even ones
            //with no real texture bound here -- or it's left as whatever the
            //physical ring slot last held (see CopyTextureSrvOrDefault).
            for (int i = 0; i < RootSignatures.PsSrvTableCount; i++)
            {
                var dst = psBase; dst.Ptr += (nuint)(i * D3D12Core.SrvDescriptorSize);
                D3D12Core.CopyTextureSrvOrDefault(dst, (i == 0) ? starfield : null);
            }
            commandList.SetGraphicsRootDescriptorTable((uint)RootSignatures.ParamPsSrvTable, D3D12Core.GetPsTextureTableGpuHandle(block));
        }

        public void RenderSun(ID3D12GraphicsCommandList commandList, Camera camera, Weather weather, ShaderGlobalLights lights)
        {
            commandList.SetPipelineState(sunPso);

            VSSunMoonVars.Vars.ViewProj = Matrix.Transpose(camera.ViewProjMatrix);
            VSSunMoonVars.Vars.ViewInv = Matrix.Transpose(camera.ViewInvMatrix);
            VSSunMoonVars.Vars.CamRel = new Vector4(lights.CurrentSunDir, 0);
            VSSunMoonVars.Vars.Size = new Vector2(weather.CurrentValues.skySunDiscSize * 0.008f);
            VSSunMoonVars.Vars.Offset = Vector2.Zero;
            VSSunMoonVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(0), VSSunMoonVars.GpuVirtualAddress);

            PSSunMoonVars.Vars.Colour = new Vector4(weather.CurrentValues.skySunDiscCol * weather.CurrentValues.skySunHdr, 1);
            PSSunMoonVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.PsCbv(0), PSSunMoonVars.GpuVirtualAddress);

            sundisc.Draw(commandList);
        }

        public void RenderMoon(ID3D12GraphicsCommandList commandList, Camera camera, Weather weather, ShaderGlobalLights lights, RenderableTexture12 moontex)
        {
            commandList.SetPipelineState(moonPso);

            Quaternion ori = Quaternion.Invert(Quaternion.LookAtRH(Vector3.Zero, lights.CurrentMoonDir, lights.MoonAxis));
            Matrix omat = ori.ToMatrix();

            VSSunMoonVars.Vars.ViewProj = Matrix.Transpose(camera.ViewProjMatrix);
            VSSunMoonVars.Vars.ViewInv = Matrix.Transpose(omat);
            VSSunMoonVars.Vars.CamRel = new Vector4(lights.CurrentMoonDir, 0);
            VSSunMoonVars.Vars.Size = new Vector2(weather.CurrentValues.skyMoonDiscSize * 0.008f);
            VSSunMoonVars.Vars.Offset = Vector2.Zero;
            VSSunMoonVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(0), VSSunMoonVars.GpuVirtualAddress);

            PSSunMoonVars.Vars.Colour = new Vector4(weather.CurrentValues.skyMoonCol * weather.CurrentValues.skyMoonIten, weather.CurrentValues.skyMoonIten);
            PSSunMoonVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.PsCbv(0), PSSunMoonVars.GpuVirtualAddress);

            SetTextures(commandList, moontex);

            moonquad.Draw(commandList);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;

            skyPso?.Dispose();
            sunPso?.Dispose();
            moonPso?.Dispose();

            sundisc.Dispose();
            moonquad.Dispose();

            VSSunMoonVars.Dispose();
            PSSunMoonVars.Dispose();

            SkyLocalVars.Dispose();
            VSSceneVars.Dispose();
            VSEntityVars.Dispose();
            VSModelVars.Dispose();
            PSSceneVars.Dispose();
        }
    }
}
