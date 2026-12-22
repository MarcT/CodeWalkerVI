// RPF9 (GTA VI) name recovery from manifest content: RAGE's
// CDataFileMgr__ContentDef / ContentChangeSetDef files list OTHER real
// entries by name in <loadPath>/<filename> tags. This is new work, not
// present in forge9 or SixNG (checked both directly: neither has any
// manifest-specific handling, only generic string-hash scanning of whatever
// text happens to decode). Two-phase, same shape as forge9's own
// catalog-then-name_rows design: collect every real hash across the given
// archives first, then mine every decoded entry's content for candidate
// names and apply any that hash-match.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace CodeWalker.GameFiles
{
    public static class Rpf9ManifestNaming
    {
        public class Result
        {
            public int EntriesScanned;
            public int CandidatesExtracted;
            public int NewlyNamed;
            public List<(string Archive, uint Hash, string Name)> Named = new List<(string, uint, string)>();
        }

        private static void CollectEntries(RpfFile f, List<(RpfFile Archive, RpfFileEntry Entry)> into)
        {
            foreach (var e in f.Root.Files) into.Add((f, e));
            if (f.Children != null)
                foreach (var c in f.Children) CollectEntries(c, into);
        }

        /// <summary>Scans every entry's own decoded content across
        /// <paramref name="archives"/> (and their already-opened children)
        /// for manifest-style name tags, hashes each candidate, and renames
        /// any entry whose stored NameHash matches one -- whether or not it
        /// already had a placeholder name (a manifest can confirm a name a
        /// different mechanism already guessed, or name something fresh).
        /// Registers every match in <see cref="Rpf9HashDict.Shared"/> too, so
        /// later-opened archives benefit from names already found here.</summary>
        public static Result DiscoverAndApply(IEnumerable<RpfFile> archives, Rpf9Crypto crypto)
        {
            var result = new Result();
            var all = new List<(RpfFile Archive, RpfFileEntry Entry)>();
            foreach (var a in archives) CollectEntries(a, all);

            var byHash = new Dictionary<uint, List<(RpfFile Archive, RpfFileEntry Entry)>>();
            foreach (var (archive, e) in all)
            {
                if (e.NameHash == 0) continue;
                if (!byHash.TryGetValue(e.NameHash, out var list)) byHash[e.NameHash] = list = new List<(RpfFile, RpfFileEntry)>();
                list.Add((archive, e));
            }

            var candidates = new HashSet<string>();
            foreach (var (archive, e) in all)
            {
                if (e.Rpf9RealOffset == null || e.Rpf9RealSize == null || e.Rpf9UnpackedSize == null) continue;
                if (e.Rpf9UnpackedSize.Value == 0 || e.Rpf9UnpackedSize.Value > 4 * 1024 * 1024) continue;
                byte[] plain;
                try { plain = DecodeForNaming(crypto, archive, e); }
                catch { continue; }
                if (plain == null) continue;
                result.EntriesScanned++;

                // Only bother regex-scanning things that look like text; binary
                // resource content (meshes, textures) never matches these tags
                // anyway, but skipping it early keeps this fast.
                int printable = 0, checkLen = Math.Min(64, plain.Length);
                for (int i = 0; i < checkLen; i++)
                    if (plain[i] == '\t' || plain[i] == '\n' || plain[i] == '\r' || (plain[i] >= 0x20 && plain[i] < 0x7f)) printable++;
                if (checkLen == 0 || printable != checkLen) continue;

                string text = Encoding.ASCII.GetString(plain);
                foreach (var c in Rpf9Content.ExtractManifestCandidates(text)) candidates.Add(c);
            }
            result.CandidatesExtracted = candidates.Count;

            foreach (var c in candidates)
            {
                uint h = Rpf9Hashes.Joaat(c);
                if (byHash.TryGetValue(h, out var matches))
                {
                    foreach (var (archive, e) in matches)
                    {
                        Rpf9HashDict.Shared.Add(h, c);
                        string lower = c.ToLowerInvariant();
                        e.Name = c;
                        e.NameLower = lower;
                        e.Path = e.Parent != null ? e.Parent.Path + "\\" + lower : lower;
                        result.NewlyNamed++;
                        result.Named.Add((archive.Name, h, c));
                    }
                }
            }
            return result;
        }

        private static byte[] DecodeForNaming(Rpf9Crypto crypto, RpfFile archive, RpfFileEntry e)
        {
            // Only RpfBinaryFileEntry/RpfResourceFileEntry carry Rpf9Real*; both
            // are RpfFileEntry. We need the archive's own file to seek in it.
            // Nested archives share the root archive's real disk file and a
            // single underlying stream; StartPos is already absolute within
            // it (see RpfFile.ReadHeaderRpf9 / ScanStructure), so only the
            // root's own FilePath is a real path on disk.
            var root = archive;
            while (root.Parent != null) root = root.Parent;
            using (var fs = new FileStream(root.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                fs.Position = archive.StartPos + (long)e.Rpf9RealOffset.Value;
                int total = (int)e.Rpf9RealSize.Value;
                byte[] storedFull = new byte[total];
                int got = 0;
                while (got < total) { int r = fs.Read(storedFull, got, total - got); if (r == 0) break; got += r; }
                int dataStart = e.Rpf9DataStart ?? 0;
                byte[] stored = new byte[storedFull.Length - dataStart];
                Array.Copy(storedFull, dataStart, stored, 0, stored.Length);
                if (e.Rpf9CryptoKeyId.HasValue)
                    crypto.StreamDecrypt(e.Rpf9CryptoKeyId.Value, e.Rpf9CryptoIv, stored);
                bool rawDeflate = (e.Rpf9Flags.GetValueOrDefault() & Rpf9Toc.FlagRawDeflate) != 0;
                ulong unpacked = e.Rpf9UnpackedSize ?? 0;
                if (unpacked == 0) return null;
                return Rpf9Content.Inflate(stored, unpacked, rawDeflate);
            }
        }
    }
}
