using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace Tinyverse.UI
{
    /// <summary>
    /// The view cube (SPEC 20.2): a small 3D cube in the top right corner that turns with the camera, with a home
    /// button and zoom buttons beside it. Dragging the cube orbits, clicking a face, edge or corner asks to look from
    /// there. The UI only reports; the glue drives the camera and feeds the heading and tilt back with
    /// <see cref="SetView"/>.
    /// </summary>
    public sealed class ViewCube : UIPanel
    {
        /// <summary>Gap between the cube and the build panel when that is open, pixels.</summary>
        public const float BuildPanelGap = 8f;

        readonly ViewCubeElement _cube;
        readonly Button _home, _zoomIn, _zoomOut;
        readonly ViewCubeGesture _gesture = new ViewCubeGesture();
        Vector2 _downAt, _last;
        int _zoomPointer = -1;
        int _zoomSign;

        /// <summary>A face, edge or corner was clicked: the world direction to look from (sum of face normals).</summary>
        public event Action<Vector3> DirectionClicked;
        /// <summary>The cube is being dragged: movement in panel pixels, y down.</summary>
        public event Action<Vector2> Dragged;
        public event Action HomeClicked;
        /// <summary>A zoom button went down: +1 in, -1 out. <see cref="ZoomReleased"/> follows when it comes up.</summary>
        public event Action<int> ZoomPressed;
        public event Action ZoomReleased;

        /// <summary>When false (typing, menus) the cube and buttons ignore the pointer, but still keep it from the world.</summary>
        public bool Interactive { get; set; } = true;

        public float Yaw => _cube.Yaw;
        public float Pitch => _cube.Pitch;
        public bool IsDragging => _gesture.IsDragging;
        /// <summary>The direction the pointer is over, or null.</summary>
        public Vector3? Hovered => _cube.Hovered;
        public int ZoomHeld => _zoomSign;

        internal ViewCubeElement CubeElement => _cube;
        internal Button HomeButton => _home;
        internal Button ZoomInButton => _zoomIn;
        internal Button ZoomOutButton => _zoomOut;

        internal ViewCube(VisualElement root) : base(root)
        {
            root.pickingMode = PickingMode.Ignore;
            var buttons = new VisualElement { name = "viewCubeButtons", pickingMode = PickingMode.Ignore };
            buttons.AddToClassList("tv-viewcube__buttons");
            _home = IconButton("viewCubeHome", IconKind.Home, "Reset the view (Home)");
            _home.clicked += ClickHome;
            _zoomIn = IconButton("viewCubeZoomIn", IconKind.Plus, "Zoom in (+)");
            _zoomOut = IconButton("viewCubeZoomOut", IconKind.Minus, "Zoom out (−)");
            HoldButton(_zoomIn, 1);
            HoldButton(_zoomOut, -1);
            buttons.Add(_home);
            buttons.Add(_zoomIn);
            buttons.Add(_zoomOut);

            _cube = new ViewCubeElement { name = "viewCubeCube", tooltip = "Drag to turn the view; click a face to look from that side" };
            root.Add(buttons);
            root.Add(_cube);

            _cube.RegisterCallback<PointerDownEvent>(OnDown);
            _cube.RegisterCallback<PointerMoveEvent>(OnMove);
            _cube.RegisterCallback<PointerUpEvent>(OnUp);
            _cube.RegisterCallback<PointerCaptureOutEvent>(_ => _gesture.Cancel());
            _cube.RegisterCallback<PointerLeaveEvent>(_ => { if (!_gesture.IsDown) _cube.SetHovered(null); });
        }

        static Button IconButton(string name, IconKind icon, string tooltip)
        {
            var b = new Button { name = name, tooltip = tooltip };
            b.AddToClassList("tv-hud-button");
            b.AddToClassList("tv-hud-button--icon");
            b.AddToClassList("tv-viewcube__button");
            b.Add(new Icon(icon));
            return b;
        }

        /// <summary>A zoom button: acts on press and release (the camera zooms one step, then on while held), not on click.</summary>
        void HoldButton(Button b, int sign)
        {
            b.clickable = null;
            b.RegisterCallback<PointerDownEvent>(e =>
            {
                if (e.button != 0) return;
                e.StopPropagation();
                if (!Interactive) return;
                b.CapturePointer(e.pointerId);
                _zoomPointer = e.pointerId;
                PressZoom(sign);
            });
            b.RegisterCallback<PointerUpEvent>(e =>
            {
                if (e.pointerId != _zoomPointer) return;
                if (b.HasPointerCapture(e.pointerId)) b.ReleasePointer(e.pointerId);
                ReleaseZoom();
            });
            b.RegisterCallback<PointerCaptureOutEvent>(_ => ReleaseZoom());
        }

        /// <summary>The home button (also for automation).</summary>
        public void ClickHome()
        {
            if (Interactive) HomeClicked?.Invoke();
        }

        /// <summary>A zoom button goes down (also for tests and automation).</summary>
        public void PressZoom(int sign)
        {
            if (_zoomSign != 0) ReleaseZoom();
            _zoomSign = sign;
            ZoomPressed?.Invoke(sign);
        }

        public void ReleaseZoom()
        {
            _zoomPointer = -1;
            if (_zoomSign == 0) return;
            _zoomSign = 0;
            ZoomReleased?.Invoke();
        }

        /// <summary>Where a face's centre is drawn now (cube element pixels; see <see cref="ViewCubeGeometry.Faces"/>), and whether it faces the viewer.</summary>
        public Vector2 FaceCentre(int face, out bool visible) => _cube.FaceCentre(face, out visible);

        /// <summary>Turns the cube to the camera's heading and downward tilt, degrees.</summary>
        public void SetView(float yaw, float pitch) => _cube.SetView(yaw, pitch);

        /// <summary>
        /// Moves the cube clear of the build panel: <paramref name="buildPanelWidth"/> pixels of the right edge are
        /// taken (0 when the panel is closed).
        /// </summary>
        public void SetRightInset(float buildPanelWidth)
        {
            Root.style.right = buildPanelWidth > 0f ? new StyleLength(buildPanelWidth + BuildPanelGap + 12f) : new StyleLength(StyleKeyword.Null);
        }

        // ---------------------------------------------------------------- pointer on the cube

        void OnDown(PointerDownEvent e)
        {
            if (e.button != 0) return;
            e.StopPropagation();
            if (!Interactive) return;
            _cube.CapturePointer(e.pointerId);
            PointerDownAt(e.localPosition);
        }

        void OnMove(PointerMoveEvent e)
        {
            if (_gesture.IsDown && !_cube.HasPointerCapture(e.pointerId)) return;
            PointerMoveTo(e.localPosition);
        }

        void OnUp(PointerUpEvent e)
        {
            if (!_cube.HasPointerCapture(e.pointerId)) return;
            _cube.ReleasePointer(e.pointerId);
            PointerUpAt(e.localPosition);
        }

        /// <summary>The left button went down at <paramref name="local"/> (cube element pixels).</summary>
        public void PointerDownAt(Vector2 local)
        {
            if (!Interactive) return;
            _gesture.Down(local);
            _downAt = local;
            _last = local;
        }

        public void PointerMoveTo(Vector2 local)
        {
            if (!_gesture.IsDown)
            {
                _cube.SetHovered(Interactive ? _cube.DirectionAt(local) : null);
                return;
            }
            var delta = _gesture.Move(local, local - _last);
            _last = local;
            if (_gesture.IsDragging) _cube.SetHovered(null);
            if (delta != Vector2.zero && Interactive) Dragged?.Invoke(delta);
        }

        public void PointerUpAt(Vector2 local)
        {
            bool click = _gesture.Up();
            if (!click || !Interactive) return;
            var dir = _cube.DirectionAt(_downAt);
            if (dir.HasValue) DirectionClicked?.Invoke(dir.Value);
        }

        protected override void OnHidden()
        {
            _gesture.Cancel();
            ReleaseZoom();
        }
    }

    /// <summary>
    /// Draws the cube with Painter2D (no textures, cameras or materials) and lays the face labels on the faces with
    /// two nested 2D transforms, so the text is crisp at any size.
    /// </summary>
    public sealed class ViewCubeElement : VisualElement
    {
        static readonly Color FaceColor = new Color(0.80f, 0.84f, 0.90f, 0.92f);
        static readonly Color TopColor = new Color(0.88f, 0.91f, 0.96f, 0.94f);
        static readonly Color UndersideColor = new Color(0.45f, 0.48f, 0.54f, 0.9f);
        static readonly Color HoverColor = new Color(0.40f, 0.67f, 1f, 0.95f);
        static readonly Color RimColor = new Color(0.10f, 0.12f, 0.17f, 0.9f);
        static readonly Color GridColor = new Color(0.10f, 0.12f, 0.17f, 0.18f);
        static readonly Color LabelColor = new Color(0.10f, 0.12f, 0.17f, 1f);
        static readonly Color NorthColor = new Color(0.78f, 0.16f, 0.16f, 1f);

        /// <summary>Side of the square label box laid on a face, before its transform, pixels.</summary>
        const float LabelBox = 40f;

        readonly VisualElement[] _labelOuter = new VisualElement[ViewCubeGeometry.Faces.Length];
        readonly VisualElement[] _labelInner = new VisualElement[ViewCubeGeometry.Faces.Length];

        public float Yaw { get; private set; }
        public float Pitch { get; private set; } = 15f;
        public Vector3? Hovered { get; private set; }

        public ViewCubeElement()
        {
            AddToClassList("tv-viewcube__cube");
            pickingMode = PickingMode.Position;
            generateVisualContent += Draw;
            for (int f = 0; f < ViewCubeGeometry.Faces.Length; f++)
            {
                string text = ViewCubeGeometry.Faces[f].Label;
                if (string.IsNullOrEmpty(text)) continue;
                var outer = new VisualElement { pickingMode = PickingMode.Ignore };
                outer.AddToClassList("tv-viewcube__label-box");
                var inner = new VisualElement { pickingMode = PickingMode.Ignore };
                inner.AddToClassList("tv-viewcube__label-turn");
                var label = new Label(text) { pickingMode = PickingMode.Ignore, name = "viewCubeLabel" + text };
                label.AddToClassList("tv-viewcube__label");
                if (text.Length > 1) label.AddToClassList("tv-viewcube__label--long");
                if (text == "N") label.style.color = NorthColor;
                inner.Add(label);
                outer.Add(inner);
                outer.style.width = LabelBox;
                outer.style.height = LabelBox;
                Add(outer);
                _labelOuter[f] = outer;
                _labelInner[f] = inner;
            }
            RegisterCallback<GeometryChangedEvent>(_ => Refresh());
        }

        float Scale => ViewCubeGeometry.ScaleFor(Mathf.Min(contentRect.width, contentRect.height));
        Vector2 Centre => contentRect.center;

        public void SetView(float yaw, float pitch)
        {
            if (Mathf.Approximately(yaw, Yaw) && Mathf.Approximately(pitch, Pitch)) return;
            Yaw = yaw;
            Pitch = pitch;
            Refresh();
        }

        public void SetHovered(Vector3? direction)
        {
            if (direction == Hovered) return;
            Hovered = direction;
            MarkDirtyRepaint();
        }

        /// <summary>The direction to look from at <paramref name="local"/> (element pixels), or null off the cube.</summary>
        public Vector3? DirectionAt(Vector2 local)
        {
            if (contentRect.width < 1f) return null;
            return ViewCubeGeometry.DirectionAt(Yaw, Pitch, Scale, local - Centre);
        }

        /// <summary>Where the centre of a face is drawn now (element pixels), and whether it faces the viewer.</summary>
        public Vector2 FaceCentre(int face, out bool visible)
        {
            var view = ViewCubeGeometry.ViewRotation(Yaw, Pitch);
            visible = ViewCubeGeometry.Facing(view, ViewCubeGeometry.Faces[face].Normal) > 0.02f;
            return Centre + ViewCubeGeometry.Project(view, ViewCubeGeometry.Faces[face].Normal, Scale);
        }

        /// <summary>The label element of a face (for tests), or null for the underside.</summary>
        internal VisualElement LabelBoxOf(int face) => _labelOuter[face];

        void Refresh()
        {
            LayoutLabels();
            MarkDirtyRepaint();
        }

        void LayoutLabels()
        {
            if (contentRect.width < 1f) return;
            var view = ViewCubeGeometry.ViewRotation(Yaw, Pitch);
            float k = Scale;
            var centre = Centre;
            for (int f = 0; f < ViewCubeGeometry.Faces.Length; f++)
            {
                var outer = _labelOuter[f];
                if (outer == null) continue;
                var face = ViewCubeGeometry.Faces[f];
                float facing = ViewCubeGeometry.Facing(view, face.Normal);
                float alpha = Mathf.Clamp01((facing - 0.12f) / 0.25f);
                if (alpha <= 0f)
                {
                    outer.style.display = DisplayStyle.None;
                    continue;
                }
                outer.style.display = DisplayStyle.Flex;
                outer.style.opacity = alpha;
                var c = centre + ViewCubeGeometry.Project(view, face.Normal, k);
                // The label box spans 70% of the face: map its pixels onto the face's right and down axes.
                float s = 2f * k * 0.7f / LabelBox;
                var (right, down) = ViewCubeGeometry.LabelAxes(view, f);
                var a = ViewCubeGeometry.Project(view, right, 1f) * s;
                var b = ViewCubeGeometry.Project(view, down, 1f) * s;
                var (phi, scale, theta) = ViewCubeGeometry.Decompose(a.x, b.x, a.y, b.y);
                outer.style.left = c.x - LabelBox * 0.5f;
                outer.style.top = c.y - LabelBox * 0.5f;
                outer.style.rotate = new Rotate(new Angle(phi, AngleUnit.Degree));
                outer.style.scale = new Scale(new Vector3(scale.x, scale.y, 1f));
                _labelInner[f].style.rotate = new Rotate(new Angle(theta, AngleUnit.Degree));
            }
        }

        void Draw(MeshGenerationContext ctx)
        {
            if (contentRect.width < 1f) return;
            var p = ctx.painter2D;
            var view = ViewCubeGeometry.ViewRotation(Yaw, Pitch);
            float k = Scale;
            var centre = Centre;
            p.lineJoin = LineJoin.Round;
            float t = 1f - 2f * ViewCubeGeometry.EdgeBand;
            float[] cuts = { -1f, -t, t, 1f };

            for (int f = 0; f < ViewCubeGeometry.Faces.Length; f++)
            {
                var face = ViewCubeGeometry.Faces[f];
                float facing = ViewCubeGeometry.Facing(view, face.Normal);
                if (facing <= 0.001f) continue;
                var c = centre + ViewCubeGeometry.Project(view, face.Normal, k);
                var a = ViewCubeGeometry.Project(view, face.Right, k);
                var b = ViewCubeGeometry.Project(view, face.Down, k);
                Vector2 At(float u, float v) => c + a * u + b * v;

                // Lit from the viewer: faces turned away are darker, so the cube reads as a solid.
                var baseColor = f == 0 ? TopColor : string.IsNullOrEmpty(face.Label) ? UndersideColor : FaceColor;
                float shade = 0.62f + 0.38f * facing;
                p.fillColor = new Color(baseColor.r * shade, baseColor.g * shade, baseColor.b * shade, baseColor.a);
                Quad(p, At(-1, -1), At(1, -1), At(1, 1), At(-1, 1));
                p.Fill();

                if (Hovered.HasValue)
                {
                    p.fillColor = HoverColor;
                    for (int i = 0; i < 3; i++)
                    for (int j = 0; j < 3; j++)
                    {
                        if (ViewCubeGeometry.Direction(f, new Vector2Int(i - 1, j - 1)) != Hovered.Value) continue;
                        Quad(p, At(cuts[i], cuts[j]), At(cuts[i + 1], cuts[j]), At(cuts[i + 1], cuts[j + 1]), At(cuts[i], cuts[j + 1]));
                        p.Fill();
                    }
                }

                // Faint lines where the edge bands start, so the edges and corners read as targets.
                p.strokeColor = GridColor;
                p.lineWidth = 1f;
                p.BeginPath();
                foreach (float x in new[] { -t, t })
                {
                    p.MoveTo(At(x, -1)); p.LineTo(At(x, 1));
                    p.MoveTo(At(-1, x)); p.LineTo(At(1, x));
                }
                p.Stroke();

                p.strokeColor = RimColor;
                p.lineWidth = 1.5f;
                Quad(p, At(-1, -1), At(1, -1), At(1, 1), At(-1, 1));
                p.Stroke();
            }
        }

        static void Quad(Painter2D p, Vector2 a, Vector2 b, Vector2 c, Vector2 d)
        {
            p.BeginPath();
            p.MoveTo(a);
            p.LineTo(b);
            p.LineTo(c);
            p.LineTo(d);
            p.ClosePath();
        }
    }
}
