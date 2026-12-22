using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Vortice.Direct3D12;

namespace CodeWalker.Rendering
{
    /// <summary>
    /// D3D12 counterpart of Rendering/Utils/GpuBuffers.cs's constant- and
    /// structured-buffer helpers (GpuVarsBuffer/GpuABuffer/GpuSBuffer/
    /// GpuCBuffer/GpuBuffer). Kept as new, separate types (suffix 12) rather
    /// than editing the originals in place, so the still-D3D11 forms keep
    /// building during the phased migration.
    ///
    /// None of these allocate a descriptor-heap slot: D3D12 root descriptors
    /// (SetGraphicsRootConstantBufferView/RootShaderResourceView/
    /// RootUnorderedAccessView) bind straight to a buffer's GPU virtual
    /// address, which covers every case GpuBuffers.cs used -- a constant
    /// buffer, or a structured buffer read in a shader as StructuredBuffer&lt;T&gt;/
    /// RWStructuredBuffer&lt;T&gt;. Only real Texture2D SRVs need an actual heap
    /// slot (D3D12Core.SrvHeap), since root descriptors only support Buffer
    /// resources -- that's handled separately, in the texture-loading code
    /// ported in Phase 3.
    ///
    /// GpuTexture/GpuMultiTexture (the render-target + depth/MSAA wrappers
    /// GpuBuffers.cs also contains) are deliberately NOT ported here -- they
    /// need RTV/DSV descriptor-heap management and resource-barrier
    /// transitions that belong with Shadowmap.cs/RenderTargetSwitch.cs's
    /// Phase 4 port, not this constant-buffer-focused pass.
    /// </summary>

    /// <summary>
    /// Single-struct constant buffer (scene vars, entity vars, etc), updated
    /// once per draw call. Backed by a ring of slots rather than one fixed
    /// address: D3D12 command-list recording finishes (and every Update() call
    /// for the frame has already run) *before* the GPU executes any of it, so
    /// a single shared address would make every draw that referenced it read
    /// back whatever the *last* Update() call during that recording wrote --
    /// not what was true when each draw was recorded. A generous ring (default
    /// 8192 slots) keeps that distance between writer and reader safely inside
    /// one ring lap for realistic draw counts per frame, across however many
    /// swapchain frames may still be in flight.
    /// </summary>
    public unsafe class GpuVarsBuffer12<T> : IDisposable where T : unmanaged
    {
        //8192 was sized for VehicleForm12/PedsForm12's handful of draws per
        //frame -- WorldForm12 streams thousands of entities/geoms per frame,
        //easily wrapping the ring within a single frame's recording (same
        //hazard the doc comment above describes, just at a larger scale).
        //65536 keeps a large safety margin for realistic world-streaming
        //draw counts; memory cost is trivial (slotStride is well under 1KB).
        public const int RingSlots = 65536;

        public int Size;
        public ID3D12Resource Buffer;
        public T Vars;
        public bool Flag; //for external use, mirrors the D3D11 version

        private readonly int slotStride;
        private byte* basePtr;
        private int slot;
        private ulong currentAddress;

        public GpuVarsBuffer12()
        {
            Size = AlignTo256(Marshal.SizeOf<T>());
            slotStride = Size;
            Buffer = D3D12Utility.CreateUploadBuffer(slotStride * RingSlots);
            basePtr = Buffer.Map<byte>(0);
            currentAddress = Buffer.GPUVirtualAddress;
        }

        public void Update()
        {
            slot = (slot + 1) % RingSlots;
            *(T*)(basePtr + slot * slotStride) = Vars;
            currentAddress = Buffer.GPUVirtualAddress + (ulong)(slot * slotStride);
        }

        public ulong GpuVirtualAddress => currentAddress;

        public void BindVS(ID3D12GraphicsCommandList commandList, int rootParamIndex)
        {
            commandList.SetGraphicsRootConstantBufferView((uint)rootParamIndex, GpuVirtualAddress);
        }

        public void Dispose()
        {
            if (Buffer != null)
            {
                Buffer.Unmap(0);
                Buffer.Dispose();
                Buffer = null;
            }
        }

        internal static int AlignTo256(int size) => (size + 255) & ~255;
    }


    /// <summary>
    /// Dynamic array-of-structs constant buffer (fixed element capacity per
    /// update, e.g. a 255-bone skin matrix palette), updated per draw call.
    /// Same ring-of-slots rationale as GpuVarsBuffer12 -- see its doc comment.
    /// </summary>
    public unsafe class GpuABuffer12<T> : IDisposable where T : unmanaged
    {
        //same WorldForm12-driven bump as GpuVarsBuffer12.RingSlots above.
        public const int RingSlots = 8192;

        public int StructSize;
        public int StructCount;
        public int BufferSize;
        public ID3D12Resource Buffer;

        private readonly int slotStride;
        private byte* basePtr;
        private int slot;
        private ulong currentAddress;

        public GpuABuffer12(int count)
        {
            StructCount = count;
            StructSize = Marshal.SizeOf<T>();
            slotStride = GpuVarsBuffer12<T>.AlignTo256(StructCount * StructSize);
            BufferSize = slotStride;
            Buffer = D3D12Utility.CreateUploadBuffer(slotStride * RingSlots);
            basePtr = Buffer.Map<byte>(0);
            currentAddress = Buffer.GPUVirtualAddress;
        }

        public void Update(T[] data)
        {
            slot = (slot + 1) % RingSlots;
            int count = Math.Min(data.Length, StructCount);
            var span = new Span<T>(basePtr + slot * slotStride, count);
            data.AsSpan(0, count).CopyTo(span);
            currentAddress = Buffer.GPUVirtualAddress + (ulong)(slot * slotStride);
        }

        public ulong GpuVirtualAddress => currentAddress;

        public void Dispose()
        {
            if (Buffer != null)
            {
                Buffer.Unmap(0);
                Buffer.Dispose();
                Buffer = null;
            }
        }
    }


    /// <summary>Static structured buffer, uploaded once (bound-shape data, unit-mesh data, etc).</summary>
    public class GpuSBuffer12<T> : IDisposable where T : unmanaged
    {
        public int StructSize;
        public int StructCount;
        public int BufferSize;
        public ID3D12Resource Buffer;

        public unsafe GpuSBuffer12(T[] data)
        {
            StructCount = data.Length;
            StructSize = Marshal.SizeOf<T>();
            BufferSize = StructCount * StructSize;
            Buffer = D3D12Utility.CreateUploadBuffer(BufferSize);
            T* ptr = Buffer.Map<T>(0);
            data.AsSpan().CopyTo(new Span<T>(ptr, StructCount));
            Buffer.Unmap(0);
        }

        public ulong GpuVirtualAddress => Buffer.GPUVirtualAddress;

        public void Dispose()
        {
            if (Buffer != null)
            {
                Buffer.Dispose();
                Buffer = null;
            }
        }
    }


    /// <summary>Dynamic, growable structured buffer updated by the CPU each frame (instance batches, LOD lights, etc).</summary>
    public unsafe class GpuCBuffer12<T> : IDisposable where T : unmanaged
    {
        public int StructSize;
        public int StructCount;
        public int BufferSize;
        public int CurrentCount;
        public ID3D12Resource Buffer;
        public List<T> Data;
        public T[] DataArray;

        private T* mappedPtr;

        public GpuCBuffer12(int count)
        {
            StructCount = count;
            StructSize = Marshal.SizeOf<T>();
            BufferSize = StructCount * StructSize;
            Buffer = D3D12Utility.CreateUploadBuffer(BufferSize);
            mappedPtr = Buffer.Map<T>(0);
            Data = new List<T>(count);
            DataArray = new T[count];
        }

        public void Clear()
        {
            Data.Clear();
            CurrentCount = 0;
        }
        public bool Add(T item)
        {
            if (CurrentCount < StructCount)
            {
                Data.Add(item);
                CurrentCount++;
                return true;
            }
            return false;
        }

        public void Update()
        {
            for (int i = 0; i < CurrentCount; i++)
            {
                DataArray[i] = Data[i];
            }
            DataArray.AsSpan(0, CurrentCount).CopyTo(new Span<T>(mappedPtr, CurrentCount));
        }
        public void Update(T[] data)
        {
            data.AsSpan().CopyTo(new Span<T>(mappedPtr, data.Length));
        }

        public ulong GpuVirtualAddress => Buffer.GPUVirtualAddress;

        public void Dispose()
        {
            if (Buffer != null)
            {
                Buffer.Unmap(0);
                Buffer.Dispose();
                Buffer = null;
            }
        }
    }


    /// <summary>Read-write structured buffer for compute-shader output (PostProcessor's luminance reduction, etc).</summary>
    public class GpuRWBuffer12<T> : IDisposable where T : unmanaged
    {
        public int StructSize;
        public int ElementCount;
        public int Size;
        public ID3D12Resource Buffer;

        public GpuRWBuffer12(int elementCount)
        {
            StructSize = Marshal.SizeOf<T>();
            ElementCount = elementCount;
            Size = StructSize * elementCount;
            Buffer = D3D12Utility.CreateDefaultBuffer(Size, ResourceStates.UnorderedAccess, ResourceFlags.AllowUnorderedAccess);
        }

        public ulong GpuVirtualAddress => Buffer.GPUVirtualAddress;

        public void Dispose()
        {
            if (Buffer != null)
            {
                Buffer.Dispose();
                Buffer = null;
            }
        }
    }


    internal static class D3D12Utility
    {
        public static ID3D12Resource CreateUploadBuffer(int size)
        {
            var heapProps = new HeapProperties(HeapType.Upload);
            var desc = ResourceDescription.Buffer((ulong)size);
            return D3D12Core.Device.CreateCommittedResource(
                heapProps, HeapFlags.None, desc, ResourceStates.GenericRead);
        }

        public static ID3D12Resource CreateDefaultBuffer(int size, ResourceStates initialState, ResourceFlags flags = ResourceFlags.None)
        {
            var heapProps = new HeapProperties(HeapType.Default);
            var desc = ResourceDescription.Buffer((ulong)size, flags);
            return D3D12Core.Device.CreateCommittedResource(
                heapProps, HeapFlags.None, desc, initialState);
        }
    }
}
