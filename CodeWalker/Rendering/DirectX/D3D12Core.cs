using System;
using Vortice.Direct3D12;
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
        public static IDXGIFactory4 Factory { get; private set; }
        public static ID3D12Device Device { get; private set; }
        public static ID3D12CommandQueue CommandQueue { get; private set; }

        private static readonly object initLock = new object();
        private static bool initialised = false;

        public static void EnsureInitialised()
        {
            if (initialised) return;
            lock (initLock)
            {
                if (initialised) return;

                if (DXGI.CreateDXGIFactory2(false, out IDXGIFactory4 factory).Failure)
                {
                    throw new Exception("Unable to create DXGI factory for D3D12.");
                }
                Factory = factory;

                ID3D12Device device = null;
                Exception failure = null;
                try
                {
                    if (D3D12.D3D12CreateDevice(null, FeatureLevel.Level_11_0, out device).Failure)
                    {
                        device = null;
                    }
                }
                catch (Exception ex)
                {
                    failure = ex;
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

                var queueDesc = new CommandQueueDescription(CommandListType.Direct);
                CommandQueue = Device.CreateCommandQueue(queueDesc);

                initialised = true;
            }
        }
    }
}
