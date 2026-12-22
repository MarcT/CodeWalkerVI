using CodeWalker.GameFiles;
using SharpDX;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Rpf9Explorer
{
    /// <summary>Wavefront OBJ export/import -- Blender's native mesh
    /// interchange format. Export covers real triangle/box geometry
    /// directly and generates simple tessellated meshes for sphere/capsule/
    /// cylinder primitives (solid, even though the in-app viewer only draws
    /// wireframe edges). Import parses a real OBJ back into flat
    /// position/index arrays for inspection -- writing it back into the
    /// actual RPF9 bound resource on disk isn't implemented (that needs a
    /// resource ENCODER, which this session only ever built decoders for).</summary>
    public static class ObjExport
    {
        public static void ExportDrawable(Rpf9DrawableModel model, string path)
        {
            using (var w = new StreamWriter(path))
            {
                w.WriteLine($"# Exported from RPF9 Explorer (drawable: {model.Name})");
                int vertBase = 1;
                foreach (var mesh in model.Meshes)
                {
                    w.WriteLine($"g {mesh.Name ?? "mesh"}");
                    foreach (var p in mesh.Positions)
                        w.WriteLine(string.Format(CultureInfo.InvariantCulture, "v {0:F6} {1:F6} {2:F6}", p.X, p.Y, p.Z));
                    if (mesh.Uvs != null)
                        foreach (var uv in mesh.Uvs)
                            w.WriteLine(string.Format(CultureInfo.InvariantCulture, "vt {0:F6} {1:F6}", uv.X, 1f - uv.Y));
                    if (mesh.Normals != null)
                        foreach (var n in mesh.Normals)
                            w.WriteLine(string.Format(CultureInfo.InvariantCulture, "vn {0:F6} {1:F6} {2:F6}", n.X, n.Y, n.Z));
                    bool hasVt = mesh.Uvs != null, hasVn = mesh.Normals != null;
                    for (int i = 0; i + 2 < mesh.Indices.Length; i += 3)
                    {
                        string F(uint ix)
                        {
                            long v = vertBase + ix;
                            if (hasVt && hasVn) return $"{v}/{v}/{v}";
                            if (hasVt) return $"{v}/{v}";
                            if (hasVn) return $"{v}//{v}";
                            return $"{v}";
                        }
                        w.WriteLine($"f {F(mesh.Indices[i])} {F(mesh.Indices[i + 1])} {F(mesh.Indices[i + 2])}");
                    }
                    vertBase += mesh.Positions.Length;
                }
            }
        }

        public static void ExportCollision(Rpf9Collision col, string path)
        {
            using (var w = new StreamWriter(path))
            {
                w.WriteLine("# Exported from RPF9 Explorer (collision bound)");
                int vertBase = 1;
                foreach (var mat in col.ByMaterial.Values)
                {
                    w.WriteLine($"g material_{mat.Id}");
                    foreach (var p in mat.Positions)
                        w.WriteLine(string.Format(CultureInfo.InvariantCulture, "v {0:F6} {1:F6} {2:F6}", p.X, p.Y, p.Z));
                    for (int i = 0; i + 2 < mat.Indices.Count; i += 3)
                        w.WriteLine($"f {vertBase + mat.Indices[i]} {vertBase + mat.Indices[i + 1]} {vertBase + mat.Indices[i + 2]}");
                    vertBase += mat.Positions.Count;
                }
                int primIdx = 0;
                foreach (var prim in col.Primitives)
                {
                    var (verts, tris) = TessellatePrimitive(prim);
                    w.WriteLine($"g primitive_{primIdx++}_{prim.Kind}");
                    foreach (var p in verts)
                        w.WriteLine(string.Format(CultureInfo.InvariantCulture, "v {0:F6} {1:F6} {2:F6}", p.X, p.Y, p.Z));
                    foreach (var (a, b, c) in tris)
                        w.WriteLine($"f {vertBase + a} {vertBase + b} {vertBase + c}");
                    vertBase += verts.Count;
                }
            }
        }

        private static (List<Vector3> verts, List<(int, int, int)> tris) TessellatePrimitive(Rpf9BoundPrimitive p)
        {
            var verts = new List<Vector3>();
            var tris = new List<(int, int, int)>();
            const int segs = 12, rings = 8;

            if (p.Kind == "sphere")
            {
                AddUvSphere(verts, tris, p.A, p.Radius, segs, rings);
            }
            else if (p.Kind == "cylinder")
            {
                AddCylinder(verts, tris, p.A, p.B, p.Radius, segs);
            }
            else // capsule: cylinder body + two hemisphere caps
            {
                AddCylinder(verts, tris, p.A, p.B, p.Radius, segs);
                AddUvSphere(verts, tris, p.A, p.Radius, segs, rings / 2);
                AddUvSphere(verts, tris, p.B, p.Radius, segs, rings / 2);
            }
            return (verts, tris);
        }

        private static void AddUvSphere(List<Vector3> verts, List<(int, int, int)> tris, Vector3 center, float radius, int segs, int rings)
        {
            int baseIdx = verts.Count;
            for (int ring = 0; ring <= rings; ring++)
            {
                float v = (float)ring / rings;
                float phi = (float)(v * Math.PI);
                for (int seg = 0; seg <= segs; seg++)
                {
                    float u = (float)seg / segs;
                    float theta = (float)(u * Math.PI * 2);
                    float x = (float)(Math.Sin(phi) * Math.Cos(theta));
                    float y = (float)(Math.Sin(phi) * Math.Sin(theta));
                    float z = (float)Math.Cos(phi);
                    verts.Add(center + new Vector3(x, y, z) * radius);
                }
            }
            for (int ring = 0; ring < rings; ring++)
            {
                for (int seg = 0; seg < segs; seg++)
                {
                    int a = baseIdx + ring * (segs + 1) + seg;
                    int b = a + segs + 1;
                    tris.Add((a, b, a + 1));
                    tris.Add((a + 1, b, b + 1));
                }
            }
        }

        private static void AddCylinder(List<Vector3> verts, List<(int, int, int)> tris, Vector3 a, Vector3 b, float radius, int segs)
        {
            var axis = b - a;
            float len = axis.Length();
            if (len < 1e-6f) return;
            axis /= len;
            var up = Math.Abs(axis.Z) < 0.99f ? Vector3.UnitZ : Vector3.UnitX;
            var u1 = Vector3.Cross(axis, up); u1.Normalize();
            var v1 = Vector3.Cross(axis, u1);

            int baseIdx = verts.Count;
            for (int seg = 0; seg <= segs; seg++)
            {
                float t = (float)(seg * 2 * Math.PI / segs);
                var dir = u1 * (float)Math.Cos(t) + v1 * (float)Math.Sin(t);
                verts.Add(a + dir * radius);
                verts.Add(b + dir * radius);
            }
            for (int seg = 0; seg < segs; seg++)
            {
                int a0 = baseIdx + seg * 2, b0 = a0 + 1, a1 = baseIdx + (seg + 1) * 2, b1 = a1 + 1;
                tris.Add((a0, b0, a1));
                tris.Add((a1, b0, b1));
            }
        }

        public class ParsedObj
        {
            public List<Vector3> Positions = new List<Vector3>();
            public List<uint> Indices = new List<uint>();
        }

        public static ParsedObj Import(string path)
        {
            var result = new ParsedObj();
            foreach (var line in File.ReadLines(path))
            {
                if (line.StartsWith("v "))
                {
                    var parts = line.Substring(2).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    result.Positions.Add(new Vector3(
                        float.Parse(parts[0], CultureInfo.InvariantCulture),
                        float.Parse(parts[1], CultureInfo.InvariantCulture),
                        float.Parse(parts[2], CultureInfo.InvariantCulture)));
                }
                else if (line.StartsWith("f "))
                {
                    var parts = line.Substring(2).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    // OBJ faces can be v, v/vt, v/vt/vn, or v//vn -- take the leading vertex index only
                    uint ParseIdx(string s) => uint.Parse(s.Split('/')[0], CultureInfo.InvariantCulture) - 1;
                    if (parts.Length >= 3)
                    {
                        uint i0 = ParseIdx(parts[0]);
                        for (int i = 1; i + 1 < parts.Length; i++)
                        {
                            result.Indices.Add(i0);
                            result.Indices.Add(ParseIdx(parts[i]));
                            result.Indices.Add(ParseIdx(parts[i + 1]));
                        }
                    }
                }
            }
            return result;
        }
    }
}
