using CodeWalker.GameFiles;
using CodeWalker.Properties;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CodeWalker.Peds
{
    static class Program
    {
        /// <summary>
        /// The main entry point for the application.
        /// </summary>
        [STAThread]
        static void Main()
        {
            //Process.Start("CodeWalker.exe", "peds");

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (!GTAFolder.UpdateGTAFolder(true)) return; //the D3D12 forms rely on the launcher to resolve the GTA folder
            Application.Run(new Forms.PedsForm12());

            GTAFolder.UpdateSettings();
        }
    }
}
