using CodeWalker.GameFiles;
using System;
using System.Linq;
using System.Windows.Forms;
using SharpDX;

namespace CodeWalker
{
    /// <summary>Dedicated viewer window for a known-type RPF9 (GTA VI) entry (a drawable
    /// model or a collision bound) -- opened from ExploreForm's View() the same way a
    /// recognized GTA5 file type opens its own dedicated form (YdrForm, YbnForm, ...),
    /// since GTA6's resource encoding is different enough that it needs its own decoder
    /// path (Rpf9ViewDecode) and its own simple GDI viewport (WireframeViewport) rather
    /// than reusing the GTA5-format-specific ModelForm/D3D pipeline.</summary>
    public class Rpf9ViewerForm : Form
    {
        private readonly WireframeViewport viewport;
        private readonly RichTextBox infoBox;
        private readonly Button exportObjBtn;
        private readonly Rpf9Collision collision;
        private readonly Rpf9DrawableModel model;

        public Rpf9ViewerForm(string title, Rpf9DecodedView decoded)
        {
            Text = title;
            Width = 1000;
            Height = 700;
            collision = decoded.Collision;
            model = decoded.Model;

            var split = new SplitContainer { Dock = DockStyle.Fill, SplitterDistance = 700 };
            viewport = new WireframeViewport { Dock = DockStyle.Fill };
            split.Panel1.Controls.Add(viewport);

            var rightPanel = new Panel { Dock = DockStyle.Fill };
            infoBox = new RichTextBox { Dock = DockStyle.Fill, Font = new System.Drawing.Font("Consolas", 9), ReadOnly = true, WordWrap = false };
            var btnPanel = new Panel { Dock = DockStyle.Bottom, Height = 32 };
            exportObjBtn = new Button { Text = "Export OBJ...", Left = 8, Top = 4, Width = 120 };
            exportObjBtn.Click += (s, e) => ExportObj();
            btnPanel.Controls.Add(exportObjBtn);
            rightPanel.Controls.Add(infoBox);
            rightPanel.Controls.Add(btnPanel);
            split.Panel2.Controls.Add(rightPanel);

            Controls.Add(split);

            if (model != null) ShowModel();
            else if (collision != null) ShowCollision();
        }

        private void ShowModel()
        {
            int totalVerts = model.Meshes.Sum(m => m.Positions.Length);
            int totalTris = model.Meshes.Sum(m => m.Indices.Length / 3);
            infoBox.Text = $"Drawable: \"{model.Name}\"\nMeshes: {model.Meshes.Count}\nVerts: {totalVerts}\nTris: {totalTris}\nMaterials: {model.Materials.Count}";

            var points = new System.Collections.Generic.List<Vector3>();
            var edges = new System.Collections.Generic.List<(Vector3, Vector3, System.Drawing.Color)>();
            foreach (var mesh in model.Meshes)
            {
                points.AddRange(mesh.Positions);
                for (int i = 0; i + 2 < mesh.Indices.Length; i += 3)
                {
                    var a = mesh.Positions[mesh.Indices[i]];
                    var b = mesh.Positions[mesh.Indices[i + 1]];
                    var c = mesh.Positions[mesh.Indices[i + 2]];
                    edges.Add((a, b, System.Drawing.Color.LightBlue));
                    edges.Add((b, c, System.Drawing.Color.LightBlue));
                    edges.Add((c, a, System.Drawing.Color.LightBlue));
                }
            }
            viewport.SetGeometry(points, edges);
        }

        private void ShowCollision()
        {
            infoBox.Text = $"Collision bound\nTriangles: {collision.Stats.Triangles}\nBoxes: {collision.Stats.Boxes}\nSpheres: {collision.Stats.Spheres}\nCapsules: {collision.Stats.Capsules}\nCylinders: {collision.Stats.Cylinders}\nChildren: {collision.Stats.Children}\nMaterials: {collision.ByMaterial.Count}";

            var points = new System.Collections.Generic.List<Vector3>();
            var edges = new System.Collections.Generic.List<(Vector3, Vector3, System.Drawing.Color)>();
            foreach (var mat in collision.ByMaterial.Values)
            {
                points.AddRange(mat.Positions);
                for (int i = 0; i + 2 < mat.Indices.Count; i += 3)
                {
                    var a = mat.Positions[(int)mat.Indices[i]];
                    var b = mat.Positions[(int)mat.Indices[i + 1]];
                    var c = mat.Positions[(int)mat.Indices[i + 2]];
                    edges.Add((a, b, System.Drawing.Color.LightGreen));
                    edges.Add((b, c, System.Drawing.Color.LightGreen));
                    edges.Add((c, a, System.Drawing.Color.LightGreen));
                }
            }
            foreach (var prim in collision.Primitives)
            {
                points.Add(prim.A); points.Add(prim.B);
                edges.Add((prim.A, prim.B, System.Drawing.Color.Orange));
            }
            viewport.SetGeometry(points, edges);
        }

        private void ExportObj()
        {
            using (var dlg = new SaveFileDialog { Filter = "Wavefront OBJ (*.obj)|*.obj", FileName = model != null ? $"{model.Name ?? "model"}.obj" : "bound.obj" })
            {
                if (dlg.ShowDialog() != DialogResult.OK) return;
                if (model != null) ObjExport.ExportDrawable(model, dlg.FileName);
                else ObjExport.ExportCollision(collision, dlg.FileName);
                MessageBox.Show(this, "Exported. Open in Blender via File > Import > Wavefront (.obj).", "Export OBJ", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
    }
}
