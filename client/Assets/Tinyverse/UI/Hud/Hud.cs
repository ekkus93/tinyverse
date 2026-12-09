using UnityEngine.UIElements;

namespace Tinyverse.UI
{
    /// <summary>The in-world overlay: status bar, chat, people list, build panel and hint line.</summary>
    public sealed class Hud : UIPanel
    {
        public StatusBar StatusBar { get; }
        public ChatPanel Chat { get; }
        public PeopleList People { get; }
        public BuildPanel Build { get; }
        public HintLine Hint { get; }
        public ViewCube ViewCube { get; }
        /// <summary>The touchscreen joystick and fly buttons (A2); hidden until the glue shows them.</summary>
        public TouchControls Touch { get; }

        internal Hud(VisualElement root, VisualElement buildRoot, ConfirmDialog confirm) : base(root)
        {
            root.pickingMode = PickingMode.Ignore;
            foreach (var layer in root.Query(className: "tv-layer").ToList()) layer.pickingMode = PickingMode.Ignore;
            StatusBar = new StatusBar(Q<VisualElement>("statusBar"));
            Chat = new ChatPanel(Q<VisualElement>("chatPanel"));
            People = new PeopleList(Q<VisualElement>("peoplePanel"), confirm);
            Hint = new HintLine(Q<VisualElement>("hintLine"));
            var buildSlot = Q<VisualElement>("buildSlot");
            buildSlot.Add(buildRoot);
            Build = new BuildPanel(buildRoot, confirm);
            People.VisibilityChanged += StatusBar.SetPeopleOpen;
            Touch = new TouchControls();
            root.Add(Touch.Root);

            // The view cube sits in the top right corner, left of the build panel while that is open (it widens for scripts).
            ViewCube = new ViewCube(Q<VisualElement>("viewCube"));
            void PlaceViewCube()
            {
                float w = buildSlot.resolvedStyle.width;
                ViewCube.SetRightInset(Build.IsVisible && !float.IsNaN(w) ? w : 0f);
            }
            buildSlot.RegisterCallback<GeometryChangedEvent>(_ => PlaceViewCube());
            Build.VisibilityChanged += _ => PlaceViewCube();
        }
    }
}
