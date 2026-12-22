using CodeWalker.GameFiles;
using System;
using System.Collections.Generic;
using System.IO;

namespace Rpf9Explorer
{
    /// <summary>Everything MainForm's info panel used to decode inline, factored out so
    /// the new per-entry viewer window (Rpf9ViewerForm) can show the exact same result
    /// in its own window instead of duplicating the decode logic.</summary>
    public class Rpf9DecodedEntry
    {
        public byte[] Stored;
        public List<byte[]> Blocks;
        public int Consumed;
        public bool RawDeflate;
        public (string Name, string Tag)? EmbeddedName;
        public Rpf9Collision Collision;
        public Rpf9DrawableModel Model;
        public Rpf9WorldFile WorldFile;
        public string SoftBodyText;
        public Exception SoftBodyError;
        public Rpf9FragPhysics Fragment;
        public Exception FragmentError;
        public Exception DecodeError;
    }

    public static class Rpf9EntryDecode
    {
        public static Rpf9DecodedEntry Decode(Rpf9Crypto crypto, Stream fs, long parentBasePos, Rpf9FileEntry e)
        {
            var result = new Rpf9DecodedEntry();
            try
            {
                result.Stored = Rpf9ContentReader.ReadStoredDecrypted(crypto, fs, parentBasePos, e);
                result.RawDeflate = (e.Flags & Rpf9Toc.FlagRawDeflate) != 0;
                result.Blocks = Rpf9Content.InflateBlocks(result.Stored, e.Unpacked, result.RawDeflate, out int consumed);
                result.Consumed = consumed;
                if (result.Blocks.Count > 0)
                {
                    result.EmbeddedName = Rpf9Content.FindResourceName(result.Blocks[0]);

                    bool isBound = false;
                    try { isBound = Rpf9Bounds.IsBound(result.Blocks[0]); } catch { }
                    if (isBound)
                    {
                        try { result.Collision = Rpf9Bounds.Decode(result.Blocks[0]); }
                        catch (Exception bex) { result.DecodeError = bex; }
                    }
                    else
                    {
                        try
                        {
                            long entryAbs = Rpf9ContentReader.EntryAbsolute(parentBasePos, e);
                            result.Model = Rpf9Drawable.ParseBlocksWithTail(result.Blocks, 0, fs, entryAbs, e.DataStart, result.Consumed);
                        }
                        catch { /* not a drawable -- try world-file last */ }

                        if (result.Model == null)
                        {
                            try { result.WorldFile = Rpf9World.ReadFile(result.Blocks[0]); }
                            catch { /* not a world file either -- leave hex dump as the only view */ }
                        }
                    }

                    if (e.Resource.HasValue && e.Resource.Value.ResourceType == 88)
                    {
                        try { result.SoftBodyText = SoftBodyInspect.Describe(result.Blocks[0], e.Resource.Value.ResourceType); }
                        catch (Exception sbex) { result.SoftBodyError = sbex; }
                    }

                    // Fragments (ResourceType 3, embedded "ft" tag) carry rigid-body
                    // archetype, breakable-group hierarchy and per-child collision --
                    // real, already-working data Rpf9Fragment decodes but nothing in
                    // this explorer surfaced until now. Needs the system/graphics
                    // split ParseBlocks itself figures out, same as Rpf9Drawable above.
                    if (e.Resource.HasValue && e.Resource.Value.ResourceType == 3 && result.Blocks.Count >= 2)
                    {
                        try { result.Fragment = Rpf9Fragment.ParseBlocks(result.Blocks); }
                        catch (Exception fex) { result.FragmentError = fex; }
                    }
                }
            }
            catch (Exception ex)
            {
                result.DecodeError = ex;
            }
            return result;
        }

        /// <summary>True when this entry decoded into something a dedicated viewer window
        /// can actually show (a model or a collision bound) -- the "known files" a double-
        /// click should open, same idea as CodeWalker's main RPF Explorer opening a
        /// dedicated editor form for a recognized file type.</summary>
        public static bool HasViewableContent(Rpf9DecodedEntry d) => d.Model != null || d.Collision != null;
    }
}
