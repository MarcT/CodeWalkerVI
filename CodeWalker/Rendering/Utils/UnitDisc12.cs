using System;
using System.Collections.Generic;
using SharpDX;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace CodeWalker.Rendering
{
    /// <summary>D3D12 counterpart of UnitDisc.cs. Static geometry, self-contained (no Renderable.cs dependency).</summary>
    public class UnitDisc12 : IDisposable
    {
        public int SegmentCount { get; set; }
        public int IndexCount { get; set; }
        public ID3D12Resource VertexBuffer { get; set; }
        public ID3D12Resource IndexBuffer { get; set; }

        private VertexBufferView vbview;

        public unsafe UnitDisc12(int segmentCount, bool invert = false)
        {
            SegmentCount = segmentCount;
            List<Vector3> verts = new List<Vector3>();
            List<uint> inds = new List<uint>();
            verts.Add(Vector3.Zero);
            float incr = (float)Math.PI * 2.0f / segmentCount;
            for (int i = 0; i < segmentCount; i++)
            {
                float a = incr * i;
                float px = (float)Math.Sin(a);
                float py = (float)Math.Cos(a);
                verts.Add(new Vector3(px, py, 0));
            }
            for (int i = 0; i < segmentCount; i++)
            {
                uint ci = (uint)((i == 0) ? segmentCount : i);
                uint ni = (uint)i + 1;
                inds.Add(0);
                inds.Add(invert ? ni : ci);
                inds.Add(invert ? ci : ni);
            }
            IndexCount = inds.Count;

            int vbSize = verts.Count * sizeof(float) * 3;
            int ibSize = inds.Count * sizeof(uint);
            VertexBuffer = D3D12Utility.CreateUploadBuffer(vbSize);
            IndexBuffer = D3D12Utility.CreateUploadBuffer(ibSize);

            var vptr = VertexBuffer.Map<Vector3>(0);
            verts.ToArray().AsSpan().CopyTo(new Span<Vector3>(vptr, verts.Count));
            VertexBuffer.Unmap(0);

            var iptr = IndexBuffer.Map<uint>(0);
            inds.ToArray().AsSpan().CopyTo(new Span<uint>(iptr, inds.Count));
            IndexBuffer.Unmap(0);

            vbview = new VertexBufferView(VertexBuffer.GPUVirtualAddress, (uint)vbSize, 12);
        }

        public void Draw(ID3D12GraphicsCommandList commandList)
        {
            commandList.IASetPrimitiveTopology(Vortice.Direct3D.PrimitiveTopology.TriangleList);
            commandList.IASetVertexBuffers(0, vbview);
            commandList.IASetIndexBuffer(new IndexBufferView(IndexBuffer.GPUVirtualAddress, (uint)(IndexCount * sizeof(uint)), Format.R32_UInt));
            commandList.DrawIndexedInstanced((uint)IndexCount, 1, 0, 0, 0);
        }

        public InputElementDescription[] GetLayout()
        {
            return new[]
            {
                new InputElementDescription("POSITION", 0, Format.R32G32B32_Float, 0, 0),
            };
        }

        public void Dispose()
        {
            VertexBuffer?.Dispose();
            VertexBuffer = null;
            IndexBuffer?.Dispose();
            IndexBuffer = null;
        }
    }
}
