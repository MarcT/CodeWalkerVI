using CodeWalker;
using CodeWalker.GameFiles;
using CodeWalker.World;
using SharpDX;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using Color = System.Drawing.Color;

namespace Rpf9Explorer
{
    /// <summary>GDI+ wireframe viewport driven by the real CodeWalker
    /// <see cref="Camera"/>/<see cref="Entity"/>/<see cref="InputManager"/>
    /// classes (from the actual CodeWalker/CodeWalker.Core projects, not
    /// reimplemented) -- same fly-camera feel as the real WorldForm: WASD
    /// to move (rotated into view space, Shift to go faster, Ctrl to go
    /// slower), right-mouse-drag to look, wheel to zoom/distance. No D3D
    /// here, so triangles are drawn as plain projected line segments
    /// through the camera's own real ViewProjMatrix instead of a shader.</summary>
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

            // Same defaults WorldForm itself ships with (Settings.settings:
            // CameraSmoothing=10, CameraSensitivity=0.005, CameraFieldOfView=1).
            camera = new Camera(10f, 0.005f, 1f) { TargetDistance = 0.01f }; // ~free-fly, same trick WorldForm uses (near-zero orbit distance)
            camera.SetFollowEntity(camEntity);
            // Camera.UpdateFollow does `rdir = FollowEntity.Orientation.Multiply(rdir)` every
            // frame -- any non-identity orientation here silently rotates the whole computed
            // view direction by a fixed extra amount on top of TargetRotation/CurrentRotation.
            // This used to be set to Quaternion.LookAtLH(Vector3.Zero, Vector3.Up, Vector3.ForwardLH)
            // (a leftover from an earlier design where Orientation alone drove the view, before
            // SetGeometry/JumpTo switched to computing TargetRotation directly -- see their own
            // comments), which is NOT identity: it rotates local Z into world Y and local Y into
            // world Z, so every rdir this viewport computes got silently skewed ~90 degrees off
            // the intended direction. That's why a model could flash correctly on the very first
            // paint (before Camera.Update() has run even once) and then visibly snap to a wrong
            // view the instant the first real frame applied this rotation. Identity makes
            // FollowEntity.Orientation.Multiply(rdir) a no-op, leaving the view direction exactly
            // what SetGeometry/JumpTo compute.
            camEntity.Orientation = Quaternion.Identity;

            MouseDown += (s, e) =>
            {
                Focus();
                if (e.Button == MouseButtons.Right) { mouseLooking = true; lastMouse = e.Location; }
                else if (e.Button == MouseButtons.Left)
                {
                    orbiting = true;
                    lastMouse = e.Location;
                    // Derive the current yaw/pitch/radius from where the camera already is,
                    // relative to the pivot, so the drag continues smoothly from the current
                    // view instead of snapping the camera somewhere else on the first move.
                    var offset = camEntity.Position - orbitPivot;
                    orbitRadius = Math.Max(0.01f, offset.Length());
                    orbitPitch = (float)Math.Asin(Math.Max(-1f, Math.Min(1f, offset.Y / orbitRadius)));
                    orbitYaw = (float)Math.Atan2(offset.X, -offset.Z);
                }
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

            // Camera.AspectRatio only updates inside OnWindowResize -- setting
            // Width/Height directly (as this used to do) silently left it
            // pinned at the class's hardcoded 1920/1080 default forever,
            // regardless of this control's real size.
            Resize += (s, e) => camera.OnWindowResize(Math.Max(1, Width), Math.Max(1, Height));
            camera.OnWindowResize(Math.Max(1, Width), Math.Max(1, Height));

            frameTimer = new Timer { Interval = 16 };
            frameTimer.Tick += (s, e) => Frame();
            frameTimer.Start();
            lastTicks = clock.ElapsedTicks;
        }

        /// <summary>Appends more edges without resetting the camera or
        /// re-fitting the view -- for progressive/streamed loading, where new
        /// geometry should just appear as it's decoded rather than yanking
        /// the camera back to re-frame everything on every batch.</summary>
        public void AppendGeometry(List<(Vector3, Vector3, Color)> moreEdges)
        {
            Edges.AddRange(moreEdges);
            Invalidate();
        }

        /// <summary>Points the camera at a specific position without touching
        /// Edges -- used to set an initial "spawn" view before any geometry
        /// has streamed in yet.</summary>
        public void JumpTo(Vector3 position, Vector3 lookTarget)
        {
            camEntity.Position = position;
            orbitPivot = lookTarget;
            var dir = Vector3.Normalize(lookTarget - position);
            // See SetGeometry's comment for the derivation (ViewDirection = -rdir, so this
            // solves rdir = -dir, not rdir = dir).
            float pitch = -(float)Math.Asin(Math.Max(-1f, Math.Min(1f, dir.Y)));
            float yaw = (float)Math.Atan2(-dir.X, dir.Z);
            camera.TargetRotation = new Vector3(yaw, pitch, 0f);
            camera.CurrentRotation = camera.TargetRotation;
            SnapZoom();
            Invalidate();
        }

        /// <summary>Current camera position, for distance-prioritizing a
        /// streaming queue as the user flies around.</summary>
        public Vector3 CameraPosition => camEntity.Position;

        /// <summary>Same fit-and-center a real WorldForm user does manually by
        /// flying to an area -- here it's automatic on load so new geometry
        /// is visible immediately: places the camera back from the bounds'
        /// center by roughly its own size, looking at the center.</summary>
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

            // Camera.UpdateFollow computes its real view direction from
            // CurrentRotation/TargetRotation (yaw=X, pitch=Y) -- confirmed by
            // reading it directly: FollowEntity.Orientation ALSO applies, via
            // `rdir = FollowEntity.Orientation.Multiply(rdir)` every frame (see the
            // constructor's camEntity.Orientation comment -- it's now Identity, a real
            // fix, not just documented intent as it was here previously: the earlier
            // version of this comment claimed the Orientation issue was already handled,
            // but the stray non-identity assignment was still live in the constructor,
            // which is exactly why a correctly-decoded mesh could flash on first paint
            // then visibly snap to the wrong view the instant the first real frame ran).
            // With Orientation now truly Identity, solve rdir = -dir (since
            // ViewDirection = normalize(-rdir) must equal dir) against WorldForm's own
            // rdir formula (rdir.X=sin(yaw)*cos(pitch), rdir.Z=-cos(yaw)*cos(pitch),
            // rdir.Y=sin(pitch)): pitch = -asin(dir.Y), yaw = atan2(-dir.X, dir.Z).
            // Verified by hand for dir=(0,0,-1): old formula gave yaw=0 -> rdir=(0,0,-1)
            // -> ViewDirection=(0,0,1), exactly the OPPOSITE of the intended (0,0,-1) --
            // this sign flip, not just the stray Orientation, was a second real bug.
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
        /// viewport (every popup Rpf9ViewerForm window, unlike the long-lived main-window
        /// one, which had already settled from earlier use) that leaves the real eye
        /// position offset by up to a full extra unit of "orbit" distance in the look
        /// direction for the first couple of seconds: often enough, on a small mesh, to
        /// start the geometry outside the frustum or too far off to read, looking like it
        /// "vanishes" right after the first paint. Snap it immediately, the same way
        /// rotation is already snapped above, instead of waiting for the ease to catch up.</summary>
        private void SnapZoom()
        {
            camera.CurrentDistance = camera.TargetDistance;
            camera.ZoomCurrentTime = camera.ZoomTargetTime;
        }

        /// <summary>Places camEntity on the sphere of radius orbitRadius around
        /// orbitPivot at (orbitYaw, orbitPitch), then points the camera back at
        /// the pivot -- reuses the same dir-to-yaw/pitch solve as JumpTo/SetGeometry
        /// (ViewDirection = -rdir) so it stays consistent with how this viewport's
        /// camera is driven everywhere else. Only orbitYaw/orbitPitch are a free
        /// parameterization private to this method; nothing else depends on their
        /// convention, so any consistent spherical mapping works here.</summary>
        private void ApplyOrbit()
        {
            float cosPitch = (float)Math.Cos(orbitPitch);
            var offset = new Vector3(
                orbitRadius * cosPitch * (float)Math.Sin(orbitYaw),
                orbitRadius * (float)Math.Sin(orbitPitch),
                -orbitRadius * cosPitch * (float)Math.Cos(orbitYaw));
            camEntity.Position = orbitPivot + offset;

            var dir = Vector3.Normalize(orbitPivot - camEntity.Position);
            float pitch = -(float)Math.Asin(Math.Max(-1f, Math.Min(1f, dir.Y)));
            float yaw = (float)Math.Atan2(-dir.X, dir.Z);
            camera.TargetRotation = new Vector3(yaw, pitch, 0f);
            camera.CurrentRotation = camera.TargetRotation;
            Invalidate();
        }

        private void Frame()
        {
            long now = clock.ElapsedTicks;
            float elapsed = (float)((now - lastTicks) / (double)Stopwatch.Frequency);
            lastTicks = now;
            if (elapsed > 0.1f) elapsed = 0.1f;

            // Mirrors WorldForm.UpdateControlInputs's free-fly movement exactly:
            // base speed 50, Shift = 5x, Ctrl = 0.2x, scaled by elapsed time and
            // (here, since TargetDistance is pinned near zero for free-fly) a
            // fixed reasonable distance factor, then rotated into view space.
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

        /// <summary>Debug-only: exposes exactly what Project() would compute for
        /// a given world point, for diagnosing "nothing renders" without
        /// guessing.</summary>
        public Vector3 DebugViewDirection => camera.ViewDirection;

        /// <summary>UNUSED by any current caller in this project, and NOT re-verified
        /// against the camEntity.Orientation / sign fixes made to JumpTo and SetGeometry
        /// just above -- this method's own tuning was almost certainly empirically
        /// compensating for the stray non-identity camEntity.Orientation that's now been
        /// removed (see the constructor's comment), so its numbers below are likely stale.
        /// Re-derive from scratch (the same way JumpTo/SetGeometry's comments show) before
        /// reviving this for a real caller.
        /// Same idea as <see cref="JumpTo"/>, but for content whose own
        /// real "up" axis is Z, not Y (confirmed this session: a ped skeleton's
        /// bind-pose pivots vary mostly in Z -- real body height spans Z, not Y
        /// -- unlike drawable mesh vertex data, which this viewport's existing
        /// JumpTo/SetGeometry already handle correctly). JumpTo's pitch/yaw
        /// derivation (pitch=asin(dir.Y)) assumes the DESIRED look direction's
        /// large/dominant component is Y; for Z-up content, placing the "back
        /// away from subject" camera offset along Y (the natural choice, since Y
        /// is the thin/depth axis) makes dir.Y dominate and saturate asin,
        /// locking the camera to looking straight along world Y regardless of
        /// where the target actually is -- confirmed numerically: a skeleton's
        /// intended look direction (0, 0.98, -0.20) produced an actual
        /// ViewDirection of exactly (0, 1, 0), explaining a camera that never
        /// finds the target. This swaps which axis feeds pitch (Z here, not Y)
        /// so the camera's real vertical variation drives a small, sane pitch
        /// instead of saturating a large one. Added rather than changing
        /// JumpTo/SetGeometry themselves, which are already proven correct for
        /// every other real caller (drawable meshes, world entities).</summary>
        public void JumpToZUp(Vector3 position, Vector3 lookTarget)
        {
            camEntity.Position = position;
            var dir = Vector3.Normalize(lookTarget - position);
            // Confirmed numerically: the naive axis-swap (pitch=asin(dir.Z),
            // yaw=atan2(dir.X,-dir.Y)) put the camera exactly 180 degrees from
            // the intended direction (ViewDirection measured as (-0,-0.98,0.20)
            // against an intended (0,0.98,-0.20)) -- negating both fixes it.
            float pitch = (float)Math.Asin(Math.Max(-1f, Math.Min(1f, -dir.Z)));
            float yaw = (float)Math.Atan2(-dir.X, dir.Y);
            camera.TargetRotation = new Vector3(yaw, pitch, 0f);
            camera.CurrentRotation = camera.TargetRotation;
            SnapZoom();
            Invalidate();
        }

        public string DebugProject(Vector3 p)
        {
            var rel = p - camera.Position;
            var v4 = Vector3.Transform(rel, camera.ViewProjMatrix);
            bool culled = v4.W <= 0.0001f;
            float ndcX = culled ? 0 : v4.X / v4.W, ndcY = culled ? 0 : v4.Y / v4.W;
            return $"camera.Position=({camera.Position.X:f1},{camera.Position.Y:f1},{camera.Position.Z:f1}) viewDir=({camera.ViewDirection.X:f2},{camera.ViewDirection.Y:f2},{camera.ViewDirection.Z:f2}) target=({p.X:f1},{p.Y:f1},{p.Z:f1}) projW={v4.W:f3} culled={culled} ndc=({ndcX:f2},{ndcY:f2})";
        }

        /// <summary>World -> screen via the real Camera's own ViewProjMatrix
        /// (perspective divide + viewport map) -- null if behind the camera.
        /// ViewMatrix is rotation-only (built from Quaternion.LookAtRH, no
        /// translation -- this engine does camera-relative transforms), so
        /// camera.Position must be subtracted from world-space points here
        /// before applying it; omitting that is what made a correctly-decoded
        /// world (real coords like (-1056,2400,2.8)) render as nothing, while
        /// the model viewer's near-origin meshes happened to mostly hide it.</summary>
        private System.Drawing.PointF? Project(Vector3 p)
        {
            var v4 = Vector3.Transform(p - camera.Position, camera.ViewProjMatrix);
            // RH convention, ViewDirection = -rdir, forward = -Z in view space,
            // so w = -z_view is POSITIVE for points in front of the camera.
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
            e.Graphics.DrawString("WASD/arrows: fly   Right-drag: look   Wheel: zoom   Shift: fast   Ctrl: slow", Font, System.Drawing.Brushes.Gray, 4, 4);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) frameTimer?.Dispose();
            base.Dispose(disposing);
        }
    }
}
