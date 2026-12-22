using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace CodeWalker.GameFiles
{
    /// <summary>Persists RPF9 entries' resolved embedded-name labels (see
    /// Rpf9Content.FindResourceName) across app runs, keyed by archive file path +
    /// row. A full folder scan's dominant cost is decrypting+inflating every
    /// unnamed small resource just to look for this label (RpfFile.ReadHeaderRpf9)
    /// -- for a static, unchanging game dump that cost only needs to be paid once,
    /// not on every launch. A row with no label still gets cached (as ""), so a
    /// confirmed miss doesn't get re-decoded forever either.</summary>
    public static class Rpf9NameCache
    {
        private static readonly string CachePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CodeWalker", "rpf9_namecache.json");

        private static readonly object Lock = new object();
        private static Dictionary<string, string> map;
        private static bool dirty;

        private static Dictionary<string, string> Map
        {
            get
            {
                if (map != null) return map;
                lock (Lock)
                {
                    if (map != null) return map;
                    try
                    {
                        map = File.Exists(CachePath)
                            ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllBytes(CachePath))
                            : new Dictionary<string, string>();
                    }
                    catch { map = new Dictionary<string, string>(); }
                    return map;
                }
            }
        }

        private static string Key(string archivePath, uint row) => archivePath + "|" + row;

        /// <summary>True if this row's label was already resolved (possibly to "",
        /// meaning a confirmed no-label miss) -- a true result means the caller
        /// should skip decoding this entry entirely.</summary>
        public static bool TryGet(string archivePath, uint row, out string name)
        {
            lock (Lock) return Map.TryGetValue(Key(archivePath, row), out name);
        }

        public static void Set(string archivePath, uint row, string name)
        {
            lock (Lock)
            {
                Map[Key(archivePath, row)] = name ?? "";
                dirty = true;
            }
        }

        /// <summary>Call after a folder scan completes. Cheap no-op if nothing new
        /// was resolved since the last save.</summary>
        public static void Save()
        {
            lock (Lock)
            {
                if (!dirty || map == null) return;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(CachePath));
                    File.WriteAllBytes(CachePath, JsonSerializer.SerializeToUtf8Bytes(map));
                    dirty = false;
                }
                catch { /* best-effort cache -- a failed save just means next launch re-decodes */ }
            }
        }
    }
}
