using NUnit.Framework;
using UnityEngine;

namespace Tinyverse.World.Tests
{
    /// <summary>M11.C: leader lines from moved labels and markers to their objects, and the extra room labels find.</summary>
    public class FloatingLeaderTests
    {
        GameObject root, camGo;
        Camera cam;
        ObjectRegistry reg;
        RenderTexture screen;

        [SetUp]
        public void SetUp()
        {
            root = new GameObject("LeaderTestRoot");
            reg = new ObjectRegistry(root.transform);
            camGo = new GameObject("LeaderTestCamera");
            cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = 60f;
            screen = new RenderTexture(1280, 720, 16);
            cam.targetTexture = screen;
            reg.TextSettings.Camera = cam;
        }

        [TearDown]
        public void TearDown()
        {
            cam.targetTexture = null;
            Object.DestroyImmediate(screen);
            reg.Clear();
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(camGo);
        }

        static PrimData Prim(ulong id, string text, Vector3 at) => new PrimData
        {
            Id = id,
            Shape = PrimShape.Box,
            Material = PrimMaterial.Matte,
            Position = at,
            Rotation = Quaternion.identity,
            Scale = Vector3.one,
            Color = Color.white,
            Solid = true,
            Text = text,
        };

        FloatingTextLabel Label(ulong id)
        {
            Assert.That(reg.TryGetFloatingText(id, out var l), Is.True);
            return l;
        }

        static Vector2 Foot(FloatingTextLabel l) => new Vector2(l.ScreenRectangle.center.x, l.ScreenRectangle.yMin);

        // Signs one behind the other, all labels on nearly one spot.
        void Crowd(int count, float cameraDistance)
        {
            for (ulong i = 1; i <= (ulong)count; i++)
                reg.Upsert(Prim(i, "A rather long sign number " + i, new Vector3(0.02f * i, 1, 0.4f * i)));
            camGo.transform.SetPositionAndRotation(new Vector3(0, 1.6f, -cameraDistance), Quaternion.identity);
        }

        [Test]
        public void LeaderAmountIsZeroAtThePlaceAndFullWhenMovedAway()
        {
            Assert.That(FloatingTextLayer.LeaderAmount(0f, 20f), Is.EqualTo(0f));
            Assert.That(FloatingTextLayer.LeaderAmount(3f, 20f), Is.EqualTo(0f), "a few pixels of slack is no move");
            Assert.That(FloatingTextLayer.LeaderAmount(40f, 20f), Is.EqualTo(1f));
            float prev = 0f;
            for (float d = 0f; d <= 20f; d += 0.5f)
            {
                float a = FloatingTextLayer.LeaderAmount(d, 20f);
                Assert.That(a, Is.GreaterThanOrEqualTo(prev), "never pops back at " + d);
                prev = a;
            }
        }

        [Test]
        public void TheLeaderMaterialIsARealAssetDrawnBeforeThePlates()
        {
            var leader = Resources.Load<Material>(FloatingTextLayer.LeaderResourcePath);
            Assert.That(leader, Is.Not.Null, "in Resources, so the player keeps it");
            Assert.That(leader.shader.name, Is.EqualTo("Tinyverse/World/TextBacking"));
            Assert.That(leader.renderQueue, Is.LessThan(FloatingTextLayer.BackingMaterial.renderQueue));
        }

        [Test]
        public void NearestOnRectClampsToTheEdge()
        {
            var r = new Rect(10, 10, 20, 10);
            Assert.That(FloatingTextLayer.NearestOnRect(r, new Vector2(20, 0)), Is.EqualTo(new Vector2(20, 10)));
            Assert.That(FloatingTextLayer.NearestOnRect(r, new Vector2(0, 0)), Is.EqualTo(new Vector2(10, 10)));
            Assert.That(FloatingTextLayer.NearestOnRect(r, new Vector2(15, 12)), Is.EqualTo(new Vector2(15, 12)));
        }

        [Test]
        public void ASmallestSizeStepSavesALabelTheOtherSizesCannotPlace()
        {
            // A 17.5 px band between two wide labels: 0.8 of a 20 px label is too tall for it, 0.66 fits.
            var rects = new[] { new Rect(-300, 60, 700, 20), new Rect(-300, 97.5f, 700, 60), new Rect(0, 81, 100, 20) };
            var items = new DeclutterLabel[3];
            for (int i = 0; i < 3; i++) items[i] = new DeclutterLabel(rects[i]);
            Assert.That(FloatingTextDeclutter.Resolve(items, 2.5f, 0.6f, 0.8f)[2].Hidden, Is.True, "two sizes: no room");
            var res = FloatingTextDeclutter.Resolve(items, 2.5f, 0.6f, 0.8f, 0.66f);
            Assert.That(res[2].Hidden, Is.False);
            Assert.That(res[2].Scale, Is.EqualTo(0.66f).Within(1e-4f));
            var r = rects[2];
            var placed = new Rect(r.center.x - 0.5f * r.width * 0.66f + res[2].Offset.x, r.y + res[2].Offset.y, r.width * 0.66f, r.height * 0.66f);
            Assert.That(placed.Overlaps(rects[0]) || placed.Overlaps(rects[1]), Is.False);
        }

        [Test]
        public void ALiftedLabelHasALeaderToItsObjectAndTheNearestHasNone()
        {
            reg.Upsert(Prim(1, "Near sign", new Vector3(0, 1, 0)));
            reg.Upsert(Prim(2, "Far sign here", new Vector3(0.05f, 1, 1.5f)));
            camGo.transform.SetPositionAndRotation(new Vector3(0, 1.6f, -6), Quaternion.identity);
            reg.RefreshFloatingText(cam);
            var a = Label(1);
            var b = Label(2);
            Assert.That(a.LeaderAlpha, Is.EqualTo(0f), "a label at its place needs no line");
            Assert.That(b.NudgePixels + Mathf.Abs(b.OffsetPixels.x), Is.GreaterThan(0f));
            Assert.That(b.LeaderAlpha, Is.GreaterThan(0.3f));
            // The line runs from the object's anchor to the plate: as long as the gap between them.
            var near = FloatingTextLayer.NearestOnRect(b.PlacedRectangle, Foot(b));
            Assert.That(b.LeaderLength, Is.EqualTo(Vector2.Distance(near, Foot(b))).Within(1.5f));
            // Moved apart again: the line goes.
            reg.Upsert(Prim(2, "Far sign here", new Vector3(5f, 1, 1.5f)));
            for (int i = 0; i < 90; i++) reg.FloatingText.Refresh(cam, 1f / 60f);
            Assert.That(b.LeaderAlpha, Is.EqualTo(0f));
        }

        [Test]
        public void ALeaderIsALightCoreOnADarkEdge()
        {
            reg.Upsert(Prim(1, "Near sign", new Vector3(0, 1, 0)));
            reg.Upsert(Prim(2, "Far sign here", new Vector3(0.05f, 1, 1.5f)));
            camGo.transform.SetPositionAndRotation(new Vector3(0, 1.6f, -6), Quaternion.identity);
            reg.RefreshFloatingText(cam);
            var b = Label(2);
            Assert.That(b.LeaderAlpha, Is.GreaterThan(0.3f));
            var mesh = b.LeaderMesh;
            var cols = mesh.colors32;
            var uv = new System.Collections.Generic.List<Vector4>();
            mesh.GetUVs(1, uv);
            Assert.That(cols.Length, Is.EqualTo(8), "edge strip, then core strip");
            Assert.That(cols[0].r, Is.LessThan(40), "edge is dark");
            Assert.That(cols[4].r, Is.GreaterThan(200), "core is light");
            Assert.That(cols[4].a, Is.GreaterThan(cols[0].a), "core is the more opaque");
            Assert.That(uv[0].y, Is.GreaterThan(uv[4].y), "the edge is wider than the core");
            Assert.That(uv[4].y * 2f, Is.GreaterThan(0f));
            Assert.That(mesh.GetTriangles(0).Length, Is.EqualTo(12));
        }

        [Test]
        public void ALeaderDoesNotFlickerWhileTheCameraDrifts()
        {
            Crowd(5, 9f);
            var layer = reg.FloatingText;
            for (int i = 0; i < 60; i++) layer.Refresh(cam, 1f / 60f);
            var prev = new float[6];
            var start = camGo.transform.position;
            for (int f = 0; f < 240; f++)
            {
                camGo.transform.position = start + new Vector3(0.05f * Mathf.Sin(f * 0.05f), 0.03f * Mathf.Cos(f * 0.04f), 0f);
                layer.Refresh(cam, 1f / 60f);
                for (ulong i = 1; i <= 5; i++)
                {
                    float a = Label(i).LeaderAlpha;
                    if (f > 0) Assert.That(Mathf.Abs(a - prev[i]), Is.LessThan(0.3f), $"leader {i} at frame {f}");
                    prev[i] = a;
                }
            }
        }

        [Test]
        public void AMarkerAwayFromItsObjectHasALeaderToo()
        {
            // Little room (one lift, no slide, no shrink), so the crowd hides labels and their markers have to move.
            reg.TextSettings.MaxNudge = 1f;
            reg.TextSettings.MaxSideways = 0f;
            reg.TextSettings.CrowdedScale = 1f;
            Crowd(12, 9f);
            reg.FloatingText.Refresh(cam);
            int away = 0;
            for (ulong i = 1; i <= 12; i++)
            {
                var l = Label(i);
                if (!l.MarkerShown) continue;
                float d = Vector2.Distance(Foot(l), FloatingTextLayer.NearestOnRect(l.MarkerRectangle, Foot(l)));
                if (d > 0.6f * l.MarkerRectangle.height)
                {
                    away++;
                    Assert.That(l.MarkerLeaderAlpha, Is.GreaterThan(0.3f), "marker of sign " + i);
                }
            }
            Assert.That(away, Is.GreaterThan(0), "the crowd leaves at least one displaced marker to check");
        }
    }
}
