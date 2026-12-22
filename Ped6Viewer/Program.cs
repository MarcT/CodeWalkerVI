using System;
using System.Windows.Forms;

namespace Ped6Viewer
{
    internal static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new PedViewerForm());
        }
    }
}
