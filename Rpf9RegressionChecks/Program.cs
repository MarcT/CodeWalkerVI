using CodeWalker.GameFiles;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

// Round 14 unified regression runner's helper exe. One subcommand per stage,
// each prints ONE line of "key=value" pairs (easy for a calling script to
// parse) then exits 0 on pass / 1 on fail. Not a general-purpose tool --
// just enough to let run_regression.ps1 drive every real check this
// investigation has accumulated from a single entry point.
class Program
{
    const string GamePath = @"C:\project\rpfextract\GTA6\game_scarlett_master.exe";
    const string ArchivePath = @"C:\project\rpfextract\GTA6\packs.rpf";

    static byte[] ReadStored(Rpf9Crypto crypto, Stream fs, long basePos, Rpf9FileEntry e)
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

    static byte[] Plain(Rpf9Crypto crypto, Stream fs, Rpf9InventoryEntry entry, Rpf9FileEntry fe)
    {
        var stored = ReadStored(crypto, fs, entry.BasePos, fe);
        bool rawDeflate = (fe.Flags & Rpf9Toc.FlagRawDeflate) != 0;
        return Rpf9Content.Inflate(stored, fe.Unpacked, rawDeflate);
    }

    static Rpf9FileEntry Relocate(Rpf9Crypto crypto, Stream fs, Rpf9InventoryEntry entry)
    {
        var toc = Rpf9Toc.Open(crypto, fs, entry.BasePos);
        foreach (var e in toc.Files()) if (e.Row == entry.Row) return e;
        return null;
    }

    static int Main(string[] args)
    {
        if (args.Length == 0) { Console.WriteLine("usage: Rpf9RegressionChecks <inventory|structural|classifier>"); return 2; }
        try
        {
            switch (args[0])
            {
                case "inventory": return CmdInventory();
                case "structural": return CmdStructural();
                case "classifier": return CmdClassifier();
                default:
                    Console.WriteLine($"unknown stage '{args[0]}'");
                    return 2;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"stage=exception message={ex.GetType().Name}:{ex.Message.Replace('\n', ' ')}");
            return 1;
        }
    }

    static int CmdInventory()
    {
        var crypto = new Rpf9Crypto(GamePath);
        var result = Rpf9ArchiveInventory.Scan(crypto, ArchivePath);
        var byClass = result.Entries.Where(e => e.Resource.HasValue && e.Resource.Value.ResourceType == 88)
            .GroupBy(e => e.Class).ToDictionary(g => g.Key, g => g.Count());
        int sum = byClass.Values.Sum();
        int volumes = byClass.TryGetValue(Rpf9SoftBodyClass.Volumes, out var v) ? v : 0;
        int cloth = byClass.TryGetValue(Rpf9SoftBodyClass.Cloth, out var c) ? c : 0;
        int groom = byClass.TryGetValue(Rpf9SoftBodyClass.Groom, out var g) ? g : 0;
        int type1 = byClass.TryGetValue(Rpf9SoftBodyClass.Type1, out var t1) ? t1 : 0;
        int type4 = byClass.TryGetValue(Rpf9SoftBodyClass.Type4, out var t4) ? t4 : 0;
        int overlap = result.Entries.Count(e => e.AllMatchedClasses.Count > 1);
        bool ok = sum == 39947 && overlap == 0 && result.CyclesDetected == 0 && volumes == 6388 && cloth == 13067 && groom == 20010 && type1 == 480 && type4 == 2;
        Console.WriteLine($"stage=inventory total={sum} volumes={volumes} cloth={cloth} groom={groom} type1={type1} type4={type4} overlap={overlap} cycles={result.CyclesDetected} visited={result.TotalEntriesVisited} pass={ok}");
        return ok ? 0 : 1;
    }

    static int CmdStructural()
    {
        // NOTE, honestly stated rather than faked: Groom's full DecodeWithGfx
        // needs a second ("graphics") archive block read via the same
        // block-split logic Rpf9Drawable/Rpf9Fragment use -- not replicated
        // in this first version of the runner. Groom's structural check here
        // is therefore CLASSIFICATION-ONLY (IsGroom, already required by
        // Rpf9ArchiveInventory to reach Class==Groom at all), not a full
        // DecodeWithGfx call. Reported as "skipped (gfx block not read)" for
        // the deeper check, not silently counted as a pass. Volumes/Cloth/
        // Type1/Type4 all decode from the single system block and are
        // checked for real.
        var crypto = new Rpf9Crypto(GamePath);
        var result = Rpf9ArchiveInventory.Scan(crypto, ArchivePath);
        using var fs = new FileStream(ArchivePath, FileMode.Open, FileAccess.Read);

        int volOk = 0, volTotal = 0, clothOk = 0, clothTotal = 0, groomClassified = 0, t1Ok = 0, t1Total = 0, t4Ok = 0, t4Total = 0;
        foreach (var entry in result.Entries)
        {
            if (entry.Class == Rpf9SoftBodyClass.None) continue;
            if (entry.Class == Rpf9SoftBodyClass.Groom) { groomClassified++; continue; }
            var fe = Relocate(crypto, fs, entry);
            if (fe == null) continue;
            byte[] plain;
            try { plain = Plain(crypto, fs, entry, fe); } catch { continue; }

            switch (entry.Class)
            {
                case Rpf9SoftBodyClass.Volumes:
                    volTotal++;
                    try { Rpf9Volumes.DecodePermissive(plain); volOk++; } catch { }
                    break;
                case Rpf9SoftBodyClass.Cloth:
                    clothTotal++;
                    try { Rpf9Cloth.DecodeLod0(plain); clothOk++; } catch { }
                    break;
                case Rpf9SoftBodyClass.Type1:
                    t1Total++;
                    try { Rpf9Type1.Decode(plain); t1Ok++; } catch { }
                    break;
                case Rpf9SoftBodyClass.Type4:
                    t4Total++;
                    try { Rpf9Type4.Decode(plain); t4Ok++; } catch { }
                    break;
            }
        }
        bool ok = volOk == 6388 && clothOk == 13067 && groomClassified == 20010 && t1Ok == 480 && t4Ok == 2;
        Console.WriteLine($"stage=structural volumes={volOk}/{volTotal} cloth={clothOk}/{clothTotal} groom_classified={groomClassified}/20010 groom_fulldecode=SKIPPED(gfx-block-not-read) type1={t1Ok}/{t1Total} type4={t4Ok}/{t4Total} pass={ok}");
        return ok ? 0 : 1;
    }

    static int CmdClassifier()
    {
        var crypto = new Rpf9Crypto(GamePath);
        var result = Rpf9ArchiveInventory.Scan(crypto, ArchivePath);
        int overlap = result.Entries.Count(e => e.AllMatchedClasses.Count > 1);
        int type88 = result.Entries.Count(e => e.Resource.HasValue && e.Resource.Value.ResourceType == 88);
        int nonType88ClassHit = result.Entries.Count(e => e.Resource.HasValue && e.Resource.Value.ResourceType != 88 && e.Class != Rpf9SoftBodyClass.None);
        bool ok = overlap == 0 && nonType88ClassHit == 0;
        Console.WriteLine($"stage=classifier type88_total={type88} total_visited={result.TotalEntriesVisited} overlap={overlap} non_type88_falsepos={nonType88ClassHit} pass={ok}");
        return ok ? 0 : 1;
    }
}
