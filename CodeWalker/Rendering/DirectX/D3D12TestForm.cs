using System;
using System.Windows.Forms;
using Vortice.Direct3D12;

namespace CodeWalker.Rendering
{
    /// <summary>
    /// Phase 1 checkpoint: a bare window that clears to a solid colour via a
    /// D3D12 command list, with resize/close handled by DXManager12. No real
    /// scene content yet -- that's Phase 3/4. Launch with "d3d12test" on the
    /// command line. Remove once WorldForm/VehicleForm/PedsForm/ModelForm are
    /// themselves ported in later phases.
    /// </summary>
    public class D3D12TestForm : Form, DXForm12
    {
        private DXManager12 dxManager;

        public Form Form => this;

        public D3D12TestForm()
        {
            Text = "D3D12 Checkpoint Test";
            ClientSize = new System.Drawing.Size(800, 600);

            //DXManager12.Init subscribes to Form.Load; must happen here (before
            //the form's own OnLoad fires), not in an OnLoad override, or the
            //subscription is added too late to catch that first Load event --
            //the render loop then never starts and the window just shows the
            //default WinForms background forever.
            dxManager = new DXManager12();
            if (!dxManager.Init(this))
            {
                Load += (s, e) => Close();
            }
        }

        public void InitScene()
        {
        }
        public void CleanupScene()
        {
        }
        public void DeviceLost()
        {
        }
        public void DeviceRestored()
        {
        }
        public void RenderScene(ID3D12GraphicsCommandList commandList)
        {
            //intentionally blank -- Phase 1 checkpoint is just the clear colour.
        }
        public void BuffersResized(int w, int h)
        {
        }
        public bool ConfirmQuit()
        {
            return true;
        }
    }
}
