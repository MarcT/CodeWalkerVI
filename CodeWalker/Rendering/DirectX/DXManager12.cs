using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Forms;
using Vortice.Direct3D12;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace CodeWalker.Rendering
{
    /// <summary>
    /// D3D12 counterpart of DXManager. One instance per render form, but all
    /// instances share the single ID3D12Device/CommandQueue in D3D12Core.
    /// Mirrors DXManager's threading/resize/shutdown model (Running/Rendering/
    /// Resizing flags, bounded-wait Cleanup) since that part is presentation-
    /// model logic, not a D3D11-specific concept.
    /// </summary>
    public class DXManager12 : IDisposable
    {
        private const int FrameCount = 2;

        private DXForm12 dxform;

        public IDXGISwapChain3 SwapChain { get; private set; }
        public ID3D12DescriptorHeap RtvHeap { get; private set; }
        private int rtvDescriptorSize;
        private ID3D12Resource[] renderTargets = new ID3D12Resource[FrameCount];
        private ID3D12DescriptorHeap dsvHeap;
        private ID3D12Resource depthBuffer;
        public CpuDescriptorHandle DsvHandle => dsvHeap.GetCPUDescriptorHandleForHeapStart();
        private ID3D12CommandAllocator[] commandAllocators = new ID3D12CommandAllocator[FrameCount];
        private ID3D12GraphicsCommandList commandList;
        private ID3D12Fence fence;
        private ulong[] fenceValues = new ulong[FrameCount];
        private ulong nextFenceValue = 1;
        private AutoResetEvent fenceEvent;
        private int frameIndex;

        private volatile bool Running = false;
        private volatile bool Rendering = false;
        private volatile bool Resizing = false;
        private object syncroot = new object();
        private System.Drawing.Size beginSize;

        public Color4 ClearColour { get; set; } = new Color4(0.2f, 0.4f, 0.6f, 1.0f);

        private static readonly object instancesLock = new object();
        private static readonly HashSet<DXManager12> instances = new HashSet<DXManager12>();

        public bool Init(DXForm12 form)
        {
            dxform = form;

            try
            {
                D3D12Core.EnsureInitialised();
                RootSignatures.EnsureCreated();

                CreateDeviceResources(form.Form.ClientSize.Width, form.Form.ClientSize.Height);

                dxform.Form.Load += Dxform_Load;
                dxform.Form.FormClosing += Dxform_FormClosing;
                dxform.Form.ClientSizeChanged += Dxform_ClientSizeChanged;
                dxform.Form.ResizeBegin += DxForm_ResizeBegin;
                dxform.Form.ResizeEnd += DxForm_ResizeEnd;

                lock (instancesLock) instances.Add(this);

                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show("Unable to initialise DirectX12.\n" + ex.Message, "CodeWalker - Error!");
                return false;
            }
        }

        /// <summary>
        /// Creates the swapchain + RTV/DSV heaps + per-frame command allocators/
        /// list/fence -- split out of Init() so device-removed recovery can
        /// rebuild just this part against a freshly recreated D3D12Core.Device,
        /// without re-wiring the Form event handlers a second time.
        /// </summary>
        private void CreateDeviceResources(int width, int height)
        {
            var swapChainDesc = new SwapChainDescription1
            {
                BufferCount = FrameCount,
                Width = (uint)width,
                Height = (uint)height,
                Format = Format.R8G8B8A8_UNorm,
                BufferUsage = Usage.RenderTargetOutput,
                SwapEffect = SwapEffect.FlipDiscard,
                SampleDescription = new SampleDescription(1, 0),
            };

            using (var tempSwapChain = D3D12Core.Factory.CreateSwapChainForHwnd(
                D3D12Core.CommandQueue, dxform.Form.Handle, swapChainDesc))
            {
                SwapChain = tempSwapChain.QueryInterface<IDXGISwapChain3>();
            }

            D3D12Core.Factory.MakeWindowAssociation(dxform.Form.Handle, WindowAssociationFlags.IgnoreAll);

            frameIndex = (int)SwapChain.CurrentBackBufferIndex;

            var rtvHeapDesc = new DescriptorHeapDescription(DescriptorHeapType.RenderTargetView, FrameCount);
            RtvHeap = D3D12Core.Device.CreateDescriptorHeap(rtvHeapDesc);
            rtvDescriptorSize = (int)D3D12Core.Device.GetDescriptorHandleIncrementSize(DescriptorHeapType.RenderTargetView);

            CreateRenderTargets();

            var dsvHeapDesc = new DescriptorHeapDescription(DescriptorHeapType.DepthStencilView, 1);
            dsvHeap = D3D12Core.Device.CreateDescriptorHeap(dsvHeapDesc);
            CreateDepthBuffer((int)swapChainDesc.Width, (int)swapChainDesc.Height);

            for (int i = 0; i < FrameCount; i++)
            {
                commandAllocators[i] = D3D12Core.Device.CreateCommandAllocator(CommandListType.Direct);
            }

            commandList = D3D12Core.Device.CreateCommandList<ID3D12GraphicsCommandList>(
                CommandListType.Direct, commandAllocators[frameIndex], null);
            commandList.Close();

            fence = D3D12Core.Device.CreateFence(0, FenceFlags.None);
            fenceEvent = new AutoResetEvent(false);

            nextFenceValue = 1;
            for (int i = 0; i < FrameCount; i++) fenceValues[i] = 0;
        }

        /// <summary>
        /// Disposes everything CreateDeviceResources created, without touching
        /// the Form event wiring -- the counterpart used both by Cleanup() (app
        /// shutdown) and by device-removed recovery (where these objects are
        /// already dead, so disposing them is just bookkeeping).
        /// </summary>
        private void ReleaseDeviceResources()
        {
            ReleaseRenderTargets();
            RtvHeap?.Dispose(); RtvHeap = null;
            ReleaseDepthBuffer();
            dsvHeap?.Dispose(); dsvHeap = null;
            commandList?.Dispose(); commandList = null;
            for (int i = 0; i < FrameCount; i++) { commandAllocators[i]?.Dispose(); commandAllocators[i] = null; }
            fence?.Dispose(); fence = null;
            fenceEvent?.Dispose(); fenceEvent = null;
            SwapChain?.Dispose(); SwapChain = null;
        }

        private void CreateRenderTargets()
        {
            var rtvHandle = RtvHeap.GetCPUDescriptorHandleForHeapStart();
            for (int i = 0; i < FrameCount; i++)
            {
                renderTargets[i] = SwapChain.GetBuffer<ID3D12Resource>((uint)i);
                D3D12Core.Device.CreateRenderTargetView(renderTargets[i], null, rtvHandle);
                rtvHandle.Ptr += (nuint)rtvDescriptorSize;
            }
        }
        private void ReleaseRenderTargets()
        {
            for (int i = 0; i < FrameCount; i++)
            {
                renderTargets[i]?.Dispose();
                renderTargets[i] = null;
            }
        }

        //reverse-Z convention (matches ShaderManager.cs's dsEnabled: Comparison.GreaterEqual,
        //cleared to 0.0f, not the usual 1.0f) -- see DXManager.cs's ClearDepth for the D3D11 original.
        private void CreateDepthBuffer(int width, int height)
        {
            var desc = ResourceDescription.Texture2D(Format.D32_Float, (uint)width, (uint)height, 1, 1);
            desc.Flags = ResourceFlags.AllowDepthStencil;
            depthBuffer = D3D12Core.Device.CreateCommittedResource(
                new HeapProperties(HeapType.Default), HeapFlags.None, desc, ResourceStates.DepthWrite,
                new ClearValue(Format.D32_Float, 0.0f, 0));
            D3D12Core.Device.CreateDepthStencilView(depthBuffer, null, DsvHandle);
        }
        private void ReleaseDepthBuffer()
        {
            depthBuffer?.Dispose();
            depthBuffer = null;
        }

        private void WaitForGpu(int index)
        {
            //fence is null if device creation/recreation failed (e.g. the
            //device-removed recovery path's D3D12Core.Recreate() throwing) --
            //closing the form afterward hit this unguarded via Cleanup().
            if (fence == null) return;
            if (fence.CompletedValue < fenceValues[index])
            {
                fence.SetEventOnCompletion(fenceValues[index], fenceEvent);
                fenceEvent.WaitOne();
            }
        }
        /// <summary>
        /// Full CPU/GPU sync across every frame-in-flight slot -- stronger than
        /// WaitForGpu(frameIndex) alone, which (with FrameCount==2) only proves
        /// frame N-2 is GPU-complete, not N-1. Needed before disposing any GPU
        /// resource a still-in-flight command list might still be reading --
        /// D3D12 has no D3D11-style automatic deferred destruction, so freeing
        /// such a resource's memory while the GPU is mid-read is a real
        /// use-after-free (see Renderer12.BeginRender's call site).
        /// </summary>
        public void WaitForAllFrames()
        {
            for (int i = 0; i < FrameCount; i++)
            {
                WaitForGpu(i);
            }
        }

        private void Cleanup()
        {
            lock (instancesLock) instances.Remove(this);

            Running = false;
            int count = 0;
            while (Rendering && (count < 1000))
            {
                Thread.Sleep(1);
                count++;
            }

            WaitForAllFrames();

            dxform.CleanupScene();

            ReleaseDeviceResources();
        }

        /// <summary>Stops the render loop without any of Cleanup()'s teardown, for device-removed recovery.</summary>
        private void PauseForRecovery()
        {
            Running = false;
            int count = 0;
            while (Rendering && (count < 1000))
            {
                Thread.Sleep(1);
                count++;
            }
        }

        private void Resize()
        {
            if (Resizing) return;
            Monitor.Enter(syncroot);

            int width = dxform.Form.ClientSize.Width;
            int height = dxform.Form.ClientSize.Height;
            if ((width == 0) || (height == 0))
            {
                Monitor.Exit(syncroot);
                return;
            }

            try
            {
                WaitForAllFrames();
                ReleaseRenderTargets();
                ReleaseDepthBuffer();

                SwapChain.ResizeBuffers((uint)FrameCount, (uint)width, (uint)height, Format.Unknown, SwapChainFlags.None);
                frameIndex = (int)SwapChain.CurrentBackBufferIndex;

                CreateRenderTargets();
                CreateDepthBuffer(width, height);
            }
            catch (Exception ex)
            {
                //seen from a maximize/restore double-resize (two ClientSizeChanged
                //events back to back) tripping ResizeBuffers/GetBuffer into
                //DXGI_ERROR_INVALID_CALL -- previously this left syncroot locked
                //forever (RenderLoop's TryEnter would spin failing every frame)
                //and the exception went fully unhandled up through WndProc,
                //crashing the app. Recover the same way device-removed does
                //(full device/swapchain recreation) instead of leaving a half-
                //torn-down swapchain around.
                string resizeFailInfo = "D3D12 resize failed, recovering device.\n" + ex;
                System.Diagnostics.Debug.WriteLine(resizeFailInfo);
                D3D12Core.LogToFile(resizeFailInfo);
                Monitor.Exit(syncroot);
                try
                {
                    HandleDeviceRemoved();
                }
                catch (Exception recreateEx)
                {
                    D3D12Core.LogToFile("D3D12 device recreation failed after resize failure; giving up.\n" + recreateEx);
                    D3D12Core.DeviceUnavailable = true;
                    MessageBox.Show("D3D12 device was lost and could not be recreated!\n" + recreateEx);
                }
                return;
            }

            Monitor.Exit(syncroot);

            dxform.BuffersResized(width, height);
        }

        private void Dxform_Load(object sender, EventArgs e)
        {
            dxform.InitScene();
            StartRenderLoop();
        }
        private void Dxform_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (!e.Cancel)
            {
                if (!dxform.ConfirmQuit())
                {
                    e.Cancel = true;
                }
            }
            if (!e.Cancel)
            {
                Cleanup();
            }
        }
        private void Dxform_ClientSizeChanged(object sender, EventArgs e)
        {
            Resize();
        }
        private void DxForm_ResizeBegin(object sender, EventArgs e)
        {
            beginSize = dxform.Form.ClientSize;
            Resizing = true;
        }
        private void DxForm_ResizeEnd(object sender, EventArgs e)
        {
            Resizing = false;
            if (dxform.Form.ClientSize != beginSize)
            {
                Resize();
            }
        }

        private void StartRenderLoop()
        {
            Running = true;
            new Thread(new ThreadStart(RenderLoop)) { IsBackground = true }.Start();
        }
        private void RenderLoop()
        {
            while (Running)
            {
                while (Resizing)
                {
                    Thread.Sleep(1);
                }
                while (dxform.Form.WindowState == FormWindowState.Minimized)
                {
                    Thread.Sleep(10);
                    if (dxform.Form.IsDisposed) return;
                }
                if (Form.ActiveForm == null)
                {
                    Thread.Sleep(100);
                    if (dxform.Form.IsDisposed) return;
                }

                Rendering = true;
                if (!Monitor.TryEnter(syncroot, 50))
                {
                    Rendering = false;
                    Thread.Sleep(10);
                    continue;
                }

                try
                {
                    if (dxform.Form.IsDisposed)
                    {
                        Monitor.Exit(syncroot);
                        Rendering = false;
                        return;
                    }

                    if (!D3D12Core.Recovering)
                    {
                        RenderFrame();
                    }
                }
                catch (Exception ex)
                {
                    //an exception partway through RenderFrame leaves commandList open (never
                    //Close()'d/ExecuteCommandList'd) -- the next frame's commandAllocators[frameIndex].Reset()
                    //would then fail with E_FAIL since D3D12 requires every command list ever
                    //allocated from an allocator to be closed before that allocator can reset.
                    try { commandList.Close(); } catch { }

                    if (D3D12Core.IsDeviceRemoved(ex))
                    {
                        //Logged, not shown -- a blocking MessageBox here would stall recovery
                        //until the user dismisses it (confirmed: recovery only ran once "OK"
                        //was clicked), making an already-recovering device look hung. Also
                        //persisted to a log file since Debug.WriteLine alone is invisible
                        //without a debugger attached -- a recovered-on-its-own event used to
                        //leave zero trace of what actually happened.
                        string removedInfo = "D3D12 device removed (RenderLoop).\n" + D3D12Core.DescribeDeviceRemoved() + "\n\nOriginal exception:\n" + ex;
                        System.Diagnostics.Debug.WriteLine(removedInfo);
                        D3D12Core.LogToFile(removedInfo);

                        Monitor.Exit(syncroot);
                        Rendering = false;
                        try
                        {
                            HandleDeviceRemoved(); //recreates everything and starts a fresh render thread per instance, including this one
                        }
                        catch (Exception recreateEx)
                        {
                            //HandleDeviceRemoved() can itself fail (CreateDeviceObjects()
                            //exhausting its retries) -- this used to be unguarded, so that
                            //failure went unhandled on this render thread (not the UI
                            //thread), killing the whole process with no dialog and nothing
                            //logged (see RenderableCacheLookup12.LoadProc's matching fix).
                            D3D12Core.LogToFile("D3D12 device recreation failed after device-removed (RenderLoop); giving up.\n" + recreateEx);
                            D3D12Core.DeviceUnavailable = true;
                            MessageBox.Show("D3D12 device was lost and could not be recreated!\n" + recreateEx);
                        }
                        return; //let the fresh thread take over -- don't fall through to this stale loop's bottom
                    }

                    if (D3D12Core.DeviceUnavailable)
                    {
                        //Device is confirmed unrecoverable (see above) -- without this,
                        //every subsequent frame attempt throws some OTHER exception now
                        //that there's no valid device (not recognised as device-removed,
                        //since there's no device left to even ask why), landing right
                        //back here and popping another blocking MessageBox the instant
                        //the last one's dismissed -- dozens of times a second. That reads
                        //as the whole app being permanently locked up, when it's actually
                        //a dialog storm. Stop silently instead of dialoguing forever.
                        Rendering = false;
                        return;
                    }

                    MessageBox.Show("Error rendering D3D12 frame!\n" + ex.ToString());
                }

                Monitor.Exit(syncroot);
                Rendering = false;
            }
        }

        /// <summary>
        /// Orchestrates recovery from DXGI_ERROR_DEVICE_REMOVED (etc) across every
        /// live DXManager12 (and the Renderer/ShaderManager/RenderableCache behind
        /// each one): pauses all render loops, tears down and recreates the shared
        /// D3D12Core device + each form's swapchain/RTV/DSV, rebuilds the shared
        /// root signatures and every shader's PSOs, and drops all cached GPU
        /// resources (vertex/index buffers, texture SRVs) so they transparently
        /// reload against the new device on next use. Safe to call from any
        /// thread (render loop or content-load thread) and reentrant -- only the
        /// first caller actually does the work.
        /// </summary>
        public static void HandleDeviceRemoved()
        {
            lock (instancesLock)
            {
                if (D3D12Core.Recovering) return;
                D3D12Core.Recovering = true;
            }

            List<DXManager12> targets;
            lock (instancesLock) targets = new List<DXManager12>(instances);

            try
            {
                foreach (var inst in targets)
                {
                    try { inst.PauseForRecovery(); } catch { }
                }
                foreach (var inst in targets)
                {
                    try { inst.dxform.DeviceLost(); } catch { } //Renderer12.DeviceDestroyed() + RenderableCache.ClearAll()
                }
                foreach (var inst in targets)
                {
                    try { inst.ReleaseDeviceResources(); } catch { } //old device is gone; disposing is just bookkeeping
                }

                RootSignatures.Reset();
                D3D12Core.Recreate();
                RootSignatures.EnsureCreated(); //must happen before any PSO rebuild below (DeviceRestored() -> ShaderManager12 ctor) references RootSignatures.Shared

                foreach (var inst in targets)
                {
                    try
                    {
                        inst.CreateDeviceResources(inst.dxform.Form.ClientSize.Width, inst.dxform.Form.ClientSize.Height);
                        inst.dxform.DeviceRestored(); //Renderer12.DeviceCreated(width, height) -- rebuilds PSOs against the new device/root signature
                    }
                    catch (Exception ex)
                    {
                        D3D12Core.LogToFile("Failed to recreate D3D12 device resources after device-removed recovery.\n" + ex);
                        MessageBox.Show("Failed to recreate D3D12 device resources after device-removed recovery!\n" + ex.ToString());
                    }
                }
            }
            finally
            {
                D3D12Core.Recovering = false;
            }

            foreach (var inst in targets)
            {
                try { inst.StartRenderLoop(); } catch { }
            }
        }

        private void RenderFrame()
        {
            WaitForGpu(frameIndex);

            commandAllocators[frameIndex].Reset();
            commandList.Reset(commandAllocators[frameIndex], null);

            commandList.ResourceBarrierTransition(renderTargets[frameIndex], ResourceStates.Present, ResourceStates.RenderTarget);

            var rtvHandle = RtvHeap.GetCPUDescriptorHandleForHeapStart();
            rtvHandle.Ptr += (nuint)(frameIndex * rtvDescriptorSize);

            commandList.OMSetRenderTargets(rtvHandle, DsvHandle);
            commandList.ClearRenderTargetView(rtvHandle, ClearColour);
            commandList.ClearDepthStencilView(DsvHandle, ClearFlags.Depth, 0.0f, 0); //reverse-Z: far=0

            //viewport/scissor are dynamic command-list state in D3D12 (not baked into the
            //PSO like D3D11's DXManager.cs ctx.Rasterizer.SetViewport did once at resize time)
            //-- they don't persist across Reset(), so they must be set every frame or nothing
            //rasterizes to the screen at all.
            int width = dxform.Form.ClientSize.Width;
            int height = dxform.Form.ClientSize.Height;
            commandList.RSSetViewport(new Vortice.Mathematics.Viewport(width, height));
            commandList.RSSetScissorRect(new Vortice.Mathematics.RectI(width, height));

            //every shader's per-draw texture binding (RootSignatures.TextureTableCount
            //descriptor table) and persistent texture SRVs both live in this one heap --
            //see D3D12Core's heap-layout comments. Only one CBV/SRV/UAV heap can be bound
            //at a time, so this must happen before any draw call on this command list.
            commandList.SetDescriptorHeaps(D3D12Core.SrvHeap);
            commandList.SetGraphicsRootSignature(RootSignatures.Shared);

            D3D12Core.BeginRingFrame(); //must bracket every AllocateTextureTableBlock call RenderScene makes
            dxform.RenderScene(commandList);

            commandList.ResourceBarrierTransition(renderTargets[frameIndex], ResourceStates.RenderTarget, ResourceStates.Present);

            commandList.Close();
            D3D12Core.CommandQueue.ExecuteCommandList(commandList);
            D3D12Core.EndRingFrameAndSignal(D3D12Core.CommandQueue); //tag this frame's ring blocks with its fence value now that submission order is known

            SwapChain.Present(1, PresentFlags.None);

            ulong fenceValue = nextFenceValue++;
            D3D12Core.CommandQueue.Signal(fence, fenceValue);
            fenceValues[frameIndex] = fenceValue;

            frameIndex = (int)SwapChain.CurrentBackBufferIndex;
        }

        /// <summary>Rebinds the current frame's backbuffer + depth target -- mirrors DXManager.SetDefaultRenderTarget.</summary>
        public void SetDefaultRenderTarget(ID3D12GraphicsCommandList cmdList)
        {
            var rtvHandle = RtvHeap.GetCPUDescriptorHandleForHeapStart();
            rtvHandle.Ptr += (nuint)(frameIndex * rtvDescriptorSize);
            cmdList.OMSetRenderTargets(rtvHandle, DsvHandle);
        }
        /// <summary>Clears depth only, keeping the current render target bound -- mirrors DXManager.ClearDepth.</summary>
        public void ClearDepth(ID3D12GraphicsCommandList cmdList)
        {
            cmdList.ClearDepthStencilView(DsvHandle, ClearFlags.Depth, 0.0f, 0);
        }

        public void Dispose()
        {
            Cleanup();
        }
    }
}
