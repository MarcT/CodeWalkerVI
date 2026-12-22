// RPF9 (GTA VI) archive inventory: one canonical, reusable full-archive scan,
// built after this session's own throwaway verification scripts disagreed
// with each other on a real count (13,067 vs 13,086 Cloth resources) because
// one used an arbitrary recursion-depth cap (10) that silently truncated a
// real nested TOC region before reaching it, while a sibling script used a
// deeper cap (15) and found it. This file replaces "every investigation
// writes its own ad-hoc walker" with one trusted, depth-unlimited,
// cycle-safe scan every future type=88 (and other RPF9) investigation in
// this session should call instead of re-deriving its own.
//
// Real soft-body classification (Volumes/Cloth/Groom/type=1/type=4) is done
// here by calling the SAME real classifier functions already proven this
// session (Rpf9Volumes.Classify, Rpf9Cloth.IsCloth, Rpf9Groom.IsGroom) --
// this file does not reimplement or guess at classification, only enumerates
// and records.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace CodeWalker.GameFiles
{
    public enum Rpf9SoftBodyClass { None, Volumes, Cloth, Groom, Type1, Type4 }

    /// <summary>One real resource found by <see cref="Rpf9ArchiveInventory.Scan"/>.
    /// For non-resource (plain) TOC entries, only <see cref="IdentityPath"/>/
    /// <see cref="Row"/>/<see cref="Stored"/> are meaningful.</summary>
    public class Rpf9InventoryEntry
    {
        /// <summary>Full chain of basePos values from the archive root down to
        /// (and including) this entry's own containing TOC -- the stable
        /// identity this entry's Row is relative to. Verified this session:
        /// the same basePos value is never reached via two different parent
        /// chains in the real archive (see Scan's own cycle-detection pass),
        /// so (basePos-chain-leaf, Row) alone is already a safe identity --
        /// the full chain is kept anyway for traceability/debugging, not
        /// because a shorter key was shown to collide.</summary>
        public List<long> BasePosChain;
        public long BasePos => BasePosChain[BasePosChain.Count - 1];
        public uint Row;
        public ulong Stored;
        public ulong Unpacked;
        public (ulong Q, uint ResourceType)? Resource;
        public uint? NameHash;

        /// <summary>Only set for real ResourceType==88 resources this session's
        /// soft-body work cares about.</summary>
        public byte? SoftBodyTypeByte;   // +0x1A, null if not read (too short / not a resource)
        public uint? SoftBodyTag;        // +0x1C
        public Rpf9SoftBodyClass Class = Rpf9SoftBodyClass.None;
        /// <summary>Every classifier that matched, for the "ensure exactly one
        /// primary classification, flag overlaps separately" requirement --
        /// normally has 0 or 1 entries; more than 1 is a real bug to report.</summary>
        public List<Rpf9SoftBodyClass> AllMatchedClasses = new List<Rpf9SoftBodyClass>();

        /// <summary>SHA256 of the real decoded (inflated) bytes, for telling
        /// real duplicate CONTENT (same hash, different identity -- legitimate
        /// shared/deduplicated game data) apart from a real duplicate
        /// ENUMERATION (same identity visited twice -- a walker bug). Null if
        /// this entry wasn't a decodable resource or was too large to hash
        /// cheaply (see Scan's own size cap).</summary>
        public string ContentHash;
    }

    public class Rpf9ArchiveInventoryException : Exception
    {
        public Rpf9ArchiveInventoryException(string message) : base(message) { }
    }

    public static class Rpf9ArchiveInventory
    {
        /// <summary>Real safety net against a truly malformed/adversarial
        /// archive (not a normal termination condition -- real depth in this
        /// archive has been observed past 10 and up to the real max seen this
        /// session, ~60 distinct TOC regions in one real chain). Cycle
        /// detection (see Scan) is the real termination condition; this cap
        /// only guards against something cycle detection can't catch (e.g. a
        /// pathologically wide, non-cyclic tree).</summary>
        public const int MaxNodesVisited = 10_000_000;

        /// <summary>Resources larger than this are enumerated and classified
        /// (header bytes read) but not content-hashed, to keep a full-corpus
        /// scan fast -- content-hash collisions are only meaningful to check
        /// among comparably-sized real soft-body resources anyway (all well
        /// under 1 MiB in every real sample this session has seen).</summary>
        public const int MaxHashableSize = 8 * 1024 * 1024;

        public class ScanResult
        {
            public List<Rpf9InventoryEntry> Entries = new List<Rpf9InventoryEntry>();
            public int TotalEntriesVisited;
            public int CyclesDetected;
            /// <summary>True if the SAME basePos was ever found reachable via
            /// two DIFFERENT parent chains (not a cycle -- a real DAG-shaped
            /// re-use). Checked explicitly per this round's design requirement
            /// ("verify this ever actually happens before designing the
            /// identity key around it"). False in every real scan so far.</summary>
            public bool SameBasePosViaDifferentParents;
            public List<(long BasePos, List<long> ChainA, List<long> ChainB)> BasePosReachedViaMultipleParents = new List<(long, List<long>, List<long>)>();
        }

        private static byte[] ReadStored(Rpf9Crypto crypto, Stream fs, long basePos, Rpf9FileEntry e)
        {
            fs.Position = basePos + (long)e.Offset;
            byte[] storedFull = new byte[e.Stored];
            int got = 0;
            while (got < storedFull.Length) { int r = fs.Read(storedFull, got, storedFull.Length - got); if (r == 0) break; got += r; }
            byte[] stored = new byte[storedFull.Length - e.DataStart];
            Array.Copy(storedFull, e.DataStart, stored, 0, stored.Length);
            if (e.Crypto != null) crypto.StreamDecrypt(e.Crypto.KeyId, e.Crypto.Iv, stored);
            return stored;
        }

        /// <summary>Full, depth-unlimited, cycle-safe scan of one archive file.
        /// Classifies every real ResourceType==88 entry against all known
        /// real soft-body classifiers (Volumes/Cloth/Groom/type=1/type=4) and
        /// flags any entry matched by more than one. This is the canonical
        /// entry point -- future investigations should call this instead of
        /// writing a new ad-hoc recursive walker.</summary>
        public static ScanResult Scan(Rpf9Crypto crypto, string archivePath)
        {
            var result = new ScanResult();
            var parentOf = new Dictionary<long, List<long>>(); // basePos -> the chain that first reached it, for the multi-parent check
            using (var sha = SHA256.Create())
            using (var fs = new FileStream(archivePath, FileMode.Open, FileAccess.Read))
            {
            int nodes = 0;

            void Walk(long basePos, List<long> chain, HashSet<long> ancestorsInChain)
            {
                if (nodes++ > MaxNodesVisited) throw new Rpf9ArchiveInventoryException($"exceeded MaxNodesVisited ({MaxNodesVisited}) -- likely a malformed/adversarial archive, not a real one");
                if (ancestorsInChain.Contains(basePos)) { result.CyclesDetected++; return; }

                if (parentOf.TryGetValue(basePos, out var earlierChain))
                {
                    // Reached the same basePos via a different parent chain -- real, checked, not assumed.
                    if (!earlierChain.SequenceEqual(chain))
                    {
                        result.SameBasePosViaDifferentParents = true;
                        result.BasePosReachedViaMultipleParents.Add((basePos, earlierChain, new List<long>(chain)));
                    }
                }
                else
                {
                    parentOf[basePos] = new List<long>(chain);
                }

                Rpf9Toc toc;
                try { toc = Rpf9Toc.Open(crypto, fs, basePos); } catch { return; }
                if (!toc.HasEntries()) return;

                var childAncestors = new HashSet<long>(ancestorsInChain) { basePos };
                foreach (var e in toc.Files())
                {
                    result.TotalEntriesVisited++;
                    var entry = new Rpf9InventoryEntry
                    {
                        BasePosChain = new List<long>(chain) { basePos },
                        Row = e.Row,
                        Stored = e.Stored,
                        Unpacked = e.Unpacked,
                        Resource = e.Resource,
                        NameHash = e.NameHash,
                    };

                    if (e.Resource.HasValue && e.Unpacked > 0 && e.Unpacked <= 16 * 1024 * 1024)
                    {
                        try
                        {
                            var stored = ReadStored(crypto, fs, basePos, e);
                            bool rawDeflate = (e.Flags & Rpf9Toc.FlagRawDeflate) != 0;
                            var plain = Rpf9Content.Inflate(stored, e.Unpacked, rawDeflate);

                            if (plain.Length <= MaxHashableSize)
                                entry.ContentHash = ToHex(sha.ComputeHash(plain));

                            if (e.Resource.Value.ResourceType == 88 && plain.Length > 0x1C)
                            {
                                entry.SoftBodyTypeByte = plain[0x1A];
                                entry.SoftBodyTag = BitConverter.ToUInt32(plain, 0x1C);

                                if (Rpf9Volumes.Classify(plain) != Rpf9SoftKind.Unknown)
                                {
                                    var k = Rpf9Volumes.Classify(plain);
                                    var cls = k == Rpf9SoftKind.Volumes ? Rpf9SoftBodyClass.Volumes
                                            : k == Rpf9SoftKind.Cloth ? Rpf9SoftBodyClass.Cloth
                                            : k == Rpf9SoftKind.Groom ? Rpf9SoftBodyClass.Groom
                                            : Rpf9SoftBodyClass.None;
                                    if (cls != Rpf9SoftBodyClass.None) entry.AllMatchedClasses.Add(cls);
                                }
                                if (Rpf9Cloth.IsCloth(plain)) entry.AllMatchedClasses.Add(Rpf9SoftBodyClass.Cloth);
                                if (Rpf9Groom.IsGroom(plain)) entry.AllMatchedClasses.Add(Rpf9SoftBodyClass.Groom);
                                if (entry.SoftBodyTypeByte == 1) entry.AllMatchedClasses.Add(Rpf9SoftBodyClass.Type1);
                                if (entry.SoftBodyTypeByte == 4) entry.AllMatchedClasses.Add(Rpf9SoftBodyClass.Type4);

                                entry.AllMatchedClasses = entry.AllMatchedClasses.Distinct().ToList();
                                entry.Class = entry.AllMatchedClasses.Count >= 1 ? entry.AllMatchedClasses[0] : Rpf9SoftBodyClass.None;
                            }
                        }
                        catch { /* unreadable resource: still recorded, just without ContentHash/soft-body fields */ }
                    }

                    result.Entries.Add(entry);

                    long childAbs = basePos + (long)e.Offset;
                    Walk(childAbs, entry.BasePosChain, childAncestors);
                }
            }

            Walk(0, new List<long>(), new HashSet<long>());
            return result;
            }
        }

        private static string ToHex(byte[] b)
        {
            var sb = new System.Text.StringBuilder(b.Length * 2);
            foreach (var x in b) sb.Append(x.ToString("x2"));
            return sb.ToString();
        }
    }
}
