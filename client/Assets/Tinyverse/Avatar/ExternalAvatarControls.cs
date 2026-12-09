using UnityEngine;

namespace Tinyverse.Avatars
{
    /// <summary>
    /// Controls that something other than the keyboard sets: the on-screen joystick and the fly, up and down buttons.
    /// <see cref="LayeredAvatarInput"/> adds them to another input source.
    /// </summary>
    public sealed class ExternalAvatarControls
    {
        bool up;
        bool jumpRequested;
        bool toggleFlyRequested;

        /// <summary>x = right, y = forward, length at most 1.</summary>
        public Vector2 Move { get; set; }

        /// <summary>Held: run on the ground (the joystick pushed far).</summary>
        public bool Run { get; set; }

        /// <summary>Held: rise while flying. Going from false to true also asks for a jump.</summary>
        public bool Up
        {
            get => up;
            set
            {
                if (value && !up) jumpRequested = true;
                up = value;
            }
        }

        /// <summary>Held: descend while flying.</summary>
        public bool Down { get; set; }

        /// <summary>The fly button was pressed.</summary>
        public void ToggleFly() => toggleFlyRequested = true;

        public bool ConsumeJump()
        {
            bool r = jumpRequested;
            jumpRequested = false;
            return r;
        }

        public bool ConsumeToggleFly()
        {
            bool r = toggleFlyRequested;
            toggleFlyRequested = false;
            return r;
        }

        /// <summary>Lets go of everything (the controls were hidden or the window lost focus).</summary>
        public void Reset()
        {
            Move = Vector2.zero;
            Run = up = Down = false;
            jumpRequested = toggleFlyRequested = false;
        }
    }

    /// <summary>
    /// Another input source plus <see cref="ExternalAvatarControls"/>: the movement vectors add (length at most 1),
    /// the held buttons and the one-shot requests combine with or. Idle controls leave the inner source unchanged.
    /// </summary>
    public sealed class LayeredAvatarInput : ILocalAvatarInput
    {
        readonly ILocalAvatarInput inner;
        readonly ExternalAvatarControls external;

        public LayeredAvatarInput(ILocalAvatarInput inner, ExternalAvatarControls external)
        {
            this.inner = inner;
            this.external = external ?? throw new System.ArgumentNullException(nameof(external));
        }

        public ILocalAvatarInput Inner => inner;

        public Vector2 Move => Vector2.ClampMagnitude((inner != null ? inner.Move : Vector2.zero) + external.Move, 1f);
        public bool Run => (inner != null && inner.Run) || external.Run;
        public bool Up => (inner != null && inner.Up) || external.Up;
        public bool Down => (inner != null && inner.Down) || external.Down;

        public bool ConsumeJump()
        {
            bool a = inner != null && inner.ConsumeJump();
            bool b = external.ConsumeJump();
            return a || b;
        }

        public bool ConsumeToggleFly()
        {
            bool a = inner != null && inner.ConsumeToggleFly();
            bool b = external.ConsumeToggleFly();
            return a || b;
        }

        public bool ConsumeToggleRunLock() => inner != null && inner.ConsumeToggleRunLock();
    }
}
