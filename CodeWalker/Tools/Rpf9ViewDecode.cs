using CodeWalker.GameFiles;
using System;
using System.Collections.Generic;

namespace CodeWalker
{
    /// <summary>Decodes an RPF9 (GTA VI) entry's content into something a viewer can show,
    /// the same detection logic Rpf9Explorer's own decode path used (bound vs drawable vs
    /// world file), but built on RpfFile.ExtractFileRpf9Blocks so it works directly against
    /// the real ExploreForm's RpfFileEntry objects instead of needing a raw stream/crypto.</summary>
    public class Rpf9DecodedView
    {
        public List<byte[]> Blocks;
        public (string Name, string Tag)? EmbeddedName;
        public Rpf9Collision Collision;
        public Rpf9DrawableModel Model;
        public Rpf9WorldFile WorldFile;
        public string SoftBodyText;
        public Exception DecodeError;

        public bool HasViewableContent => Model != null || Collision != null;
    }

    public static class Rpf9ViewDecode
    {
        public static Rpf9DecodedView Decode(RpfFile file, RpfFileEntry entry)
        {
            var result = new Rpf9DecodedView();
            try
            {
                result.Blocks = file.ExtractFileRpf9Blocks(entry);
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
                        // Plain ParseBlocks, not the tail-following ParseBlocksWithTail
                        // Rpf9Explorer uses -- that needs a raw stream positioned at the
                        // entry's exact file offset to search past what these blocks
                        // cover for huge paged resources' trailing graphics chunks. Good
                        // enough for most models; a LOD/graphics-chunk gap on a very
                        // large resource is a known limitation of this simpler path, not
                        // a bug to chase before this integration's first cut.
                        try { result.Model = Rpf9Drawable.ParseBlocks(result.Blocks, 0); }
                        catch { /* not a drawable -- try world-file last */ }

                        if (result.Model == null)
                        {
                            try { result.WorldFile = Rpf9World.ReadFile(result.Blocks[0]); }
                            catch { /* not a world file either */ }
                        }
                    }

                    if (entry.Rpf9Flags.HasValue)
                    {
                        // ResourceType isn't carried on RpfFileEntry today (only Flags/
                        // crypto/offset fields are -- see RpfFile.cs's Rpf9* fields), so
                        // soft-body detection (which needs ResourceType==88) isn't wired
                        // here yet. Not attempted: would need adding that field through
                        // ReadHeaderRpf9 first.
                    }
                }
            }
            catch (Exception ex)
            {
                result.DecodeError = ex;
            }
            return result;
        }
    }
}
