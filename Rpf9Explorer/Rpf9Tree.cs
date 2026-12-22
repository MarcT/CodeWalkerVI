using CodeWalker.GameFiles;
using System;
using System.Collections.Generic;
using System.IO;

namespace Rpf9Explorer
{
    /// <summary>One node in the RPF9 browse tree: either a nested archive
    /// (own Rpf9Toc, recursed into lazily) or a leaf content entry.
    /// Detecting "is this a nested archive" the same way every other
    /// Rpf9*Test harness this session does: try Rpf9Toc.Open directly at the
    /// entry's own raw offset (nested archives sit there uncompressed, as
    /// their own TOC+data, not inside the parent's chunked content) and
    /// catch failure -- there is no flag or name that says so up front.</summary>
    public class Rpf9Node
    {
        public string Archive; // absolute path of the physical .rpf file on disk
        public long BasePos;   // this node's own TOC base position within Archive
        public Rpf9Toc Toc;    // non-null only for nested-archive / folder nodes
        public Rpf9FileEntry Entry; // non-null for a leaf (or a not-yet-descended folder) -- its own row in the parent TOC
        public Rpf9Node Parent;
        public string DisplayName;
        /// <summary>A folder-scan root whose Toc hasn't been opened yet (we don't want to
        /// open every .rpf found by a folder scan up front -- only when the user expands it).</summary>
        public bool IsLazyRoot;
        public bool IsFolder => Toc != null || IsLazyRoot;

        public List<Rpf9Node> GetChildren(Rpf9Crypto crypto, Stream fs)
        {
            var list = new List<Rpf9Node>();
            if (Toc == null) return list;
            foreach (var e in Toc.Files())
            {
                long childAbs = BasePos + (long)e.Offset;
                Rpf9Toc childToc = null;
                try
                {
                    var t = Rpf9Toc.Open(crypto, fs, childAbs);
                    if (t.HasEntries()) childToc = t;
                }
                catch { /* not a nested archive -- a plain leaf entry */ }

                string name = e.NameHash.HasValue ? Rpf9HashDict.Shared.Name(e.NameHash.Value) : null;
                // Most leaf entries carry no NameHash at all (only ~12% of streams do,
                // per the GTA6 RE notes), so the dict lookup above rarely fires. Fall back
                // to the resource's own embedded self-label (e.g. "foo.#dr") the same way
                // the entry-details panel does -- capped to small entries so expanding a
                // folder full of multi-hundred-MB audio/video streams doesn't stall reading
                // each one fully off disk just to build a tree label.
                if (name == null && childToc == null && e.Stored < 4_000_000)
                {
                    try
                    {
                        var stored = Rpf9ContentReader.ReadStoredDecrypted(crypto, fs, BasePos, e);
                        bool rawDeflate = (e.Flags & Rpf9Toc.FlagRawDeflate) != 0;
                        var blocks = Rpf9Content.InflateBlocks(stored, e.Unpacked, rawDeflate);
                        if (blocks.Count > 0)
                        {
                            var found = Rpf9Content.FindResourceName(blocks[0]);
                            if (found.HasValue) name = found.Value.Name;
                        }
                    }
                    catch { /* not decodable as a resource, or no embedded label -- keep row# */ }
                }
                if (name == null) name = $"row{e.Row}";
                var node = new Rpf9Node
                {
                    Archive = Archive,
                    BasePos = childToc != null ? childAbs : BasePos,
                    Toc = childToc,
                    Entry = e,
                    Parent = this,
                    DisplayName = name,
                };
                list.Add(node);
            }
            return list;
        }
    }

    public static class Rpf9TreeRoot
    {
        public static Rpf9Node OpenRoot(Rpf9Crypto crypto, Stream fs, string archivePath)
        {
            var toc = Rpf9Toc.Open(crypto, fs, 0);
            return new Rpf9Node { Archive = archivePath, BasePos = 0, Toc = toc, DisplayName = Path.GetFileName(archivePath) };
        }
    }
}
