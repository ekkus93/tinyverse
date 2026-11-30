using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace Tinyverse.World.Tests
{
    public class FloatingTextTests
    {
        GameObject root, camGo;
        Camera cam;
        ObjectRegistry reg;

        [SetUp]
        public void SetUp()
        {
            root = new GameObject("FloatingTextTestRoot");
            reg = new ObjectRegistry(root.transform);
            camGo = new GameObject("FloatingTextTestCamera");
            cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = 60f;
            camGo.transform.position = new Vector3(0, 2, -8);
            reg.TextSettings.Camera = cam;
        }

        RenderTexture screen;

        // A fixed 1280x720 screen, so on-screen sizes do not depend on the test runner's window.
        void UseScreen()
        {
            screen = new RenderTexture(1280, 720, 16);
            cam.targetTexture = screen;
        }

        [TearDown]
        public void TearDown()
        {
            if (screen != null)
            {
                cam.targetTexture = null;
                Object.DestroyImmediate(screen);
                screen = null;
            }
            reg.Clear();
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(camGo);
        }

        static PrimData Prim(ulong id, string text, PrimShape shape = PrimShape.Box) => new PrimData
        {
            Id = id,
            Shape = shape,
            Material = PrimMaterial.Matte,
            Position = new Vector3(0, 1, 0),
            Rotation = Quaternion.identity,
            Scale = Vector3.one,
            Color = Color.white,
            Solid = true,
            Text = text,
        };

        FloatingTextLabel Label(ulong id)
        {
            Assert.That(reg.TryGetFloatingText(id, out var l), Is.True, "label exists");
            return l;
        }

        [Test]
        public void NoTextNoLabelAndNoLayer()
        {
            reg.Upsert(Prim(1, null));
            reg.Upsert(Prim(2, ""));
            Assert.That(reg.FloatingText, Is.Null, "nothing is created until some object has text");
            Assert.That(reg.TryGetFloatingText(1, out _), Is.False);
            Assert.That(reg.GetGameObject(1).transform.childCount, Is.EqualTo(0));
        }

        [Test]
        public void TextAppearsChangesAndClears()
        {
            reg.Upsert(Prim(1, "Open"));
            var l = Label(1);
            Assert.That(l.Text, Is.EqualTo("Open"));
            reg.RefreshFloatingText(cam);
            Assert.That(l.IsShown, Is.True);
            Assert.That(l.Alpha, Is.EqualTo(1f));
            var outlines = l.Transform.GetComponentsInChildren<TextMesh>();
            Assert.That(outlines.Length, Is.EqualTo(5), "text plus a four-way outline, like name tags");
            foreach (var t in outlines) Assert.That(t.text, Is.EqualTo("Open"));

            var p = Prim(1, "Closed");
            reg.Upsert(p);
            Assert.That(Label(1), Is.SameAs(l), "a change keeps the label");
            foreach (var t in l.Transform.GetComponentsInChildren<TextMesh>()) Assert.That(t.text, Is.EqualTo("Closed"));

            var go = l.Transform.gameObject;
            reg.Upsert(Prim(1, ""));
            Assert.That(reg.TryGetFloatingText(1, out _), Is.False);
            Assert.That(go == null, Is.True, "label destroyed when the text is cleared");

            reg.Upsert(Prim(1, "Again"));
            Assert.That(Label(1).Text, Is.EqualTo("Again"));
            reg.Upsert(Prim(1, null));
            Assert.That(reg.TryGetFloatingText(1, out _), Is.False);
        }

        [Test]
        public void MultiLineTextGrowsUpwards()
        {
            reg.Upsert(Prim(1, "Score\nRed 3\nBlue 2"));
            reg.RefreshFloatingText(cam);
            var l = Label(1);
            Assert.That(l.Text.Split('\n').Length, Is.EqualTo(3));
            Assert.That(l.TextMesh.anchor, Is.EqualTo(TextAnchor.LowerCenter), "extra lines go up, never into the object");
        }

        [Test]
        public void OnlyTheTextChangingStillUpdatesTheLabel()
        {
            var p = Prim(1, "A");
            reg.Upsert(p);
            p.Text = "B";
            reg.Upsert(p);
            Assert.That(Label(1).Text, Is.EqualTo("B"));
            Assert.That(reg.TryGet(1, out var d) && d.Text == "B", Is.True);
        }

        [Test]
        public void SitsJustAboveTheTopOfEveryShapeScaleAndRotation()
        {
            var rotations = new[] { Quaternion.identity, Quaternion.Euler(90, 0, 0), Quaternion.Euler(30, 40, 50), Quaternion.Euler(180, 0, 0) };
            var scales = new[] { Vector3.one, new Vector3(1, 4, 1), new Vector3(3, 0.2f, 0.5f) };
            ulong id = 1;
            foreach (PrimShape shape in System.Enum.GetValues(typeof(PrimShape)))
            {
                foreach (var rot in rotations)
                {
                    foreach (var scale in scales)
                    {
                        var p = Prim(id, "Sign", shape);
                        p.Position = new Vector3(id * 3f, 2f, 0);
                        p.Rotation = rot;
                        p.Scale = scale;
                        reg.Upsert(p);
                        camGo.transform.position = p.Position + new Vector3(0, 1, -8);
                        reg.RefreshFloatingText(cam);
                        var tf = reg.GetGameObject(id).transform;
                        float meshTop = float.MinValue;
                        foreach (var v in PrimMeshes.Get(shape).vertices)
                            meshTop = Mathf.Max(meshTop, tf.TransformPoint(v).y);
                        var anchor = Label(id).Transform.position;
                        string what = $"{shape} {rot.eulerAngles} {scale}";
                        Assert.That(anchor.x, Is.EqualTo(p.Position.x).Within(1e-4f), what);
                        Assert.That(anchor.z, Is.EqualTo(p.Position.z).Within(1e-4f), what);
                        float gap = anchor.y - meshTop;
                        Assert.That(gap, Is.GreaterThanOrEqualTo(reg.TextSettings.Gap - 1e-3f), "above the top: " + what);
                        Assert.That(gap, Is.LessThanOrEqualTo(reg.TextSettings.Gap + 0.05f), "and just above it: " + what);
                        id++;
                    }
                }
            }
        }

        [Test]
        public void ClearsTheObjectOnScreenWhenLookedDownOn()
        {
            // From above, a box's far top edge is higher on screen than its top centre: the text goes above it.
            cam.pixelRect = new Rect(0, 0, 1280, 720);
            camGo.transform.position = new Vector3(0, 6, -6);
            camGo.transform.LookAt(new Vector3(0, 1, 0));
            ulong id = 1;
            foreach (PrimShape shape in System.Enum.GetValues(typeof(PrimShape)))
            {
                var p = Prim(id, "Sign", shape);
                p.Scale = new Vector3(2, 1, 2);
                p.Rotation = Quaternion.Euler(0, 25, 0);
                reg.Upsert(p);
                reg.RefreshFloatingText(cam);
                var tf = reg.GetGameObject(id).transform;
                float highest = float.MinValue;
                foreach (var v in PrimMeshes.Get(shape).vertices)
                    highest = Mathf.Max(highest, cam.WorldToScreenPoint(tf.TransformPoint(v)).y);
                float labelBottom = cam.WorldToScreenPoint(Label(id).Transform.position).y;
                Assert.That(labelBottom, Is.GreaterThan(highest), shape.ToString());
                Assert.That(labelBottom, Is.LessThan(highest + 40f), "and close to it: " + shape);
                reg.Remove(id);
                id++;
            }
        }

        [Test]
        public void FollowsAMovedObject()
        {
            reg.Upsert(Prim(1, "Here"));
            reg.RefreshFloatingText(cam);
            var before = Label(1).Transform.position;
            var p = Prim(1, "Here");
            p.Position = new Vector3(3, 5, 1);
            reg.Upsert(p);
            reg.RefreshFloatingText(cam);
            var after = Label(1).Transform.position;
            Assert.That(after - before, Is.EqualTo(new Vector3(3, 4, 1)).Using(Vector3EqualityComparerWithin(1e-4f)));

            // While smoothing, the label follows the visible transform, not the target.
            p.Position = new Vector3(13, 5, 1);
            reg.Upsert(p, smooth: true);
            reg.Tick(ObjectRegistry.SmoothDuration * 0.5f);
            reg.RefreshFloatingText(cam);
            float x = Label(1).Transform.position.x;
            Assert.That(x, Is.GreaterThan(3.1f).And.LessThan(12.9f));
            reg.Tick(1f);
            reg.RefreshFloatingText(cam);
            Assert.That(Label(1).Transform.position.x, Is.EqualTo(13f).Within(1e-4f));
        }

        [Test]
        public void FollowsShapeChanges()
        {
            var p = Prim(1, "x", PrimShape.Box);
            p.Rotation = Quaternion.Euler(45, 0, 45);
            reg.Upsert(p);
            reg.RefreshFloatingText(cam);
            float boxY = Label(1).Transform.position.y;
            p.Shape = PrimShape.Sphere;
            reg.Upsert(p);
            reg.RefreshFloatingText(cam);
            float sphereY = Label(1).Transform.position.y;
            Assert.That(sphereY, Is.EqualTo(1f + 0.5f + reg.TextSettings.Gap).Within(1e-3f));
            Assert.That(sphereY, Is.LessThan(boxY), "a tilted box reaches higher than the sphere that replaced it");
        }

        [Test]
        public void FacesTheCameraAndKeepsAReadableSize()
        {
            reg.Upsert(Prim(1, "Hello"));
            camGo.transform.SetPositionAndRotation(new Vector3(0, 2, -8), Quaternion.Euler(10, 20, 0));
            reg.RefreshFloatingText(cam);
            var l = Label(1);
            Assert.That(Quaternion.Angle(l.Transform.rotation, camGo.transform.rotation), Is.LessThan(0.01f));
            // Near: the line is capped in screen size; further away it grows in world size to stay readable.
            float near = l.Transform.localScale.y;
            camGo.transform.position = new Vector3(0, 2, -16);
            reg.RefreshFloatingText(cam);
            Assert.That(l.Transform.localScale.y, Is.GreaterThanOrEqualTo(near));
        }

        [Test]
        public void FadesAndHidesWithDistance()
        {
            reg.Upsert(Prim(1, "Far"));
            var s = reg.TextSettings;
            var l = Label(1);

            camGo.transform.position = new Vector3(0, 1.6f, -(s.FadeStart - 2f));
            reg.RefreshFloatingText(cam);
            Assert.That(l.IsShown, Is.True);
            Assert.That(l.Alpha, Is.EqualTo(1f));

            camGo.transform.position = new Vector3(0, 1.6f, -(s.FadeStart + s.FadeEnd) * 0.5f);
            reg.RefreshFloatingText(cam);
            Assert.That(l.IsShown, Is.True);
            Assert.That(l.Alpha, Is.GreaterThan(0.1f).And.LessThan(0.9f), "fading");

            camGo.transform.position = new Vector3(0, 1.6f, -(s.FadeEnd + 5f));
            reg.RefreshFloatingText(cam);
            Assert.That(l.IsShown, Is.False);
            Assert.That(l.Transform.gameObject.activeSelf, Is.False, "far labels are switched off entirely");

            camGo.transform.position = new Vector3(0, 2f, -8f);
            reg.RefreshFloatingText(cam);
            Assert.That(l.IsShown, Is.True, "and come back");
            Assert.That(l.Alpha, Is.EqualTo(1f));

            // Behind the camera: hidden.
            camGo.transform.rotation = Quaternion.Euler(0, 180, 0);
            reg.RefreshFloatingText(cam);
            Assert.That(l.IsShown, Is.False);
        }

        [Test]
        public void RemovedWithTheObject()
        {
            reg.Upsert(Prim(1, "Bye"));
            reg.Upsert(Prim(2, "Stay"));
            var go = Label(1).Transform.gameObject;
            Assert.That(reg.Remove(1), Is.True);
            Assert.That(go == null, Is.True);
            Assert.That(reg.TryGetFloatingText(1, out _), Is.False);
            Assert.That(reg.FloatingText.Count, Is.EqualTo(1));
            reg.RefreshFloatingText(cam);
            Assert.That(Label(2).IsShown, Is.True);

            var layer = reg.FloatingText.gameObject;
            reg.Clear();
            Assert.That(layer == null, Is.True, "Clear removes the layer too");
            Assert.That(root.transform.childCount, Is.EqualTo(0));
        }

        [Test]
        public void ManyLabelsRefreshWithoutAllocating()
        {
            for (ulong i = 1; i <= 300; i++)
            {
                var p = Prim(i, "Sign " + i);
                p.Position = new Vector3((i % 20) * 3f, 1, (i / 20) * 3f);
                reg.Upsert(p);
            }
            reg.TextSettings.FocusPosition = new Vector3(10, 0, 10);
            reg.TextSettings.Pointer = new Vector2(400, 300);
            reg.SetHovered(42, true);
            reg.RefreshFloatingText(cam);
            reg.RefreshFloatingText(cam);
            // Moving through the town: labels fade in and out and switch on and off, still without allocating.
            Assert.That(() =>
            {
                for (int f = 0; f < 30; f++)
                {
                    camGo.transform.position += new Vector3(1f, 0, 1f);
                    reg.RefreshFloatingText(cam);
                }
            }, Is.Not.AllocatingGCMemory());
        }

        // ------------------------------------------------------------------ legibility and overlap

        [Test]
        public void TextSitsOnADarkPlateFromARealMaterial()
        {
            reg.Upsert(Prim(1, "Plate"));
            reg.RefreshFloatingText(cam);
            var l = Label(1);
            Assert.That(l.Backing, Is.Not.Null);
            Assert.That(l.Backing.enabled, Is.True);
            var mat = Resources.Load<Material>(FloatingTextLayer.BackingResourcePath);
            Assert.That(mat, Is.Not.Null, "a real asset, so the player keeps its shader");
            Assert.That(l.Backing.sharedMaterial, Is.SameAs(mat));
            Assert.That(mat.shader.name, Is.EqualTo("Tinyverse/World/TextBacking"));
            Assert.That(mat.renderQueue, Is.LessThan(l.TextMesh.GetComponent<MeshRenderer>().sharedMaterial.renderQueue), "drawn before the text");
            var mesh = l.Backing.GetComponent<MeshFilter>().sharedMesh;
            Assert.That(mesh.vertexCount, Is.EqualTo(4));
            Assert.That(mesh.bounds.size.x, Is.GreaterThan(0.1f));
            Assert.That(mesh.bounds.min.y, Is.GreaterThanOrEqualTo(-1e-4f), "the plate starts at the label's foot, above the object");
            Assert.That(mesh.colors32[0].a, Is.InRange(60, 200), "translucent");
            Assert.That(mesh.colors32[0].r, Is.LessThan(40), "dark");
        }

        [Test]
        public void FarTextKeepsAReadableSizeUntilItFades()
        {
            reg.Upsert(Prim(1, "Far but readable"));
            var s = reg.TextSettings;
            var l = Label(1);
            foreach (float z in new[] { 10f, 16f, 22f })
            {
                camGo.transform.SetPositionAndRotation(new Vector3(0, 1.6f, -z), Quaternion.identity);
                reg.RefreshFloatingText(cam);
                Assert.That(l.IsShown, Is.True);
                float line = l.Transform.localScale.y * FloatingTextLayer.BaseLineHeight;
                float viewHeight = 2f * z * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
                Assert.That(line / viewHeight, Is.GreaterThanOrEqualTo(s.MinScreenFraction - 1e-3f), "at " + z + " m");
                Assert.That(l.Alpha, Is.EqualTo(1f), "not fading yet at " + z + " m");
            }
            Assert.That(s.MinScreenFraction, Is.GreaterThanOrEqualTo(0.022f), "about 16 pixels at 720p");
            Assert.That(s.FadeStart, Is.GreaterThanOrEqualTo(22f));
        }

        [Test]
        public void SmallTextIsRasterisedSmall()
        {
            UseScreen();
            Assert.That(FloatingTextLayer.FontSizeFor(17f, 0), Is.EqualTo(24), "a little above the size on screen");
            Assert.That(FloatingTextLayer.FontSizeFor(38f, 0), Is.EqualTo(48));
            Assert.That(FloatingTextLayer.FontSizeFor(80f, 0), Is.EqualTo(64), "capped");
            Assert.That(FloatingTextLayer.FontSizeFor(5f, 0), Is.EqualTo(16), "floor");
            // Hysteresis: a size in use is kept while it is not too far off.
            Assert.That(FloatingTextLayer.FontSizeFor(21f, 24), Is.EqualTo(24));
            Assert.That(FloatingTextLayer.FontSizeFor(12f, 24), Is.EqualTo(24));
            Assert.That(FloatingTextLayer.FontSizeFor(24f, 24), Is.EqualTo(32), "too small for the line now");
            Assert.That(FloatingTextLayer.FontSizeFor(8f, 24), Is.EqualTo(16), "far too large");

            reg.Upsert(Prim(1, "Crisp"));
            camGo.transform.SetPositionAndRotation(new Vector3(0, 1.6f, -20f), Quaternion.identity);
            reg.RefreshFloatingText(cam);
            var l = Label(1);
            float px = l.Transform.localScale.y * FloatingTextLayer.BaseLineHeight / (2f * 20f * Mathf.Tan(30f * Mathf.Deg2Rad)) * cam.pixelHeight;
            Assert.That(l.FontSize, Is.GreaterThanOrEqualTo(px).And.LessThanOrEqualTo(Mathf.Max(16f, px * 2.6f)));
            Assert.That(l.FontSize * l.TextMesh.characterSize, Is.EqualTo(64 * 0.035f).Within(1e-4f), "same world size");
            foreach (var t in l.Transform.GetComponentsInChildren<TextMesh>()) Assert.That(t.fontSize, Is.EqualTo(l.FontSize), "outline too");
        }

        static Rect R(float x, float y, float w = 100f, float h = 20f) => new Rect(x, y, w, h);

        static DeclutterLabel[] L(params Rect[] rects)
        {
            var a = new DeclutterLabel[rects.Length];
            for (int i = 0; i < rects.Length; i++) a[i] = new DeclutterLabel(rects[i]);
            return a;
        }

        static bool Overlap(Rect a, Rect b) => a.xMin < b.xMax && a.xMax > b.xMin && a.yMin < b.yMax && a.yMax > b.yMin;

        static Rect Placed(Rect r, DeclutterPlacement p) =>
            new Rect(r.center.x - 0.5f * r.width * p.Scale + p.Offset.x, r.y + p.Offset.y, r.width * p.Scale, r.height * p.Scale);

        [Test]
        public void DeclutterLeavesSeparateLabelsAlone()
        {
            var res = FloatingTextDeclutter.Resolve(L(R(0, 0), R(200, 0), R(0, 100)), 2.5f, 0.6f, 0.8f);
            foreach (var p in res)
            {
                Assert.That(p.Hidden, Is.False);
                Assert.That(p.Offset, Is.EqualTo(Vector2.zero));
                Assert.That(p.Scale, Is.EqualTo(1f));
            }
        }

        [Test]
        public void DeclutterNudgesASlightlyOverlappingFartherLabelUp()
        {
            // The second (farther) overlaps the top 5 px of the first: lifted clear, the nearest stays.
            var res = FloatingTextDeclutter.Resolve(L(R(0, 100), R(30, 115)), 2.5f, 0.6f, 0.8f);
            Assert.That(res[0].Offset, Is.EqualTo(Vector2.zero));
            Assert.That(res[1].Hidden, Is.False);
            Assert.That(res[1].Offset.x, Is.EqualTo(0f), "going up is cheaper than going aside");
            Assert.That(res[1].Offset.y, Is.EqualTo(120f + FloatingTextDeclutter.GapPixels - 115f).Within(1e-4f));
        }

        [Test]
        public void ThreeLabelsAtOneSpotAllStayReadable()
        {
            // The tea party's Hatter end from afar: three labels on (nearly) one spot. Before M10 only the nearest showed.
            var rects = new[] { R(0, 100), R(5, 98), R(-4, 101) };
            var res = FloatingTextDeclutter.Resolve(L(rects), 2.5f, 0.6f, 0.8f);
            for (int i = 0; i < 3; i++) Assert.That(res[i].Hidden, Is.False, "label " + i);
            for (int i = 0; i < 3; i++)
            for (int j = i + 1; j < 3; j++)
                Assert.That(Overlap(Placed(rects[i], res[i]), Placed(rects[j], res[j])), Is.False, $"{i} and {j} apart");
            Assert.That(res[0].Offset, Is.EqualTo(Vector2.zero), "the first stays put");
        }

        [Test]
        public void ACrowdedLabelSlidesAsideOrShrinksBeforeItHides()
        {
            // A label boxed in from above (a wide one just over it) cannot go up: it slides aside.
            var rects = new[] { R(0, 100), R(-150, 122, 400, 60), R(60, 100) };
            var res = FloatingTextDeclutter.Resolve(L(rects), 2.5f, 0.6f, 0.8f);
            Assert.That(res[2].Hidden, Is.False);
            Assert.That(res[2].Offset.x, Is.GreaterThan(0f), "aside, to the right where there is room");
            Assert.That(Overlap(Placed(rects[2], res[2]), rects[0]), Is.False);
            Assert.That(Overlap(Placed(rects[2], res[2]), rects[1]), Is.False);

            // With no sideways room either, it tries a smaller size: an 18 px gap above a 20 px label.
            var tight = new[] { R(-300, 60, 700, 20), R(-300, 100, 700, 60), R(0, 81) };
            var small = FloatingTextDeclutter.Resolve(L(tight), 2.5f, 0.6f, 0.8f);
            Assert.That(small[2].Hidden, Is.False);
            Assert.That(small[2].Scale, Is.EqualTo(0.8f));
            // And with no room at all it hides.
            var none = new[] { R(-300, 60, 700, 20), R(-300, 96, 700, 60), R(0, 81) };
            Assert.That(FloatingTextDeclutter.Resolve(L(none), 2.5f, 0.6f, 0.8f)[2].Hidden, Is.True);
        }

        [Test]
        public void AHiddenLabelLeavesAMarkerWhereThereIsRoom()
        {
            // Walled in above and below: the label hides, its marker (small) still fits.
            var rects = new[] { R(-300, 20, 700, 60), R(-300, 95, 700, 60), R(0, 81) };
            var items = L(rects);
            items[2].MarkerSize = new Vector2(10, 6);
            items[2].MarkerPrevious = 0;
            var res = FloatingTextDeclutter.Resolve(items, 2.5f, 0.6f, 0.8f);
            Assert.That(res[2].Hidden, Is.True);
            Assert.That(res[2].Marker, Is.True);
            var m = new Rect(rects[2].center.x - 5f + res[2].MarkerOffset.x, rects[2].y + res[2].MarkerOffset.y, 10, 6);
            Assert.That(Overlap(m, rects[0]) || Overlap(m, rects[1]), Is.False, "the marker covers no label");
            // No room even for the marker: none.
            var full = new[] { R(-300, 20, 700, 60), R(-300, 88, 700, 60), R(0, 81) };
            var items2 = L(full);
            items2[2].MarkerSize = new Vector2(10, 6);
            var res2 = FloatingTextDeclutter.Resolve(items2, 2.5f, 0.6f, 0.8f);
            Assert.That(res2[2].Hidden && !res2[2].Marker, Is.True);
        }

        [Test]
        public void DeclutterOnlyLiftingLikeBefore()
        {
            // No sideways room and no shrinking: only up, and a big overlap hides (the old behaviour).
            var res = FloatingTextDeclutter.Resolve(L(R(0, 100), R(10, 98), R(400, 100)), 0.75f);
            Assert.That(res[1].Hidden, Is.True);
            Assert.That(res[0].Hidden || res[2].Hidden, Is.False);
            // A hidden label does not push others.
            var res2 = FloatingTextDeclutter.Resolve(L(R(0, 100), R(10, 98), R(150, 98)), 0.75f);
            Assert.That(res2[2].Hidden, Is.False);
            Assert.That(res2[2].Offset, Is.EqualTo(Vector2.zero), "only the visible ones block");
            Assert.That(FloatingTextDeclutter.Resolve(L(R(0, 100), R(30, 115)), 0f)[1].Hidden, Is.True, "no lifting: every overlap hides");
        }

        [Test]
        public void DeclutterNeedsAMarginToShowAHiddenLabelAgain()
        {
            // Just clear (3 px gap) of the nearer label: shown if it was shown, kept hidden if it was hidden.
            var a = new DeclutterLabel(R(0, 100), 0);
            var shownBefore = FloatingTextDeclutter.Resolve(new[] { a, new DeclutterLabel(R(103, 100), 0) }, 0f);
            Assert.That(shownBefore[1].Hidden, Is.False);
            var hiddenBefore = FloatingTextDeclutter.Resolve(new[] { a, new DeclutterLabel(R(103, 100), DeclutterLabel.WasHidden) }, 0f);
            Assert.That(hiddenBefore[1].Hidden, Is.True, "no flicker at the edge");
            var farEnough = FloatingTextDeclutter.Resolve(new[] { a, new DeclutterLabel(R(110, 100), DeclutterLabel.WasHidden) }, 0f);
            Assert.That(farEnough[1].Hidden, Is.False);
        }

        [Test]
        public void ALabelKeepsItsPlaceWhileTheViewMovesALittle()
        {
            // A label that went aside stays aside while the one it avoids drifts a pixel or two either way, and only
            // goes back once its own spot is clearly free.
            var wall = R(-400, 122, 900, 60);
            var first = FloatingTextDeclutter.Resolve(new[] { new DeclutterLabel(R(0, 100)), new DeclutterLabel(wall), new DeclutterLabel(R(50, 100)) }, 2.5f, 0.6f, 0.8f);
            int chosen = first[2].Candidate;
            Assert.That(first[2].Hidden, Is.False);
            Assert.That(first[2].Offset.x, Is.Not.EqualTo(0f));
            foreach (float drift in new[] { 1f, -1f, 2f, -2f, 1.5f })
            {
                var res = FloatingTextDeclutter.Resolve(new[] { new DeclutterLabel(R(drift, 100), 0), new DeclutterLabel(wall, 0), new DeclutterLabel(R(50, 100), chosen) }, 2.5f, 0.6f, 0.8f);
                Assert.That(res[2].Candidate, Is.EqualTo(chosen), "drift " + drift);
            }
            // The near label goes away: it returns over its object.
            var back = FloatingTextDeclutter.Resolve(new[] { new DeclutterLabel(R(600, 100), 0), new DeclutterLabel(wall, 0), new DeclutterLabel(R(50, 100), chosen) }, 2.5f, 0.6f, 0.8f);
            Assert.That(back[2].Offset, Is.EqualTo(Vector2.zero));
        }

        [Test]
        public void OverlappingLabelsTheNearerStaysAndTheFartherGoesAbove()
        {
            UseScreen();
            // Two objects one behind the other: their labels land on the same spot on screen.
            var near = Prim(1, "Move one place on!");
            near.Position = new Vector3(0, 1, 0);
            var far = Prim(2, "Day of the month: the 31st");
            far.Position = new Vector3(0.05f, 1, 1.5f);
            var aside = Prim(3, "Far to the side");
            aside.Position = new Vector3(6, 1, 0);
            reg.Upsert(near);
            reg.Upsert(far);
            reg.Upsert(aside);
            camGo.transform.SetPositionAndRotation(new Vector3(0, 1.6f, -6), Quaternion.identity);
            reg.RefreshFloatingText(cam);

            var a = Label(1);
            var b = Label(2);
            Assert.That(a.IsShown && a.Alpha == 1f, Is.True, "the nearer label stays");
            Assert.That(a.OffsetPixels, Is.EqualTo(Vector2.zero));
            Assert.That(Label(3).Alpha, Is.EqualTo(1f), "a label elsewhere is untouched");
            Assert.That(b.IsShown, Is.True, "the farther one is still readable");
            Assert.That(b.NudgePixels, Is.GreaterThan(0f));
            Assert.That(Overlap(a.PlacedRectangle, b.PlacedRectangle), Is.False, "no longer overlapping");
            Assert.That(b.MarkerShown, Is.False);

            // And far apart again: no move.
            far.Position = new Vector3(4f, 1f, 1.5f);
            reg.Upsert(far);
            reg.RefreshFloatingText(cam);
            Assert.That(b.IsShown, Is.True);
            Assert.That(b.OffsetPixels, Is.EqualTo(Vector2.zero));
        }

        // Four signs nearly on one spot, one behind the other: more than fits, so the farthest hides.
        void Crowd()
        {
            UseScreen();
            // The pre-M11.C room (no smallest size, narrower slides), so four signs are still more than fits.
            reg.TextSettings.MaxSideways = 0.6f;
            reg.TextSettings.SmallestScale = 1f;
            reg.TextSettings.MaxNudge = 3f;
            for (ulong i = 1; i <= 4; i++)
            {
                var p = Prim(i, "A rather long sign number " + i);
                p.Position = new Vector3(0.02f * i, 1, 0.4f * i);
                reg.Upsert(p);
            }
            camGo.transform.SetPositionAndRotation(new Vector3(0, 1.6f, -6), Quaternion.identity);
        }

        [Test]
        public void TheFarthestOfACrowdHidesBehindAMarker()
        {
            Crowd();
            reg.RefreshFloatingText(cam);
            for (ulong i = 1; i <= 3; i++) Assert.That(Label(i).IsShown, Is.True, "sign " + i);
            var hidden = Label(4);
            Assert.That(hidden.IsShown, Is.False);
            Assert.That(hidden.MarkerShown, Is.True, "a marker shows where it would be");
            Assert.That(hidden.Marker.GetComponentInChildren<TextMesh>().text, Is.EqualTo(FloatingTextLayer.MarkerText));
            for (ulong i = 1; i <= 3; i++)
                Assert.That(Overlap(hidden.MarkerRectangle, Label(i).PlacedRectangle), Is.False, "the marker covers no label");
        }

        [Test]
        public void TheHoveredObjectsLabelComesFirst()
        {
            Crowd();
            reg.RefreshFloatingText(cam);
            Assert.That(Label(4).IsShown, Is.False);
            reg.SetHovered(4, true);
            reg.RefreshFloatingText(cam);
            Assert.That(reg.FloatingText.HoveredId, Is.EqualTo(4UL));
            Assert.That(Label(4).IsShown, Is.True, "hovered: shown");
            Assert.That(Label(4).OffsetPixels, Is.EqualTo(Vector2.zero), "where its object puts it");
            Assert.That(Label(4).MarkerShown, Is.False);
            reg.SetHovered(4, false);
            reg.RefreshFloatingText(cam);
            Assert.That(Label(4).IsShown, Is.False, "and makes way again");
        }

        [Test]
        public void TheLabelInFrontOfTheViewerComesFirst()
        {
            Crowd();
            // Standing among the signs, facing the way the camera looks (+Z): signs at z 0.4, 0.8, 1.2 and 1.6.
            reg.TextSettings.FocusPosition = new Vector3(0.06f, 0f, 1.0f);
            reg.RefreshFloatingText(cam);
            Assert.That(reg.FloatingText.FocusId, Is.EqualTo(3UL), "the nearest in front: sign 3 (sign 2 is as near, but behind)");
            reg.TextSettings.FocusPosition = new Vector3(0.08f, 0f, 1.45f);
            reg.RefreshFloatingText(cam);
            Assert.That(reg.FloatingText.FocusId, Is.EqualTo(4UL));
            Assert.That(Label(4).IsShown, Is.True, "the farthest, hidden from the camera before, comes first");
            Assert.That(Label(4).OffsetPixels, Is.EqualTo(Vector2.zero));
            // Behind the viewer does not count.
            reg.TextSettings.FocusPosition = new Vector3(0f, 0f, 3f);
            reg.RefreshFloatingText(cam);
            Assert.That(reg.FloatingText.FocusId, Is.EqualTo(0UL));
            reg.TextSettings.FocusPosition = null;
        }

        [Test]
        public void PointingAtAMarkerShowsItsLabel()
        {
            Crowd();
            var layer = reg.FloatingText;
            layer.Refresh(cam, 1f / 60f);
            var hidden = Label(4);
            Assert.That(hidden.MarkerShown, Is.True);
            reg.TextSettings.Pointer = hidden.MarkerRectangle.center;
            for (int i = 0; i < 60; i++) layer.Refresh(cam, 1f / 60f);
            Assert.That(layer.PointerId, Is.EqualTo(4UL));
            Assert.That(hidden.IsShown && hidden.Alpha == 1f, Is.True, "the label comes forward");
            // It stays while the pointer is on it, and goes back when the pointer leaves.
            reg.TextSettings.Pointer = hidden.PlacedRectangle.center;
            for (int i = 0; i < 30; i++) layer.Refresh(cam, 1f / 60f);
            Assert.That(layer.PointerId, Is.EqualTo(4UL));
            reg.TextSettings.Pointer = new Vector2(5, 5);
            for (int i = 0; i < 60; i++) layer.Refresh(cam, 1f / 60f);
            Assert.That(layer.PointerId, Is.EqualTo(0UL));
            Assert.That(hidden.IsShown, Is.False);
            reg.TextSettings.Pointer = null;
        }

        [Test]
        public void ACrowdDoesNotJiggleAsTheCameraMovesSlightly()
        {
            Crowd();
            var layer = reg.FloatingText;
            for (int i = 0; i < 60; i++) layer.Refresh(cam, 1f / 60f);
            var candidates = new int[5];
            for (ulong i = 1; i <= 4; i++) candidates[i] = Label(i).Placement;
            var start = camGo.transform.position;
            for (int f = 0; f < 120; f++)
            {
                camGo.transform.position = start + new Vector3(0.03f * Mathf.Sin(f * 0.3f), 0.02f * Mathf.Cos(f * 0.2f), 0f);
                layer.Refresh(cam, 1f / 60f);
                for (ulong i = 1; i <= 4; i++) Assert.That(Label(i).Placement, Is.EqualTo(candidates[i]), $"sign {i} at frame {f}");
            }
        }

        [Test]
        public void DeclutterChangesEaseInPlay()
        {
            UseScreen();
            reg.TextSettings.MaxNudge = 0f; // overlap hides, so the fade can be watched
            reg.TextSettings.MaxSideways = 0f;
            reg.TextSettings.CrowdedScale = 1f;
            var near = Prim(1, "Near");
            var far = Prim(2, "Far label");
            far.Position = new Vector3(0.05f, 1, 1.5f);
            reg.Upsert(near);
            reg.Upsert(far);
            camGo.transform.SetPositionAndRotation(new Vector3(0, 1.6f, -6), Quaternion.identity);
            var layer = reg.FloatingText;
            layer.Refresh(cam, 1f / 60f);
            var b = Label(2);
            Assert.That(b.DeclutterAlpha, Is.EqualTo(0f), "a label that just appeared takes its state at once");
            // Moved clear: it fades in over a few frames rather than popping.
            far.Position = new Vector3(5f, 1, 1.5f);
            reg.Upsert(far);
            layer.Refresh(cam, 1f / 60f);
            Assert.That(b.DeclutterAlpha, Is.GreaterThan(0f).And.LessThan(0.5f));
            for (int i = 0; i < 60; i++) layer.Refresh(cam, 1f / 60f);
            Assert.That(b.DeclutterAlpha, Is.EqualTo(1f));
        }

        static System.Collections.Generic.IEqualityComparer<Vector3> Vector3EqualityComparerWithin(float eps) =>
            new Vector3Within(eps);

        sealed class Vector3Within : System.Collections.Generic.IEqualityComparer<Vector3>
        {
            readonly float eps;
            public Vector3Within(float eps) => this.eps = eps;
            public bool Equals(Vector3 a, Vector3 b) => (a - b).sqrMagnitude <= eps * eps;
            public int GetHashCode(Vector3 v) => 0;
        }
    }
}
