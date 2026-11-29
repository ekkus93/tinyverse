using System;
using System.Linq;
using Tinyverse.Avatars;
using Tinyverse.World;
using UnityEngine;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// <c>--demo-sit</c>: walks up to the seat nearest the spawn point (any object marked as a seat; the templates mark
    /// their chairs and benches), points at it (hover outline), clicks it, and once the server has seated the avatar
    /// turns the camera to look at it from the front and the side; then walks off (standing up) and is done. Raises
    /// <see cref="DemoScript.ShotWanted"/> at each moment worth a screenshot: <c>sit-hover</c>, <c>sit-front</c>,
    /// <c>sit-side</c>, <c>sit-stood</c>.
    /// </summary>
    public sealed class DemoSit
    {
        public readonly ScriptedTouchInput Input = new ScriptedTouchInput { HasPointer = false };
        public readonly ScriptedAvatarInput AvatarInput = new ScriptedAvatarInput();

        readonly WorldSession session;
        float t = -1f;
        float phaseStart;
        ulong seat;

        public DemoSit(WorldSession session)
        {
            this.session = session ?? throw new ArgumentNullException(nameof(session));
            session.Ready += () => { if (t < 0f) t = 0f; };
        }

        /// <summary>What the demo is doing now, for logs and tests.</summary>
        public string Phase { get; private set; } = "waiting";

        /// <summary>The seat it went for, 0 before it chose one.</summary>
        public ulong Seat => seat;

        float InPhase => t - phaseStart;

        void Next(string phase)
        {
            Phase = phase;
            phaseStart = t;
            Debug.Log($"[DemoSit] {phase} at {t:0.0} s");
        }

        void Shot(string label)
        {
            Debug.Log($"[DemoSit] shot {label} (seated on {session.OwnSeat})");
            DemoScript.RaiseShot(label);
        }

        public void Tick(float dt)
        {
            if (t < 0f || Phase == "done") return;
            t += dt;
            var avatar = session.LocalAvatar;
            var orbit = session.Orbit;
            if (avatar == null) return;
            switch (Phase)
            {
                case "waiting":
                    if (t < 2f) return;
                    var from = avatar.transform.position;
                    var seats = session.Objects.All.Where(o => o.Seat).OrderBy(o => (o.Position - from).sqrMagnitude).ToList();
                    if (seats.Count == 0)
                    {
                        Debug.LogWarning("[DemoSit] no seat in this world: use a template with chairs or benches");
                        Next("done");
                        return;
                    }
                    seat = seats[0].Id;
                    Debug.Log($"[DemoSit] going for seat {seat} '{seats[0].Name}' at {seats[0].Position}");
                    Next("walk");
                    break;

                case "walk":
                {
                    if (!session.Objects.TryGet(seat, out var d)) { Next("done"); return; }
                    // Straight toward the seat, stopping a step short of it (whatever side that is: the seat's
                    // front is often under a table).
                    var to = d.Position - avatar.transform.position;
                    to.y = 0f;
                    bool arrived = to.magnitude < 0.5f * Mathf.Max(d.Scale.x, d.Scale.z) + 0.8f || InPhase > 20f;
                    AvatarInput.Move = arrived ? Vector2.zero : ViewRelative(to.normalized, orbit);
                    if (arrived) Next("settle");
                    break;
                }

                case "settle":
                    AvatarInput.Move = Vector2.zero;
                    if (orbit != null && session.Objects.TryGet(seat, out var s))
                        orbit.Yaw = Mathf.LerpAngle(orbit.Yaw, AvatarMotion.YawOf(s.Position - avatar.transform.position), 1f - Mathf.Exp(-4f * dt));
                    if (InPhase > 1.5f) Next("hover");
                    break;

                case "hover":
                    PointAtSeat();
                    if (InPhase > 1.5f)
                    {
                        Shot("sit-hover");
                        Next("click");
                    }
                    break;

                case "click":
                    PointAtSeat();
                    if (InPhase > 0.5f)
                    {
                        Input.Click();
                        Next("sitting");
                    }
                    break;

                case "sitting":
                    Input.HasPointer = false;
                    if (session.OwnSeat == seat && InPhase > 1.5f) Next("front");
                    else if (InPhase > 6f)
                    {
                        Debug.LogWarning("[DemoSit] the server did not seat the avatar");
                        Next("done");
                    }
                    break;

                case "front":
                    // Look at the seated avatar from in front, a little to one side.
                    if (orbit != null)
                    {
                        orbit.Yaw = Mathf.LerpAngle(orbit.Yaw, avatar.CurrentPose.Yaw + 180f - 30f, 1f - Mathf.Exp(-3f * dt));
                        orbit.Pitch = Mathf.Lerp(orbit.Pitch, 12f, 1f - Mathf.Exp(-3f * dt));
                        orbit.Distance = 3.2f;
                    }
                    if (InPhase > 2.5f)
                    {
                        Shot("sit-front");
                        Next("side");
                    }
                    break;

                case "side":
                    if (orbit != null) orbit.Yaw = Mathf.LerpAngle(orbit.Yaw, avatar.CurrentPose.Yaw - 90f, 1f - Mathf.Exp(-3f * dt));
                    if (InPhase > 2.5f)
                    {
                        Shot("sit-side");
                        Next("stand");
                    }
                    break;

                case "stand":
                    // Walking off stands the avatar up.
                    AvatarInput.Move = ViewRelative(Quaternion.Euler(0f, avatar.CurrentPose.Yaw, 0f) * Vector3.forward, orbit);
                    if (InPhase > 1.2f)
                    {
                        AvatarInput.Move = Vector2.zero;
                        Next("stood");
                    }
                    break;

                case "stood":
                    if (InPhase > 1.5f)
                    {
                        Shot("sit-stood");
                        Next("done");
                    }
                    break;
            }
        }

        /// <summary>The move input that walks along the world direction <paramref name="dir"/> (the keys are relative to the camera).</summary>
        static Vector2 ViewRelative(Vector3 dir, OrbitCamera orbit)
        {
            float yaw = orbit != null ? orbit.Yaw : 0f;
            var local = Quaternion.Euler(0f, -yaw, 0f) * dir;
            return Vector2.ClampMagnitude(new Vector2(local.x, local.z), 1f);
        }

        /// <summary>Points at a part of the seat's top the camera can see (its back or a table may hide the middle).</summary>
        void PointAtSeat()
        {
            var cam = session.Orbit != null ? session.Orbit.Camera : null;
            var touch = session.Touch;
            if (cam == null || touch == null || !session.Objects.TryGet(seat, out var d)) return;
            Vector2? best = null;
            for (int i = 0; i <= 2 && best == null; i++)
            {
                float f = i * 0.35f; // the middle, then further out toward each edge
                foreach (var o in new[] { Vector3.zero, Vector3.right, Vector3.left, Vector3.forward, Vector3.back })
                {
                    var local = o * f + new Vector3(0f, 0.5f, 0f);
                    var world = d.Position + d.Rotation * Vector3.Scale(local, d.Scale);
                    var p = cam.WorldToScreenPoint(world);
                    if (p.z <= 0f) continue;
                    if (touch.Pick(cam.ScreenPointToRay(p)) == seat)
                    {
                        best = new Vector2(p.x, p.y);
                        break;
                    }
                }
            }
            if (best == null)
            {
                var c = cam.WorldToScreenPoint(d.Position);
                best = new Vector2(c.x, c.y);
            }
            Input.HasPointer = true;
            Input.Pointer = best.Value;
        }
    }
}
