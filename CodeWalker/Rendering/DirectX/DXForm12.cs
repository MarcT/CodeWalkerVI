using System.Windows.Forms;
using Vortice.Direct3D12;

namespace CodeWalker.Rendering
{
    /// <summary>
    /// D3D12 counterpart of DXForm. Kept as a separate interface (rather than
    /// changing DXForm's method signatures in place) so WorldForm/VehicleForm/
    /// PedsForm can keep running on the D3D11 DXManager while each viewer is
    /// ported across in its own phase.
    /// </summary>
    public interface DXForm12
    {
        Form Form { get; }

        void InitScene();
        void CleanupScene();
        void RenderScene(ID3D12GraphicsCommandList commandList);
        void BuffersResized(int w, int h);
        bool ConfirmQuit();

        /// <summary>
        /// Called by DXManager12's device-removed recovery, before the shared
        /// D3D12Core.Device is torn down -- should destroy anything bound to the
        /// old device (PSOs/shaders) and drop cached GPU resources (vertex/index
        /// buffers, texture SRVs), without the camera reset / new content thread
        /// that InitScene()/CleanupScene() do for the normal open/close lifecycle.
        /// </summary>
        void DeviceLost();
        /// <summary>Counterpart to DeviceLost(), called once the device has been recreated.</summary>
        void DeviceRestored();
    }
}
