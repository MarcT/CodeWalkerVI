using System;
using SharpDX;
using CodeWalker.GameFiles;
using CodeWalker.World;
using Vortice.Direct3D;
using Vortice.Direct3D12;

namespace CodeWalker.Rendering
{
    /// <summary>
    /// D3D12 counterpart of WidgetShader.cs -- draws editor gizmos (move/rotate/scale
    /// widgets). No vertex layout, no Renderable.cs dependency, no textures: the VS
    /// pulls per-vertex data from a StructuredBuffer&lt;WidgetShaderVertex&gt; via
    /// SV_VertexID, bound as a raw buffer SRV at VS t0. D3D12 root descriptors only
    /// cover Buffer resources via CBV/SRV/UAV root params, and RootSignatures.cs's
    /// VS SRV table (t0-t2) is already a descriptor-table slot, not a root SRV --
    /// easiest fix is to write a Buffer-type SRV descriptor directly into that
    /// table's t0 sub-slot (same mechanism BasicShader12 uses for Texture2D SRVs,
    /// just a different ShaderResourceViewDescription.ViewDimension) rather than
    /// adding a new root signature param.
    ///
    /// Three PSOs (line list / line strip / triangle list) since D3D12 bakes
    /// primitive topology into the PSO, unlike D3D11's per-draw
    /// InputAssembler.PrimitiveTopology assignment. Default raster/blend/depth
    /// state, same deferred-combinatorics simplification as every other Shader12.
    /// </summary>
    public class WidgetShader12 : Shader12, IDisposable
    {
        bool disposed = false;

        ID3D12PipelineState psoLines;
        ID3D12PipelineState psoLineStrip;
        ID3D12PipelineState psoTriangles;
        ID3D12PipelineState currentPso;

        GpuVarsBuffer12<WidgetShaderSceneVars> SceneVars;
        GpuCBuffer12<WidgetShaderVertex> Vertices;

        public WidgetShader12()
        {
            byte[] vsbytes = PathUtil.ReadAllBytes("Shaders\\WidgetVS.cso");
            byte[] psbytes = PathUtil.ReadAllBytes("Shaders\\WidgetPS.cso");

            //no input layout -- the VS pulls vertex data from the StructuredBuffer via SV_VertexID.
            var layout = new InputLayoutDescription();

            psoLines = PipelineStates12.CreatePso(RootSignatures.Shared, vsbytes, psbytes, layout,
                PipelineStates12.RasterizerSolid, PipelineStates12.BlendDefault, PipelineStates12.DepthEnabled,
                topology: PrimitiveTopologyType.Line);
            psoLineStrip = PipelineStates12.CreatePso(RootSignatures.Shared, vsbytes, psbytes, layout,
                PipelineStates12.RasterizerSolid, PipelineStates12.BlendDefault, PipelineStates12.DepthEnabled,
                topology: PrimitiveTopologyType.Line);
            psoTriangles = PipelineStates12.CreatePso(RootSignatures.Shared, vsbytes, psbytes, layout,
                PipelineStates12.RasterizerSolid, PipelineStates12.BlendDefault, PipelineStates12.DepthEnabled,
                topology: PrimitiveTopologyType.Triangle);

            SceneVars = new GpuVarsBuffer12<WidgetShaderSceneVars>();
            Vertices = new GpuCBuffer12<WidgetShaderVertex>(150); //should be more than needed....
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Vertices.Dispose();
            SceneVars.Dispose();
            psoLines.Dispose();
            psoLineStrip.Dispose();
            psoTriangles.Dispose();
        }

        public override void SetShader(ID3D12GraphicsCommandList commandList)
        {
            //PSO selection happens per-draw via SetTopology, since topology is baked
            //into the PSO under D3D12 -- nothing stage-specific to bind here.
        }

        public override bool SetInputLayout(ID3D12GraphicsCommandList commandList, VertexType type)
        {
            return true; //no vertex buffer / input layout used at all
        }

        public override void SetSceneVars(ID3D12GraphicsCommandList commandList, Camera camera, Shadowmap shadowmap, ShaderGlobalLights lights)
        {
            SceneVars.Vars.ViewProj = Matrix.Transpose(camera.ViewProjMatrix);
            SceneVars.Update();
            commandList.SetGraphicsRootConstantBufferView((uint)RootSignatures.VsCbv(0), SceneVars.GpuVirtualAddress);
        }
        public override void SetEntityVars(ID3D12GraphicsCommandList commandList, ref RenderableInst rend)
        {
        }
        public override void SetModelVars(ID3D12GraphicsCommandList commandList, RenderableModel model)
        {
        }
        public override void SetGeomVars(ID3D12GraphicsCommandList commandList, RenderableGeometry geom)
        {
        }

        /// <summary>
        /// Writes Vertices' current contents as a raw StructuredBuffer SRV into the
        /// VS texture table's t0 sub-slot, then binds the table. Allocates a fresh
        /// ring block per call, same as BasicShader12's BindTextureTables.
        /// </summary>
        void BindVertexBuffer(ID3D12GraphicsCommandList commandList)
        {
            Vertices.Update();

            int block = D3D12Core.AllocateTextureTableBlock();
            var vsBase = D3D12Core.GetVsTextureTableCpuHandle(block);
            //every declared table slot must be written every draw -- even ones
            //with no real texture bound here -- or it's left as whatever the
            //physical ring slot last held (see D3D12Core.CopyTextureSrvOrDefault).
            for (int i = 1; i < RootSignatures.VsSrvTableCount; i++)
            {
                var d = vsBase; d.Ptr += (nuint)(i * D3D12Core.SrvDescriptorSize);
                D3D12Core.CopyTextureSrvOrDefault(d, null);
            }
            var dst = vsBase;

            var srvDesc = new ShaderResourceViewDescription
            {
                Format = Vortice.DXGI.Format.Unknown,
                ViewDimension = Vortice.Direct3D12.ShaderResourceViewDimension.Buffer,
                Shader4ComponentMapping = 0x1688, //D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING
                Buffer = new BufferShaderResourceView
                {
                    FirstElement = 0,
                    NumElements = (uint)Vertices.CurrentCount,
                    StructureByteStride = (uint)Vertices.StructSize,
                    Flags = BufferShaderResourceViewFlags.None,
                },
            };
            D3D12Core.Device.CreateShaderResourceView(Vertices.Buffer, srvDesc, dst);

            commandList.SetGraphicsRootDescriptorTable((uint)RootSignatures.ParamVsSrvTable, D3D12Core.GetVsTextureTableGpuHandle(block));
        }

        void DrawCurrent(ID3D12GraphicsCommandList commandList, ID3D12PipelineState pso, PrimitiveTopology topology, int vertCount)
        {
            if (currentPso != pso)
            {
                commandList.SetPipelineState(pso);
                currentPso = pso;
            }
            BindVertexBuffer(commandList);
            commandList.IASetPrimitiveTopology(topology);
            commandList.DrawInstanced((uint)vertCount, 1, 0, 0);
        }

        public void DrawDefaultWidget(ID3D12GraphicsCommandList commandList, Camera cam, Vector3 camrel, Quaternion ori, float size)
        {
            SetShader(commandList);
            commandList.SetGraphicsRootSignature(RootSignatures.Shared); //no-op if already bound by DXManager12, kept for parity with D3D11's SetShader

            SceneVars.Vars.Mode = 0; //vertices mode
            SceneVars.Vars.CamRel = camrel;
            SetSceneVars(commandList, cam, null, null);

            Vector3 xdir = ori.Multiply(Vector3.UnitX);
            Vector3 ydir = ori.Multiply(Vector3.UnitY);
            Vector3 zdir = ori.Multiply(Vector3.UnitZ);
            Color4 xcolour = new Color4(0.8f, 0.0f, 0.0f, 1.0f);
            Color4 ycolour = new Color4(0.8f, 0.0f, 0.0f, 1.0f);
            Color4 zcolour = new Color4(0.5f, 0.5f, 0.5f, 1.0f);

            Vector3[] axes = { xdir, ydir, zdir };
            Vector3[] sides = { ydir, xdir, xdir };
            Color4[] colours = { xcolour, ycolour, zcolour };

            float linestart = 0.0f * size;
            float lineend = 1.0f * size;
            float arrowstart = 0.9f * size;
            float arrowend = 1.0f * size;
            float arrowrad = 0.05f * size;

            Vertices.Clear();

            for (int i = 0; i < 3; i++)
            {
                Color4 axcol = colours[i];

                Vertices.Add(new WidgetShaderVertex(axes[i] * linestart, axcol));
                Vertices.Add(new WidgetShaderVertex(axes[i] * lineend, axcol));

                Vector3 astart = axes[i] * arrowstart;
                Vector3 aend = axes[i] * arrowend;
                Vector3 aside = sides[i] * arrowrad;
                Vertices.Add(new WidgetShaderVertex(aend, axcol));
                Vertices.Add(new WidgetShaderVertex(astart + aside, axcol));
                Vertices.Add(new WidgetShaderVertex(aend, axcol));
                Vertices.Add(new WidgetShaderVertex(astart - aside, axcol));
            }

            DrawCurrent(commandList, psoLines, PrimitiveTopology.LineList, Vertices.CurrentCount);
        }

        public void DrawPositionWidget(ID3D12GraphicsCommandList commandList, Camera cam, Vector3 camrel, Quaternion ori, float size, WidgetAxis selax)
        {
            SetShader(commandList);

            SceneVars.Vars.Mode = 0;
            SceneVars.Vars.CamRel = camrel;
            SetSceneVars(commandList, cam, null, null);

            Vector3 xdir = ori.Multiply(Vector3.UnitX);
            Vector3 ydir = ori.Multiply(Vector3.UnitY);
            Vector3 zdir = ori.Multiply(Vector3.UnitZ);
            Color4 xcolour = new Color4(1.0f, 0.0f, 0.0f, 1.0f);
            Color4 ycolour = new Color4(0.0f, 1.0f, 0.0f, 1.0f);
            Color4 zcolour = new Color4(0.0f, 0.0f, 1.0f, 1.0f);
            Color4 selaxcol = new Color4(1.0f, 1.0f, 0.0f, 1.0f);
            Color4 selplcol = new Color4(1.0f, 1.0f, 0.0f, 0.5f);

            Vector3[] axes = { xdir, ydir, zdir };
            Vector3[] sides1 = { ydir, zdir, xdir };
            Vector3[] sides2 = { zdir, xdir, ydir };
            WidgetAxis[] sideax1 = { WidgetAxis.Y, WidgetAxis.Z, WidgetAxis.X };
            WidgetAxis[] sideax2 = { WidgetAxis.Z, WidgetAxis.X, WidgetAxis.Y };
            Color4[] colours = { xcolour, ycolour, zcolour };
            Color4[] coloursdark = { xcolour * 0.5f, ycolour * 0.5f, zcolour * 0.5f };
            for (int i = 0; i < 3; i++) coloursdark[i].Alpha = 1.0f;

            float linestart = 0.2f * size;
            float lineend = 1.0f * size;
            float sideval = 0.4f * size;
            float arrowstart = 1.0f * size;
            float arrowend = 1.33f * size;
            float arrowrad = 0.06f * size;

            float hexx = 0.5f;
            float hexy = 0.86602540378443864676372317075294f;
            Vector2[] arrowv =
            {
                new Vector2(-1, 0) * arrowrad,
                new Vector2(-hexx, hexy) * arrowrad,
                new Vector2(hexx, hexy) * arrowrad,
                new Vector2(1, 0) * arrowrad,
                new Vector2(hexx, -hexy) * arrowrad,
                new Vector2(-hexx, -hexy) * arrowrad,
                new Vector2(-1, 0) * arrowrad
            };

            Vertices.Clear();

            for (int i = 0; i < 3; i++)
            {
                WidgetAxis sa = (WidgetAxis)(1 << i);
                bool axsel = ((selax & sa) > 0);
                Color4 axcol = axsel ? selaxcol : colours[i];

                Vector3 ax = axes[i] * sideval;
                Vector3 s1 = sides1[i] * sideval;
                Vector3 s2 = sides2[i] * sideval;
                Color4 sc1 = (axsel && ((selax & sideax1[i]) > 0)) ? selaxcol : colours[i];
                Color4 sc2 = (axsel && ((selax & sideax2[i]) > 0)) ? selaxcol : colours[i];
                Vertices.Add(new WidgetShaderVertex(ax, sc1));
                Vertices.Add(new WidgetShaderVertex(ax + s1, sc1));
                Vertices.Add(new WidgetShaderVertex(ax, sc2));
                Vertices.Add(new WidgetShaderVertex(ax + s2, sc2));

                Vertices.Add(new WidgetShaderVertex(axes[i] * linestart, axcol));
                Vertices.Add(new WidgetShaderVertex(axes[i] * lineend, axcol));
            }

            DrawCurrent(commandList, psoLines, PrimitiveTopology.LineList, Vertices.CurrentCount);

            Vertices.Clear();

            for (int i = 0; i < 3; i++)
            {
                Vector3 aend = axes[i] * arrowend;
                Vector3 astart = axes[i] * arrowstart;
                for (int n = 0; n < 6; n++)
                {
                    Vector2 a1 = arrowv[n];
                    Vector2 a2 = arrowv[n + 1];
                    Vector3 ap1 = astart + sides1[i] * a1.Y + sides2[i] * a1.X;
                    Vector3 ap2 = astart + sides1[i] * a2.Y + sides2[i] * a2.X;
                    Vertices.Add(new WidgetShaderVertex(aend, colours[i]));
                    Vertices.Add(new WidgetShaderVertex(ap1, colours[i]));
                    Vertices.Add(new WidgetShaderVertex(ap2, colours[i]));
                    Vertices.Add(new WidgetShaderVertex(astart, coloursdark[i]));
                    Vertices.Add(new WidgetShaderVertex(ap2, coloursdark[i]));
                    Vertices.Add(new WidgetShaderVertex(ap1, coloursdark[i]));
                }

                WidgetAxis sa = (WidgetAxis)(1 << i);
                if (((selax & sa) > 0))
                {
                    Vector3 ax = axes[i] * sideval;
                    for (int n = i + 1; n < 3; n++)
                    {
                        WidgetAxis tsa = (WidgetAxis)(1 << n);
                        if (((selax & tsa) > 0))
                        {
                            Vector3 tax = axes[n] * sideval;
                            Vertices.Add(new WidgetShaderVertex(Vector3.Zero, selplcol));
                            Vertices.Add(new WidgetShaderVertex(ax, selplcol));
                            Vertices.Add(new WidgetShaderVertex(tax, selplcol));
                            Vertices.Add(new WidgetShaderVertex(tax + ax, selplcol));
                            Vertices.Add(new WidgetShaderVertex(tax, selplcol));
                            Vertices.Add(new WidgetShaderVertex(ax, selplcol));
                        }
                    }
                }
            }

            DrawCurrent(commandList, psoTriangles, PrimitiveTopology.TriangleList, Vertices.CurrentCount);
        }

        public void DrawRotationWidget(ID3D12GraphicsCommandList commandList, Camera cam, Vector3 camrel, Quaternion ori, float size, WidgetAxis selax, WidgetAxis drawax)
        {
            SetShader(commandList);

            SceneVars.Vars.Mode = 0;
            SceneVars.Vars.CamRel = camrel;
            SetSceneVars(commandList, cam, null, null);

            Vector3 xdir = ori.Multiply(Vector3.UnitX);
            Vector3 ydir = ori.Multiply(Vector3.UnitY);
            Vector3 zdir = ori.Multiply(Vector3.UnitZ);
            Color4 xcolour = new Color4(1.0f, 0.0f, 0.0f, 1.0f);
            Color4 ycolour = new Color4(0.0f, 1.0f, 0.0f, 1.0f);
            Color4 zcolour = new Color4(0.0f, 0.0f, 1.0f, 1.0f);
            Color4 icolour = new Color4(0.5f, 0.5f, 0.5f, 1.0f);
            Color4 ocolour = new Color4(0.7f, 0.7f, 0.7f, 1.0f);
            Color4 scolour = new Color4(1.0f, 1.0f, 0.0f, 1.0f);

            Vector3[] axes = { xdir, ydir, zdir };
            Color4[] colours = { xcolour, ycolour, zcolour };

            float linestart = 0.0f * size;
            float lineend = 0.3f * size;
            float ocircsize = 1.0f * size;
            float icircsize = 0.75f * size;

            Vertices.Clear();

            for (int i = 0; i < 3; i++)
            {
                WidgetAxis sa = (WidgetAxis)(1 << i);
                bool axsel = ((selax & sa) > 0);
                Color4 axcol = axsel ? colours[i] : icolour;

                Vertices.Add(new WidgetShaderVertex(axes[i] * linestart, axcol));
                Vertices.Add(new WidgetShaderVertex(axes[i] * lineend, axcol));
            }

            DrawCurrent(commandList, psoLines, PrimitiveTopology.LineList, Vertices.CurrentCount);

            Vector3 sdir = Vector3.Normalize(camrel);
            float ad1 = Math.Abs(Vector3.Dot(sdir, Vector3.UnitY));
            float ad2 = Math.Abs(Vector3.Dot(sdir, Vector3.UnitZ));
            Vector3 ax1 = Vector3.Normalize(Vector3.Cross(sdir, (ad1 > ad2) ? Vector3.UnitY : Vector3.UnitZ));
            Vector3 ax2 = Vector3.Normalize(Vector3.Cross(sdir, ax1));

            int segcount = 40;
            int vertcount = segcount + 1;
            SceneVars.Vars.Mode = 1; //arc mode
            SceneVars.Vars.SegScale = ((float)Math.PI) * 2.0f / segcount;
            SceneVars.Vars.SegOffset = 0.0f;
            SceneVars.Vars.Axis1 = ax1;
            SceneVars.Vars.Axis2 = ax2;
            SceneVars.Vars.CullBack = 0;

            //arc/circle draws don't go through Vertices (no vertex data needed, VS
            //generates positions from SceneVars via SV_VertexID) -- still need a
            //bound (even if unused) VS t0 table since the root signature always
            //expects one; reuse BindVertexBuffer with whatever's currently in
            //Vertices (harmless, PS/VS arc-mode path doesn't read it).

            if (drawax == WidgetAxis.XYZ)
            {
                SceneVars.Vars.Size = ocircsize;
                SceneVars.Vars.Colour = (selax == WidgetAxis.XYZ) ? scolour : ocolour;
                SetSceneVars(commandList, cam, null, null);
                DrawArc(commandList, vertcount);
            }

            SceneVars.Vars.Size = icircsize;
            SceneVars.Vars.Colour = icolour;
            SetSceneVars(commandList, cam, null, null);
            DrawArc(commandList, vertcount);

            SceneVars.Vars.Size = icircsize;
            SceneVars.Vars.CullBack = 1;

            if ((drawax & WidgetAxis.X) != 0)
            {
                SceneVars.Vars.SegOffset = 0.0f;
                SceneVars.Vars.Axis1 = ydir;
                SceneVars.Vars.Axis2 = zdir;
                SceneVars.Vars.Colour = (selax == WidgetAxis.X) ? scolour : xcolour;
                SetSceneVars(commandList, cam, null, null);
                DrawArc(commandList, vertcount);
            }

            if ((drawax & WidgetAxis.Y) != 0)
            {
                SceneVars.Vars.SegOffset = 0.0f;
                SceneVars.Vars.Axis1 = xdir;
                SceneVars.Vars.Axis2 = zdir;
                SceneVars.Vars.Colour = (selax == WidgetAxis.Y) ? scolour : ycolour;
                SetSceneVars(commandList, cam, null, null);
                DrawArc(commandList, vertcount);
            }

            if ((drawax & WidgetAxis.Z) != 0)
            {
                SceneVars.Vars.SegOffset = 0.0f;
                SceneVars.Vars.Axis1 = xdir;
                SceneVars.Vars.Axis2 = ydir;
                SceneVars.Vars.Colour = (selax == WidgetAxis.Z) ? scolour : zcolour;
                SetSceneVars(commandList, cam, null, null);
                DrawArc(commandList, vertcount);
            }
        }

        void DrawArc(ID3D12GraphicsCommandList commandList, int vertCount)
        {
            if (currentPso != psoLineStrip)
            {
                commandList.SetPipelineState(psoLineStrip);
                currentPso = psoLineStrip;
            }
            BindVertexBuffer(commandList);
            commandList.IASetPrimitiveTopology(PrimitiveTopology.LineStrip);
            commandList.DrawInstanced((uint)vertCount, 1, 0, 0);
        }

        public void DrawScaleWidget(ID3D12GraphicsCommandList commandList, Camera cam, Vector3 camrel, Quaternion ori, float size, WidgetAxis selax)
        {
            SetShader(commandList);

            SceneVars.Vars.Mode = 0;
            SceneVars.Vars.CamRel = camrel;
            SetSceneVars(commandList, cam, null, null);

            Vector3 xdir = ori.Multiply(Vector3.UnitX);
            Vector3 ydir = ori.Multiply(Vector3.UnitY);
            Vector3 zdir = ori.Multiply(Vector3.UnitZ);
            Color4 xcolour = new Color4(1.0f, 0.0f, 0.0f, 1.0f);
            Color4 ycolour = new Color4(0.0f, 1.0f, 0.0f, 1.0f);
            Color4 zcolour = new Color4(0.0f, 0.0f, 1.0f, 1.0f);
            Color4 selaxcol = new Color4(1.0f, 1.0f, 0.0f, 1.0f);
            Color4 selplcol = new Color4(1.0f, 1.0f, 0.0f, 0.5f);

            Vector3[] axes = { xdir, ydir, zdir };
            Vector3[] sides1 = { ydir, zdir, xdir };
            Vector3[] sides2 = { zdir, xdir, ydir };
            WidgetAxis[] sideax1 = { WidgetAxis.Y, WidgetAxis.Z, WidgetAxis.X };
            Color4[] colours = { xcolour, ycolour, zcolour };
            Color4[] coloursn = { ycolour, zcolour, xcolour };
            Color4[] coloursdark = { xcolour * 0.5f, ycolour * 0.5f, zcolour * 0.5f };
            for (int i = 0; i < 3; i++) coloursdark[i].Alpha = 1.0f;

            float linestart = 0.0f * size;
            float lineend = 1.33f * size;
            float innertri = 0.7f * size;
            float outertri = 1.0f * size;
            float cubestart = 1.28f * size;
            float cubeend = 1.33f * size;
            float cubesize = 0.025f * size;

            Vertices.Clear();

            for (int i = 0; i < 3; i++)
            {
                WidgetAxis sa = (WidgetAxis)(1 << i);
                bool axsel = ((selax & sa) > 0);
                Color4 axcol = axsel ? selaxcol : colours[i];

                WidgetAxis triaxn = sideax1[i];
                bool trisel = axsel && ((selax & triaxn) > 0);
                Color4 tricol = trisel ? selaxcol : colours[i];
                Color4 trincol = trisel ? selaxcol : coloursn[i];

                Vector3 inner1 = axes[i] * innertri;
                Vector3 inner2 = sides1[i] * innertri;
                Vector3 innera = (inner1 + inner2) * 0.5f;
                Vector3 outer1 = axes[i] * outertri;
                Vector3 outer2 = sides1[i] * outertri;
                Vector3 outera = (outer1 + outer2) * 0.5f;

                Vertices.Add(new WidgetShaderVertex(inner1, tricol));
                Vertices.Add(new WidgetShaderVertex(innera, tricol));
                Vertices.Add(new WidgetShaderVertex(innera, trincol));
                Vertices.Add(new WidgetShaderVertex(inner2, trincol));
                Vertices.Add(new WidgetShaderVertex(outer1, tricol));
                Vertices.Add(new WidgetShaderVertex(outera, tricol));
                Vertices.Add(new WidgetShaderVertex(outera, trincol));
                Vertices.Add(new WidgetShaderVertex(outer2, trincol));

                Vertices.Add(new WidgetShaderVertex(axes[i] * linestart, axcol));
                Vertices.Add(new WidgetShaderVertex(axes[i] * lineend, axcol));
            }

            DrawCurrent(commandList, psoLines, PrimitiveTopology.LineList, Vertices.CurrentCount);

            Vertices.Clear();

            for (int i = 0; i < 3; i++)
            {
                Vector3 cend = axes[i] * cubeend;
                Vector3 cstart = axes[i] * cubestart;
                Vector3 cside1 = sides1[i] * cubesize;
                Vector3 cside2 = sides2[i] * cubesize;
                Vector3 cv1 = cstart + cside1 - cside2;
                Vector3 cv2 = cstart - cside1 - cside2;
                Vector3 cv3 = cend + cside1 - cside2;
                Vector3 cv4 = cend - cside1 - cside2;
                Vector3 cv5 = cstart + cside1 + cside2;
                Vector3 cv6 = cstart - cside1 + cside2;
                Vector3 cv7 = cend + cside1 + cside2;
                Vector3 cv8 = cend - cside1 + cside2;
                Color4 col = colours[i];
                Color4 cold = coloursdark[i];
                Vertices.Add(new WidgetShaderVertex(cv1, cold));
                Vertices.Add(new WidgetShaderVertex(cv2, cold));
                Vertices.Add(new WidgetShaderVertex(cv5, cold));
                Vertices.Add(new WidgetShaderVertex(cv5, cold));
                Vertices.Add(new WidgetShaderVertex(cv2, cold));
                Vertices.Add(new WidgetShaderVertex(cv6, cold));
                Vertices.Add(new WidgetShaderVertex(cv3, col));
                Vertices.Add(new WidgetShaderVertex(cv4, col));
                Vertices.Add(new WidgetShaderVertex(cv7, col));
                Vertices.Add(new WidgetShaderVertex(cv7, col));
                Vertices.Add(new WidgetShaderVertex(cv4, col));
                Vertices.Add(new WidgetShaderVertex(cv8, col));
                Vertices.Add(new WidgetShaderVertex(cv1, col));
                Vertices.Add(new WidgetShaderVertex(cv2, col));
                Vertices.Add(new WidgetShaderVertex(cv3, col));
                Vertices.Add(new WidgetShaderVertex(cv3, col));
                Vertices.Add(new WidgetShaderVertex(cv2, col));
                Vertices.Add(new WidgetShaderVertex(cv4, col));
                Vertices.Add(new WidgetShaderVertex(cv5, col));
                Vertices.Add(new WidgetShaderVertex(cv6, col));
                Vertices.Add(new WidgetShaderVertex(cv7, col));
                Vertices.Add(new WidgetShaderVertex(cv7, col));
                Vertices.Add(new WidgetShaderVertex(cv6, col));
                Vertices.Add(new WidgetShaderVertex(cv8, col));
                Vertices.Add(new WidgetShaderVertex(cv1, col));
                Vertices.Add(new WidgetShaderVertex(cv5, col));
                Vertices.Add(new WidgetShaderVertex(cv3, col));
                Vertices.Add(new WidgetShaderVertex(cv3, col));
                Vertices.Add(new WidgetShaderVertex(cv5, col));
                Vertices.Add(new WidgetShaderVertex(cv7, col));
                Vertices.Add(new WidgetShaderVertex(cv2, col));
                Vertices.Add(new WidgetShaderVertex(cv6, col));
                Vertices.Add(new WidgetShaderVertex(cv4, col));
                Vertices.Add(new WidgetShaderVertex(cv4, col));
                Vertices.Add(new WidgetShaderVertex(cv6, col));
                Vertices.Add(new WidgetShaderVertex(cv8, col));

                if (selax == WidgetAxis.XYZ)
                {
                    Vertices.Add(new WidgetShaderVertex(Vector3.Zero, selplcol));
                    Vertices.Add(new WidgetShaderVertex(axes[i] * innertri, selplcol));
                    Vertices.Add(new WidgetShaderVertex(sides1[i] * innertri, selplcol));
                }
                else
                {
                    WidgetAxis sa = (WidgetAxis)(1 << i);
                    WidgetAxis na = sideax1[i];
                    if (((selax & sa) > 0) && ((selax & na) > 0))
                    {
                        Vertices.Add(new WidgetShaderVertex(axes[i] * innertri, selplcol));
                        Vertices.Add(new WidgetShaderVertex(sides1[i] * innertri, selplcol));
                        Vertices.Add(new WidgetShaderVertex(axes[i] * outertri, selplcol));
                        Vertices.Add(new WidgetShaderVertex(axes[i] * outertri, selplcol));
                        Vertices.Add(new WidgetShaderVertex(sides1[i] * innertri, selplcol));
                        Vertices.Add(new WidgetShaderVertex(sides1[i] * outertri, selplcol));
                    }
                }
            }

            DrawCurrent(commandList, psoTriangles, PrimitiveTopology.TriangleList, Vertices.CurrentCount);
        }
    }
}
