using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace Tinyverse.UI
{
    /// <summary>
    /// The on-screen controls for a touchscreen (SPEC_ANDROID 4.2): the floating joystick (drawn only: the fingers are
    /// read by the avatar's touchscreen controller, which says where to draw it with <see cref="SetJoystick"/>) and,
    /// bottom right, the Fly toggle and the Up and Down buttons. Up is always there (it jumps when walking); Down shows
    /// only while flying. Hidden until the glue shows it (<see cref="UIPanel.SetVisible"/>). The UI only reports: the
    /// glue feeds the presses to the avatar and the flying state back with <see cref="SetFlying"/>.
    /// </summary>
    public sealed class TouchControls : UIPanel
    {
        public const string StyleSheetPath = UIResources.Folder + "TouchControls";

        readonly VisualElement _joystick, _ring, _knob;
        readonly Button _fly, _up, _down;
        bool _flying;
        int _upPointer = -1, _downPointer = -1;

        /// <summary>The Fly button was pressed (toggles flying).</summary>
        public event Action FlyPressed;

        /// <summary>The Up button went down (true) or up (false).</summary>
        public event Action<bool> UpChanged;

        /// <summary>The Down button went down (true) or up (false).</summary>
        public event Action<bool> DownChanged;

        public bool IsFlying => _flying;
        public bool UpHeld { get; private set; }
        public bool DownHeld { get; private set; }

        /// <summary>True while the joystick is drawn.</summary>
        public bool JoystickShown => _joystick.style.display != DisplayStyle.None;

        internal VisualElement JoystickElement => _joystick;
        internal VisualElement KnobElement => _knob;
        internal Button FlyButton => _fly;
        internal Button UpButton => _up;
        internal Button DownButton => _down;

        internal TouchControls() : base(Build())
        {
            _joystick = Q<VisualElement>("touchJoystick");
            _ring = Q<VisualElement>("touchJoystickRing");
            _knob = Q<VisualElement>("touchJoystickKnob");
            _fly = Q<Button>("touchFly");
            _up = Q<Button>("touchUp");
            _down = Q<Button>("touchDown");
            _joystick.style.display = DisplayStyle.None;
            _down.style.display = DisplayStyle.None;
            Root.style.display = DisplayStyle.None;

            _fly.clickable = null;
            _fly.RegisterCallback<PointerDownEvent>(e =>
            {
                if (e.button != 0) return;
                e.StopPropagation();
                PressFly();
            });
            Hold(_up, true);
            Hold(_down, false);
        }

        static VisualElement Build()
        {
            var root = new VisualElement { name = "touchControls", pickingMode = PickingMode.Ignore };
            root.AddToClassList("tv-touch");
            root.styleSheets.Add(UIResources.Load<StyleSheet>(StyleSheetPath));

            var joystick = new VisualElement { name = "touchJoystick", pickingMode = PickingMode.Ignore };
            joystick.AddToClassList("tv-touch__joystick");
            var ring = new VisualElement { name = "touchJoystickRing", pickingMode = PickingMode.Ignore };
            ring.AddToClassList("tv-touch__ring");
            var knob = new VisualElement { name = "touchJoystickKnob", pickingMode = PickingMode.Ignore };
            knob.AddToClassList("tv-touch__knob");
            joystick.Add(ring);
            joystick.Add(knob);
            root.Add(joystick);

            // Two buttons tall, so a short landscape phone keeps it clear of the view cube: Fly at the bottom, and to its
            // right Up above the place Down takes while flying. No button moves when flying starts or stops.
            var cluster = new VisualElement { name = "touchCluster", pickingMode = PickingMode.Ignore };
            cluster.AddToClassList("tv-touch__cluster");
            cluster.Add(ClusterButton("touchFly", "Fly"));
            var upDown = new VisualElement { name = "touchUpDown", pickingMode = PickingMode.Ignore }; // Down's empty place lets touches through
            upDown.AddToClassList("tv-touch__updown");
            upDown.Add(ClusterButton("touchUp", "Up"));
            upDown.Add(ClusterButton("touchDown", "Down"));
            cluster.Add(upDown);
            root.Add(cluster);
            return root;
        }

        static Button ClusterButton(string name, string text)
        {
            var b = new Button { name = name, text = text };
            b.AddToClassList("tv-touch__button");
            return b;
        }

        /// <summary>The Fly, Up and Down buttons are this many dp square (the USS gives the same number in points).</summary>
        public const float ButtonDp = 72f;

        /// <summary>Points between the buttons (their top margin in the USS, and Fly's right margin).</summary>
        const float ButtonGap = 6f;

        /// <summary>
        /// Sizes the buttons in dp: <paramref name="pointsPerDp"/> is panel points per dp (dp scale / panel scale, 1 when
        /// the UI-scale setting is 1 in density mode). Zero or less leaves the USS size (a desktop with no density scale).
        /// </summary>
        public void SetDpPoints(float pointsPerDp)
        {
            if (pointsPerDp <= 0f) return;
            float size = ButtonDp * pointsPerDp;
            foreach (var b in new[] { _fly, _up, _down })
            {
                b.style.width = size;
                b.style.height = size;
                b.style.borderTopLeftRadius = b.style.borderTopRightRadius = size * 0.5f;
                b.style.borderBottomLeftRadius = b.style.borderBottomRightRadius = size * 0.5f;
            }
            // Room for Up and Down (with their top margins) whether or not Down shows, so Up stays put.
            _up.parent.style.height = 2f * (size + ButtonGap);
        }

        /// <summary>Fly is on: the button lights up and Down appears.</summary>
        public void SetFlying(bool flying)
        {
            if (_flying == flying) return;
            _flying = flying;
            UIUtil.SetClass(_fly, "tv-touch__button--on", flying);
            UIUtil.SetShown(_down, flying);
            if (!flying && DownHeld) ReleaseDown();
        }

        /// <summary>
        /// Draws the joystick: its ring centred on <paramref name="origin"/> and the knob on <paramref name="thumb"/>
        /// (screen pixels, origin bottom-left), the ring <paramref name="radius"/> pixels in radius. Hides it when
        /// <paramref name="active"/> is false.
        /// </summary>
        public void SetJoystick(bool active, Vector2 origin, Vector2 thumb, float radius)
        {
            UIUtil.SetShown(_joystick, active);
            if (!active) return;
            float scale = PanelScale();
            var panel = ScreenToPanel(origin, scale);
            var knob = ScreenToPanel(thumb, scale);
            float r = radius / scale;
            Place(_ring, panel, r);
            Place(_knob, knob, r * 0.45f);
        }

        static void Place(VisualElement e, Vector2 centre, float radius)
        {
            e.style.left = centre.x - radius;
            e.style.top = centre.y - radius;
            e.style.width = radius * 2f;
            e.style.height = radius * 2f;
        }

        /// <summary>Panel units per screen pixel's inverse: screen pixels per panel unit.</summary>
        float PanelScale()
        {
            var panel = Root.panel;
            if (panel == null) return 1f;
            var a = RuntimePanelUtils.ScreenToPanel(panel, Vector2.zero);
            var b = RuntimePanelUtils.ScreenToPanel(panel, new Vector2(100f, 0f));
            float d = b.x - a.x;
            return d > 0.0001f ? 100f / d : 1f;
        }

        Vector2 ScreenToPanel(Vector2 screen, float scale)
        {
            // Screen y grows up, the panel's grows down.
            var panel = Root.panel;
            if (panel == null) return new Vector2(screen.x, Screen.height - screen.y);
            return RuntimePanelUtils.ScreenToPanel(panel, new Vector2(screen.x, Screen.height - screen.y));
        }

        // ---- presses (also for tests and automation)

        public void PressFly() => FlyPressed?.Invoke();

        public void PressUp()
        {
            if (UpHeld) return;
            UpHeld = true;
            UIUtil.SetClass(_up, "tv-touch__button--on", true);
            UpChanged?.Invoke(true);
        }

        public void ReleaseUp()
        {
            if (!UpHeld) return;
            UpHeld = false;
            _upPointer = -1;
            UIUtil.SetClass(_up, "tv-touch__button--on", false);
            UpChanged?.Invoke(false);
        }

        public void PressDown()
        {
            if (DownHeld) return;
            DownHeld = true;
            UIUtil.SetClass(_down, "tv-touch__button--on", true);
            DownChanged?.Invoke(true);
        }

        public void ReleaseDown()
        {
            if (!DownHeld) return;
            DownHeld = false;
            _downPointer = -1;
            UIUtil.SetClass(_down, "tv-touch__button--on", false);
            DownChanged?.Invoke(false);
        }

        /// <summary>A held button: down on press, up on release or when the pointer is taken away.</summary>
        void Hold(Button b, bool up)
        {
            b.clickable = null;
            b.RegisterCallback<PointerDownEvent>(e =>
            {
                if (e.button != 0) return;
                e.StopPropagation();
                b.CapturePointer(e.pointerId);
                if (up) { _upPointer = e.pointerId; PressUp(); }
                else { _downPointer = e.pointerId; PressDown(); }
            });
            b.RegisterCallback<PointerUpEvent>(e =>
            {
                if (e.pointerId != (up ? _upPointer : _downPointer)) return;
                if (b.HasPointerCapture(e.pointerId)) b.ReleasePointer(e.pointerId);
                if (up) ReleaseUp(); else ReleaseDown();
            });
            b.RegisterCallback<PointerCaptureOutEvent>(_ => { if (up) ReleaseUp(); else ReleaseDown(); });
        }

        protected override void OnHidden()
        {
            ReleaseUp();
            ReleaseDown();
            UIUtil.SetShown(_joystick, false);
        }
    }
}
