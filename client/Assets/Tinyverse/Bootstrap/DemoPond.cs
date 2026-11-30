using System;
using System.Linq;
using Tinyverse.Avatars;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.UIElements;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// <c>--demo-pond</c> (SPEC 18): walks into the water object nearest the spawn point (the house template's garden
    /// pond), swims to its middle, then onto the solid object standing in it nearest to the avatar (a stepping stone),
    /// and finally opens build mode with the pond selected so the panel shows its Water checkbox. Raises
    /// <see cref="DemoScript.ShotWanted"/> at <c>pond-swim</c>, <c>pond-stone</c> and <c>pond-panel</c>.
    /// </summary>
    public sealed class DemoPond
    {
        public readonly ScriptedAvatarInput AvatarInput = new ScriptedAvatarInput();

        readonly WorldSession session;
        float t = -1f;
        float phaseStart;
        ulong pond, stone;
        int waypoint;

        /// <summary>The house template's pond, and the way to it from the spawn point.</summary>
        static readonly Vector3 HousePond = new Vector3(-7.7f, 0.25f, 9f);
        static readonly Vector3[] HouseRoute =
        {
            new Vector3(0f, 0f, -2.5f), new Vector3(0f, 0f, 0.5f), new Vector3(-3f, 0f, 1.5f),
            new Vector3(-9f, 0f, 1.2f), new Vector3(-9.5f, 0f, 5f),
        };

        public DemoPond(WorldSession session)
        {
            this.session = session ?? throw new ArgumentNullException(nameof(session));
            session.Ready += () => { if (t < 0f) t = 0f; };
        }

        /// <summary>What the demo is doing now, for logs and tests.</summary>
        public string Phase { get; private set; } = "waiting";

        float InPhase => t - phaseStart;

        void Next(string phase)
        {
            Phase = phase;
            phaseStart = t;
            Debug.Log($"[DemoPond] {phase} at {t:0.0} s");
        }

        void Shot(string label)
        {
            var a = session.LocalAvatar;
            Debug.Log($"[DemoPond] shot {label} (at {a?.transform.position}, swimming {a?.IsSwimming})");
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
                {
                    if (t < 2f) return;
                    var from = avatar.transform.position;
                    var water = session.Objects.All.Where(o => o.Water).OrderBy(o => (o.Position - from).sqrMagnitude).ToList();
                    if (water.Count == 0)
                    {
                        Debug.LogWarning("[DemoPond] no water object in this world: use the house template");
                        Next("done");
                        return;
                    }
                    pond = water[0].Id;
                    Debug.Log($"[DemoPond] going for '{water[0].Name}' ({pond}) at {water[0].Position}");
                    Next("walk");
                    break;
                }

                case "walk":
                {
                    if (!session.Objects.TryGet(pond, out var d)) { Next("done"); return; }
                    // In the house template, through the garden gate and round the house and the tree first.
                    if (waypoint < HouseRoute.Length && (d.Position - HousePond).sqrMagnitude < 1f)
                    {
                        var leg = HouseRoute[waypoint] - avatar.transform.position;
                        leg.y = 0f;
                        if (leg.magnitude < 0.5f) waypoint++;
                        else AvatarInput.Move = ViewRelative(leg.normalized, orbit);
                        if (InPhase < 60f) break;
                    }
                    var to = d.Position - avatar.transform.position;
                    to.y = 0f;
                    bool arrived = to.magnitude < 0.4f || InPhase > 40f;
                    AvatarInput.Move = arrived ? Vector2.zero : ViewRelative(to.normalized, orbit) * (to.magnitude < 2f ? 0.5f : 1f);
                    if (arrived) Next("swim");
                    break;
                }

                case "swim":
                    AvatarInput.Move = Vector2.zero;
                    LookFrom(orbit, avatar, 140f, 14f, 4.2f, dt);
                    if (InPhase > 3f)
                    {
                        Shot("pond-swim");
                        ChooseStone(avatar);
                        Next(stone != 0 ? "to-stone" : "panel");
                    }
                    break;

                case "to-stone":
                {
                    if (!session.Objects.TryGet(stone, out var s)) { Next("panel"); return; }
                    var to = s.Position - avatar.transform.position;
                    to.y = 0f;
                    bool arrived = to.magnitude < 0.12f || InPhase > 30f;
                    AvatarInput.Move = arrived ? Vector2.zero : ViewRelative(to.normalized, orbit) * Mathf.Clamp(to.magnitude, 0.25f, 1f);
                    if (arrived) Next("stand");
                    break;
                }

                case "stand":
                    AvatarInput.Move = Vector2.zero;
                    LookFrom(orbit, avatar, 120f, 12f, 4.2f, dt);
                    if (InPhase > 3f)
                    {
                        Shot("pond-stone");
                        Next("panel");
                    }
                    break;

                case "panel":
                    session.SetBuildMode(true);
                    session.UI?.Build.ChooseTool(Tinyverse.UI.BuildTool.Select);
                    session.Build?.Select(pond);
                    Next("selected");
                    break;

                case "selected":
                    if (InPhase > 0.5f && InPhase < 0.6f)
                    {
                        // Bring the flags row into view.
                        var root = session.UI?.Build.Root;
                        var body = root?.Q<ScrollView>("buildTools");
                        var row = root?.Q<Toggle>("inspectorWater")?.parent;
                        if (body != null && row != null)
                            body.scrollOffset = new Vector2(0f, Mathf.Max(0f, row.worldBound.y - body.contentContainer.worldBound.y - 160f));
                    }
                    if (InPhase > 2f)
                    {
                        Shot("pond-panel");
                        Next("done");
                    }
                    break;
            }
        }

        /// <summary>The solid object that is not water nearest the avatar whose centre lies over the pond.</summary>
        void ChooseStone(LocalAvatar avatar)
        {
            if (!session.Objects.TryGet(pond, out var d)) return;
            var from = avatar.transform.position;
            var half = new Vector2(d.Scale.x, d.Scale.z) * 0.5f;
            var stones = session.Objects.All
                .Where(o => o.Solid && !o.Water && o.Id != pond)
                .Where(o => Mathf.Abs(o.Position.x - d.Position.x) < half.x && Mathf.Abs(o.Position.z - d.Position.z) < half.y)
                .Where(o => o.Position.y + 0.5f * o.Scale.y > d.Position.y)
                .OrderBy(o => (o.Position - from).sqrMagnitude)
                .ToList();
            stone = stones.Count > 0 ? stones[0].Id : 0;
            if (stone != 0) Debug.Log($"[DemoPond] stepping stone '{stones[0].Name}' ({stone}) at {stones[0].Position}");
        }

        static void LookFrom(OrbitCamera orbit, LocalAvatar avatar, float yawOffset, float pitch, float distance, float dt)
        {
            if (orbit == null) return;
            float k = 1f - Mathf.Exp(-3f * dt);
            orbit.Yaw = Mathf.LerpAngle(orbit.Yaw, avatar.CurrentPose.Yaw + yawOffset, k);
            orbit.Pitch = Mathf.Lerp(orbit.Pitch, pitch, k);
            orbit.Distance = Mathf.Lerp(orbit.Distance, distance, k);
        }

        /// <summary>The move input that walks along the world direction <paramref name="dir"/> (the keys are relative to the camera).</summary>
        static Vector2 ViewRelative(Vector3 dir, OrbitCamera orbit)
        {
            float yaw = orbit != null ? orbit.Yaw : 0f;
            var local = Quaternion.Euler(0f, -yaw, 0f) * dir;
            return Vector2.ClampMagnitude(new Vector2(local.x, local.z), 1f);
        }
    }
}
