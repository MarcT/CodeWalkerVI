using System;
using System.Threading;
using SharpGen.Runtime;
using Vortice.Direct3D12;
using Vortice.Direct3D12.Debug;
using Vortice.DXGI;
using Vortice.Direct3D;

namespace CodeWalker.Rendering
{
    /// <summary>
    /// Shared D3D12 device/factory/command-queue, created once for the whole
    /// process. D3D11's one-device-per-form pattern doesn't fit D3D12 well
    /// (device/queue creation is heavier and meant to be shared), so every
    /// DXManager12 instance (one per render form) reuses this.
    /// </summary>
    public static class D3D12Core
    {
        /// <summary>
        /// Must match DXManager12's own FrameCount (frames-in-flight). Used by
        /// RenderableCache12's deferred-release scheme to know how many frames
        /// to let pass before it's safe to actually free a resource an evicted
        /// item's draws might still be referencing, without ever blocking on
        /// the GPU to find out (see RenderableCacheLookup12.RenderThreadSync).
        /// </summary>
        public const int GpuFramesInFlight = 2;

        /// <summary>
        /// Set once device-removed recovery has definitively failed (device
        /// recreation exhausted its retries) and there's no valid device left
        /// to render or load anything with. Without this, the render thread
        /// and content thread each kept hammering the broken device every
        /// frame/item, each hit throwing some OTHER exception (not recognised
        /// as device-removed this time, since there's no device to even ask
        /// GetDeviceRemovedReason of) and landing in a generic catch that pops
        /// a blocking MessageBox -- immediately replaced by another the instant
        /// it's dismissed, dozens of times a second. That reads as a permanent
        /// UI lockup, not the dialog storm it actually is. Checked at the top
        /// of both loops so they stop cleanly after the one terminal dialog.
        /// </summary>
        public static bool DeviceUnavailable;

        public static IDXGIFactory4 Factory { get; private set; }
        public static ID3D12Device Device { get; private set; }
        public static ID3D12CommandQueue CommandQueue { get; private set; }

        /// <summary>
        /// Shader-visible CBV/SRV/UAV heap for Texture2D SRVs only. Constant
        /// buffers and structured buffers are bound as root descriptors
        /// instead (see RootSignatures.cs) -- D3D12 root CBV/SRV/UAV params
        /// can point straight at a buffer's GPU virtual address, so none of
        /// GpuBuffers12's buffer types need a heap slot at all. Only actual
        /// textures need a real SRV descriptor + table, since root
        /// descriptors only support Buffer resources, not Texture2D.
        /// </summary>
        public static ID3D12DescriptorHeap SrvHeap { get; private set; }
        public static int SrvDescriptorSize { get; private set; }

        /// <summary>
        /// Persistent per-texture SRVs live in this separate, NON-shader-visible
        /// heap. A shader-visible heap's CPU-side descriptor handles are
        /// write-only per the D3D12 spec -- CreateShaderResourceView can target
        /// them fine, but using one as CopyDescriptorsSimple's *source* (as
        /// BindTextureTables does every draw, copying into the SrvHeap ring
        /// below) is invalid and was seen in practice as a DXGI_ERROR_DEVICE_HUNG
        /// with a "descriptor heap type that is CPU write only" debug-layer
        /// message. Keeping persistent SRVs in a CPU-only heap and copying them
        /// into the shader-visible ring at draw time is the correct split.
        /// </summary>
        private static ID3D12DescriptorHeap PersistentSrvHeap;
        private const int PersistentSrvCapacity = 49152;
        /// <summary>Per-draw block = VS texture table (t0-t2) + PS texture table (t0-t11), contiguous, VS first.</summary>
        public const int TextureTableSlotCount = RootSignatures.VsSrvTableCount + RootSignatures.PsSrvTableCount;
        //2048 was sized for VehicleForm12/PedsForm12's handful of draws per
        //frame -- WorldForm12 can easily record thousands of draws in one
        //frame (world streaming), and since all of a frame's CPU-side writes
        //happen before the GPU executes any of it (same hazard class as the
        //GpuVarsBuffer12/GpuABuffer12 fix), wrapping within a single frame
        //silently clobbers earlier draws' texture-table SRVs with later
        //draws' textures before the GPU ever reads them -- symptoms seen:
        //wrong/missing textures, then a GPU hang reading a mismatched
        //descriptor. 32768 blocks is comfortably under the ~1,000,000
        //shader-visible CBV_SRV_UAV descriptor limit (Tier 1+ hardware).
        private const int TextureTableRingBlocks = 32768;
        private const int SrvHeapCapacity = TextureTableRingBlocks * TextureTableSlotCount;
        private static int nextSrvIndex = 0;
        private static int nextTextureTableBlock = 0;
        private static readonly object srvAllocLock = new object();
        private static readonly object textureTableAllocLock = new object();

        //Fences the texture-table ring against the wraparound AllocateTextureTableBlock's
        //own doc comment flags as unfenced. All forms' command lists submit through the
        //one shared CommandQueue, so a single fence here -- signalled once per submitted
        //frame, from any thread -- gives every block a monotonically-ordered "done" value
        //regardless of which form's render thread recorded it. blockFenceValue[i] records
        //the fence value of the most recent submission that used block i (0 = never used);
        //AllocateTextureTableBlock waits on that specific value (cheap, targeted -- not a
        //WaitForAllFrames-style full stall) before handing the block out again, so the GPU
        //is guaranteed done reading it first. Confirmed needed: a native fault inside
        //ID3D12CommandQueue.ExecuteCommandList, captured via a full crash dump, traced back
        //to this exact gap during a vehicle-switch load burst.
        private static ID3D12Fence ringFence;
        private static ulong ringFenceValue = 0;
        private static readonly ulong[] blockFenceValue = new ulong[TextureTableRingBlocks];
        private static readonly object ringFenceLock = new object();
        private static readonly AutoResetEvent ringFenceEvent = new AutoResetEvent(false);
        [ThreadStatic] private static int ringFrameStartBlock;
        [ThreadStatic] private static bool ringFrameActive;

        private static readonly object initLock = new object();
        private static bool initialised = false;

        /// <summary>
        /// Set while DXManager12.HandleDeviceRemoved() is tearing down/recreating
        /// the device -- other threads (render loops, the content-load thread)
        /// check this to skip touching GPU objects mid-recovery instead of racing
        /// the teardown and throwing a second, confusing exception.
        /// </summary>
        public static volatile bool Recovering = false;

        private static ID3D12InfoQueue infoQueue;

        /// <summary>
        /// Diagnostic only, for the Phase 4 PSO-creation debugging pass -- drains
        /// the D3D12 debug layer's validation messages so a CreateGraphicsPipelineState
        /// E_INVALIDARG (otherwise just a bare HRESULT) reports the real reason.
        /// </summary>
        public static string DrainDebugMessages()
        {
            if (infoQueue == null) return null;
            int count = (int)infoQueue.NumStoredMessages;
            if (count == 0) return null;
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < count; i++)
            {
                var msg = infoQueue.GetMessage((ulong)i);
                sb.AppendLine(msg.Description);
            }
            infoQueue.ClearStoredMessages();
            return sb.ToString();
        }

        private static readonly object logFileLock = new object();

        /// <summary>
        /// Persists device-removed/recovery diagnostics to a log file next to the
        /// exe. Debug.WriteLine alone (the previous approach) only reaches a
        /// debugger -- in a normal run those messages went nowhere, so a device-
        /// removed event that recovered on its own left no trace of what
        /// actually happened. Best-effort: never let a logging failure surface
        /// as its own exception during an already-abnormal recovery path.
        /// </summary>
        public static void LogToFile(string message)
        {
            try
            {
                lock (logFileLock)
                {
                    string path = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "CodeWalker_D3D12.log");
                    System.IO.File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + message + Environment.NewLine + Environment.NewLine);
                }
            }
            catch { }
        }

        public static void EnsureInitialised()
        {
            if (initialised) return;
            lock (initLock)
            {
                if (initialised) return;
                CreateDeviceObjects();
                initialised = true;
            }
        }

        /// <summary>
        /// Checks whether an exception from a D3D12/DXGI call represents the GPU
        /// device being lost (DEVICE_REMOVED/DEVICE_HUNG/DEVICE_RESET/DRIVER_INTERNAL_ERROR).
        /// Once this happens, every object bound to the old Device is permanently
        /// unusable; recovery means recreating the device and everything on top
        /// of it from scratch.
        /// </summary>
        public static bool IsDeviceRemoved(Exception ex)
        {
            if (ex is SharpGen.Runtime.SharpGenException sge)
            {
                int code = sge.ResultCode.Code;
                return (code == unchecked((int)0x887A0005))  //DXGI_ERROR_DEVICE_REMOVED
                    || (code == unchecked((int)0x887A0006))  //DXGI_ERROR_DEVICE_HUNG
                    || (code == unchecked((int)0x887A0007))  //DXGI_ERROR_DEVICE_RESET
                    || (code == unchecked((int)0x887A0020)); //DXGI_ERROR_DRIVER_INTERNAL_ERROR
            }
            return false;
        }

        /// <summary>
        /// Diagnostic only -- reports which specific HRESULT ID3D12Device.GetDeviceRemovedReason()
        /// returns. Distinguishes an actual GPU/driver reset or hang (nothing an
        /// app can prevent) from something more specific.
        /// </summary>
        public static string DescribeDeviceRemoved()
        {
            string reasonStr;
            try
            {
                var reason = Device?.DeviceRemovedReason ?? Result.Ok;
                reasonStr = "GetDeviceRemovedReason: 0x" + ((uint)reason.Code).ToString("X8") + " (" + reason.Code + ")";
            }
            catch (Exception ex)
            {
                reasonStr = "GetDeviceRemovedReason query failed: " + ex.Message;
            }

            var debugMsgs = DrainDebugMessages();
            if (debugMsgs != null)
            {
                reasonStr += "\n\nDebug layer messages leading up to removal:\n" + debugMsgs;
            }
            return reasonStr;
        }

        /// <summary>
        /// Tears down and recreates the shared device/factory/queue/SRV heap after
        /// a device-removed event. Doesn't touch per-form swapchains/PSOs/cached
        /// GPU resources -- those are all bound to the now-dead device too, and
        /// are the caller's responsibility to recreate/reload afterwards (see
        /// DXManager12.HandleDeviceRemoved, which orchestrates the whole recovery).
        /// </summary>
        public static void Recreate()
        {
            lock (initLock)
            {
                initialised = false;

                uploadCommandList?.Dispose(); uploadCommandList = null;
                uploadAllocator?.Dispose(); uploadAllocator = null;
                uploadFence?.Dispose(); uploadFence = null;
                uploadFenceValue = 0;

                ringFence?.Dispose(); ringFence = null;
                ringFenceValue = 0;
                Array.Clear(blockFenceValue, 0, blockFenceValue.Length);
                nextTextureTableBlock = 0;

                SrvHeap?.Dispose(); SrvHeap = null;
                PersistentSrvHeap?.Dispose(); PersistentSrvHeap = null;
                infoQueue?.Dispose(); infoQueue = null;
                CommandQueue?.Dispose(); CommandQueue = null;
                Device?.Dispose(); Device = null;
                Factory?.Dispose(); Factory = null;

                nextSrvIndex = 0;
                nextTextureTableBlock = 0;

                CreateDeviceObjects();
                initialised = true;
            }
        }

        private static void CreateDeviceObjects()
        {
            if (D3D12.D3D12GetDebugInterface<ID3D12Debug>(out var debugInterface).Success)
            {
                debugInterface.EnableDebugLayer();
                //GPU-Based Validation catches what the GPU actually does with a
                //command list (uninitialized descriptors, resources freed while
                //still referenced) -- the plain debug layer above only validates
                //API calls at record time. It slows every load and draw down
                //massively, so it's opt-in: set CODEWALKER_GBV=1 to diagnose a
                //device-removed crash.
                if ((Environment.GetEnvironmentVariable("CODEWALKER_GBV") == "1")
                    && (debugInterface.QueryInterfaceOrNull<ID3D12Debug1>() is ID3D12Debug1 debug1))
                {
                    debug1.SetEnableGPUBasedValidation(true);
                    debug1.Dispose();
                }
                debugInterface.Dispose();
            }

            if (DXGI.CreateDXGIFactory2(false, out IDXGIFactory4 factory).Failure)
            {
                throw new Exception("Unable to create DXGI factory for D3D12.");
            }
            Factory = factory;

            //Right after a device-removed event, the very first D3D12CreateDevice
            //attempt can spuriously fail even though a retry a moment later
            //succeeds (the driver/adapter can take a moment to actually settle).
            //A few short-delayed retries turn that transient failure into a
            //successful recovery instead of a dead, unrecoverable form.
            ID3D12Device device = null;
            Exception failure = null;
            //Seen genuinely insufficient: 5 attempts/300ms gave up while the
            //adapter was still settling, surfacing as a hard, unrecoverable
            //"unable to initialise" failure for a device that (based on a
            //later successful relaunch) wasn't actually unrecoverable -- just
            //slower to come back than this budget allowed. GPU-Based
            //Validation in particular makes recreation noticeably slower.
            const int maxAttempts = 10;
            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                try
                {
                    if (D3D12.D3D12CreateDevice(null, FeatureLevel.Level_11_0, out device).Success)
                    {
                        failure = null;
                        break;
                    }
                    device = null;
                }
                catch (Exception ex)
                {
                    device = null;
                    failure = ex;
                }
                if (attempt < maxAttempts)
                {
                    System.Threading.Thread.Sleep(500);
                }
            }

            if (device == null)
            {
                var msg = "CodeWalker was unable to initialise the D3D12 graphics device. Please ensure your system meets the minimum requirements and that your graphics drivers are up to date.";
                if (failure != null)
                {
                    msg += "\n\nException info: " + failure.ToString();
                }
                throw new Exception(msg);
            }
            Device = device;

            infoQueue = Device.QueryInterfaceOrNull<ID3D12InfoQueue>();

            var queueDesc = new CommandQueueDescription(CommandListType.Direct);
            CommandQueue = Device.CreateCommandQueue(queueDesc);

            var srvHeapDesc = new DescriptorHeapDescription(
                DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView,
                SrvHeapCapacity,
                DescriptorHeapFlags.ShaderVisible);
            SrvHeap = Device.CreateDescriptorHeap(srvHeapDesc);
            SrvDescriptorSize = (int)Device.GetDescriptorHandleIncrementSize(
                DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView);

            var persistentSrvHeapDesc = new DescriptorHeapDescription(
                DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView,
                PersistentSrvCapacity,
                DescriptorHeapFlags.None);
            PersistentSrvHeap = Device.CreateDescriptorHeap(persistentSrvHeapDesc);

            //One reusable "null" SRV descriptor (CreateShaderResourceView with a
            //null resource reads as all-zero per the D3D12 spec) for shaders'
            //BindTextureTables-style helpers to copy into any texture-table
            //slot that has no real texture bound. Without this, a material
            //missing an optional texture (bump/spec/detail/etc) left that
            //slot's ring-heap descriptor completely unwritten -- genuinely
            //uninitialized GPU memory on a just-recreated heap, or a stale
            //leftover descriptor from whatever draw last used that physical
            //ring slot otherwise. Confirmed via GPU-Based Validation: "Draw,
            //Uninitialized descriptor accessed" right before a real device
            //removal/crash during a vehicle-switch load burst.
            int nullSrvSlot = AllocateSrvSlot();
            NullSrvCpuHandle = GetSrvCpuHandle(nullSrvSlot);
            var nullSrvDesc = new ShaderResourceViewDescription
            {
                Format = Format.R8G8B8A8_UNorm,
                ViewDimension = Vortice.Direct3D12.ShaderResourceViewDimension.Texture2D,
                Shader4ComponentMapping = 0x1688, //D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING
                Texture2D = new Texture2DShaderResourceView { MipLevels = 1 },
            };
            Device.CreateShaderResourceView(null, nullSrvDesc, NullSrvCpuHandle);

            ringFence = Device.CreateFence(0, FenceFlags.None);
        }

        /// <summary>See the comment where this is created in CreateDeviceObjects.</summary>
        public static CpuDescriptorHandle NullSrvCpuHandle { get; private set; }

        /// <summary>
        /// Bump-allocates one slot in the shared texture-SRV heap. There's no
        /// free-list -- texture SRVs live for the process lifetime in
        /// practice (RenderableCache evicts the textures themselves, not
        /// individual heap slots), so a simple bump allocator is enough.
        /// </summary>
        public static int AllocateSrvSlot()
        {
            lock (srvAllocLock)
            {
                if (nextSrvIndex >= PersistentSrvCapacity)
                {
                    throw new Exception("D3D12 texture SRV heap exhausted.");
                }
                return nextSrvIndex++;
            }
        }
        /// <summary>CPU handle, in the non-shader-visible persistent heap, for a slot allocated by AllocateSrvSlot.</summary>
        public static CpuDescriptorHandle GetSrvCpuHandle(int slot)
        {
            var handle = PersistentSrvHeap.GetCPUDescriptorHandleForHeapStart();
            handle.Ptr += (nuint)(slot * SrvDescriptorSize);
            return handle;
        }

        /// <summary>
        /// Allocates the next block (TextureTableSlotCount contiguous slots) in
        /// the per-draw texture-table ring, which is the entirety of the
        /// shader-visible SrvHeap (persistent per-texture SRVs live in the
        /// separate non-shader-visible PersistentSrvHeap instead -- see its
        /// summary). Unlike AllocateSrvSlot, these blocks are reused -- a draw
        /// call copies its active textures' SRVs into the next block and binds
        /// that block's table, so the same physical slots get overwritten by
        /// later draws. Fenced against wraparound via ringFence/blockFenceValue
        /// (see their declaration) -- if the ring has wrapped back around to a
        /// block the GPU might still be reading (a prior frame's submission
        /// hasn't been confirmed complete yet), this blocks on that frame's
        /// specific fence value before handing the block out again. Confirmed
        /// via a crash dump that this gap was real: a native fault inside
        /// ID3D12CommandQueue.ExecuteCommandList during a vehicle-switch load
        /// burst, consistent with the GPU reading a descriptor a later draw
        /// had already overwritten.
        /// </summary>
        public static int AllocateTextureTableBlock()
        {
            int block;
            lock (textureTableAllocLock)
            {
                block = nextTextureTableBlock;
                nextTextureTableBlock = (nextTextureTableBlock + 1) % TextureTableRingBlocks;
            }
            ulong pending = blockFenceValue[block];
            if ((pending != 0) && (ringFence != null) && (ringFence.CompletedValue < pending))
            {
                lock (ringFenceLock) //SetEventOnCompletion/WaitOne on a shared event isn't safe for concurrent callers
                {
                    if (ringFence.CompletedValue < pending)
                    {
                        ringFence.SetEventOnCompletion(pending, ringFenceEvent);
                        ringFenceEvent.WaitOne();
                    }
                }
            }
            return block * TextureTableSlotCount;
        }

        /// <summary>
        /// Call once at the start of a frame's recording (before any draws), from
        /// the thread that will record that frame -- remembers where the ring
        /// pointer currently sits so EndRingFrameAndSignal can tag every block
        /// this frame uses. [ThreadStatic] since multiple forms' render threads
        /// can each be mid-recording their own frame concurrently, all drawing
        /// from the one shared ring.
        /// </summary>
        public static void BeginRingFrame()
        {
            lock (textureTableAllocLock)
            {
                ringFrameStartBlock = nextTextureTableBlock;
            }
            ringFrameActive = true;
        }

        /// <summary>
        /// Call right after ExecuteCommandList for a frame that called
        /// BeginRingFrame. Assigning this frame's fence value here (not at
        /// BeginRingFrame time) guarantees values are handed out in actual
        /// submission order even if multiple forms' frames are recorded out of
        /// that order on different threads -- a fence signalled out of order
        /// would make CompletedValue jump around non-monotonically, breaking
        /// every wait check above.
        /// </summary>
        public static void EndRingFrameAndSignal(ID3D12CommandQueue queue)
        {
            if (!ringFrameActive) return;
            ringFrameActive = false;
            int start = ringFrameStartBlock;
            int end;
            lock (textureTableAllocLock)
            {
                end = nextTextureTableBlock;
            }
            if (start == end) return; //no blocks allocated this frame

            ulong v;
            lock (ringFenceLock)
            {
                v = ++ringFenceValue;
                queue.Signal(ringFence, v);
            }
            if (end > start)
            {
                for (int i = start; i < end; i++) blockFenceValue[i] = v;
            }
            else //wrapped past the end of the ring
            {
                for (int i = start; i < TextureTableRingBlocks; i++) blockFenceValue[i] = v;
                for (int i = 0; i < end; i++) blockFenceValue[i] = v;
            }
        }
        private static CpuDescriptorHandle GetRingCpuHandle(int slot)
        {
            var handle = SrvHeap.GetCPUDescriptorHandleForHeapStart();
            handle.Ptr += (nuint)(slot * SrvDescriptorSize);
            return handle;
        }
        private static GpuDescriptorHandle GetRingGpuHandle(int slot)
        {
            var handle = SrvHeap.GetGPUDescriptorHandleForHeapStart();
            handle.Ptr += (ulong)(slot * SrvDescriptorSize);
            return handle;
        }
        /// <summary>CPU handle for the VS sub-range (t0-t2) of a block allocated by AllocateTextureTableBlock.</summary>
        public static CpuDescriptorHandle GetVsTextureTableCpuHandle(int baseSlot) => GetRingCpuHandle(baseSlot);
        public static GpuDescriptorHandle GetVsTextureTableGpuHandle(int baseSlot) => GetRingGpuHandle(baseSlot);
        /// <summary>CPU handle for the PS sub-range (t0-t11) of a block allocated by AllocateTextureTableBlock.</summary>
        public static CpuDescriptorHandle GetPsTextureTableCpuHandle(int baseSlot) => GetRingCpuHandle(baseSlot + RootSignatures.VsSrvTableCount);
        public static GpuDescriptorHandle GetPsTextureTableGpuHandle(int baseSlot) => GetRingGpuHandle(baseSlot + RootSignatures.VsSrvTableCount);

        /// <summary>
        /// Writes a texture-table slot -- the real texture's SRV if it's bound
        /// and loaded, otherwise NullSrvCpuHandle. Every declared table slot
        /// (VS t0-t2, PS t0-t11) must be written via this on every draw, even
        /// ones the material has no real texture for -- skipping the write
        /// entirely (the previous approach) left that physical ring slot's
        /// descriptor as whatever it last was: genuinely uninitialized on a
        /// freshly (re)created heap, or a stale descriptor from a past draw
        /// otherwise, either of which the GPU can fault reading.
        /// </summary>
        public static void CopyTextureSrvOrDefault(CpuDescriptorHandle dst, RenderableTexture12 tex)
        {
            var src = ((tex != null) && tex.IsLoaded) ? tex.CpuHandle : NullSrvCpuHandle;
            Device.CopyDescriptorsSimple(1, dst, src, DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView);
        }

        private static ID3D12CommandAllocator uploadAllocator;
        private static ID3D12GraphicsCommandList uploadCommandList;
        private static ID3D12Fence uploadFence;
        private static ulong uploadFenceValue;
        private static readonly object uploadLock = new object();

        /// <summary>
        /// Records and submits a one-shot copy-queue-style upload (e.g. a
        /// texture upload-heap -> default-heap copy), then blocks until the
        /// GPU finishes it. Content loading happens off the render thread on
        /// its own schedule (see RenderableCache), so a simple synchronous
        /// submit-and-wait is fine here -- this isn't the per-frame hot path
        /// DXManager12's fence/frame-in-flight machinery exists for.
        /// </summary>
        public static void ExecuteAndWait(Action<ID3D12GraphicsCommandList> record)
        {
            EnsureInitialised();
            lock (uploadLock)
            {
                if (uploadAllocator == null)
                {
                    uploadAllocator = Device.CreateCommandAllocator(CommandListType.Direct);
                    uploadCommandList = Device.CreateCommandList<ID3D12GraphicsCommandList>(CommandListType.Direct, uploadAllocator, null);
                    uploadFence = Device.CreateFence(0, FenceFlags.None);
                }
                else
                {
                    uploadAllocator.Reset();
                    uploadCommandList.Reset(uploadAllocator);
                }

                record(uploadCommandList);

                uploadCommandList.Close();
                CommandQueue.ExecuteCommandList(uploadCommandList);

                uploadFenceValue++;
                CommandQueue.Signal(uploadFence, uploadFenceValue);
                if (uploadFence.CompletedValue < uploadFenceValue)
                {
                    using var evt = new System.Threading.AutoResetEvent(false);
                    uploadFence.SetEventOnCompletion(uploadFenceValue, evt);
                    evt.WaitOne();
                }
            }
        }
    }
}
