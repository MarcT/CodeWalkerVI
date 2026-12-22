using CodeWalker.GameFiles;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

// Real extraction tool (not a throwaway harness): walks a GTA6 RPF9 archive
// recursively and dumps every resource's DECOMPRESSED content to disk, plus
// a CSV manifest, so ordinary tools (grep, a text editor, a hex viewer) can
// scan the whole archive instead of writing a new targeted harness each time.
class Program
{
    static Rpf9Crypto crypto;
    const long MaxSize = 64 * 1024 * 1024; // skip pathological outliers, note in manifest

    static byte[] ReadStored(Stream fs, long basePos, Rpf9FileEntry e)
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

    static bool LooksLikeText(byte[] data, int sampleLen)
    {
        int n = Math.Min(data.Length, sampleLen);
        if (n < 8) return false;
        int printable = 0;
        for (int i = 0; i < n; i++)
        {
            byte b = data[i];
            if (b == 9 || b == 10 || b == 13 || (b >= 0x20 && b < 0x7f)) printable++;
        }
        return printable / (double)n > 0.90;
    }

    // Plain (non-resource) TOC entries are still raw zlib-deflated on disk
    // (confirmed: magic 0x78 0xda/0x9c), just not using the resource-format
    // unpacked-size framing Rpf9Content.Inflate expects -- a standard
    // 2-byte zlib header followed by a raw deflate stream.
    static byte[] TryZlibInflate(byte[] data)
    {
        if (data.Length < 3 || data[0] != 0x78) return null;
        try
        {
            using var ms = new MemoryStream(data, 2, data.Length - 2);
            using var zs = new DeflateStream(ms, CompressionMode.Decompress);
            using var outMs = new MemoryStream();
            zs.CopyTo(outMs);
            return outMs.ToArray();
        }
        catch { return null; }
    }

    static string SafeName(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in s)
            sb.Append(char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.' ? c : '_');
        return sb.ToString();
    }

    static void Main(string[] args)
    {
        string exePath = @"C:\project\rpfextract\GTA6\game_scarlett_master.exe";
        crypto = new Rpf9Crypto(exePath);

        // Real name coverage boost for the filenames this tool writes: when a resource has
        // no embedded self-label (FindResourceName finds nothing -- previously left as an
        // anonymous 0x..._row....bin/.metabin), fall back to resolving its TOC NameHash
        // through the real name dictionaries instead. gta6-durtyfree/names.json alone took
        // real TOC-name coverage from 96/140,699 to 63,713/140,699 in this session's own
        // validation scan, so this materially changes how many files come out with a real
        // readable name instead of a hex tag.
        try
        {
            var repoRoot = @"C:\project\rpfextract\gta6-namehash";
            Rpf9HashDict.MergeJsonFiles(
                @"C:\project\rpfextract\gta6-durtyfree\names.json",
                Path.Combine(repoRoot, "dictionary.json"),
                Path.Combine(repoRoot, "confirmed.json"));
        }
        catch { /* best-effort only -- built-in names still work without this */ }

        string outRoot = args.Length > 0 ? args[0] : @"C:\project\rpfextract\GTA6_extracted";
        // Real archive set confirmed from the actual game folder listing -- the previous
        // default silently omitted levels.rpf (76 GB, the real world/placement data: this
        // is where 257,573 distinct archetype/entity model-name hashes and 36,189 extra TOC
        // names turned out to live, none of them reachable from data/common/packs alone) and
        // movies.rpf/appdata0.rpf. Not a guess: `ls` against the real game directory.
        var archives = args.Length > 1 ? args[1].Split(',') : new[]
        {
            "data.rpf", "common.rpf", "packs.rpf", "script.rpf", "shaders.rpf",
            "textures.rpf", "audio.rpf", "anim.rpf", "navmeshes.rpf",
            "levels.rpf", "movies.rpf", "appdata0.rpf",
        };

        foreach (var archiveName in archives)
        {
            string archivePath = @"C:\project\rpfextract\GTA6\" + archiveName;
            if (!File.Exists(archivePath)) { Console.WriteLine($"{archiveName}: not found, skipping"); continue; }
            string outDir = Path.Combine(outRoot, Path.GetFileNameWithoutExtension(archiveName));
            Directory.CreateDirectory(outDir);
            string manifestPath = Path.Combine(outDir, "_manifest.csv");
            string errorsPath = Path.Combine(outDir, "_errors.csv");
            int written = 0, skippedSize = 0, skippedErr = 0, plainCopied = 0;

            using (var fs = new FileStream(archivePath, FileMode.Open, FileAccess.Read))
            using (var manifest = new StreamWriter(manifestPath, false, Encoding.UTF8))
            using (var errors = new StreamWriter(errorsPath, false, Encoding.UTF8))
            {
                manifest.WriteLine("basePos,row,nameHash,resourceType,unpackedSize,kind,label,tag,file");
                // Full failure identity, not just a count -- stage tells which step threw
                // (read_stored / inflate / other) so a root cause can be assigned per entry.
                errors.WriteLine("basePos,row,nameHash,resourceType,offset,storedSize,unpackedSize,flags,isCrypto,stage,error");

                void Walk(long basePos, int depth, string relDir)
                {
                    // No depth cap: Rpf9ArchiveInventory.cs's own header comment documents a
                    // real prior bug where an arbitrary cap (also 10) silently truncated a
                    // real nested TOC region before reaching it. This tool had the exact same
                    // cap until a cross-check against that trusted walker's TotalEntriesVisited
                    // found per-archive undercounts (audio -49, movies -34, levels -305, etc.)
                    // -- i.e. it was happening here too, silently, with no error logged.
                    if (depth > 10000) return; // cycle-safety backstop only, not a real limit
                    Rpf9Toc toc;
                    try { toc = Rpf9Toc.Open(crypto, fs, basePos); } catch { return; }
                    if (!toc.HasEntries()) return;
                    string dirPath = Path.Combine(outDir, relDir);
                    Directory.CreateDirectory(dirPath);

                    foreach (var e in toc.Files())
                    {
                        string baseTag = $"0x{basePos:x}_row{e.Row}";
                        string stage = "none";
                        try
                        {
                            if (e.Resource.HasValue)
                            {
                                if ((long)e.Unpacked > MaxSize) { skippedSize++; manifest.WriteLine($"{basePos},{e.Row},{e.NameHash},{e.Resource.Value.ResourceType},{e.Unpacked},skip_too_large,,"); continue; }
                                stage = "read_stored";
                                var stored = ReadStored(fs, basePos, e);
                                stage = "inflate";
                                bool rawDeflate = (e.Flags & Rpf9Toc.FlagRawDeflate) != 0;
                                var plain = Rpf9Content.Inflate(stored, e.Unpacked, rawDeflate);

                                stage = "label_lookup";
                                // Labeling is best-effort: a bad embedded-name scan or dict
                                // lookup must not cost us the resource bytes we already have.
                                string label = "", tag = "";
                                try
                                {
                                    var nameHit = Rpf9Content.FindResourceName(plain);
                                    if (nameHit.HasValue) { label = nameHit.Value.Name; tag = nameHit.Value.Tag; }
                                    else if (e.NameHash.HasValue && e.NameHash.Value != 0)
                                        label = Rpf9HashDict.Shared.Name(e.NameHash.Value) ?? "";
                                }
                                catch { label = ""; tag = ""; }

                                stage = "classify_and_write";
                                string kind; string ext;
                                if (Rpf9Meta.IsMeta(plain)) { kind = "meta"; ext = ".metabin"; }
                                else if (LooksLikeText(plain, 512)) { kind = "text"; ext = plain.Length > 0 && plain[0] == '<' ? ".xml" : ".txt"; }
                                else { kind = "binary"; ext = ".bin"; }

                                string fname = string.IsNullOrEmpty(label)
                                    ? $"{baseTag}{ext}"
                                    : $"{baseTag}_{SafeName(label)}{ext}";
                                string fpath = Path.Combine(dirPath, fname);
                                File.WriteAllBytes(fpath, plain);
                                written++;
                                manifest.WriteLine($"{basePos},{e.Row},{e.NameHash},{e.Resource.Value.ResourceType},{e.Unpacked},{kind},\"{label}\",\"{tag}\",{Path.Combine(relDir, fname)}");
                            }
                            else if (e.Stored > 0 && e.Stored <= (ulong)MaxSize)
                            {
                                stage = "read_stored";
                                var stored = ReadStored(fs, basePos, e);
                                stage = "inflate";
                                var inflated = TryZlibInflate(stored);
                                stage = "classify_and_write";
                                bool isMeta = inflated != null && Rpf9Meta.IsMeta(inflated);
                                bool isText = inflated != null && LooksLikeText(inflated, 512);
                                var finalBytes = inflated ?? stored;
                                string kind = inflated == null ? "plain_raw" : (isMeta ? "plain_meta" : (isText ? "plain_text" : "plain_binary"));
                                string ext = inflated == null ? ".plain" : (isMeta ? ".metabin" : (isText ? (finalBytes.Length > 0 && finalBytes[0] == '<' ? ".xml" : ".txt") : ".bin"));
                                string label = (e.NameHash.HasValue && e.NameHash.Value != 0) ? (Rpf9HashDict.Shared.Name(e.NameHash.Value) ?? "") : "";
                                string tag = "";
                                try { var th = Rpf9Content.FindResourceName(finalBytes); if (th.HasValue) tag = th.Value.Tag; } catch { tag = ""; }
                                string fname = string.IsNullOrEmpty(label) ? $"{baseTag}{ext}" : $"{baseTag}_{SafeName(label)}{ext}";
                                string fpath = Path.Combine(dirPath, fname);
                                File.WriteAllBytes(fpath, finalBytes);
                                plainCopied++;
                                manifest.WriteLine($"{basePos},{e.Row},{e.NameHash},,{e.Stored},{kind},\"{label}\",\"{tag}\",{Path.Combine(relDir, fname)}");
                            }
                        }
                        catch (Exception ex)
                        {
                            skippedErr++;
                            string rt = e.Resource.HasValue ? e.Resource.Value.ResourceType.ToString() : "";
                            errors.WriteLine($"{basePos},{e.Row},{e.NameHash},{rt},{e.Offset},{e.Stored},{e.Unpacked},{e.Flags},{e.Crypto != null},{stage},\"{ex.GetType().Name}: {ex.Message.Replace('"', '\'')}\"");
                        }

                        long childAbs = basePos + (long)e.Offset;
                        try { var ct = Rpf9Toc.Open(crypto, fs, childAbs); if (ct.HasEntries()) Walk(childAbs, depth + 1, Path.Combine(relDir, $"nested_0x{childAbs:x}")); } catch { }
                    }
                }
                Walk(0, 0, "");
            }
            Console.WriteLine($"{archiveName}: wrote {written} resources, {plainCopied} plain files, skipped {skippedSize} too-large, {skippedErr} errors -> {outDir}");
        }
    }
}
