using System;
using System.Collections.Generic;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.Rendering;

namespace Tinyverse.Building
{
    /// <summary>
    /// Dragging a gizmo handle: moves, turns or sizes the selected prim (and its group) under the pointer or a finger,
    /// sends the changes at a limited rate, and records the result for undo.
    /// </summary>
    internal sealed class BuildDrag
    {
        readonly BuildController c;

        internal BuildDrag(BuildController c)
        {
            this.c = c;
        }

        // Drag state.
        internal bool Dragging;
        internal BuildHandle Handle;
        internal ulong Id;
        internal PrimData Start, Live;
        PrimData lastSent;
        // The other selected prims while a group is dragged: where each began and where each is now.
        internal readonly List<PrimData> MemberStart = new List<PrimData>();
        internal readonly List<PrimData> MemberLive = new List<PrimData>();
        float lastSendTime;
        bool sentAny;
        Vector3 dragAxis;
        float dragS0;
        Vector3 dragHit0;
        Vector3 ringPrev;
        float ringAngle;
        bool ringTangentMode;
        Vector2 dragPointer0, tangentScreen;
        float tangentPixelRadius;
        internal bool TouchDrag;

        internal void Begin(BuildHandle h, Ray ray, Vector2 pointer)
        {
            if (!c.Sel.Selected.HasValue || !c.registry.TryGet(c.Sel.Selected.Value, out var data) || !c.Editable(data)) return;
            if (c.Sel.Members.Count > 1)
            {
                if (!c.Sel.AllMembersEditable())
                {
                    c.Refuse("You can't edit all of these objects.");
                    return;
                }
            }
            var center = data.Position;
            float size = c.Gz.SizeAt(center);
            int axis = GizmoGeometry.AxisIndex(h);

            if (GizmoGeometry.IsMoveAxis(h))
            {
                dragAxis = BuildMath.Axis(axis);
                if (!BuildMath.AxisParameter(ray, center, dragAxis, out dragS0)) return;
            }
            else if (GizmoGeometry.IsMovePlane(h))
            {
                dragAxis = BuildMath.Axis(axis);
                if (!BuildMath.RayPlane(ray, center, dragAxis, out dragHit0)) return;
            }
            else if (GizmoGeometry.IsRotate(h))
            {
                dragAxis = BuildMath.Axis(axis);
                ringAngle = 0f;
                ringTangentMode = Mathf.Abs(Vector3.Dot(ray.direction.normalized, dragAxis)) < 0.2f;
                if (ringTangentMode)
                {
                    GizmoGeometry.RingDistance(ray, center, dragAxis, GizmoGeometry.RingRadius * size, out _, out var grab);
                    var tangent = Vector3.Cross(dragAxis, grab - center).normalized;
                    var cam = c.Camera;
                    Vector2 s0 = cam.WorldToScreenPoint(grab);
                    Vector2 s1 = cam.WorldToScreenPoint(grab + tangent * (0.25f * size));
                    Vector2 sc = cam.WorldToScreenPoint(center);
                    tangentScreen = (s1 - s0).sqrMagnitude > 1e-6f ? (s1 - s0).normalized : Vector2.right;
                    tangentPixelRadius = Mathf.Max(30f, (s0 - sc).magnitude);
                    dragPointer0 = pointer;
                }
                else if (!BuildMath.RingVector(ray, center, dragAxis, out ringPrev))
                {
                    return;
                }
            }
            else if (GizmoGeometry.IsScaleAxis(h))
            {
                dragAxis = data.Rotation * BuildMath.Axis(axis);
                if (!BuildMath.AxisParameter(ray, center, dragAxis, out dragS0)) return;
                float minGrab = 0.1f * size;
                if (Mathf.Abs(dragS0) < minGrab) dragS0 = dragS0 < 0f ? -minGrab : minGrab;
            }
            else if (h == BuildHandle.ScaleUniform)
            {
                dragPointer0 = pointer;
            }
            else
            {
                return;
            }

            // Re-taking a prim that still waits for its last echo: keep local control, drop the wait.
            c.Echoes.Unhold(data.Id);

            Dragging = true;
            Handle = h;
            Id = data.Id;
            Start = Live = lastSent = data;
            sentAny = false;
            lastSendTime = float.NegativeInfinity;
            c.registry.SetLocallyControlled(data.Id, true);
            ApplyTransform(data);

            MemberStart.Clear();
            MemberLive.Clear();
            foreach (var id in c.Sel.Members)
            {
                if (id == data.Id || !c.registry.TryGet(id, out var other)) continue;
                c.Echoes.Unhold(id);
                c.registry.SetLocallyControlled(id, true);
                MemberStart.Add(other);
                MemberLive.Add(other);
            }
        }

        internal void Update(Ray ray, BuildInputFrame f)
        {
            var cur = Start;
            var center = Start.Position;
            var h = Handle;
            int axis = GizmoGeometry.AxisIndex(h);

            if (GizmoGeometry.IsMoveAxis(h))
            {
                if (!BuildMath.AxisParameter(ray, center, dragAxis, out float s)) return;
                var p = Start.Position + dragAxis * (s - dragS0);
                if (c.snap) p[axis] = BuildMath.Snap(p[axis], c.MoveSnap);
                cur.Position = BuildMath.ClampToBounds(p, c.limits.BoundsMin, c.limits.BoundsMax);
            }
            else if (GizmoGeometry.IsMovePlane(h))
            {
                if (!BuildMath.RayPlane(ray, center, dragAxis, out var hit)) return;
                var p = Start.Position + (hit - dragHit0);
                p[axis] = Start.Position[axis];
                if (c.snap)
                {
                    int u = (axis + 1) % 3, v = (axis + 2) % 3;
                    p[u] = BuildMath.Snap(p[u], c.MoveSnap);
                    p[v] = BuildMath.Snap(p[v], c.MoveSnap);
                }
                cur.Position = BuildMath.ClampToBounds(p, c.limits.BoundsMin, c.limits.BoundsMax);
            }
            else if (GizmoGeometry.IsRotate(h))
            {
                if (ringTangentMode)
                {
                    if (!f.HasPointer) return;
                    ringAngle = Vector2.Dot(f.Pointer - dragPointer0, tangentScreen) / tangentPixelRadius * Mathf.Rad2Deg;
                }
                else
                {
                    if (!BuildMath.RingVector(ray, center, dragAxis, out var v)) return;
                    ringAngle += BuildMath.SignedAngle(ringPrev, v, dragAxis);
                    ringPrev = v;
                }
                float angle = c.snap ? BuildMath.SnapAngle(ringAngle, c.RotateSnap) : ringAngle;
                cur.Rotation = BuildMath.Normalised(Quaternion.AngleAxis(angle, dragAxis) * Start.Rotation);
            }
            else if (GizmoGeometry.IsScaleAxis(h))
            {
                if (!BuildMath.AxisParameter(ray, center, dragAxis, out float s)) return;
                float factor = Mathf.Max(0f, s / dragS0);
                var sc = Start.Scale;
                sc[axis] = BuildMath.ScaleComponent(sc[axis] * factor, c.snap ? c.ScaleSnap : 0f, c.limits.MinScale, c.limits.MaxScale);
                cur.Scale = sc;
            }
            else if (h == BuildHandle.ScaleUniform)
            {
                if (!f.HasPointer) return;
                var dp = f.Pointer - dragPointer0;
                float factor = Mathf.Exp((dp.x + dp.y) / BuildController.UniformScalePixels);
                cur.Scale = BuildMath.ScaleUniform(Start.Scale, factor, c.snap ? c.ScaleSnap : 0f, c.limits.MinScale, c.limits.MaxScale);
            }

            if (BuildMath.SameTransform(cur, Live) && cur.Position == Live.Position && cur.Scale == Live.Scale
                && cur.Rotation == Live.Rotation)
                return;
            if (!MoveMembers(cur)) return;
            Live = cur;
            ApplyTransform(cur);
            c.RaiseSelectedDataChanged(cur);
            if (c.now - lastSendTime >= 1f / BuildController.UpdateRate - 1e-4f && !BuildMath.SameTransform(Live, lastSent))
                Send();
        }

        void Send()
        {
            lastSent = Live;
            lastSendTime = c.now;
            sentAny = true;
            c.Echoes.LastRequested[Id] = Live;
            c.RaiseUpdateRequested(Id, Live);
            foreach (var m in MemberLive)
            {
                c.Echoes.LastRequested[m.Id] = m;
                c.RaiseUpdateRequested(m.Id, m);
            }
        }

        /// <summary>
        /// Puts every other prim of a dragged group where the dragged prim's change (from its start to <paramref name="to"/>)
        /// takes it: moved, turned and sized with it. False, and nothing changes, when a member would leave the scale limits.
        /// </summary>
        bool MoveMembers(PrimData to)
        {
            var next = new List<PrimData>(MemberStart.Count);
            foreach (var start in MemberStart)
            {
                if (!BuildGroups.TryTransformed(start, Start, to, c.limits, out var m)) return false;
                next.Add(m);
            }
            for (int i = 0; i < next.Count; i++)
            {
                MemberLive[i] = next[i];
                ApplyTransform(next[i]);
            }
            return true;
        }

        internal void End()
        {
            if (!Dragging) return;
            Dragging = false;
            bool changed = !BuildMath.SameTransform(Live, Start);
            int batch = changed && MemberStart.Count > 0 ? c.history.NextBatch() : 0;
            if (changed || sentAny)
            {
                c.Echoes.Hold(Id, Live);
                if (changed) c.history.RecordModify(Id, Start, Live, batch);
                c.Echoes.LastRequested[Id] = Live;
                c.Echoes.Expect(Id, Live);
                c.RaiseUpdateRequested(Id, Live);
                for (int i = 0; i < MemberStart.Count; i++)
                {
                    var live = MemberLive[i];
                    c.Echoes.Hold(live.Id, live);
                    if (changed) c.history.RecordModify(live.Id, MemberStart[i], live, batch);
                    c.Echoes.LastRequested[live.Id] = live;
                    c.Echoes.Expect(live.Id, live);
                    c.RaiseUpdateRequested(live.Id, live);
                }
            }
            else
            {
                c.registry.SetLocallyControlled(Id, false);
                foreach (var m in MemberStart) c.registry.SetLocallyControlled(m.Id, false);
            }
            MemberStart.Clear();
            MemberLive.Clear();
        }

        /// <summary>Cancels a drag in progress and puts the prim back where it was (Escape).</summary>
        internal void Cancel()
        {
            if (!Dragging) return;
            Dragging = false;
            ApplyTransform(Start);
            if (sentAny)
            {
                // The server already has intermediate states: ask it for the original back.
                c.Echoes.Hold(Id, Start);
                c.Echoes.LastRequested[Id] = Start;
                c.Echoes.Expect(Id, Start);
                c.RaiseUpdateRequested(Id, Start);
            }
            else
            {
                c.registry.SetLocallyControlled(Id, false);
            }
            foreach (var m in MemberStart)
            {
                ApplyTransform(m);
                if (sentAny)
                {
                    c.Echoes.Hold(m.Id, m);
                    c.Echoes.LastRequested[m.Id] = m;
                    c.Echoes.Expect(m.Id, m);
                    c.RaiseUpdateRequested(m.Id, m);
                }
                else
                {
                    c.registry.SetLocallyControlled(m.Id, false);
                }
            }
            MemberStart.Clear();
            MemberLive.Clear();
            if (c.Sel.Selected == Id) c.RaiseSelectedDataChanged(Start);
        }

        internal void ApplyTransform(in PrimData d)
        {
            var go = c.registry.GetGameObject(d.Id);
            if (go == null) return;
            var tf = go.transform;
            tf.SetLocalPositionAndRotation(d.Position, d.Rotation);
            tf.localScale = BuildMath.VisibleScale(d.Shape, d.Scale);
        }

        /// <summary>The primary dragged prim is gone: the drag ends, and the others stop being held.</summary>
        internal void EndState()
        {
            Dragging = false;
            foreach (var m in MemberStart) c.registry.SetLocallyControlled(m.Id, false);
            MemberStart.Clear();
            MemberLive.Clear();
        }

        internal void RemoveMember(ulong id)
        {
            for (int i = MemberStart.Count - 1; i >= 0; i--)
            {
                if (MemberStart[i].Id != id) continue;
                MemberStart.RemoveAt(i);
                MemberLive.RemoveAt(i);
            }
        }
    }
}
