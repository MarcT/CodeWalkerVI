// RPF9 (GTA VI) ped wardrobe/outfit "VARIATION" data (SixNG's name, struct
// hash 0xa9d57751), found inside packs.rpf's self-describing "0DRP v0x7a"
// metadata resources. Ported from SixNG's crates/sixng-core/src/meta7a.rs
// -- specifically its generic Member::ty dispatch (`Meta::value`/`Meta::object`)
// and pool-reference pointer resolution (`Meta::ptr`/`Meta::pool_ref`), none
// of which Rpf9World.cs's Rpf9Meta.Parse ports (it only reads the struct
// table and instance blocks). This file adds that generic value decoder on
// top of the existing Rpf9Meta -- it does not modify Rpf9Meta.Parse itself.
//
// Confirmed real (verified against packs.rpf basePos=0x306000, rows 0-4,
// via the struct's own byte layout -- offsets below sum to exactly the
// struct's declared Size=80 with no gaps or overlaps):
//   0x00 u32  0x65121749  the variation's own id
//   0x04 u32  0x080eec39  TemplateName: real, named field per SixNG's
//                          clothskin.rs ("up their TemplateName (080eec39)
//                          chain") and pedtint.rs ("walk the item and its
//                          parents (080eec39)") -- a colour-variant item's
//                          link to the template/base item it inherits
//                          unset properties from. Same field as ITEM's own
//                          0x080eec39 below (ParentId), just reused on
//                          VARIATION -- SixNG's own real name is
//                          TemplateName, not "parent id" (renamed here to
//                          match, was previously SecondaryHash/unconfirmed).
//   0x08 map  0x12f85293  PropertyTags: real, named per SixNG's
//                          skinoverlay.rs ("Wardrobe property tag key
//                          (PropertyTags / 12f85293)") and wardrobe.rs's
//                          own doc comment ("12f85293 tag map {Key,
//                          Item[u32]}") -- a word/string-keyed tag map.
//   0x20 map  0x9a289423  NumericProperties: real, named per SixNG's
//                          skinoverlay.rs ("Wardrobe numeric property key
//                          (9a289423) whose integer percentages (0..100)
//                          scale...") -- a DIFFERENT real map from
//                          PropertyTags above (numeric-valued properties,
//                          not word tags), confirmed by direct source read,
//                          not assumed from the shared 24-byte map shape.
//   0x38 arr  0xfb5bb20d  16-byte array header (ty=0x5c) of struct
//                          0x67e54cb2 ({u32 id, u32 hash} pairs, size 8)
//   0x48 u32  0xba2e6e5b  STILL genuinely unconfirmed: grepped SixNG's
//                          entire sixng-core source (v0.37.0) for this
//                          exact hash, zero matches anywhere -- a real,
//                          confirmed-absent negative, not just untried.
//   0x4c f32  0x3cba3fe6  body scale (plausible: small value near 1.0)
//
// NOT confirmed: the semantic meaning of PropertyTags'/NumericProperties'
// own individual KEY values (which specific property each key represents)
// -- the two maps' own existence/purpose is now real and named, but their
// per-entry key vocabulary is not independently decoded here.
// NOT confirmed: any correlation between a VARIATION object's id/hash
// fields and a specific ped body type (male/female) -- re-checked this
// pass, still no direct real evidence found at the VARIATION level (the
// closest adjacent real material is pedlook.rs's skin-overlay body-zone
// code, which operates on ITEM-level skin-overlay tags, not VARIATION
// itself) -- see Ped6Viewer's wiring comment for what was and wasn't found.
using System;
using System.Collections.Generic;

namespace CodeWalker.GameFiles
{
    public class Rpf9VariationException : Exception
    {
        public Rpf9VariationException(string message) : base(message) { }
    }

    /// <summary>One decoded field of a generic 0DRP object: either a plain
    /// scalar (uint/int/ulong/float/string), a nested object (Dictionary
    /// keyed by field-name hash), or a list of either.</summary>
    public class Rpf9MetaObject : Dictionary<uint, object>
    {
        public uint StructHash;
    }

    public class Rpf9VariationLinkedItem
    {
        public uint Id;
        public uint Hash;
    }

    /// <summary>One ped wardrobe ITEM (struct 0xf795e8ba, 2,715 real resources
    /// found in packs.rpf, same 0DRP/Rpf9Meta format as VARIATION -- NOT a
    /// separate PSO-format resource, despite an earlier research pass's
    /// unverified claim that it was; confirmed by reading SixNG's real
    /// wardrobe.rs, which decodes it with the same `meta7a::Meta` VARIATION
    /// uses). A VARIATION's LinkedItems entries hold an ITEM's id, letting
    /// a variation's parts be resolved to real items.
    ///
    /// Confirmed real (decoded and sanity-checked against 612,950 real ITEM
    /// objects across 2,715 resources): `0x65121749` id, `0x080eec39`
    /// TemplateName -- real SixNG name (clothskin.rs/pedtint.rs, same field
    /// as VARIATION's own 0x080eec39 above), a colour variant points at its
    /// base garment via this -- `0xb53667be` Category (slot hash: eyes/
    /// hair/hats/etc, per SixNG's wardrobe.rs -- not independently decoded
    /// to a human name here), `0xebacf18c` list of 64-bit texture hashes
    /// (struct `0x37e52277`, NOT 32-bit joaat -- this is why this session's
    /// earlier male/female correlation search via 32-bit drawable-name
    /// hashes always found zero matches), `0xe13ebaf8` matlib preset,
    /// `0x12f85293` PropertyTags/`0x9a289423` NumericProperties (real SixNG
    /// names, skinoverlay.rs -- same two map fields VARIATION has, reused
    /// identically on ITEM). Also now confirmed real, named (SixNG's
    /// partskin.rs/pedtint.rs): `0x5ecf9331` PaletteNameHash (joaat of the
    /// tint-palette's own texture name), `0xc4d75d79`/`0xf4fb3dec`/
    /// `0xab5d2a85` Tint0/Tint1/Tint2 (one byte each, the tint-palette ROW
    /// for each of 3 tint slots -- 255 means "off/inherit", per pedtint.rs's
    /// own doc comment).
    /// STILL NOT decoded: `0xa41d353b` -- grepped SixNG's entire source,
    /// zero matches anywhere, a real confirmed-absent negative, not just
    /// untried; present on every object, meaning genuinely unknown.</summary>
    public class Rpf9Item
    {
        public const uint STRUCT_HASH = 0xf795e8ba;

        public uint Id;
        public uint ParentId; // SixNG's own real name: TemplateName
        public uint Category;
        public float MatlibPreset;
        public uint PaletteNameHash;
        public byte Tint0 = 255, Tint1 = 255, Tint2 = 255; // 255 = off/inherit
        public List<ulong> TextureHashes = new List<ulong>();
        public List<(object Key, object Value)> Tags = new List<(object, object)>();

        public static List<Rpf9Item> ParseAll(Rpf9Meta meta)
        {
            var list = new List<Rpf9Item>();
            if (meta == null || !meta.Structs.ContainsKey(STRUCT_HASH)) return list;
            foreach (var off in meta.Objects(STRUCT_HASH))
            {
                try { list.Add(Decode(meta, off)); }
                catch (Rpf9VariationException) { }
            }
            return list;
        }

        public static Rpf9Item Decode(Rpf9Meta meta, int offset)
        {
            if (!meta.Structs.TryGetValue(STRUCT_HASH, out var sd))
                throw new Rpf9VariationException("resource has no ITEM struct");

            var it = new Rpf9Item();
            foreach (var m in sd.Members)
            {
                if (m.Hash == 0x100) continue;
                int p = offset + (int)m.Off;
                switch (m.Hash)
                {
                    case 0x65121749: it.Id = meta.R.U32(p); break;
                    case 0x080eec39: it.ParentId = meta.R.U32(p); break; // TemplateName
                    case 0xb53667be: it.Category = meta.R.U32(p); break;
                    case 0xe13ebaf8: it.MatlibPreset = meta.R.F32(p); break;
                    case 0x5ecf9331: it.PaletteNameHash = meta.R.U32(p); break;
                    case 0xc4d75d79: it.Tint0 = p < meta.R.Sys.Length ? meta.R.Sys[p] : (byte)255; break;
                    case 0xf4fb3dec: it.Tint1 = p < meta.R.Sys.Length ? meta.R.Sys[p] : (byte)255; break;
                    case 0xab5d2a85: it.Tint2 = p < meta.R.Sys.Length ? meta.R.Sys[p] : (byte)255; break;
                    case 0x12f85293: it.Tags = Rpf9MetaValue.ReadMap(meta, sd, m, p, 0); break;
                    case 0xebacf18c:
                        // Real shape (confirmed against real bytes): each
                        // element (struct 0x37e52277) has a nested struct
                        // pointer at 0xe7cb9e1b (struct 0x147fdab5) whose
                        // OWN fields are the real 64-bit texture hashes
                        // (e.g. 0xead733fc diffuse, per SixNG's wardrobe.rs
                        // doc comment) -- NOT flat on 0x37e52277 itself.
                        // 0x41acf8eb on that nested struct is a separate
                        // "asset GUID" per the same doc comment, excluded
                        // here since it isn't a texture map reference.
                        foreach (var v in Rpf9MetaValue.ReadArray(meta, sd, m, p, 0))
                            CollectTextureHashes(v, it.TextureHashes);
                        break;
                }
            }
            return it;
        }

        private const uint AssetGuidHash = 0x41acf8eb;

        private static void CollectTextureHashes(object v, List<ulong> outp, int depth = 0)
        {
            if (depth > 8) return;
            if (v is Rpf9MetaObject o)
            {
                foreach (var kv in o)
                {
                    if (kv.Key == AssetGuidHash) continue;
                    CollectTextureHashes(kv.Value, outp, depth + 1);
                }
            }
            else if (v is List<object> list)
            {
                foreach (var item in list) CollectTextureHashes(item, outp, depth + 1);
            }
            else if (v is string s && ulong.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out var h) && h != 0)
            {
                outp.Add(h);
            }
        }
    }

    public class Rpf9Variation
    {
        public const uint STRUCT_HASH = 0xa9d57751;

        public int Offset;
        public uint Id;
        public uint TemplateName; // was SecondaryHash; real SixNG name, see file header
        public uint Unknown48; // still genuinely unresolved, confirmed absent from SixNG source
        public float BodyScale;
        public List<Rpf9VariationLinkedItem> LinkedItems = new List<Rpf9VariationLinkedItem>();
        public List<(object Key, object Value)> PropertyTags = new List<(object, object)>(); // was Map1
        public List<(object Key, object Value)> NumericProperties = new List<(object, object)>(); // was Map2

        /// <summary>Decodes every VARIATION object (struct 0xa9d57751) found
        /// in this resource's instance blocks. Empty if the struct isn't
        /// present or the resource doesn't define it.</summary>
        public static List<Rpf9Variation> ParseAll(Rpf9Meta meta)
        {
            var list = new List<Rpf9Variation>();
            if (meta == null || !meta.Structs.ContainsKey(STRUCT_HASH)) return list;
            foreach (var off in meta.Objects(STRUCT_HASH))
            {
                try { list.Add(Decode(meta, off)); }
                catch (Rpf9VariationException) { }
            }
            return list;
        }

        public static Rpf9Variation Decode(Rpf9Meta meta, int offset)
        {
            if (!meta.Structs.TryGetValue(STRUCT_HASH, out var sd))
                throw new Rpf9VariationException("resource has no VARIATION struct");

            var v = new Rpf9Variation { Offset = offset };
            foreach (var m in sd.Members)
            {
                if (m.Hash == 0x100) continue; // element-type describer, not real instance data
                int p = offset + (int)m.Off;
                switch (m.Hash)
                {
                    case 0x65121749: v.Id = meta.R.U32(p); break;
                    case 0x080eec39: v.TemplateName = meta.R.U32(p); break;
                    case 0xba2e6e5b: v.Unknown48 = meta.R.U32(p); break;
                    case 0x3cba3fe6: v.BodyScale = meta.R.F32(p); break;
                    case 0x12f85293: v.PropertyTags = Rpf9MetaValue.ReadMap(meta, sd, m, p, 0); break;
                    case 0x9a289423: v.NumericProperties = Rpf9MetaValue.ReadMap(meta, sd, m, p, 0); break;
                    case 0xfb5bb20d:
                        foreach (var item in Rpf9MetaValue.ReadArray(meta, sd, m, p, 0))
                        {
                            if (item is Rpf9MetaObject o && o.TryGetValue(0x65121749, out var idv) && o.TryGetValue(0x3eaddcd7, out var hv))
                                v.LinkedItems.Add(new Rpf9VariationLinkedItem { Id = Convert.ToUInt32(idv), Hash = Convert.ToUInt32(hv) });
                        }
                        break;
                }
            }
            return v;
        }
    }

    /// <summary>Generic decoder for a 0DRP metadata member's value, covering
    /// only the Member::ty codes this file's callers need (VARIATION and its
    /// nested structs/maps/arrays). Ported from SixNG's `Meta::value` --
    /// NOT a full port (strings, vectors, matrices, bit sets, PSO-specific
    /// map/array variants are not implemented; unhandled types return null).</summary>
    public static class Rpf9MetaValue
    {
        /// <summary>Resolve a pool-reference pointer (1-based block index in
        /// the low 12 bits, byte offset in bits 20+) to (struct hash, sys
        /// offset), falling back to a real system pointer. Mirrors SixNG's
        /// `Meta::ptr`/`Meta::pool_ref` -- not ported into Rpf9Meta.Parse
        /// itself since no existing caller needed pointer resolution before.</summary>
        public static bool Ptr(Rpf9Meta meta, ulong v, out uint structHash, out int off)
        {
            structHash = 0; off = -1;
            int bi = (int)(v & 0xFFF);
            if (bi >= 1 && bi <= meta.Blocks.Count)
            {
                var (h, size, o) = meta.Blocks[bi - 1];
                int byteOff = (int)(v >> 20);
                if (byteOff < size && o >= 0)
                {
                    structHash = h;
                    off = o + byteOff;
                    return true;
                }
            }
            if (!meta.IsPso)
            {
                int sysOff = meta.R.SysOff(v);
                if (sysOff >= 0) { structHash = 0; off = sysOff; return true; }
            }
            return false;
        }

        /// <summary>Byte size of an array/map element member (0 if unknown).</summary>
        public static int ElemSize(Rpf9Meta meta, Rpf9MetaMember el)
        {
            switch (el.Ty)
            {
                case 0x01: case 0x10: case 0x11: case 0x60: return 1;
                case 0x12: case 0x13: case 0x20: case 0x61: return 2;
                case 0x14: case 0x15: case 0x4a: case 0x4d: case 0x21: case 0x62: return 4;
                case 0x32: return 12;
                case 0x31: case 0x33: case 0x34: return 16;
                case 0x35: return 48;
                case 0x36: return 64;
                case 0x08: case 0x4f: case 0x07: case 0x16: case 0x17: case 0x30: case 0x42: return 8;
                case 0x44: return 16;
                case 0x52: return 16;
                case 0x05:
                    return meta.Structs.TryGetValue(el.Extra, out var sd) ? (int)sd.Size : 0;
                default: return 0;
            }
        }

        /// <summary>Decode one member's value at system offset p. Returns
        /// null for an unhandled type or out-of-range read.</summary>
        public static object Read(Rpf9Meta meta, Rpf9MetaStruct sd, Rpf9MetaMember m, int p, int depth)
        {
            if (depth > 16) return null;
            var r = meta.R;
            switch (m.Ty)
            {
                case 0x10: return (sbyte)(p < r.Sys.Length ? r.Sys[p] : 0);
                case 0x11: case 0x60: return p < r.Sys.Length ? r.Sys[p] : (byte)0;
                case 0x12: return (short)r.U16(p);
                case 0x13: case 0x61: return r.U16(p);
                case 0x14: return (int)r.U32(p);
                case 0x15: case 0x4a: case 0x62: case 0x4d: return r.U32(p);
                case 0x16: return (long)r.U64(p);
                case 0x17: return r.U64(p);
                case 0x21: return r.F32(p);
                case 0x08: case 0x4f: return r.U64(p).ToString("x16");
                case 0x05:
                    return ReadObject(meta, m.Extra, p, depth + 1);
                case 0x5c:
                    return ReadArray(meta, sd, m, p, depth);
                case 0x71:
                    return ReadMap(meta, sd, m, p, depth);
                default:
                    return null;
            }
        }

        /// <summary>0x5c array: u32 count, u32 capacity, u64 pool-ref pointer
        /// to `count` consecutive elements of the member referenced by
        /// `m.Reference` (a sibling member used purely as a type describer,
        /// per SixNG's convention -- its own Off/hash is not used).</summary>
        public static List<object> ReadArray(Rpf9Meta meta, Rpf9MetaStruct sd, Rpf9MetaMember m, int p, int depth)
        {
            var list = new List<object>();
            if (m.Reference >= sd.Members.Count) return list;
            var el = sd.Members[m.Reference];
            int n = (int)meta.R.U32(p);
            if (n <= 0 || n > 100_000) return list;
            int esz = ElemSize(meta, el);
            if (esz == 0) return list;
            if (!Ptr(meta, meta.R.U64(p + 8), out _, out int baseOff)) return list;
            for (int i = 0; i < n; i++)
            {
                var v = Read(meta, sd, el, baseOff + i * esz, depth);
                if (v != null) list.Add(v);
            }
            return list;
        }

        /// <summary>0x71 "meta map" (24 bytes): u64 marker(=1), u64 pool-ref
        /// to `count` consecutive entry structs (struct hash taken from the
        /// pointed-to block itself, per SixNG's Meta::ptr), u16 count, u16
        /// capacity. Each entry's own struct is expected to carry a key
        /// field (hash 0x6098a50e) and a value field (hash 0x063fa3f2),
        /// same convention SixNG documents for every map variant.</summary>
        public static List<(object Key, object Value)> ReadMap(Rpf9Meta meta, Rpf9MetaStruct sd, Rpf9MetaMember m, int p, int depth)
        {
            var list = new List<(object, object)>();
            int n = meta.R.U16(p + 16);
            if (n <= 0 || n > 100_000) return list;
            if (!Ptr(meta, meta.R.U64(p + 8), out uint entryHash, out int baseOff)) return list;
            if (!meta.Structs.TryGetValue(entryHash, out var esd) || esd.Size == 0) return list;
            for (int i = 0; i < n; i++)
            {
                var obj = ReadObject(meta, entryHash, baseOff + i * (int)esd.Size, depth + 1);
                if (obj == null) continue;
                object key = obj.TryGetValue(0x6098a50e, out var k) ? k : null;
                object val = obj.TryGetValue(0x063fa3f2, out var vv) ? vv : null;
                list.Add((key, val));
            }
            return list;
        }

        /// <summary>Decodes every real field (skipping anonymous 0x100
        /// element-type describers) of one object, mirroring SixNG's
        /// `Meta::object`. Null if the struct hash isn't known.</summary>
        public static Rpf9MetaObject ReadObject(Rpf9Meta meta, uint structHash, int offset, int depth)
        {
            if (depth > 16) return null;
            if (!meta.Structs.TryGetValue(structHash, out var sd)) return null;
            var o = new Rpf9MetaObject { StructHash = structHash };
            foreach (var m in sd.Members)
            {
                if (m.Hash == 0x100) continue;
                var v = Read(meta, sd, m, offset + (int)m.Off, depth);
                if (v != null) o[m.Hash] = v;
            }
            return o;
        }
    }
}
