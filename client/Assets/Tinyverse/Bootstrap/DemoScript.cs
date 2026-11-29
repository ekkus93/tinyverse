using System;
using System.Linq;
using Tinyverse.Avatars;
using Tinyverse.UI;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.UIElements;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// <c>--demo-script</c>, for a world made from the <c>house</c> template: walks up the garden path, points at the
    /// front door (hover outline), clicks it (the door's script slides it open), waits for it to close, then opens
    /// build mode with the door selected (the selection bar shows its script is running), opens its script from the
    /// bar so it shows in the editor, breaks the script (an error and its
    /// line), and fixes it again. It needs edit rights on the door (join as the owner) for the editor steps.
    /// Raises <see cref="ShotWanted"/> at each moment worth a screenshot.
    /// </summary>
    public sealed class DemoScript
    {
        public const string DoorName = "front door";

        /// <summary>A moment worth a screenshot: its label. The Bootstrap takes it when screenshots are on.</summary>
        public static event Action<string> ShotWanted;

        /// <summary>Asks for a screenshot labelled <paramref name="label"/> (for the other demos too).</summary>
        internal static void RaiseShot(string label) => ShotWanted?.Invoke(label);

        public readonly ScriptedTouchInput Input = new ScriptedTouchInput { HasPointer = false };
        public readonly ScriptedAvatarInput AvatarInput = new ScriptedAvatarInput();

        readonly WorldSession session;
        float t = -1f;
        float phaseStart;
        ulong door;
        string original;

        public DemoScript(WorldSession session)
        {
            this.session = session ?? throw new ArgumentNullException(nameof(session));
            session.Ready += () => { if (t < 0f) t = 0f; };
        }

        /// <summary>What the demo is doing now, for logs and tests.</summary>
        public string Phase { get; private set; } = "waiting";

        void Next(string phase)
        {
            Phase = phase;
            phaseStart = t;
            Debug.Log($"[DemoScript] {phase} at {t:0.0} s");
        }

        void Shot(string label)
        {
            var editor = session.UI?.Build.Script;
            Debug.Log($"[DemoScript] shot {label} (editor: {editor?.Status}, error line {editor?.ErrorLine}: {editor?.ErrorMessage})");
            ShotWanted?.Invoke(label);
        }

        float InPhase => t - phaseStart;

        public void Tick(float dt)
        {
            if (t < 0f || Phase == "done") return;
            t += dt;
            var avatar = session.LocalAvatar;
            var editor = session.UI?.Build.Script;
            if (Phase == "loading" || Phase == "break" || Phase == "broken" || Phase == "error" || Phase == "fix" || Phase == "fixing") ShowScriptSection();
            switch (Phase)
            {
                case "waiting":
                    if (t < 2f) return;
                    var found = session.Objects.All.Where(d => d.Name == DoorName).Select(d => (ulong?)d.Id).FirstOrDefault();
                    if (!found.HasValue)
                    {
                        Debug.LogWarning("[DemoScript] no object called '" + DoorName + "': use the house template");
                        Next("done");
                        return;
                    }
                    door = found.Value;
                    Next("walk");
                    break;

                case "walk":
                    // Up the garden path until the door is a few metres ahead.
                    bool arrived = avatar == null || avatar.transform.position.z >= -0.3f || InPhase > 8f;
                    AvatarInput.Move = arrived ? Vector2.zero : new Vector2(0f, 1f);
                    if (arrived) Next("settle");
                    break;

                case "settle":
                    if (InPhase > 1.5f) Next("hover");
                    break;

                case "hover":
                    PointAtDoor();
                    if (InPhase > 2f)
                    {
                        Shot("door-hover");
                        Next("click");
                    }
                    break;

                case "click":
                    PointAtDoor();
                    if (InPhase > 0.6f)
                    {
                        Input.Click();
                        Next("opening");
                    }
                    break;

                case "opening":
                    if (InPhase > 1.6f)
                    {
                        Shot("door-open");
                        Next("closing");
                    }
                    break;

                case "closing":
                    // The door's script closes it after five seconds.
                    Input.HasPointer = false;
                    if (InPhase > 5.5f)
                    {
                        session.SetBuildMode(true);
                        session.UI?.Build.ChooseTool(Tinyverse.UI.BuildTool.Select);
                        session.Build?.Select(door);
                        Next("selected");
                    }
                    break;

                case "selected":
                    // The panel as it first opens: the selection bar says the door has a running script.
                    if (editor == null || session.Build == null) { Next("done"); return; }
                    if (editor.Status == ScriptEditorStatus.Loading && InPhase < 10f) return;
                    if (InPhase > 2.5f)
                    {
                        Shot("door-selected");
                        Next("open-script");
                    }
                    break;

                case "open-script":
                    // After the shot has been taken: what clicking the bar's script button does.
                    if (InPhase > 0.5f)
                    {
                        session.UI.Build.ShowScriptEditor();
                        editor.SetWide(true);
                        Next("loading");
                    }
                    break;

                case "loading":
                    if (editor == null || session.Build == null) { Next("done"); return; }
                    if (editor.Status == ScriptEditorStatus.Loading && InPhase < 10f) return;
                    if (InPhase > 2.5f)
                    {
                        Shot("door-script");
                        original = editor.Source;
                        if (editor.Status != ScriptEditorStatus.Running || string.IsNullOrEmpty(original))
                        {
                            Debug.LogWarning($"[DemoScript] the editor shows {editor.Status}: join as the owner to edit the door");
                            Next("done");
                            return;
                        }
                        Next("break");
                    }
                    break;

                case "break":
                    // After the shot has been taken: break it by dropping a closing bracket, as a typo would.
                    if (InPhase > 0.5f)
                    {
                        editor.Code.ReplaceAll(original.Replace("function on_touch(who)", "function on_touch(who"));
                        editor.Save();
                        Next("broken");
                    }
                    break;

                case "broken":
                    if (editor.Status == ScriptEditorStatus.Saving && InPhase < 10f) return;
                    if (InPhase > 2f)
                    {
                        editor.GoToErrorLine();
                        Next("error");
                    }
                    break;

                case "error":
                    if (InPhase > 1.5f)
                    {
                        Shot("door-script-error");
                        Next("fix");
                    }
                    break;

                case "fix":
                    if (InPhase > 0.5f)
                    {
                        editor.Code.ReplaceAll(original);
                        editor.Save();
                        Next("fixing");
                    }
                    break;

                case "fixing":
                    if (editor.Status == ScriptEditorStatus.Saving && InPhase < 10f) return;
                    if (InPhase > 2f)
                    {
                        Shot("door-script-fixed");
                        Next("done");
                    }
                    break;
            }
        }

        /// <summary>Scrolls the build panel so that the Script section is at its top.</summary>
        void ShowScriptSection()
        {
            var section = session.UI?.RootElement.Q("scriptSection");
            var scroll = section?.GetFirstAncestorOfType<ScrollView>();
            if (scroll == null) return;
            float y = section.worldBound.y - scroll.contentContainer.worldBound.y;
            if (!float.IsNaN(y)) scroll.scrollOffset = new Vector2(0f, Mathf.Max(0f, y - 4f));
        }

        void PointAtDoor()
        {
            var cam = session.Orbit != null ? session.Orbit.Camera : null;
            var go = session.Objects.GetGameObject(door);
            if (cam == null || go == null) return;
            var p = cam.WorldToScreenPoint(go.transform.position);
            Input.HasPointer = p.z > 0f;
            Input.Pointer = new Vector2(p.x, p.y);
        }
    }
}
