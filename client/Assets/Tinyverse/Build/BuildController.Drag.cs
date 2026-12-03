using System;
using System.Collections.Generic;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.Rendering;

namespace Tinyverse.Building
{
    // Dragging the gizmo handles (BuildController is split across BuildController*.cs).
    public sealed partial class BuildController
    {
        // ------------------------------------------------------------------ dragging

        void BeginDrag(BuildHandle h, Ray ray, Vector2 pointer)
        {
            if (!selected.HasValue || !registry.TryGet(selected.Value, out var data) || !Editable(data)) return;
            if (members.Count > 1)
            {
                if (!AllMembersEditable())
                {
                    Refuse("You can't edit all of these objects.");
                    return;
                }
            }
            var center = data.Position;
            float size = GizmoSize(center);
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
                    var cam = Camera;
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
            for (int i = pendingReleases.Count - 1; i >= 0; i--)
                if (pendingReleases[i].Id == data.Id) pendingReleases.RemoveAt(i);

            dragging = true;
            dragHandle = h;
            dragId = data.Id;
            dragStart = dragLive = lastSent = data;
            sentAny = false;
            lastSendTime = float.NegativeInfinity;
            registry.SetLocallyControlled(data.Id, true);
            ApplyTransform(data);

            dragMemberStart.Clear();
            dragMemberLive.Clear();
            foreach (var id in members)
            {
                if (id == data.Id || !registry.TryGet(id, out var other)) continue;
                for (int i = pendingReleases.Count - 1; i >= 0; i--)
                    if (pendingReleases[i].Id == id) pendingReleases.RemoveAt(i);
                registry.SetLocallyControlled(id, true);
                dragMemberStart.Add(other);
                dragMemberLive.Add(other);
            }
        }

        void UpdateDrag(Ray ray, BuildInputFrame f)
        {
            var c = dragStart;
            var center = dragStart.Position;
            var h = dragHandle;
            int axis = GizmoGeometry.AxisIndex(h);

            if (GizmoGeometry.IsMoveAxis(h))
            {
                if (!BuildMath.AxisParameter(ray, center, dragAxis, out float s)) return;
                var p = dragStart.Position + dragAxis * (s - dragS0);
                if (snap) p[axis] = BuildMath.Snap(p[axis], MoveSnap);
                c.Position = BuildMath.ClampToBounds(p, limits.BoundsMin, limits.BoundsMax);
            }
            else if (GizmoGeometry.IsMovePlane(h))
            {
                if (!BuildMath.RayPlane(ray, center, dragAxis, out var hit)) return;
                var p = dragStart.Position + (hit - dragHit0);
                p[axis] = dragStart.Position[axis];
                if (snap)
                {
                    int u = (axis + 1) % 3, v = (axis + 2) % 3;
                    p[u] = BuildMath.Snap(p[u], MoveSnap);
                    p[v] = BuildMath.Snap(p[v], MoveSnap);
                }
                c.Position = BuildMath.ClampToBounds(p, limits.BoundsMin, limits.BoundsMax);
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
                float angle = snap ? BuildMath.SnapAngle(ringAngle, RotateSnap) : ringAngle;
                c.Rotation = BuildMath.Normalised(Quaternion.AngleAxis(angle, dragAxis) * dragStart.Rotation);
            }
            else if (GizmoGeometry.IsScaleAxis(h))
            {
                if (!BuildMath.AxisParameter(ray, center, dragAxis, out float s)) return;
                float factor = Mathf.Max(0f, s / dragS0);
                var sc = dragStart.Scale;
                sc[axis] = BuildMath.ScaleComponent(sc[axis] * factor, snap ? ScaleSnap : 0f, limits.MinScale, limits.MaxScale);
                c.Scale = sc;
            }
            else if (h == BuildHandle.ScaleUniform)
            {
                if (!f.HasPointer) return;
                var dp = f.Pointer - dragPointer0;
                float factor = Mathf.Exp((dp.x + dp.y) / UniformScalePixels);
                c.Scale = BuildMath.ScaleUniform(dragStart.Scale, factor, snap ? ScaleSnap : 0f, limits.MinScale, limits.MaxScale);
            }

            if (BuildMath.SameTransform(c, dragLive) && c.Position == dragLive.Position && c.Scale == dragLive.Scale
                && c.Rotation == dragLive.Rotation)
                return;
            if (!MoveDragMembers(c)) return;
            dragLive = c;
            ApplyTransform(c);
            SelectedDataChanged?.Invoke(c);
            if (now - lastSendTime >= 1f / UpdateRate - 1e-4f && !BuildMath.SameTransform(dragLive, lastSent))
                SendDrag();
        }

        void SendDrag()
        {
            lastSent = dragLive;
            lastSendTime = now;
            sentAny = true;
            lastRequested[dragId] = dragLive;
            UpdateRequested?.Invoke(dragId, dragLive);
            foreach (var m in dragMemberLive)
            {
                lastRequested[m.Id] = m;
                UpdateRequested?.Invoke(m.Id, m);
            }
        }

        /// <summary>
        /// Puts every other prim of a dragged group where the dragged prim's change (from its start to <paramref name="to"/>)
        /// takes it: moved, turned and sized with it. False, and nothing changes, when a member would leave the scale limits.
        /// </summary>
        bool MoveDragMembers(PrimData to)
        {
            var next = new List<PrimData>(dragMemberStart.Count);
            foreach (var start in dragMemberStart)
            {
                if (!BuildGroups.TryTransformed(start, dragStart, to, limits, out var m)) return false;
                next.Add(m);
            }
            for (int i = 0; i < next.Count; i++)
            {
                dragMemberLive[i] = next[i];
                ApplyTransform(next[i]);
            }
            return true;
        }

        void EndDrag()
        {
            if (!dragging) return;
            dragging = false;
            bool changed = !BuildMath.SameTransform(dragLive, dragStart);
            int batch = changed && dragMemberStart.Count > 0 ? history.NextBatch() : 0;
            if (changed || sentAny)
            {
                pendingReleases.Add(new PendingRelease { Id = dragId, Target = dragLive, Deadline = now + ReleaseTimeout });
                if (changed) history.RecordModify(dragId, dragStart, dragLive, batch);
                lastRequested[dragId] = dragLive;
                Expect(dragId, dragLive);
                UpdateRequested?.Invoke(dragId, dragLive);
                for (int i = 0; i < dragMemberStart.Count; i++)
                {
                    var live = dragMemberLive[i];
                    pendingReleases.Add(new PendingRelease { Id = live.Id, Target = live, Deadline = now + ReleaseTimeout });
                    if (changed) history.RecordModify(live.Id, dragMemberStart[i], live, batch);
                    lastRequested[live.Id] = live;
                    Expect(live.Id, live);
                    UpdateRequested?.Invoke(live.Id, live);
                }
            }
            else
            {
                registry.SetLocallyControlled(dragId, false);
                foreach (var m in dragMemberStart) registry.SetLocallyControlled(m.Id, false);
            }
            dragMemberStart.Clear();
            dragMemberLive.Clear();
        }

        /// <summary>Cancels a drag in progress and puts the prim back where it was (Escape).</summary>
        public void CancelDrag()
        {
            if (!dragging) return;
            dragging = false;
            ApplyTransform(dragStart);
            if (sentAny)
            {
                // The server already has intermediate states: ask it for the original back.
                pendingReleases.Add(new PendingRelease { Id = dragId, Target = dragStart, Deadline = now + ReleaseTimeout });
                lastRequested[dragId] = dragStart;
                Expect(dragId, dragStart);
                UpdateRequested?.Invoke(dragId, dragStart);
            }
            else
            {
                registry.SetLocallyControlled(dragId, false);
            }
            foreach (var m in dragMemberStart)
            {
                ApplyTransform(m);
                if (sentAny)
                {
                    pendingReleases.Add(new PendingRelease { Id = m.Id, Target = m, Deadline = now + ReleaseTimeout });
                    lastRequested[m.Id] = m;
                    Expect(m.Id, m);
                    UpdateRequested?.Invoke(m.Id, m);
                }
                else
                {
                    registry.SetLocallyControlled(m.Id, false);
                }
            }
            dragMemberStart.Clear();
            dragMemberLive.Clear();
            if (selected == dragId) SelectedDataChanged?.Invoke(dragStart);
        }

        void ApplyTransform(in PrimData d)
        {
            var go = registry.GetGameObject(d.Id);
            if (go == null) return;
            var tf = go.transform;
            tf.SetLocalPositionAndRotation(d.Position, d.Rotation);
            tf.localScale = BuildMath.VisibleScale(d.Shape, d.Scale);
        }

        void ProcessPendingTimeouts()
        {
            for (int i = pendingReleases.Count - 1; i >= 0; i--)
            {
                var p = pendingReleases[i];
                if (now < p.Deadline) continue;
                pendingReleases.RemoveAt(i);
                if (!(dragging && dragId == p.Id)) registry.SetLocallyControlled(p.Id, false);
            }
            if (optimistic.Count == 0) return;
            List<ulong> expired = null;
            foreach (var kv in optimistic)
                if (now >= kv.Value.Deadline) (expired ??= new List<ulong>()).Add(kv.Key);
            if (expired == null) return;
            foreach (var id in expired)
            {
                // No echo in time (refused silently, or changed by the server): show the server's state again.
                optimistic.Remove(id);
                if (selected == id && !(dragging && dragId == id) && registry.TryGet(id, out var d)) SelectedDataChanged?.Invoke(d);
            }
        }

        /// <summary>Shows <paramref name="data"/> for the prim until the server echoes it (or the timeout).</summary>
        void Expect(ulong id, PrimData data)
        {
            data.Id = id;
            optimistic[id] = new Optimistic { Data = data, Deadline = now + OptimisticTimeout };
        }

        /// <summary>True while the prim is held locally after an edit, waiting for the server's echo.</summary>
        public bool IsAwaitingEcho(ulong id)
        {
            foreach (var p in pendingReleases)
                if (p.Id == id) return true;
            return false;
        }
    }
}
