using CodeWalker.GameFiles;
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Rpf9Explorer
{
    /// <summary>Standalone .ttpf texture-store browser: list, preview (decode
    /// to RGBA where a standard decoder is ported -- BC1/3/4/5; BC7/BC6H show
    /// raw-only), and export/import. Export: PNG (general use/Blender) and
    /// "original" (the exact standard BC block bytes Rpf9BcPack/Read
    /// produced -- lossless, game-native). Import: "original" (raw bytes
    /// back in directly) and PNG (re-encoded to BC1 only for now -- no
    /// BC3/4/5/7 encoder ported yet).</summary>
    public class TextureViewerForm : Form
    {
        private Rpf9TtpfStore store;
        private ListBox list;
        private PictureBox preview;
        private Label infoLabel;
        private Button exportPngBtn, exportOrigBtn, importOrigBtn, importPngBtn;
        private Rpf9TexEntry selected;
        private byte[] selectedRawBlocks; // standard BC block bytes for the selected texture's mip0

        public TextureViewerForm()
        {
            Text = "Texture Viewer";
            Width = 900;
            Height = 650;

            var topPanel = new Panel { Dock = DockStyle.Top, Height = 36 };
            var openBtn = new Button { Text = "Open .ttpf store...", Left = 8, Top = 6, Width = 140 };
            openBtn.Click += (s, e) => OpenStore();
            topPanel.Controls.Add(openBtn);

            var split = new SplitContainer { Dock = DockStyle.Fill, SplitterDistance = 300 };
            list = new ListBox { Dock = DockStyle.Fill, Font = new Font("Consolas", 9) };
            list.SelectedIndexChanged += (s, e) => ShowSelected();
            split.Panel1.Controls.Add(list);

            var rightPanel = new Panel { Dock = DockStyle.Fill };
            preview = new PictureBox { Left = 8, Top = 8, Width = 512, Height = 400, SizeMode = PictureBoxSizeMode.Zoom, BorderStyle = BorderStyle.FixedSingle };
            infoLabel = new Label { Left = 8, Top = 416, Width = 560, Height = 60, AutoSize = false };
            exportPngBtn = new Button { Text = "Export PNG...", Left = 8, Top = 480, Width = 130, Enabled = false };
            exportPngBtn.Click += (s, e) => ExportPng();
            exportOrigBtn = new Button { Text = "Export original...", Left = 146, Top = 480, Width = 130, Enabled = false };
            exportOrigBtn.Click += (s, e) => ExportOriginal();
            importOrigBtn = new Button { Text = "Import original...", Left = 8, Top = 514, Width = 130, Enabled = false };
            importOrigBtn.Click += (s, e) => ImportOriginal();
            importPngBtn = new Button { Text = "Import PNG...", Left = 146, Top = 514, Width = 130, Enabled = false };
            importPngBtn.Click += (s, e) => ImportPng();
            rightPanel.Controls.Add(preview);
            rightPanel.Controls.Add(infoLabel);
            rightPanel.Controls.Add(exportPngBtn);
            rightPanel.Controls.Add(exportOrigBtn);
            rightPanel.Controls.Add(importOrigBtn);
            rightPanel.Controls.Add(importPngBtn);
            split.Panel2.Controls.Add(rightPanel);

            Controls.Add(split);
            Controls.Add(topPanel);
        }

        private void OpenStore()
        {
            using (var dlg = new OpenFileDialog { Filter = "Texture store (*.ttpf)|*.ttpf|All files (*.*)|*.*", Title = "Select a .ttpf texture store" })
            {
                if (dlg.ShowDialog() != DialogResult.OK) return;
                try
                {
                    store = Rpf9TtpfStore.Open(dlg.FileName);
                    list.Items.Clear();
                    foreach (var t in store.Textures)
                        list.Items.Add($"{t.Hash:x16}  {t.Width}x{t.Height}  {t.Fmt}");
                    Text = $"Texture Viewer - {Path.GetFileName(dlg.FileName)} ({store.Textures.Count} textures)";
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, $"Failed to open store: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private static ulong Mip0BlockBytes(Rpf9TexEntry t)
        {
            int bw = (int)((t.Width + 3) / 4), bh = (int)((t.Height + 3) / 4);
            int stepBytes = (t.Fmt == Rpf9TexFmt.Bc1 || t.Fmt == Rpf9TexFmt.Bc4) ? 8
                : (t.Fmt == Rpf9TexFmt.Bc3 || t.Fmt == Rpf9TexFmt.Bc5 || t.Fmt == Rpf9TexFmt.Bc7) ? 16
                : 0;
            return (ulong)(bw * bh * stepBytes);
        }

        private void ShowSelected()
        {
            int idx = list.SelectedIndex;
            if (idx < 0 || store == null) return;
            selected = store.Textures[idx];
            selectedRawBlocks = null;
            preview.Image = null;

            ulong need = Mip0BlockBytes(selected);
            string err = null;
            if (need > 0)
            {
                try
                {
                    var data = store.Read(selected.Virt, need, out ulong undecoded);
                    if (undecoded == 0) selectedRawBlocks = data;
                    else err = $"{undecoded} bytes undecoded (BCPack codec not fully ported for this chunk)";
                }
                catch (Exception ex) { err = ex.Message; }
            }
            else
            {
                err = $"{selected.Fmt}: no block-size rule for export/preview here (only BC1/3/4/5/7)";
            }

            if (selectedRawBlocks != null && Rpf9BcnToRgba.CanDecode(selected.Fmt))
            {
                try
                {
                    var rgba = Rpf9BcnToRgba.DecodeToRgba(selectedRawBlocks, selected.Width, selected.Height, selected.Fmt);
                    preview.Image = RgbaToBitmap(rgba, (int)selected.Width, (int)selected.Height);
                }
                catch (Exception ex) { err = $"decode failed: {ex.Message}"; }
            }
            else if (selectedRawBlocks != null)
            {
                err = $"{selected.Fmt}: raw bytes available (export works) but no standard RGBA decoder ported for preview yet";
            }

            infoLabel.Text = $"Hash: {selected.Hash:x16}\nSize: {selected.Width}x{selected.Height}  Format: {selected.Fmt} (dxgi {selected.DxgiFormat})\nMips: {selected.Mips()}  Tile: {selected.TileMode}\n{(err != null ? "Note: " + err : "")}";

            exportOrigBtn.Enabled = selectedRawBlocks != null;
            importOrigBtn.Enabled = selectedRawBlocks != null;
            exportPngBtn.Enabled = preview.Image != null;
            importPngBtn.Enabled = selected.Fmt == Rpf9TexFmt.Bc1; // only format we can encode back right now
        }

        private static Bitmap RgbaToBitmap(byte[] rgba, int width, int height)
        {
            var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            var rect = new Rectangle(0, 0, width, height);
            var bits = bmp.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            var bgra = new byte[rgba.Length];
            for (int i = 0; i < rgba.Length; i += 4)
            {
                bgra[i + 0] = rgba[i + 2];
                bgra[i + 1] = rgba[i + 1];
                bgra[i + 2] = rgba[i + 0];
                bgra[i + 3] = rgba[i + 3];
            }
            Marshal.Copy(bgra, 0, bits.Scan0, bgra.Length);
            bmp.UnlockBits(bits);
            return bmp;
        }

        private void ExportPng()
        {
            if (preview.Image == null) return;
            using (var dlg = new SaveFileDialog { Filter = "PNG image (*.png)|*.png", FileName = $"{selected.Hash:x16}.png" })
            {
                if (dlg.ShowDialog() != DialogResult.OK) return;
                preview.Image.Save(dlg.FileName, ImageFormat.Png);
            }
        }

        private void ExportOriginal()
        {
            if (selectedRawBlocks == null) return;
            using (var dlg = new SaveFileDialog { Filter = "Raw BC block bytes (*.bin)|*.bin", FileName = $"{selected.Hash:x16}_{selected.Fmt}_{selected.Width}x{selected.Height}.bin" })
            {
                if (dlg.ShowDialog() != DialogResult.OK) return;
                File.WriteAllBytes(dlg.FileName, selectedRawBlocks);
                MessageBox.Show(this, "Exported original (lossless, game-native BC block bytes).\n\nNote: writing this back into the live .ttpf/archive isn't implemented yet -- this is a standalone export.", "Export original", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private void ImportOriginal()
        {
            if (selected == null) return;
            using (var dlg = new OpenFileDialog { Filter = "Raw BC block bytes (*.bin)|*.bin|All files (*.*)|*.*" })
            {
                if (dlg.ShowDialog() != DialogResult.OK) return;
                var bytes = File.ReadAllBytes(dlg.FileName);
                ulong expected = Mip0BlockBytes(selected);
                if ((ulong)bytes.Length != expected)
                {
                    MessageBox.Show(this, $"Size mismatch: file has {bytes.Length} bytes, this texture's mip0 needs exactly {expected}. Not imported.", "Import original", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                selectedRawBlocks = bytes;
                if (Rpf9BcnToRgba.CanDecode(selected.Fmt))
                {
                    var rgba = Rpf9BcnToRgba.DecodeToRgba(bytes, selected.Width, selected.Height, selected.Fmt);
                    preview.Image = RgbaToBitmap(rgba, (int)selected.Width, (int)selected.Height);
                }
                MessageBox.Show(this, "Imported into memory and re-previewed.\n\nNote: writing this back into the live .ttpf/archive on disk isn't implemented yet.", "Import original", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private void ImportPng()
        {
            if (selected == null || selected.Fmt != Rpf9TexFmt.Bc1) return;
            using (var dlg = new OpenFileDialog { Filter = "PNG image (*.png)|*.png" })
            {
                if (dlg.ShowDialog() != DialogResult.OK) return;
                using (var src = new Bitmap(dlg.FileName))
                {
                    if (src.Width != selected.Width || src.Height != selected.Height)
                    {
                        MessageBox.Show(this, $"PNG is {src.Width}x{src.Height}, texture needs exactly {selected.Width}x{selected.Height}. Not imported.", "Import PNG", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    var rgba = BitmapToRgba(src);
                    var encoded = Rpf9BcnFromRgba.EncodeFromRgba(rgba, src.Width, src.Height);
                    selectedRawBlocks = encoded;
                    var redecoded = Rpf9BcnToRgba.DecodeToRgba(encoded, selected.Width, selected.Height, Rpf9TexFmt.Bc1);
                    preview.Image = RgbaToBitmap(redecoded, (int)selected.Width, (int)selected.Height);
                    MessageBox.Show(this, "PNG encoded to BC1 and loaded into memory (preview shows the re-decoded result, so you can see the real lossy-compression effect).\n\nNote: writing this back into the live .ttpf/archive on disk isn't implemented yet.", "Import PNG", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
        }

        private static byte[] BitmapToRgba(Bitmap bmp)
        {
            var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
            var converted = bmp.PixelFormat == PixelFormat.Format32bppArgb ? bmp : bmp.Clone(rect, PixelFormat.Format32bppArgb);
            var bits = converted.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var bgra = new byte[bmp.Width * bmp.Height * 4];
            Marshal.Copy(bits.Scan0, bgra, 0, bgra.Length);
            converted.UnlockBits(bits);
            if (!ReferenceEquals(converted, bmp)) converted.Dispose();
            var rgba = new byte[bgra.Length];
            for (int i = 0; i < bgra.Length; i += 4)
            {
                rgba[i + 0] = bgra[i + 2];
                rgba[i + 1] = bgra[i + 1];
                rgba[i + 2] = bgra[i + 0];
                rgba[i + 3] = bgra[i + 3];
            }
            return rgba;
        }
    }
}
