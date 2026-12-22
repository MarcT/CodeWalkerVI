using CodeWalker.GameFiles;
using System;
using System.IO;

namespace Rpf9Explorer
{
    /// <summary>Reads an entry's raw stored bytes (past the resource prefix,
    /// decrypted) off disk -- the exact same read+decrypt sequence every
    /// Rpf9*Test harness this session used, centralized here so the viewer
    /// doesn't repeat it per content type.</summary>
    public static class Rpf9ContentReader
    {
        public static byte[] ReadStoredDecrypted(Rpf9Crypto crypto, Stream fs, long parentBasePos, Rpf9FileEntry e)
        {
            long entryAbs = parentBasePos + (long)e.Offset;
            fs.Position = entryAbs;
            var storedFull = new byte[e.Stored];
            int got = 0;
            while (got < storedFull.Length)
            {
                int r = fs.Read(storedFull, got, storedFull.Length - got);
                if (r == 0) break;
                got += r;
            }
            var stored = new byte[storedFull.Length - e.DataStart];
            Array.Copy(storedFull, e.DataStart, stored, 0, stored.Length);
            if (e.Crypto != null) crypto.StreamDecrypt(e.Crypto.KeyId, e.Crypto.Iv, stored);
            return stored;
        }

        public static long EntryAbsolute(long parentBasePos, Rpf9FileEntry e) => parentBasePos + (long)e.Offset;
    }
}
