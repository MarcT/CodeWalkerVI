using System;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace CodeWalker.Rendering
{
    /// <summary>D3D12 counterpart of UnitQuad.cs. Static geometry, self-contained (no Renderable.cs dependency).</summary>
    public class UnitQuad12 : IDisposable
    {
        public ID3D12Resource VertexBuffer { get; set; }
        public ID3D12Resource IndexBuffer { get; set; }

        private VertexBufferView vbview;

        public unsafe UnitQuad12(bool invert = false)
        {
            float[] verts =
            {
                //position (x4), texture (x2)
                -1.0f, -1.0f, 0.0f, 1.0f, 0.0f, 1.0f,       1.0f, -1.0f, 0.0f, 1.0f, 1.0f, 1.0f,
                -1.0f,  1.0f, 0.0f, 1.0f, 0.0f, 0.0f,       1.0f,  1.0f, 0.0f, 1.0f, 1.0f, 0.0f,
            };
            uint[] inds = invert
                ? new uint[] { 0u, 1u, 2u, 1u, 3u, 2u }
                : new uint[] { 0u, 2u, 1u, 1u, 2u, 3u };

            int vbSize = verts.Length * sizeof(float);
            int ibSize = inds.Length * sizeof(uint);
            VertexBuffer = D3D12Utility.CreateUploadBuffer(vbSize);
            IndexBuffer = D3D12Utility.CreateUploadBuffer(ibSize);

            var vptr = VertexBuffer.Map<float>(0);
            verts.AsSpan().CopyTo(new Span<float>(vptr, verts.Length));
            VertexBuffer.Unmap(0);

            var iptr = IndexBuffer.Map<uint>(0);
            inds.AsSpan().CopyTo(new Span<uint>(iptr, inds.Length));
            IndexBuffer.Unmap(0);

            vbview = new VertexBufferView(VertexBuffer.GPUVirtualAddress, (uint)vbSize, 24);
        }

        public void Draw(ID3D12GraphicsCommandList commandList)
        {
            commandList.IASetPrimitiveTopology(Vortice.Direct3D.PrimitiveTopology.TriangleList);
            commandList.IASetVertexBuffers(0, vbview);
            commandList.IASetIndexBuffer(new IndexBufferView(IndexBuffer.GPUVirtualAddress, 6 * sizeof(uint), Format.R32_UInt));
            commandList.DrawIndexedInstanced(6, 1, 0, 0, 0);
        }

        public InputElementDescription[] GetLayout()
        {
            return new[]
            {
                new InputElementDescription("POSITION", 0, Format.R32G32B32A32_Float, 0, 0),
                new InputElementDescription("TEXCOORD", 0, Format.R32G32_Float, 16, 0),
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
