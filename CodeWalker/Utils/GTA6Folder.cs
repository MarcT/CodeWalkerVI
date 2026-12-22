using System.IO;
using System.Windows.Forms;
using CodeWalker.Properties;
using CodeWalker.GameFiles;

namespace CodeWalker
{
    /// <summary>GTA6's equivalent of GTAFolder -- the install folder RPF Explorer
    /// now defaults to on startup, since this fork's RPF9/GTA VI support is meant
    /// to replace its GTA5 roots rather than sit alongside them as an afterthought
    /// (see RPF9_NOTES.md's phase-out plan). Unlike GTAFolder there's no legacy/
    /// enhanced split and no AES key to preload here: a folder just needs a
    /// supported game exe in it, the same check Rpf9CryptoCache.ForArchive already
    /// relies on for decrypting RPF9 content.</summary>
    public static class GTA6Folder
    {
        public static string CurrentGTA6Folder { get; private set; } = Settings.Default.GTA6Folder;

        public static bool ValidateGTA6Folder(string folder, out string failReason)
        {
            failReason = "";
            if (string.IsNullOrWhiteSpace(folder))
            {
                failReason = "No folder specified";
                return false;
            }
            if (!Directory.Exists(folder))
            {
                failReason = $"Folder \"{folder}\" does not exist";
                return false;
            }
            if (!Rpf9CryptoCache.FolderHasSupportedExe(folder))
            {
                failReason = $"No supported GTA VI game executable found in \"{folder}\"";
                return false;
            }
            return true;
        }
        public static bool ValidateGTA6Folder(string folder) => ValidateGTA6Folder(folder, out _);
        public static bool IsCurrentGTA6FolderValid() => ValidateGTA6Folder(CurrentGTA6Folder);

        public static bool UpdateGTA6Folder(bool useCurrentIfValid = false)
        {
            if (useCurrentIfValid && IsCurrentGTA6FolderValid()) return true;

            string folder = CurrentGTA6Folder;
            using (var fbd = new FolderBrowserDialog { Description = "Please select your GTA VI folder:", SelectedPath = Directory.Exists(folder) ? folder : "" })
            {
                if (fbd.ShowDialogNew() != DialogResult.OK) return false;
                folder = fbd.SelectedPath;
            }

            if (ValidateGTA6Folder(folder, out string failReason))
            {
                SetGTA6Folder(folder);
                return true;
            }
            else
            {
                var tryAgain = MessageBox.Show($"Folder \"{folder}\" is not a valid GTA VI folder:\n\n{failReason}\n\nDo you want to try choosing a different folder?", "Unable to set GTA VI Folder", MessageBoxButtons.RetryCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1);
                return (tryAgain == DialogResult.Retry) && UpdateGTA6Folder(false);
            }
        }

        public static bool SetGTA6Folder(string folder)
        {
            if (!ValidateGTA6Folder(folder)) return false;
            CurrentGTA6Folder = folder;
            Settings.Default.GTA6Folder = folder;
            Settings.Default.Save();
            return true;
        }

        public static string GetCurrentGTA6FolderWithTrailingSlash() => CurrentGTA6Folder.EndsWith(@"\") ? CurrentGTA6Folder : CurrentGTA6Folder + @"\";
    }
}
