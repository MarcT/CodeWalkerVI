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
    }
}
