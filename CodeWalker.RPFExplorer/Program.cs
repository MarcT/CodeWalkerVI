using CodeWalker.GameFiles;
using CodeWalker.Properties;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CodeWalker.RPFExplorer
{
    static class Program
    {
        /// <summary>
        /// The main entry point for the application.
        /// </summary>
        [STAThread]
        static void Main()
        {
            //Process.Start("CodeWalker.exe", "explorer");

            // Without these, an exception anywhere outside a local try/catch (eg. in
            // ModelForm's per-frame RenderScene/Renderer.RenderQueued, which has none)
            // terminates the process silently -- no dialog, straight to desktop, nothing
            // to diagnose from. ThreadException covers the UI thread (most WinForms event
            // handlers); UnhandledException covers everything else (eg. a render/timer
            // thread), though for that one the process is already unrecoverable by the
            // time .NET raises it -- this only gets the message on screen before exit.
            Application.ThreadException += (s, e) =>
                MessageBox.Show($"Unhandled exception:\n\n{e.Exception}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                MessageBox.Show($"Fatal unhandled exception:\n\n{e.ExceptionObject}", "Fatal Error", MessageBoxButtons.OK, MessageBoxIcon.Error);

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new ExploreForm());

            GTAFolder.UpdateSettings();
        }
    }
}
