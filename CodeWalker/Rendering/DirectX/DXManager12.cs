using System;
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

        public bool Init(DXForm12 form)
        {
            dxform = form;

            try
            {
                D3D12Core.EnsureInitialised();

                var swapChainDesc = new SwapChainDescription1
                {
                    BufferCount = FrameCount,
                    Width = (uint)form.Form.ClientSize.Width,
                    Height = (uint)form.Form.ClientSize.Height,
                    Format = Format.R8G8B8A8_UNorm,
                    BufferUsage = Usage.RenderTargetOutput,
                    SwapEffect = SwapEffect.FlipDiscard,
                    SampleDescription = new SampleDescription(1, 0),
                };

                using (var tempSwapChain = D3D12Core.Factory.CreateSwapChainForHwnd(
                    D3D12Core.CommandQueue, form.Form.Handle, swapChainDesc))
                {
                    SwapChain = tempSwapChain.QueryInterface<IDXGISwapChain3>();
                }

                D3D12Core.Factory.MakeWindowAssociation(form.Form.Handle, WindowAssociationFlags.IgnoreAll);

                frameIndex = (int)SwapChain.CurrentBackBufferIndex;

                var rtvHeapDesc = new DescriptorHeapDescription(DescriptorHeapType.RenderTargetView, FrameCount);
                RtvHeap = D3D12Core.Device.CreateDescriptorHeap(rtvHeapDesc);
                rtvDescriptorSize = (int)D3D12Core.Device.GetDescriptorHandleIncrementSize(DescriptorHeapType.RenderTargetView);

                CreateRenderTargets();

                for (int i = 0; i < FrameCount; i++)
                {
                    commandAllocators[i] = D3D12Core.Device.CreateCommandAllocator(CommandListType.Direct);
                }

                commandList = D3D12Core.Device.CreateCommandList<ID3D12GraphicsCommandList>(
                    CommandListType.Direct, commandAllocators[frameIndex], null);
                commandList.Close();

                fence = D3D12Core.Device.CreateFence(0, FenceFlags.None);
                fenceEvent = new AutoResetEvent(false);

                dxform.Form.Load += Dxform_Load;
                dxform.Form.FormClosing += Dxform_FormClosing;
                dxform.Form.ClientSizeChanged += Dxform_ClientSizeChanged;
                dxform.Form.ResizeBegin += DxForm_ResizeBegin;
                dxform.Form.ResizeEnd += DxForm_ResizeEnd;

                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show("Unable to initialise DirectX12.\n" + ex.Message, "CodeWalker - Error!");
                return false;
            }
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

        private void WaitForGpu(int index)
        {
            if (fence.CompletedValue < fenceValues[index])
            {
                fence.SetEventOnCompletion(fenceValues[index], fenceEvent);
                fenceEvent.WaitOne();
            }
        }
        private void WaitForAllFrames()
        {
            for (int i = 0; i < FrameCount; i++)
            {
                WaitForGpu(i);
            }
        }

        private void Cleanup()
        {
            Running = false;
            int count = 0;
            while (Rendering && (count < 1000))
            {
                Thread.Sleep(1);
                count++;
            }

            WaitForAllFrames();

            dxform.CleanupScene();

            ReleaseRenderTargets();
            RtvHeap?.Dispose();
            commandList?.Dispose();
            foreach (var alloc in commandAllocators) alloc?.Dispose();
            fence?.Dispose();
            fenceEvent?.Dispose();
            SwapChain?.Dispose();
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

            WaitForAllFrames();
            ReleaseRenderTargets();

            SwapChain.ResizeBuffers((uint)FrameCount, (uint)width, (uint)height, Format.Unknown, SwapChainFlags.None);
            frameIndex = (int)SwapChain.CurrentBackBufferIndex;

            CreateRenderTargets();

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

                    RenderFrame();
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Error rendering D3D12 frame!\n" + ex.ToString());
                }

                Monitor.Exit(syncroot);
                Rendering = false;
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

            commandList.OMSetRenderTargets(rtvHandle);
            commandList.ClearRenderTargetView(rtvHandle, ClearColour);

            dxform.RenderScene(commandList);

            commandList.ResourceBarrierTransition(renderTargets[frameIndex], ResourceStates.RenderTarget, ResourceStates.Present);

            commandList.Close();
            D3D12Core.CommandQueue.ExecuteCommandList(commandList);

            SwapChain.Present(1, PresentFlags.None);

            ulong fenceValue = nextFenceValue++;
            D3D12Core.CommandQueue.Signal(fence, fenceValue);
            fenceValues[frameIndex] = fenceValue;

            frameIndex = (int)SwapChain.CurrentBackBufferIndex;
        }

        public void Dispose()
        {
            Cleanup();
        }
    }
}
