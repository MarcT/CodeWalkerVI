// Finds and caches one Rpf9Crypto per game installation (mapping the exe is
// real work -- VirtualAlloc of its whole image -- so this is done once per
// folder, not once per archive).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CodeWalker.GameFiles
{
    public static class Rpf9CryptoCache
    {
        private static readonly Dictionary<string, Rpf9Crypto> Cache = new Dictionary<string, Rpf9Crypto>(StringComparer.OrdinalIgnoreCase);
        private static readonly object Lock = new object();

        /// <summary>The Rpf9Crypto for the game install that owns <paramref name="rpfPath"/>
        /// (walks up from the archive's own folder looking for the game exe,
        /// since RPF9 archives can live in subfolders like pack\). Null if no
        /// supported exe is found.</summary>
        public static Rpf9Crypto ForArchive(string rpfPath)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(rpfPath));
            for (int depth = 0; dir != null && depth < 6; depth++, dir = Path.GetDirectoryName(dir))
            {
                string exe = FindSupportedExe(dir);
                if (exe != null)
                    return ForExe(exe);
            }
            return null;
        }

        public static Rpf9Crypto ForExe(string exePath)
        {
            exePath = Path.GetFullPath(exePath);
            lock (Lock)
            {
                if (Cache.TryGetValue(exePath, out var c)) return c;
                var made = new Rpf9Crypto(exePath);
                Cache[exePath] = made;
                return made;
            }
        }

        /// <summary>Whether a supported GTA VI game exe can be found directly in
        /// <paramref name="dir"/> -- for validating a user-chosen install folder
        /// before trying to use it, the same check ForArchive relies on.</summary>
        public static bool FolderHasSupportedExe(string dir) => FindSupportedExe(dir) != null;

        private static string FindSupportedExe(string dir)
        {
            string[] exes;
            try { exes = Directory.GetFiles(dir, "*.exe"); }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            foreach (var exe in exes.OrderBy(e => e, StringComparer.OrdinalIgnoreCase))
            {
                if (IsSupportedBuild(exe)) return exe;
            }
            return null;
        }

        private static bool IsSupportedBuild(string exePath)
        {
            try
            {
                using (var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read))
                {
                    byte[] head = new byte[0x1000];
                    int n = fs.Read(head, 0, head.Length);
                    if (n < 0x200) return false;
                    uint pe = BitConverter.ToUInt32(head, 0x3c);
                    if (pe + 4 > (uint)n || head[pe] != (byte)'P' || head[pe + 1] != (byte)'E') return false;
                    uint stamp = BitConverter.ToUInt32(head, (int)pe + 8);
                    uint imageSize = BitConverter.ToUInt32(head, (int)pe + 24 + 56);
                    return stamp == 0x6af783d4 && imageSize == 0xb06d000;
                }
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }
}
