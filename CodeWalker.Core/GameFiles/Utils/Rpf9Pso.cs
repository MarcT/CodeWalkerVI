// RPF9 (GTA VI) "PSO" files: a second, distinct RAGE self-describing
// metadata serialization alongside the "0DRP v0x7a" format Rpf9World.cs's
// Rpf9Meta decodes. Ported from SixNG's crates/sixng-core/src/pso.rs (its
// `parse`/little-endian `LSCH` path only -- the legacy big-endian
// `PMAP`/`PSCH` "PSO1" variant it also supports is NOT ported here; it's
// documented there as only 62 retail files across the whole game, none
// found yet in the structs this file's callers need).
//
// Confirmed real (matches SixNG's own doc comment, cross-checked against
// this codebase's own already-working 0DRP decoder): a PSO's struct/member
// table uses the EXACT SAME Member/StructDef record layout as a 0DRP
// resource's struct table (`{u32 name hash, u32 offset, u8 type, u8 sub,
// u16 reference, u32 extra}` members, same type-code meanings), and its
// instance-block pointers use the exact same pool-reference scheme (1-based
// block index in the low 12 bits, byte offset in bits 20+) as Rpf9World.cs's
// Rpf9Meta already implements via Rpf9MetaValue.Ptr -- so this file only
// needs to parse a PSO's own section/schema/block framing (which IS
// different from 0DRP's) into the same Rpf9Meta shape; every existing
// Rpf9MetaValue array/map/object decoder then works unchanged (Rpf9Meta.IsPso
// is set true so Ptr() skips the real-system-pointer fallback 0DRP uses,
// matching SixNG's `if !self.pso`).
//
// NOT ported: `LENM` enum-value tables and `LRSC` root-block detection --
// this file's callers (ITEM/peddeco decode) look up specific struct hashes
// directly via Rpf9Meta.Objects(), they don't need a "root object" or enum
// value names.
using System;
using System.Collections.Generic;

namespace CodeWalker.GameFiles
{
    public static class Rpf9Pso
    {
        public static bool IsPso(byte[] d) => d != null && d.Length >= 8 &&
            d[0] == (byte)'P' && d[1] == (byte)'S' && d[2] == (byte)'I' && d[3] == (byte)'N';

        /// <summary>Magic (4 ASCII bytes) + u32 BIG-ENDIAN size (including the
        /// 8-byte header) -> (data offset, data length), one entry per
        /// section, scanned sequentially from byte 0. Mirrors SixNG's
        /// `pso::sections`.</summary>
        private static Dictionary<string, (int Off, int Len)> Sections(byte[] d)
        {
            var map = new Dictionary<string, (int Off, int Len)>();
            int o = 0;
            while (o + 8 <= d.Length)
            {
                uint sz = BeU32(d, o + 4);
                if (sz < 8 || o + sz > d.Length) break;
                string tag = System.Text.Encoding.ASCII.GetString(d, o, 4);
                map[tag] = (o + 8, (int)sz - 8);
                o += (int)sz;
            }
            return map;
        }

        private static uint BeU32(byte[] d, int o) =>
            (o >= 0 && o + 4 <= d.Length) ? (uint)((d[o] << 24) | (d[o + 1] << 16) | (d[o + 2] << 8) | d[o + 3]) : 0;
        private static ulong LeU64(byte[] d, int o) => (o >= 0 && o + 8 <= d.Length) ? BitConverter.ToUInt64(d, o) : 0;
        private static uint LeU32(byte[] d, int o) => (o >= 0 && o + 4 <= d.Length) ? BitConverter.ToUInt32(d, o) : 0;
        private static ushort LeU16(byte[] d, int o) => (o >= 0 && o + 2 <= d.Length) ? BitConverter.ToUInt16(d, o) : (ushort)0;
        private static bool IsAaRun(byte[] d, int o, int len)
        {
            if (o + len > d.Length) return false;
            for (int i = 0; i < len; i++) if (d[o + i] != 0xAA) return false;
            return true;
        }

        /// <summary>Parses a little-endian `PSIN`+`LSCH` PSO's struct table
        /// and instance blocks into a Rpf9Meta (IsPso=true) usable with every
        /// existing Rpf9MetaValue decoder. Null if the file isn't this PSO
        /// variant (e.g. the legacy big-endian PSO1 form, not ported).</summary>
        public static Rpf9Meta Parse(byte[] d)
        {
            if (!IsPso(d)) return null;
            var sec = Sections(d);
            if (!sec.TryGetValue("PSIN", out var psin) || !sec.TryGetValue("LSCH", out var lsch)) return null;

            // sys: the PSIN section INCLUDING its own 8-byte magic+size header
            // (block offsets below are relative to that header, byte 0).
            int sysStart = psin.Off - 8;
            int sysLen = psin.Len + 8;
            if (sysStart < 0 || sysStart + sysLen > d.Length) return null;
            var sys = new byte[sysLen];
            Array.Copy(d, sysStart, sys, 0, sysLen);

            // Schema: 32-byte struct headers {u64 hash, u32 info, u32 0,
            // 8xAA, u32 size, u16 0, u16 member count}, then every struct's
            // members as 16-byte records, in header order.
            var s = new byte[lsch.Len];
            Array.Copy(d, lsch.Off, s, 0, lsch.Len);
            var headers = new List<(ulong Hash64, uint Size, int MemberCount)>();
            int k = 0;
            while (k + 32 <= s.Length && IsAaRun(s, k + 16, 8))
            {
                headers.Add((LeU64(s, k), LeU32(s, k + 24), LeU16(s, k + 30)));
                k += 32;
            }
            var meta = new Rpf9Meta { R = new Rpf9MetaReader(sys), IsPso = true };
            foreach (var (hash64, size, mc) in headers)
            {
                var sd = new Rpf9MetaStruct { Hash = (uint)hash64, Size = size };
                for (int i = 0; i < mc; i++)
                {
                    int m = k + 16 * i;
                    if (m + 16 > s.Length) break;
                    sd.Members.Add(new Rpf9MetaMember
                    {
                        Hash = LeU32(s, m),
                        Off = LeU32(s, m + 4),
                        Ty = s[m + 8],
                        Sub = s[m + 9],
                        Reference = LeU16(s, m + 10),
                        Extra = LeU32(s, m + 12),
                    });
                }
                k += 16 * mc;
                meta.Structs[(uint)hash64] = sd;
            }

            // Block table: 16-byte entries {u32 hash, u32 length, 8xAA} from
            // sys+8, then the blocks themselves, each 16-byte aligned,
            // starting at the first aligned offset after the table.
            var tab = new List<(uint Hash, uint Len)>();
            int o = 8;
            while (o + 16 <= sys.Length && IsAaRun(sys, o + 8, 8))
            {
                tab.Add((LeU32(sys, o), LeU32(sys, o + 4)));
                o += 16;
            }
            foreach (var (hash, len) in tab)
            {
                o = (o + 15) & ~15;
                int blockOff = (o + (int)len <= sys.Length) ? o : -1;
                meta.Blocks.Add((hash, len, blockOff));
                o += (int)len;
            }
            return meta;
        }
    }
}
