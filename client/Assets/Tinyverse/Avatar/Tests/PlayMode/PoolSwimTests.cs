using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tinyverse.Avatars.Tests
{
    /// <summary>
    /// Swimming in a water object (<see cref="AvatarWater.Surface"/>, SPEC 18). Here the pond is the box x in [-6, -1],
    /// z in [-3, 3] from the ground (y = 0) up to its surface at y = 0.6; the ground is solid everywhere. Nothing blocks
    /// the avatar at the pond's edge (water objects are triggers); it floats up to the surface and is held there.
    /// </summary>
    public class PoolSwimTests
    {
        private const float Surface = 0.6f;
        private AvatarTestScene scene;

        private static float? Pond(Vector3 p) =>
            p.x >= -6f && p.x <= -1f && p.z >= -3f && p.z <= 3f && p.y >= -0.05f && p.y <= Surface + AvatarWater.SurfaceBand
                ? Surface
                : (float?)null;

        [SetUp]
        public void SetUp()
        {
            scene = new AvatarTestScene();
            AvatarWater.Surface = Pond;
        }

        [TearDown]
        public void TearDown()
        {
            AvatarWater.Surface = null;
            AvatarWater.Test = null;
            scene.Dispose();
        }

        [Test]
        public void TheSurfaceTestAnswersForEveryAvatar()
        {
            Assert.That(AvatarWater.IsOpenWater(new Vector3(-3f, 0f, 0f)), Is.True, "on the pond's floor");
            Assert.That(AvatarWater.IsOpenWater(new Vector3(-3f, 0.7f, 0f)), Is.True, "just above the surface");
            Assert.That(AvatarWater.IsOpenWater(new Vector3(-3f, 0.8f, 0f)), Is.False, "above the band");
            Assert.That(AvatarWater.IsOpenWater(new Vector3(2f, 0f, 0f)), Is.False, "beside it");
            Assert.That(AvatarWater.IsSea(new Vector3(-3f, 0f, 0f)), Is.False, "a pond is not the sea");
            Assert.That(AvatarWater.SwimPosition(new Vector3(-3f, 0f, 1f)), Is.EqualTo(new Vector3(-3f, Surface, 1f)));
            Assert.That(AvatarWater.SwimPosition(new Vector3(2f, 0f, 1f)), Is.EqualTo(new Vector3(2f, 0f, 1f)));
            AvatarWater.Surface = null;
            Assert.That(AvatarWater.IsOpenWater(new Vector3(-3f, 0f, 0f)), Is.False, "no water objects");
        }

        [UnityTest]
        public IEnumerator TheLocalAvatarWalksIn_FloatsUp_SwimsAndClimbsOutTheFarSide()
        {
            scene.Ground();
            var (avatar, input) = scene.Local(new Vector3(1f, 0.05f, 0f));
            for (int i = 0; i < 30; i++) yield return null;
            Assert.That(avatar.IsSwimming, Is.False);
            Assert.That(avatar.transform.position.y, Is.EqualTo(0f).Within(0.05f), "on the ground beside the pond");

            // Walk in: nothing blocks it, it floats up to the surface and swims there.
            input.Move = Vector2.left;
            for (int i = 0; i < 600 && avatar.transform.position.x > -3f; i++) yield return null;
            Assert.That(avatar.transform.position.x, Is.LessThanOrEqualTo(-3f), "walked into the pond");
            input.Reset();
            for (int i = 0; i < 60; i++) yield return null;
            Assert.That(avatar.IsSwimming, Is.True);
            Assert.That(avatar.IsGrounded, Is.True, "held by the water");
            Assert.That(avatar.transform.position.y, Is.EqualTo(Surface).Within(0.01f), "at the surface");
            Assert.That(avatar.CurrentPose.Animation, Is.EqualTo(AvatarAnimations.Swim));
            Assert.That(avatar.CurrentPose.Velocity.y, Is.EqualTo(0f), "held, not falling");
            var figure = ((HumanAvatarVisual)avatar.Visual).Figure;
            Assert.That(figure.SwimShare, Is.EqualTo(1f), "drawn swimming");

            // Held there: it stays at the surface and cannot jump.
            input.Jump();
            for (int i = 0; i < 40; i++)
            {
                yield return null;
                Assert.That(avatar.transform.position.y, Is.EqualTo(Surface).Within(0.01f), "no jump, no sinking");
            }

            // Swimming speed, not walking or running speed.
            input.Move = Vector2.up;
            input.Run = true;
            for (int i = 0; i < 40; i++) yield return null;
            Assert.That(avatar.CurrentPose.Velocity.magnitude, Is.EqualTo(Mathf.Min(AvatarWater.SwimRunSpeed, avatar.Limits.RunSpeed)).Within(0.05f));
            input.Reset();
            for (int i = 0; i < 30; i++) yield return null;

            // F takes off; flying, it is not held by the water.
            input.ToggleFly();
            input.Up = true;
            for (int i = 0; i < 30; i++) yield return null;
            input.Up = false;
            Assert.That(avatar.IsFlying, Is.True);
            Assert.That(avatar.IsSwimming, Is.False);
            Assert.That(avatar.transform.position.y, Is.GreaterThan(Surface + 0.2f));
            // Stop flying above the pond: it falls into the water and comes to rest at the surface.
            input.ToggleFly();
            for (int i = 0; i < 120; i++) yield return null;
            Assert.That(avatar.IsSwimming, Is.True, "fell back in");
            Assert.That(avatar.transform.position.y, Is.EqualTo(Surface).Within(0.01f));

            // Out over the far side (x < -6): back on the ground below.
            input.Move = Vector2.left;
            for (int i = 0; i < 900 && avatar.transform.position.x > -7.5f; i++) yield return null;
            input.Reset();
            for (int i = 0; i < 60; i++) yield return null;
            Assert.That(avatar.IsSwimming, Is.False);
            Assert.That(avatar.transform.position.y, Is.EqualTo(0f).Within(0.05f), "dropped back onto the ground");
            Assert.That(avatar.CurrentPose.Animation, Is.EqualTo(AvatarAnimations.Idle));
        }

        [UnityTest]
        public IEnumerator SeaSwimmingIsUnchangedBesideAPond()
        {
            // The sea (x > 10) works as before: the ground carries the avatar, which swims where it stands.
            AvatarWater.Test = p => p.x > 10f && p.y < 0.15f;
            scene.Ground();
            var (avatar, _) = scene.Local(new Vector3(15f, 0.05f, 0f));
            for (int i = 0; i < 60; i++) yield return null;
            Assert.That(avatar.IsSwimming, Is.True);
            Assert.That(avatar.transform.position.y, Is.EqualTo(0f).Within(0.05f), "at the ground's level");
        }

        [UnityTest]
        public IEnumerator RemoteAvatarsWalkingInAPondAreDrawnSwimmingAtTheSurface()
        {
            var remote = scene.Remote(41, "Bot", agent: true);
            var walking = new AvatarPose(new Vector3(-3f, 0f, 0f), 0f, new Vector3(0f, 0f, 1f), MoveKind.Walk, AvatarAnimations.Walk);
            remote.SnapTo(walking);
            Assert.That(remote.transform.position, Is.EqualTo(new Vector3(-3f, Surface, 0f)), "at the surface, not on the floor");
            Assert.That(remote.CurrentPose.Position.y, Is.EqualTo(Surface));
            var visual = (HumanAvatarVisual)remote.Visual;
            for (int i = 0; i < 180; i++) visual.UpdatePose(remote.CurrentPose, AvatarTestScene.Dt);
            Assert.That(visual.Figure.SwimShare, Is.EqualTo(1f), "drawn swimming");
            yield return null;

            // Flying over the pond, or beside it, nothing changes.
            var flying = new AvatarPose(new Vector3(-3f, 0.2f, 0f), 0f, Vector3.zero, MoveKind.Fly, AvatarAnimations.Fly);
            remote.SnapTo(flying);
            Assert.That(remote.transform.position.y, Is.EqualTo(0.2f).Within(1e-5f), "flying is drawn where it is");
            remote.SnapTo(new AvatarPose(new Vector3(2f, 0f, 0f), 0f));
            Assert.That(remote.transform.position.y, Is.EqualTo(0f), "on land");
        }
    }
}
