using UnityEngine;

namespace Tinyverse.World
{
    /// <summary>
    /// How floating text is sized and faded. One instance belongs to each <see cref="ObjectRegistry"/>
    /// (<see cref="ObjectRegistry.TextSettings"/>); changes apply from the next frame.
    /// </summary>
    public sealed class FloatingTextSettings
    {
        /// <summary>Camera the text faces and is sized for. Null means <see cref="Camera.main"/>.</summary>
        public Camera Camera { get; set; }

        /// <summary>Gap between the top of the object and the bottom of the text, metres.</summary>
        public float Gap { get; set; } = 0.12f;

        /// <summary>Largest on-screen height of one line, as a fraction of the screen height.</summary>
        public float MaxScreenFraction { get; set; } = 0.032f;

        /// <summary>
        /// Smallest on-screen height of one line while it may still grow, fraction of the screen height (about
        /// 17 pixels at 720p): far text keeps a readable size until <see cref="MaxWorldScale"/>.
        /// </summary>
        public float MinScreenFraction { get; set; } = 0.024f;

        /// <summary>Largest growth factor in world space; past it, far text gets smaller and then fades.</summary>
        public float MaxWorldScale { get; set; } = 4f;

        /// <summary>Closer than this to the camera the text is invisible, metres.</summary>
        public float NearHide { get; set; } = 0.6f;

        /// <summary>From this distance on the text is fully opaque, metres.</summary>
        public float NearFull { get; set; } = 1.2f;

        /// <summary>Distance where fading starts, metres. Shorter than name tags' so a town of signs stays calm.</summary>
        public float FadeStart { get; set; } = 24f;

        /// <summary>Distance where the text is gone (and costs only a distance check), metres.</summary>
        public float FadeEnd { get; set; } = 32f;

        /// <summary>
        /// Labels that overlap on screen: the farther one may be lifted by at most this many of its own heights
        /// (4: room for a cluster of three or four from afar, where a two-line label sits among one-line ones) to clear the nearer ones. Zero never lifts.
        /// </summary>
        public float MaxNudge { get; set; } = 4f;

        /// <summary>The most a crowded label slides sideways, as a fraction of its width. Zero never slides.</summary>
        public float MaxSideways { get; set; } = 1.5f;

        /// <summary>A crowded label that finds no room at full size tries this size. One never shrinks.</summary>
        public float CrowdedScale { get; set; } = 0.8f;

        /// <summary>
        /// The smallest size a crowded label may shrink to, relative to normal, as a last resort before it is hidden.
        /// At or above <see cref="CrowdedScale"/>: no such step.
        /// </summary>
        public float SmallestScale { get; set; } = 0.66f;

        /// <summary>Opacity of the thin leader line from a moved label (or marker) back to its object, 0..1 (0: none).</summary>
        public float LeaderOpacity { get; set; } = 0.9f;

        /// <summary>Whether a label hidden for want of room leaves a small marker ("…") where it would be.</summary>
        public bool HiddenMarkers { get; set; } = true;

        /// <summary>
        /// The viewer's own position (the local avatar's): the nearest labelled object in front of it, within
        /// <see cref="FocusRadius"/>, is drawn first, so its label is never the one that makes way. Null: none.
        /// Set every frame by <see cref="TouchController"/>.
        /// </summary>
        public Vector3? FocusPosition { get; set; }

        /// <summary>How near (level distance, metres) an object must be to <see cref="FocusPosition"/> to take the focus.</summary>
        public float FocusRadius { get; set; } = 2.5f;

        /// <summary>
        /// The pointer on screen (pixels, y up), or null. A hidden label's marker under it brings that label to the
        /// front, and the label stays in front while the pointer is on it. Set every frame by <see cref="TouchController"/>.
        /// </summary>
        public Vector2? Pointer { get; set; }

        /// <summary>Opacity of the dark plate behind the text, 0..1 (0: none).</summary>
        public float BackingOpacity { get; set; } = 0.5f;
    }
}
