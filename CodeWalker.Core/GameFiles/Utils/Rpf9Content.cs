// RPF9 (GTA VI) entry content: chunked-zlib decompression and embedded
// resource-name-label extraction. Ported from SixNG's
// crates/sixng-core/src/resource.rs (find_resource_name, credited there) and
// the chunk layout documented in SixNG's rpf9toc.rs (both; not independent
// work). "Stored data is a row of chunks, each on a 16-byte boundary: a zlib
// stream (64 KiB of data in a file; more in a resource), or 64 KiB as they
// are when they did not compress."
using ICSharpCode.SharpZipLib.Zip.Compression;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace CodeWalker.GameFiles
{
    public static class Rpf9Content
    {
        /// <summary>Shared bounds-safe little-endian readers. Round 15: found
        /// byte-for-byte identical in Rpf9Cloth.cs/Rpf9Groom.cs/Rpf9Type4.cs
        /// (round 13's quality audit) -- consolidated here with
        /// characterization tests confirming identical behavior before and
        /// after the move (project_gta6_type88_round15_bytereader.md).
        /// Rpf9Volumes.cs/Rpf9Type1.cs keep their own local copies for now
        /// (actively owned by other round-15 work); consolidating those is
        /// deferred to a future round.</summary>
        public static uint U32(byte[] b, int o) => (o >= 0 && o + 4 <= b.Length) ? BitConverter.ToUInt32(b, o) : 0;
        public static ulong U64(byte[] b, int o) => (o >= 0 && o + 8 <= b.Length) ? BitConverter.ToUInt64(b, o) : 0;
        public static float F32(byte[] b, int o) => (o >= 0 && o + 4 <= b.Length) ? BitConverter.ToSingle(b, o) : 0f;

        /// <summary>Shared, bounds-safe system-pointer resolver for any FUTURE
        /// RPF9 decoder. Added after a real bug class (cast a ulong offset to
        /// int BEFORE checking it against the buffer length, letting a
        /// garbage/out-of-range pointer silently wrap into a small positive
        /// int that then passed every downstream bounds check) was found and
        /// independently fixed 6 times across 5 files this investigation
        /// (`Rpf9Cloth.cs`, `Rpf9SoftBodyCoverage.cs`, `Rpf9Skeleton.cs`,
        /// `Rpf9Drawable.cs`, `Rpf9Volumes.cs`, `Rpf9Bounds.cs`) -- each a
        /// separate, independently-reinvented, near-identical private helper.
        /// Deliberately NOT retrofitted into those 6 already-fixed,
        /// already-reverified call sites: `Rpf9Drawable.cs` in particular is
        /// this session's single most validated decoder (100% success across
        /// the full real corpus, re-verified multiple times); touching its
        /// proven-correct code for a pure refactor risks a new regression for
        /// no behavioral benefit, since the bug there is already fixed. This
        /// helper exists so the NEXT new decoder reaches for one shared,
        /// correct implementation instead of writing an 7th copy.</summary>
        public static int? SafeSysOff(byte[] sys, ulong ptr, ulong virtualBase)
        {
            if (sys == null || ptr < virtualBase) return null;
            ulong off = ptr - virtualBase;
            if (off > (ulong)sys.Length) return null;
            return (int)off;
        }

        private static readonly Regex LoadPathTag = new Regex(@"<loadPath>([^<]+)</loadPath>", RegexOptions.Compiled);
        private static readonly Regex FilenameTag = new Regex(@"<[Ff]ilename>([^<]+)</[Ff]ilename>", RegexOptions.Compiled);

        /// <summary>Candidate real names (full value and bare basename) found
        /// in a decoded manifest-style XML's own content -- RAGE's
        /// `CDataFileMgr__ContentDef`/`ContentChangeSetDef` files list other
        /// real files by name in `&lt;loadPath&gt;`/`&lt;filename&gt;` tags.
        /// Not an embedded self-label (see `FindResourceName`): these are
        /// names of *other* entries, found incidentally because this file's
        /// job is to list them. New work, not present in forge9/SixNG (both
        /// checked directly: neither has any manifest-specific handling,
        /// only generic string-hash scanning of whatever text they happen to
        /// decode).</summary>
        public static IEnumerable<string> ExtractManifestCandidates(string text)
        {
            var seen = new HashSet<string>();
            foreach (Match m in LoadPathTag.Matches(text))
                Emit(m.Groups[1].Value, seen);
            foreach (Match m in FilenameTag.Matches(text))
                Emit(m.Groups[1].Value, seen);
            return seen;
        }

        private static void Emit(string raw, HashSet<string> seen)
        {
            raw = raw.Trim();
            if (raw.Length == 0) return;
            if (seen.Add(raw)) { }
            string basename = raw.Substring(raw.LastIndexOfAny(new[] { '/', '\\' }) + 1);
            if (basename.Length > 0) seen.Add(basename);
        }

        private const int Chunk = 0x10000;

        /// <summary>Exact count of compressed bytes a zlib deflate stream at
        /// <paramref name="stored"/>[<paramref name="start"/>..] consumes to
        /// produce the real, exact compressed size -- NOT via .NET's raw
        /// <see cref="DeflateStream"/>, which doesn't track consumption and,
        /// worse, a binary search that infers it from output length alone is
        /// unreliable: deflate bitstreams can have more than one valid
        /// truncation point that decodes to identical output (trailing
        /// flush/padding artifacts), so that approach silently undershoots
        /// the true size for some inputs and not others. SharpZipLib's
        /// <see cref="Inflater"/> is a real zlib-aware decompressor (like
        /// SixNG's own Rust `flate2`) that tracks every byte it actually
        /// consumed -- including the 2-byte zlib header and 4-byte Adler32
        /// trailer -- via <c>TotalIn</c>, with no manual arithmetic at all.
        /// Confirmed exact against SixNG's own real ground-truth decode on
        /// four independent real GTA6 entries (including the two that a
        /// manual "+4 bytes" guess broke elsewhere after fixing two others --
        /// this is the real, uniform rule, not a guess).</summary>
        private static byte[] InflateZlibChunk(byte[] stored, int start, int maxLen, out int consumed)
        {
            var inflater = new Inflater(noHeader: false);
            inflater.SetInput(stored, start, maxLen);
            var outBuf = new byte[Chunk];
            int totalOut = 0;
            while (!inflater.IsFinished)
            {
                if (totalOut == outBuf.Length) Array.Resize(ref outBuf, outBuf.Length * 2);
                int n = inflater.Inflate(outBuf, totalOut, outBuf.Length - totalOut);
                if (n == 0 && (inflater.IsNeedingInput || inflater.IsNeedingDictionary)) break;
                totalOut += n;
            }
            consumed = (int)inflater.TotalIn;
            var result = new byte[totalOut];
            Array.Copy(outBuf, result, totalOut);
            return result;
        }

        /// <summary>Decompresses <paramref name="stored"/> (the entry's raw
        /// stored bytes, starting right at its data -- callers skip
        /// <see cref="Rpf9FileEntry.DataStart"/> themselves) as a sequence of
        /// 16-byte-aligned zlib chunks, each up to 64 KiB of *output*.
        /// `rawDeflate`: FLAG_RAW_DEFLATE entries are one raw deflate stream
        /// over the whole buffer instead of chunked zlib.</summary>
        /// <summary>Same chunked-zlib decode as <see cref="Inflate"/>, but returns each
        /// chunk's own decompressed bytes separately instead of concatenated -- a paged
        /// resource's system/graphics pages are usually one chunk each (see
        /// Rpf9Drawable.ParseBlocks), so the chunk boundaries are the page boundaries.</summary>
        public static List<byte[]> InflateBlocks(byte[] stored, ulong unpackedSize, bool rawDeflate) =>
            InflateBlocks(stored, unpackedSize, rawDeflate, out _);

        /// <summary>Same as <see cref="InflateBlocks(byte[], ulong, bool)"/>, but also
        /// reports the 16-byte-aligned position right after the last processed
        /// chunk (<paramref name="consumedBytes"/>) -- some resources (confirmed on
        /// real collision bounds) keep a small extra array stored raw past this
        /// point, outside the entry's own declared `Stored` span entirely; a
        /// caller with real file access can read more bytes from there (see
        /// SixNG's `resource.rs::extend_sys_tail`, which this mirrors).</summary>
        public static List<byte[]> InflateBlocks(byte[] stored, ulong unpackedSize, bool rawDeflate, out int consumedBytes) =>
            InflateBlocks(stored, unpackedSize, rawDeflate, out consumedBytes, int.MaxValue);

        /// <summary>Same as <see cref="InflateBlocks(byte[], ulong, bool, out int)"/>, but
        /// stops after decoding <paramref name="maxBlocks"/> chunks instead of the whole
        /// buffer -- for callers (name-label probing during a folder scan, see
        /// RpfFile.ReadHeaderRpf9) that only need the first page and would otherwise pay
        /// to decompress the rest of a large multi-chunk resource for nothing: a paged
        /// drawable's embedded name lives in its first (system) page, never a later
        /// graphics page, so maxBlocks=1 is exact, not an approximation, for that case.</summary>
        public static List<byte[]> InflateBlocks(byte[] stored, ulong unpackedSize, bool rawDeflate, out int consumedBytes, int maxBlocks)
        {
            if (rawDeflate) { consumedBytes = stored.Length; return new List<byte[]> { Inflate(stored, unpackedSize, rawDeflate) }; }

            var blocks = new List<byte[]>();
            int pos = 0;
            ulong total = 0;
            // Deliberately NOT bounded by `total < unpackedSize`: for a paged
            // resource, `unpackedSize` (from the TOC) only covers the system
            // page -- graphics-page chunks follow immediately after in
            // `stored` and would otherwise be silently dropped (confirmed on
            // real GTA6 data: a 184,096-byte `stored` entry whose declared
            // `unpacked` is only 5,680 bytes -- ~178 KB of real trailing
            // chunk data was never being read). Keep decoding every chunk
            // until `stored` itself is exhausted; callers that need exactly
            // `unpackedSize` bytes (plain, non-paged entries) trim afterwards
            // (see Inflate).
            while (pos < stored.Length && blocks.Count < maxBlocks)
            {
                int remaining = stored.Length - pos;
                // forge9's own real chunking (rpf9/reader.rs inflate_zlib_chain)
                // requires the exact byte 0x78 (CMF: CM=8 deflate, CINFO=7 the
                // standard 32K window), not merely "low nibble 8" -- a raw/
                // uncompressed chunk whose first byte happens to be 0x18/0x28/
                // .../0xF8 would otherwise be misdetected as a zlib chunk start,
                // desyncing every chunk boundary after it.
                bool looksZlib = remaining >= 2 && stored[pos] == 0x78;
                if (!looksZlib)
                {
                    // SixNG's own real raw-chunk scan (scan.rs raw_run) just
                    // advances by the exact CHUNK byte count with no extra
                    // padding -- CHUNK (64 KiB) is itself always 16-aligned,
                    // and a raw chunk has no trailer to account for.
                    int take = Math.Min(Chunk, remaining);
                    var raw = new byte[take];
                    Array.Copy(stored, pos, raw, 0, take);
                    blocks.Add(raw);
                    total += (ulong)take;
                    pos += take;
                    continue;
                }
                byte[] chunkOut2;
                int consumed2;
                try
                {
                    chunkOut2 = InflateZlibChunk(stored, pos, remaining, out consumed2);
                }
                catch (ICSharpCode.SharpZipLib.SharpZipBaseException) when (total >= unpackedSize)
                {
                    // Root cause (confirmed on all 66 real GTA6 levels.rpf type=73
                    // extraction failures this was found from): the real data always
                    // decodes correctly on the FIRST pass through this loop. The
                    // declared Stored span is 16-byte aligned, so up to 15 trailing
                    // padding bytes can be left after the real chunk ends; those
                    // bytes aren't random -- confirmed on every real failure case,
                    // they coincidentally start with 0x78 themselves often enough
                    // that `looksZlib` here misfires and tries to parse them as a
                    // second chunk, which of course isn't a valid zlib stream and
                    // throws ("header checksum illegal" etc -- exactly what garbage
                    // fed to a zlib parser looks like). Once the real declared
                    // output size is already satisfied, a parse failure on what's
                    // left is trailing padding, not a real error -- stop cleanly
                    // instead of discarding the resource that already decoded fine.
                    break;
                }
                blocks.Add(chunkOut2);
                total += (ulong)chunkOut2.Length;
                pos += (consumed2 + 15) & ~15;
            }
            consumedBytes = pos;
            return blocks;
        }

        /// <summary>Reads <paramref name="need"/> - <paramref name="sys"/>.Length more
        /// raw (uncompressed) bytes straight from the archive file and appends them,
        /// when a resource's own pointers reach past what <see cref="InflateBlocks"/>
        /// decoded. Ported from SixNG's `resource.rs::extend_sys_tail`: some resources
        /// (confirmed on real collision bounds) keep a small trailing array stored
        /// raw immediately after the last processed chunk, 16-byte aligned, entirely
        /// outside the entry's own declared `Stored` span -- the TOC's size field
        /// simply doesn't cover it, so no decompression is involved, just a direct
        /// read at the right absolute file position. No-op if `sys` already covers
        /// `need`, or if the gap is implausibly large (&gt;16MB, SixNG's own bound).</summary>
        public static byte[] ExtendTail(Stream fs, long entryAbsoluteStart, int entryDataStart, int consumedBytes, byte[] sys, int need)
        {
            if (need <= sys.Length) return sys;
            int extra = need - sys.Length;
            if (extra > 16 * 1024 * 1024) return sys;
            long tailPos = entryAbsoluteStart + entryDataStart + ((consumedBytes + 15) & ~15);
            byte[] buf = new byte[extra];
            long savedPos = fs.Position;
            try
            {
                fs.Position = tailPos;
                int got = 0;
                while (got < buf.Length) { int r = fs.Read(buf, got, buf.Length - got); if (r == 0) break; got += r; }
                if (got < buf.Length) { var trimmed = new byte[got]; Array.Copy(buf, trimmed, got); buf = trimmed; }
            }
            finally { fs.Position = savedPos; }
            var result = new byte[sys.Length + buf.Length];
            Array.Copy(sys, result, sys.Length);
            Array.Copy(buf, 0, result, sys.Length, buf.Length);
            return result;
        }

        // Same stepped sizes as Rpf9Drawable's own private TailExtensionTries
        // (kept as a separate copy, not shared, so this generic helper can't
        // regress Drawable's already-proven-correct retry loop if this array
        // or the helper below is ever changed) -- the ceiling must track
        // ExtendTail's own real 16 MiB cap above, not an independently
        // chosen smaller number (a real bug fixed twice already this session
        // for the Drawable copy of this same list).
        private static readonly int[] TailExtensionTries = { 8192, 16384, 32768, 65536, 131072, 262144, 524288, 1048576, 2097152, 4194304, 8388608, 16 * 1024 * 1024 };

        /// <summary>Generic version of the tail-extension retry loop already
        /// proven for Drawables (<see cref="Rpf9Drawable.ResolveSysGfxWithTail"/>):
        /// calls <paramref name="tryDecode"/> with <paramref name="firstBlock"/>
        /// as-is first; on failure, retries with progressively larger tail-
        /// extended system bytes (via <see cref="ExtendTail"/>) until one
        /// succeeds or every real step is exhausted. Lets any resource kind
        /// whose real system segment can extend past its first inflated
        /// block (confirmed so far for Drawables, and by the same symptom
        /// for Cloth) reuse the identical real mechanism without duplicating
        /// Drawable's own dictionary/LOD-specific decode logic.</summary>
        public static T TryWithTailExtension<T>(byte[] firstBlock, Stream fs, long entryAbsoluteStart, int entryDataStart, int consumedBytes, Func<byte[], T> tryDecode)
        {
            Exception firstFailure;
            try { return tryDecode(firstBlock); }
            catch (Exception e) { firstFailure = e; }

            byte[] sysTry = firstBlock;
            foreach (var need in TailExtensionTries)
            {
                if (need <= sysTry.Length) continue;
                byte[] extended;
                try { extended = ExtendTail(fs, entryAbsoluteStart, entryDataStart, consumedBytes, firstBlock, need); }
                catch { continue; }
                if (extended.Length <= sysTry.Length) continue; // no more real bytes available at this position
                sysTry = extended;
                try { return tryDecode(sysTry); }
                catch { /* keep extending */ }
            }
            throw firstFailure;
        }

        public static byte[] Inflate(byte[] stored, ulong unpackedSize, bool rawDeflate)
        {
            if (rawDeflate)
            {
                using (var ms = new MemoryStream(stored))
                using (var ds = new DeflateStream(ms, CompressionMode.Decompress))
                using (var outp = new MemoryStream())
                {
                    ds.CopyTo(outp);
                    return outp.ToArray();
                }
            }

            var blocks = InflateBlocks(stored, unpackedSize, rawDeflate);
            var result = new List<byte>((int)Math.Min(unpackedSize, int.MaxValue));
            foreach (var b in blocks)
            {
                if ((ulong)result.Count >= unpackedSize) break;
                result.AddRange(b);
            }
            // Plain (non-paged) entries: trim to exactly the declared size,
            // same contract as before this change (InflateBlocks no longer
            // stops there itself, since paged resources need the trailing
            // graphics chunks it would otherwise cut off).
            if ((ulong)result.Count > unpackedSize) result.RemoveRange((int)unpackedSize, result.Count - (int)unpackedSize);
            return result.ToArray();
        }

        /// <summary>Finds a resource's own embedded name label, if the game
        /// wrote one into its content: a literal ".#xx" tag (two lowercase
        /// letters -- "dr" drawable, "ft" fragment, "dd" drawable dictionary,
        /// etc), walked back to where the preceding name characters start.
        /// Ported from SixNG's `resource::find_resource_name`, which this
        /// mirrors closely (including its "name char" rule and its pointer-
        /// walkback heuristic for names split by an internal pointer).</summary>
        public static (string Name, string Tag)? FindResourceName(byte[] sys)
        {
            int i = 0;
            while (true)
            {
                int p = IndexOf(sys, (byte)'.', (byte)'#', i);
                if (p < 0) return null;
                int at = p;
                if (at + 4 > sys.Length) { i = at + 2; continue; }
                byte t0 = sys[at + 2], t1 = sys[at + 3];
                if (IsLower(t0) && IsLower(t1))
                {
                    int s = at;
                    while (s > 0 && IsNameChar(sys[s - 1])) s--;
                    if (s < at)
                    {
                        // A pointer (0x5000_0000 | offset, 8-byte aligned) inside
                        // [s, at) may mark where the name string actually starts
                        // (split by an internal resource pointer).
                        long best = -1;
                        for (int o = s - (s % 8); o + 8 <= at; o += 8)
                        {
                            if (o < 0) continue;
                            ulong ptr = BitConverter.ToUInt64(sys, o);
                            if ((ptr >> 28) == 5)
                            {
                                long target = (long)(ptr & 0x0FFF_FFFF);
                                if (target >= s && target < at) best = target;
                            }
                        }
                        if (best >= 0) s = (int)best;
                    }
                    if (at - s >= 2)
                    {
                        string name = Encoding.ASCII.GetString(sys, s, at - s);
                        string tag = Encoding.ASCII.GetString(new[] { t0, t1 }, 0, 2);
                        return (name, tag);
                    }
                }
                i = at + 2;
            }
        }

        private static bool IsLower(byte c) => c >= (byte)'a' && c <= (byte)'z';
        /// <summary>Resource names are lowercase. Stopping at anything else
        /// (including uppercase) avoids picking up stray bytes in front of the string.</summary>
        private static bool IsNameChar(byte c) => IsLower(c) || (c >= (byte)'0' && c <= (byte)'9') || c == (byte)'_' || c == (byte)'-';

        private static int IndexOf(byte[] h, byte a, byte b, int from)
        {
            for (int i = from; i + 1 < h.Length; i++)
                if (h[i] == a && h[i + 1] == b) return i;
            return -1;
        }
    }
}
