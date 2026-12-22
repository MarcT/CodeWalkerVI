// Exports a decoded RPF9 (GTA VI) drawable model (Rpf9Drawable.Rpf9DrawableModel)
// to Wavefront OBJ -- a plain text format Blender imports natively, no addon
// or intermediate conversion needed. One mesh per OBJ "o" group, matching the
// drawable's own mesh/material split.
using System;
using System.Globalization;
using System.IO;
using System.Text;
using SharpDX;

namespace CodeWalker.GameFiles
{
    public static class Rpf9ObjExporter
    {
        public static string ToObj(Rpf9DrawableModel model)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"# {model.Name ?? "drawable"} (RPF9/GTA6, LOD{model.Lod})");
            sb.AppendLine("# exported by CodeWalker RPF9 support");

            int vertexBase = 0; // OBJ indices are 1-based and global across the file
            foreach (var mesh in model.Meshes)
            {
                sb.AppendLine($"o {Sanitize(mesh.Name ?? "mesh")}");

                for (int i = 0; i < mesh.Positions.Length; i++)
                {
                    var p = mesh.Positions[i];
                    sb.AppendLine($"v {F(p.X)} {F(p.Y)} {F(p.Z)}");
                }
                if (mesh.Normals != null)
                {
                    for (int i = 0; i < mesh.Normals.Length; i++)
                    {
                        var n = mesh.Normals[i];
                        sb.AppendLine($"vn {F(n.X)} {F(n.Y)} {F(n.Z)}");
                    }
                }
                if (mesh.Uvs != null)
                {
                    for (int i = 0; i < mesh.Uvs.Length; i++)
                    {
                        var uv = mesh.Uvs[i];
                        // OBJ's V axis is bottom-up; GTA6's (like most game
                        // engines') is top-down, so flip V on export.
                        sb.AppendLine($"vt {F(uv.X)} {F(1.0f - uv.Y)}");
                    }
                }

                bool hasN = mesh.Normals != null && mesh.Normals.Length == mesh.Positions.Length;
                bool hasUv = mesh.Uvs != null && mesh.Uvs.Length == mesh.Positions.Length;

                for (int t = 0; t < mesh.Indices.Length; t += 3)
                {
                    uint ia = mesh.Indices[t] + 1 + (uint)vertexBase;
                    uint ib = mesh.Indices[t + 1] + 1 + (uint)vertexBase;
                    uint ic = mesh.Indices[t + 2] + 1 + (uint)vertexBase;
                    sb.AppendLine($"f {Face(ia, hasUv, hasN)} {Face(ib, hasUv, hasN)} {Face(ic, hasUv, hasN)}");
                }
                vertexBase += mesh.Positions.Length;
            }
            return sb.ToString();
        }

        public static void Export(Rpf9DrawableModel model, string path)
        {
            File.WriteAllText(path, ToObj(model));
        }

        private static string Face(uint vi, bool hasUv, bool hasN)
        {
            if (hasUv && hasN) return $"{vi}/{vi}/{vi}";
            if (hasN) return $"{vi}//{vi}";
            if (hasUv) return $"{vi}/{vi}";
            return vi.ToString();
        }

        private static string F(float v) => v.ToString("0.000000", CultureInfo.InvariantCulture);

        private static string Sanitize(string name)
        {
            var sb = new StringBuilder();
            foreach (char c in name)
                sb.Append(char.IsWhiteSpace(c) ? '_' : c);
            return sb.ToString();
        }
    }
}
