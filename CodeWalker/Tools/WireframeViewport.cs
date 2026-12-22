using CodeWalker.World;
using SharpDX;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using Color = System.Drawing.Color;

namespace CodeWalker
{
    /// <summary>GDI+ wireframe viewport driven by the real CodeWalker
    /// <see cref="Camera"/>/<see cref="Entity"/>/<see cref="InputManager"/>
    /// classes -- same fly-camera feel as the real WorldForm: WASD to move
    /// (rotated into view space, Shift to go faster, Ctrl to go slower),
    /// right-mouse-drag to look, wheel to zoom/distance. No D3D here, so
    /// triangles are drawn as plain projected line segments through the
    /// camera's own real ViewProjMatrix instead of a shader. Ported from
    /// Rpf9Explorer's own copy of this file (same fixes applied there:
    /// camEntity.Orientation must stay Identity, and the pitch/yaw sign in
    /// SetGeometry/JumpTo -- see their comments below for why).</summary>
    public class WireframeViewport : Panel
    {
        public List<(Vector3 A, Vector3 B, Color Color)> Edges = new List<(Vector3, Vector3, Color)>();

        private readonly Camera camera;
        private readonly Entity camEntity = new Entity();
        private readonly InputManager input = new InputManager();
        private readonly Timer frameTimer;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private long lastTicks;
        private bool mouseLooking;
        private bool orbiting;
        private System.Drawing.Point lastMouse;

        // Left-drag orbit state: spherical angles of camEntity.Position around
        // orbitPivot. Kept separate from camera.TargetRotation/CurrentRotation
        // (which are the camera's own FACING angles, derived from the direction
        // toward the pivot, not the orbit position itself) -- two different
        // angle pairs describing two different things, conflating them was the
        // easy mistake to make here.
        private Vector3 orbitPivot = Vector3.Zero;
        private float orbitRadius = 1f;
        private float orbitYaw;
        private float orbitPitch;

        public WireframeViewport()
        {
            DoubleBuffered = true;
            BackColor = Color.Black;
            TabStop = true;

            camera = new Camera(10f, 0.005f, 1f) { TargetDistance = 0.01f }; // ~free-fly, near-zero orbit distance
            camera.SetFollowEntity(camEntity);
            // Camera.UpdateFollow does `rdir = FollowEntity.Orientation.Multiply(rdir)` every
            // frame -- any non-identity orientation here silently rotates the whole computed
            // view direction. Identity makes that a no-op, leaving the view direction exactly
            // what SetGeometry/JumpTo compute below.
            camEntity.Orientation = Quaternion.Identity;

            MouseDown += (s, e) =>
            {
                Focus();
                if (e.Button == MouseButtons.Right) { mouseLooking = true; lastMouse = e.Location; }
                else if (e.Button == MouseButtons.Left) { orbiting = true; lastMouse = e.Location; }
            };
            MouseUp += (s, e) =>
            {
                if (e.Button == MouseButtons.Right) mouseLooking = false;
                else if (e.Button == MouseButtons.Left) orbiting = false;
            };
            MouseMove += (s, e) =>
            {
                if (mouseLooking)
                {
                    camera.MouseRotate(e.X - lastMouse.X, e.Y - lastMouse.Y);
                    lastMouse = e.Location;
                }
                else if (orbiting)
                {
                    const float sensitivity = 0.008f;
                    orbitYaw -= (e.X - lastMouse.X) * sensitivity;
                    orbitPitch = Math.Max(-1.5f, Math.Min(1.5f, orbitPitch + (e.Y - lastMouse.Y) * sensitivity)); // clamp short of the poles
                    ApplyOrbit();
                    lastMouse = e.Location;
                }
            };
            MouseWheel += (s, e) => camera.MouseZoom(-e.Delta / 40);
            KeyDown += (s, e) => input.KeyDown(new KeyEventArgs(e.KeyCode), true);
            KeyUp += (s, e) => input.KeyUp(new KeyEventArgs(e.KeyCode));

            Resize += (s, e) => camera.OnWindowResize(Math.Max(1, Width), Math.Max(1, Height));
            camera.OnWindowResize(Math.Max(1, Width), Math.Max(1, Height));

            frameTimer = new Timer { Interval = 16 };
            frameTimer.Tick += (s, e) => Frame();
            frameTimer.Start();
            lastTicks = clock.ElapsedTicks;
        }

        public void AppendGeometry(List<(Vector3, Vector3, Color)> moreEdges)
        {
            Edges.AddRange(moreEdges);
            Invalidate();
        }

        public void JumpTo(Vector3 position, Vector3 lookTarget)
        {
            camEntity.Position = position;
            orbitPivot = lookTarget;
            SetOrbitAnglesFromPosition();
            var dir = Vector3.Normalize(lookTarget - position);
            float pitch = -(float)Math.Asin(Math.Max(-1f, Math.Min(1f, dir.Y)));
            float yaw = (float)Math.Atan2(-dir.X, dir.Z);
            camera.TargetRotation = new Vector3(yaw, pitch, 0f);
            camera.CurrentRotation = camera.TargetRotation;
            SnapZoom();
            Invalidate();
        }

        /// <summary>Recomputes orbitYaw/orbitPitch/orbitRadius from where the camera
        /// already is relative to orbitPivot, so a left-drag immediately after
        /// SetGeometry/JumpTo continues smoothly from the current view instead of
        /// snapping to some default angle.</summary>
        private void SetOrbitAnglesFromPosition()
        {
            var rel = camEntity.Position - orbitPivot;
            orbitRadius = Math.Max(0.01f, rel.Length());
            orbitYaw = (float)Math.Atan2(rel.X, rel.Z);
            orbitPitch = (float)Math.Asin(Math.Max(-1f, Math.Min(1f, rel.Y / orbitRadius)));
        }

        /// <summary>Places camEntity.Position on the sphere of radius orbitRadius
        /// around orbitPivot at the current orbitYaw/orbitPitch, then points the
        /// camera back at the pivot using the same verified pitch/yaw-for-direction
        /// formula SetGeometry/JumpTo use (see SetGeometry's comment for the
        /// derivation) -- this is a different angle pair from orbitYaw/orbitPitch
        /// (which describe the camera's POSITION on the sphere, not which way it
        /// faces), so it has to be recomputed from the resulting look direction
        /// rather than reused directly.</summary>
        private void ApplyOrbit()
        {
            var rel = new Vector3(
                orbitRadius * (float)Math.Cos(orbitPitch) * (float)Math.Sin(orbitYaw),
                orbitRadius * (float)Math.Sin(orbitPitch),
                orbitRadius * (float)Math.Cos(orbitPitch) * (float)Math.Cos(orbitYaw));
            camEntity.Position = orbitPivot + rel;

            var dir = Vector3.Normalize(orbitPivot - camEntity.Position);
            float pitch = -(float)Math.Asin(Math.Max(-1f, Math.Min(1f, dir.Y)));
            float yaw = (float)Math.Atan2(-dir.X, dir.Z);
            camera.TargetRotation = new Vector3(yaw, pitch, 0f);
            camera.CurrentRotation = camera.TargetRotation;
            Invalidate();
        }

        public Vector3 CameraPosition => camEntity.Position;

        /// <summary>Fits and centers the camera on the given geometry's bounds -- places
        /// the camera back from the bounds' center by roughly its own size, looking at
        /// the center. pitch/yaw solve rdir = -dir against Camera.UpdateFollow's own
        /// formula (rdir.X=sin(yaw)*cos(pitch), rdir.Z=-cos(yaw)*cos(pitch),
        /// rdir.Y=sin(pitch), ViewDirection=normalize(-rdir)), which requires
        /// camEntity.Orientation to be Identity (see the constructor) -- with a non-
        /// identity Orientation in the way, no fixed sign choice here is correct for
        /// every direction, which is exactly the bug this was debugged from.</summary>
        public void SetGeometry(IEnumerable<Vector3> allPoints, List<(Vector3, Vector3, Color)> edges)
        {
            Edges = edges;
            var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
            bool any = false;
            foreach (var p0 in allPoints)
            {
                any = true;
                var p = p0;
                Vector3.Min(ref min, ref p, out min);
                Vector3.Max(ref max, ref p, out max);
            }
            if (!any) return;
            var center = (min + max) * 0.5f;
            var size = max - min;
            float maxDim = Math.Max(0.5f, Math.Max(size.X, Math.Max(size.Y, size.Z)));
            camEntity.Position = center + new Vector3(0, -maxDim * 1.5f, maxDim * 0.6f);
            orbitPivot = center;
            SetOrbitAnglesFromPosition();

            var dir = Vector3.Normalize(center - camEntity.Position);
            float pitch = -(float)Math.Asin(Math.Max(-1f, Math.Min(1f, dir.Y)));
            float yaw = (float)Math.Atan2(-dir.X, dir.Z);
            camera.TargetRotation = new Vector3(yaw, pitch, 0f);
            camera.CurrentRotation = camera.TargetRotation; // snap immediately, don't smooth in from zero
            SnapZoom();
            Invalidate();
        }

        /// <summary>Camera.CurrentDistance defaults to 1.0 and only eases toward
        /// TargetDistance (pinned near-zero for this viewport's free-fly trick) over a
        /// multi-second cubic zoom animation (see Camera.UpdateFollow) -- on a brand-new
        /// viewport that leaves the real eye position offset by up to a full extra unit
        /// of "orbit" distance in the look direction for the first couple of seconds,
        /// often enough on a small mesh to start the geometry outside the frustum. Snap
        /// it immediately, the same way rotation is already snapped above.</summary>
        private void SnapZoom()
        {
            camera.CurrentDistance = camera.TargetDistance;
            camera.ZoomCurrentTime = camera.ZoomTargetTime;
        }

        private void Frame()
        {
            long now = clock.ElapsedTicks;
            float elapsed = (float)((now - lastTicks) / (double)Stopwatch.Frequency);
            lastTicks = now;
            if (elapsed > 0.1f) elapsed = 0.1f;

            float moveSpeed = 50f;
            if (input.ShiftPressed) moveSpeed *= 5f;
            if (input.CtrlPressed) moveSpeed *= 0.2f;
            Vector3 movevec = input.KeyboardMoveVec(false);
            movevec *= elapsed * moveSpeed * 5f;
            var movewvec = camera.ViewInvQuaternion.Multiply(movevec);
            camEntity.Position += movewvec;

            camera.Update(elapsed);
            Invalidate();
        }

        private System.Drawing.PointF? Project(Vector3 p)
        {
            var v4 = Vector3.Transform(p - camera.Position, camera.ViewProjMatrix);
            if (v4.W <= 0.0001f) return null; // behind the camera
            float ndcX = v4.X / v4.W, ndcY = v4.Y / v4.W;
            return new System.Drawing.PointF((ndcX * 0.5f + 0.5f) * Width, (1f - (ndcY * 0.5f + 0.5f)) * Height);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            foreach (var (a, b, col) in Edges)
            {
                var pa = Project(a);
                var pb = Project(b);
                if (pa == null || pb == null) continue;
                using (var pen = new Pen(col))
                    e.Graphics.DrawLine(pen, pa.Value, pb.Value);
            }
            e.Graphics.DrawString("Left-drag: orbit   WASD/arrows: fly   Right-drag: look   Wheel: zoom   Shift: fast   Ctrl: slow", Font, System.Drawing.Brushes.Gray, 4, 4);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) frameTimer?.Dispose();
            base.Dispose(disposing);
        }
    }
}
