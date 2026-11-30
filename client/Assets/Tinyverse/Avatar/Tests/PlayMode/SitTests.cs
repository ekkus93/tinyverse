using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tinyverse.Avatars.Tests
{
    /// <summary>
    /// Sitting: the pose on every body of both styles (hips on the seat, knees bent forward, hands on the thighs,
    /// facing the seat's way, name tag over the seated head), remote and local avatars, the local avatar's seated
    /// state and the ways out of it, and the camera.
    /// </summary>
    public class SitTests
    {
        private AvatarTestScene scene;
        private AvatarStyle styleBefore;
        private readonly List<GameObject> spawned = new List<GameObject>();

        [SetUp]
        public void SetUp()
        {
            scene = new AvatarTestScene();
            styleBefore = HumanCatalog.Style;
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var go in spawned) if (go != null) Object.Destroy(go);
            spawned.Clear();
            scene.Dispose();
            HumanCatalog.Style = styleBefore;
        }

        private static IEnumerator Frames(int n)
        {
            for (int i = 0; i < n; i++) yield return null;
        }

        private static AvatarPose SeatPose(Vector3 seatTop, float yaw, ulong seat = 42) =>
            new AvatarPose(seatTop, yaw, Vector3.zero, MoveKind.Walk, AvatarAnimations.Sit) { SeatedOn = seat };

        private static IEnumerable<BodyPreset> AllPresets() => HumanCatalog.ModernPresets.Concat(HumanCatalog.ClassicPresets);

        /// <summary>A figure of <paramref name="preset"/> on its own root, animated seated for a second and a half.</summary>
        private HumanFigure SeatedFigure(BodyPreset preset, Vector3 seatTop, float yaw, float seconds = 1.5f)
        {
            HumanCatalog.Style = preset.Style;
            var root = new GameObject("Seated " + preset);
            spawned.Add(root);
            root.transform.SetPositionAndRotation(seatTop, Quaternion.Euler(0f, yaw, 0f));
            var f = HumanFigure.Create(root.transform, preset);
            Assert.That(f, Is.Not.Null, preset.ToString());
            var look = AvatarLook.Default;
            look.BodyPreset = preset.Id;
            f.ApplyLook(look);
            var pose = SeatPose(seatTop, yaw);
            int frames = Mathf.RoundToInt(seconds * 60f);
            for (int i = 0; i < frames; i++) f.Animate(pose, 1f / 60f);
            return f;
        }

        private static List<SkinnedMeshRenderer> Skins(HumanFigure f) => f.Renderers.OfType<SkinnedMeshRenderer>().ToList();

        // ---------------------------------------------------------------- the pose

        [Test]
        public void EveryBodySitsWithItsHipsOnTheSeat([Values(0.3f, 0.45f, 0.75f)] float seatHeight)
        {
            var scratch = new Mesh();
            try
            {
                foreach (var preset in AllPresets())
                {
                    var seat = new Vector3(2f, seatHeight, -1f);
                    var f = SeatedFigure(preset, seat, 0f);
                    string who = $"{preset.Style} {preset.Id} on {seatHeight} m";
                    Assert.That(f.SitShare, Is.EqualTo(1f).Within(1e-3f), who);
                    var hips = f.CurrentHipJoints;
                    Assert.That(hips.y, Is.EqualTo(f.SeatClearance).Within(0.005f), $"{who}: hip joints above the seat point");
                    Assert.That(hips.z, Is.EqualTo(-HumanFigure.SeatBack).Within(0.005f), $"{who}: a little behind the seat's middle");
                    Assert.That(hips.x, Is.EqualTo(0f).Within(0.005f), who);
                    // What rests on the seat: the flesh under the hips, neither sunk in nor floating.
                    float contact = SeatedMeasure.SeatContact(f.Animator, Skins(f), scratch) - seatHeight;
                    Assert.That(contact, Is.InRange(-0.012f, 0.012f), $"{who}: the buttocks on the seat");
                    // The torso is above the seat, upright.
                    var chest = f.Animator.GetBoneTransform(HumanBodyBones.Chest).position;
                    Assert.That(chest.y - seatHeight - hips.y, Is.GreaterThan(0.12f), $"{who}: torso upright above the hips");
                    Assert.That(f.CurrentHeadTop, Is.InRange(0.7f, 1.1f), $"{who}: the head a seated height above the seat");
                    Object.Destroy(f.transform.parent.gameObject);
                }
            }
            finally
            {
                Object.Destroy(scratch);
            }
        }

        [Test]
        public void KneesBendForwardAndHandsRestOnTheThighs()
        {
            var scratch = new Mesh();
            try
            {
                foreach (var preset in AllPresets())
                foreach (var seconds in new[] { 1.5f, 4.5f, 7.5f, 10.5f }) // across the loop: hands stay put while it breathes
                {
                    var seat = new Vector3(0f, 0.45f, 0f);
                    var f = SeatedFigure(preset, seat, 90f, seconds); // facing +X
                    string who = $"{preset.Style} {preset.Id} at {seconds} s";
                    var a = f.Animator;
                    foreach (var left in new[] { true, false })
                    {
                        var hip = a.GetBoneTransform(left ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg).position;
                        var knee = a.GetBoneTransform(left ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg).position;
                        var ankle = a.GetBoneTransform(left ? HumanBodyBones.LeftFoot : HumanBodyBones.RightFoot).position;
                        var toes = a.GetBoneTransform(left ? HumanBodyBones.LeftToes : HumanBodyBones.RightToes).position;
                        Assert.That(knee.x - hip.x, Is.GreaterThan(0.3f), $"{who}: thigh forward, the way the seat faces");
                        Assert.That(Mathf.Abs(knee.y - hip.y), Is.LessThan(0.08f), $"{who}: thigh about level");
                        Assert.That(knee.y - ankle.y, Is.GreaterThan(0.3f), $"{who}: lower leg down");
                        Assert.That(Mathf.Abs(ankle.x - knee.x), Is.LessThan(0.12f), $"{who}: foot under the knee");
                        Assert.That(toes.x - ankle.x, Is.GreaterThan(0.05f), $"{who}: toes point forward (feet not twisted)");
                        float rest = SeatedMeasure.HandOnThigh(a, Skins(f), left, scratch);
                        Assert.That(float.IsNaN(rest), Is.False, $"{who}: the {(left ? "left" : "right")} hand is over its thigh");
                        Debug.Log($"[SitTests] {who} {(left ? "left" : "right")} hand {rest * 100f:0.0} cm over the thigh");
                        Assert.That(rest, Is.InRange(-0.015f, 0.02f), $"{who}: the {(left ? "left" : "right")} hand rests on the thigh, not in it");
                    }
                    Object.DestroyImmediate(f.transform.parent.gameObject);
                }
            }
            finally
            {
                Object.Destroy(scratch);
            }
        }

        [Test]
        public void FeetRestOnTheFloorWithinReachAndHangFromAHighSeat([Values(0.3f, 0.4f, 0.45f, 0.5f, 0.75f)] float seatHeight)
        {
            scene.Ground();
            var scratch = new Mesh();
            try
            {
                foreach (var preset in AllPresets())
                {
                    var seat = new Vector3(2f, seatHeight, -1f);
                    scene.Box(new Vector3(seat.x, seatHeight * 0.5f, seat.z), new Vector3(0.45f, seatHeight, 0.45f), "Seat");
                    var f = SeatedFigure(preset, seat, 0f);
                    string who = $"{preset.Style} {preset.Id} on {seatHeight} m";
                    // The lowest point of a seated figure is its feet: on the floor, or well above it from a stool.
                    float feet = f.LowestPoint(scratch) + seatHeight;
                    Debug.Log($"[SitTests] {who}: feet {feet * 100f:0.0} cm above the floor");
                    if (seatHeight < 0.7f)
                        Assert.That(feet, Is.InRange(-0.025f, 0.02f), $"{who}: the feet on the floor, not above it or through it");
                    else
                        Assert.That(feet, Is.GreaterThan(0.1f), $"{who}: the feet hang from a high seat");
                    // Still sitting on the seat, hands resting on the thighs, knees forward.
                    float contact = SeatedMeasure.SeatContact(f.Animator, Skins(f), scratch) - seatHeight;
                    Assert.That(contact, Is.GreaterThan(-0.03f), $"{who}: the thighs not sunk into the seat");
                    foreach (var left in new[] { true, false })
                    {
                        float rest = SeatedMeasure.HandOnThigh(f.Animator, Skins(f), left, scratch);
                        Assert.That(rest, Is.InRange(-0.015f, 0.025f), $"{who}: the {(left ? "left" : "right")} hand rests on the thigh");
                        var hip = f.Animator.GetBoneTransform(left ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg).position;
                        var knee = f.Animator.GetBoneTransform(left ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg).position;
                        Assert.That(knee.z - hip.z, Is.GreaterThan(0.25f), $"{who}: thigh forward");
                    }
                    Object.Destroy(f.transform.parent.gameObject);
                }
            }
            finally
            {
                Object.Destroy(scratch);
            }
        }

        /// <summary>Knee and ankle of the left leg, relative to the left hip joint, for a figure facing +Z.</summary>
        private static (Vector3 knee, Vector3 ankle) LeftLeg(HumanFigure f)
        {
            var a = f.Animator;
            var hip = a.GetBoneTransform(HumanBodyBones.LeftUpperLeg).position;
            return (a.GetBoneTransform(HumanBodyBones.LeftLowerLeg).position - hip, a.GetBoneTransform(HumanBodyBones.LeftFoot).position - hip);
        }

        [Test]
        public void OnALowSeatTheFeetSlideForwardInsteadOfTheKneesComingUp()
        {
            scene.Ground();
            try
            {
                foreach (var preset in AllPresets())
                {
                    string who = $"{preset.Style} {preset.Id}";
                    var legs = new Dictionary<(float, bool), (Vector3 knee, Vector3 ankle)>();
                    foreach (float h in new[] { 0.3f, 0.45f })
                    {
                        var seat = new Vector3(2f, h, -1f);
                        var box = scene.Box(new Vector3(seat.x, h * 0.5f, seat.z), new Vector3(0.45f, h, 0.45f), "Seat");
                        foreach (bool slide in new[] { false, true })
                        {
                            HumanFigure.LowSeatSlideEnabled = slide;
                            var f = SeatedFigure(preset, seat, 0f);
                            legs[(h, slide)] = LeftLeg(f);
                            Object.DestroyImmediate(f.transform.parent.gameObject);
                        }
                        Object.DestroyImmediate(box);
                    }
                    HumanFigure.LowSeatSlideEnabled = true;
                    var (knee, ankle) = legs[(0.3f, true)];
                    var (oldKnee, oldAnkle) = legs[(0.3f, false)];
                    Debug.Log($"[SitTests] {who} on 0.3 m: knee {knee.y * 100f:0.0} cm above the hip (raised straight up: {oldKnee.y * 100f:0.0}), " +
                              $"ankle {(ankle.z - knee.z) * 100f:0.0} cm ahead of the knee (was {(oldAnkle.z - oldKnee.z) * 100f:0.0})");
                    Assert.That(knee.y, Is.LessThan(oldKnee.y - 0.02f), $"{who}: the knee stays lower than when the foot is just raised");
                    Assert.That(knee.y, Is.LessThan(0.09f), $"{who}: the knee well below the chest");
                    Assert.That(ankle.z - knee.z, Is.GreaterThan(oldAnkle.z - oldKnee.z + 0.05f), $"{who}: the shin slopes forward, the foot out in front");
                    Assert.That(ankle.z, Is.LessThan(0.9f), $"{who}: but not stretched out flat");
                    // From 0.45 m the pose is as it was.
                    var (k45, a45) = legs[(0.45f, true)];
                    var (ok45, oa45) = legs[(0.45f, false)];
                    Assert.That(Vector3.Distance(k45, ok45), Is.LessThan(0.002f), $"{who}: a chair-height seat unchanged (knee)");
                    Assert.That(Vector3.Distance(a45, oa45), Is.LessThan(0.002f), $"{who}: a chair-height seat unchanged (foot)");
                }
            }
            finally
            {
                HumanFigure.LowSeatSlideEnabled = true;
            }
        }

        /// <summary>The farthest point ahead (+Z) of the shoes: Bottom mesh vertices within 12 cm of the floor (at y = 0).</summary>
        private static float FootFront(HumanFigure f, Mesh scratch)
        {
            float front = float.MinValue;
            foreach (var smr in Skins(f))
            {
                if (smr.name != "Bottom") continue;
                smr.BakeMesh(scratch, true);
                var m = Matrix4x4.TRS(smr.transform.position, smr.transform.rotation, Vector3.one);
                foreach (var v in scratch.vertices)
                {
                    var w = m.MultiplyPoint3x4(v);
                    if (w.y < 0.12f) front = Mathf.Max(front, w.z);
                }
            }
            return front;
        }

        [Test]
        public void ASolidThingInFrontOfALowSeatStopsTheFeetSlidingIntoIt()
        {
            scene.Ground();
            var scratch = new Mesh();
            try
            {
                foreach (var preset in HumanCatalog.ModernPresets)
                {
                    const float h = 0.3f;
                    var seat = new Vector3(2f, h, -1f);
                    var seatBox = scene.Box(new Vector3(seat.x, h * 0.5f, seat.z), new Vector3(0.45f, h, 0.45f), "Seat");
                    var free = SeatedFigure(preset, seat, 0f);
                    float freeFront = FootFront(free, scratch);
                    var freeAnkle = free.Animator.GetBoneTransform(HumanBodyBones.LeftFoot).position;
                    Object.DestroyImmediate(free.transform.parent.gameObject);
                    HumanFigure.LowSeatSlideEnabled = false;
                    var raised = SeatedFigure(preset, seat, 0f);
                    float raisedFront = FootFront(raised, scratch);
                    Object.DestroyImmediate(raised.transform.parent.gameObject);
                    HumanFigure.LowSeatSlideEnabled = true;
                    Assert.That(freeFront - raisedFront, Is.GreaterThan(0.1f), $"{preset.Id}: the foot slides a good way in the open");

                    // A solid block (a table with a modesty panel) whose face is half way along the slide.
                    float face = raisedFront + 0.5f * (freeFront - raisedFront);
                    var block = scene.Box(new Vector3(seat.x, 0.4f, face + 0.5f), new Vector3(2f, 0.8f, 1f), "Block");
                    Physics.SyncTransforms();
                    var blocked = SeatedFigure(preset, seat, 0f);
                    float front = FootFront(blocked, scratch);
                    var ankle = blocked.Animator.GetBoneTransform(HumanBodyBones.LeftFoot).position;
                    Debug.Log($"[SitTests] {preset.Id}: free toe front {freeFront:0.000}, block face {face:0.000}, blocked toe front {front:0.000}");
                    Assert.That(front, Is.LessThanOrEqualTo(face + 0.01f), $"{preset.Id}: the toes stop at the block, not inside it");
                    Assert.That(ankle.z, Is.LessThan(freeAnkle.z), $"{preset.Id}: the foot slid less than in the open");
                    Assert.That(ankle.y, Is.GreaterThanOrEqualTo(freeAnkle.y - 1e-3f), $"{preset.Id}: with no room to slide the foot is raised, not sunk");
                    Object.DestroyImmediate(blocked.transform.parent.gameObject);
                    Object.DestroyImmediate(block);
                    Object.DestroyImmediate(seatBox);
                }
            }
            finally
            {
                HumanFigure.LowSeatSlideEnabled = true;
                Object.Destroy(scratch);
            }
        }

        /// <summary>Smallest distance of any vertex of <paramref name="mesh"/> (in the space of <paramref name="space"/>) in front of the plane's face; negative: behind it.</summary>
        private static float NearestToPlane(Mesh mesh, Transform space, Plane plane)
        {
            float nearest = float.MaxValue;
            foreach (var v in mesh.vertices) nearest = Mathf.Min(nearest, plane.GetDistanceToPoint(space.TransformPoint(v)));
            return nearest;
        }

        [Test]
        public void LongHairLiesFlatAgainstTheBackOfAChair_AndIsLeftAloneWithNothingBehind([Values("long", "buns", "braid")] string hair)
        {
            scene.Ground();
            var scratch = new Mesh();
            try
            {
                foreach (var preset in HumanCatalog.ModernPresets)
                {
                    var seat = new Vector3(2f, 0.45f, -1f);
                    var seatBox = scene.Box(new Vector3(seat.x, 0.225f, seat.z), new Vector3(0.45f, 0.45f, 0.45f), "Seat");
                    // Without a back the hair is drawn as it is skinned.
                    HumanCatalog.Style = preset.Style;
                    var open = SeatedFigure(preset, seat, 0f);
                    Assert.That(open.HairAgainstSeatBack, Is.False, $"{preset.Id}: nothing behind");
                    Object.DestroyImmediate(open.transform.parent.gameObject);

                    // A back 17 cm behind the seat point, which the hair and the shoulders reach.
                    const float face = 0.17f;
                    var back = scene.Box(new Vector3(seat.x, 1.0f, seat.z - face - 0.1f), new Vector3(0.6f, 2f, 0.2f), "Back");
                    Physics.SyncTransforms();
                    var root = new GameObject("Seated " + preset);
                    spawned.Add(root);
                    root.transform.SetPositionAndRotation(seat, Quaternion.identity);
                    var f = HumanFigure.Create(root.transform, preset);
                    var look = AvatarLook.Default;
                    look.BodyPreset = preset.Id;
                    look.HairStyle = hair;
                    f.ApplyLook(look);
                    var pose = SeatPose(seat, 0f);
                    for (int i = 0; i < 90; i++) f.Animate(pose, 1f / 60f);

                    string who = $"{preset.Id} {hair}";
                    var plane = new Plane(Vector3.forward, new Vector3(seat.x, 0f, seat.z - face));
                    var hairSkin = f.Renderers.OfType<SkinnedMeshRenderer>().First(r => r.name == "Hair");
                    hairSkin.BakeMesh(scratch, true);
                    var toWorld = Matrix4x4.TRS(hairSkin.transform.position, hairSkin.transform.rotation, Vector3.one);
                    float skinnedNearest = float.MaxValue;
                    foreach (var v in scratch.vertices) skinnedNearest = Mathf.Min(skinnedNearest, plane.GetDistanceToPoint(toWorld.MultiplyPoint3x4(v)));
                    Assert.That(f.HairAgainstSeatBack, Is.True, who);
                    var proxy = hairSkin.GetComponentInChildren<MeshFilter>();
                    Assert.That(proxy, Is.Not.Null, who);
                    float flat = NearestToPlane(proxy.sharedMesh, proxy.transform, plane);
                    Debug.Log($"[SitTests] {who}: hair {skinnedNearest * 100f:0.0} cm from the chair back skinned, {flat * 100f:0.0} cm drawn");
                    Assert.That(skinnedNearest, Is.LessThan(0.0f), $"{who}: the test scene has hair in the chair back");
                    Assert.That(flat, Is.GreaterThanOrEqualTo(HumanFigure.HairBackMargin - 0.002f), $"{who}: the drawn hair is in front of the chair back");
                    Assert.That(hairSkin.enabled, Is.False, who + ": the skinned hair is replaced");
                    Assert.That(proxy.GetComponent<MeshRenderer>().enabled, Is.True, who);
                    Assert.That(proxy.sharedMesh.vertexCount, Is.EqualTo(hairSkin.sharedMesh.vertexCount));

                    // Hiding the figure (first person) hides the flat hair too; standing up (the back gone) restores it.
                    f.SetVisible(false);
                    Assert.That(proxy.GetComponent<MeshRenderer>().enabled, Is.False, who + ": hidden");
                    f.SetVisible(true);
                    Object.DestroyImmediate(back);
                    Physics.SyncTransforms();
                    f.Animate(pose, 1f / 60f);
                    Assert.That(f.HairAgainstSeatBack, Is.False, who + ": the back is gone");
                    Assert.That(hairSkin.enabled, Is.True, who);
                    Assert.That(proxy.GetComponent<MeshRenderer>().enabled, Is.False, who);
                    Object.DestroyImmediate(root);
                    Object.DestroyImmediate(seatBox);
                }
            }
            finally
            {
                Object.Destroy(scratch);
            }
        }

        [Test]
        public void ATableTopWellAboveTheShoesLeavesTheFeetSlidingFreely()
        {
            scene.Ground();
            var preset = HumanCatalog.ModernPresets[0];
            const float h = 0.3f;
            var seat = new Vector3(2f, h, -1f);
            scene.Box(new Vector3(seat.x, h * 0.5f, seat.z), new Vector3(0.45f, h, 0.45f), "Seat");
            var free = SeatedFigure(preset, seat, 0f);
            var freeAnkle = free.Animator.GetBoneTransform(HumanBodyBones.LeftFoot).position;
            Object.DestroyImmediate(free.transform.parent.gameObject);
            // A table top 60 cm above the floor, well above the shoes.
            scene.Box(new Vector3(seat.x, 0.65f, seat.z + 0.6f), new Vector3(2f, 0.1f, 1.6f), "Top");
            Physics.SyncTransforms();
            var under = SeatedFigure(preset, seat, 0f);
            var ankle = under.Animator.GetBoneTransform(HumanBodyBones.LeftFoot).position;
            Assert.That(Vector3.Distance(ankle, freeAnkle), Is.LessThan(0.005f), "feet slide under a table top as in the open");
        }

        [Test]
        public void LowSeatSlideGrowsSmoothlyAsTheSeatGetsLower()
        {
            // A leg like the clip's: thigh level 0.45 m forward, shin straight down 0.45 m.
            var hip = new Vector3(0f, 0.5f, 0f);
            var knee = new Vector3(0f, 0.5f, 0.45f);
            var ankle = new Vector3(0f, 0.05f, 0.45f);
            Assert.That(HumanFigure.LowSeatSlide(hip, knee, ankle, 0f), Is.EqualTo(0f));
            Assert.That(HumanFigure.LowSeatSlide(hip, knee, ankle, HumanFigure.LowSeatKneeRise), Is.EqualTo(0f), "a little: the knee takes it");
            float last = 0f;
            for (float raise = 0.04f; raise <= 0.2f; raise += 0.01f)
            {
                float s = HumanFigure.LowSeatSlide(hip, knee, ankle, raise);
                Assert.That(s, Is.GreaterThanOrEqualTo(last), "more as the seat gets lower");
                Assert.That(s, Is.LessThanOrEqualTo(HumanFigure.LowSeatMaxSlide));
                last = s;
            }
            Assert.That(last, Is.GreaterThan(0.15f));
            Assert.That(HumanFigure.LowSeatKneeLift(0.15f), Is.LessThan(0.08f), "the knee comes up only a little");
        }

        [UnityTest]
        public IEnumerator RemoteAvatarsSitOnTheirSeatWithTheTagOverTheSeatedHead()
        {
            foreach (var style in new[] { AvatarStyle.Modern, AvatarStyle.Classic })
            {
                HumanCatalog.Style = style;
                var standing = scene.Remote(1, "Stan");
                var sitter = scene.Remote(2, "Sue");
                standing.SnapTo(new AvatarPose(new Vector3(-3f, 0f, 0f), 0f));
                var seat = new Vector3(3f, 0.45f, 0f);
                sitter.SnapTo(SeatPose(seat, 270f));
                yield return Frames(60);
                var visual = (HumanAvatarVisual)sitter.Visual;
                Assert.That(visual.Figure.SitShare, Is.EqualTo(1f).Within(1e-3f), $"{style}: drawn sitting");
                Assert.That(sitter.transform.position, Is.EqualTo(seat));
                Assert.That(Vector3.Dot(sitter.transform.forward, Vector3.left), Is.GreaterThan(0.99f), $"{style}: faces the seat's way");
                var standTag = ((HumanAvatarVisual)standing.Visual).NameTag.AnchorHeight;
                var sitTag = visual.NameTag.AnchorHeight;
                float head = visual.Figure.CurrentHeadTop;
                Assert.That(sitTag, Is.GreaterThan(head), $"{style}: the tag is above the seated head");
                Assert.That(sitTag, Is.LessThan(head + 0.4f), $"{style}: and comes down with it");
                Assert.That(seat.y + sitTag, Is.LessThan(standTag), $"{style}: lower than a standing avatar's tag");

                // Standing up again (a later state without the seat).
                sitter.SnapTo(new AvatarPose(new Vector3(3f, 0f, 0.6f), 270f));
                yield return Frames(60);
                Assert.That(visual.Figure.SitShare, Is.LessThan(0.01f), $"{style}: standing again");
                Object.Destroy(standing.gameObject);
                Object.Destroy(sitter.gameObject);
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator AnAgentReportingTheSitHintIsDrawnSitting()
        {
            var agent = scene.Remote(3, "Bot", agent: true);
            agent.SnapTo(new AvatarPose(new Vector3(0f, 0.45f, 0f), 0f, animation: AvatarAnimations.Sit));
            yield return Frames(60);
            Assert.That(((HumanAvatarVisual)agent.Visual).Figure.SitShare, Is.EqualTo(1f).Within(1e-3f));
        }

        [UnityTest]
        public IEnumerator ThePlaceholderSitsToo()
        {
            var remote = scene.Remote(4, "Odd");
            var look = AvatarLook.Default;
            look.BodyPreset = "dragon";
            remote.SetLook(look);
            var visual = (HumanAvatarVisual)remote.Visual;
            Assert.That(visual.Placeholder, Is.Not.Null);
            float standingTag = visual.NameTag.AnchorHeight;
            remote.SnapTo(SeatPose(new Vector3(0f, 0.45f, 0f), 0f));
            yield return Frames(90);
            Assert.That(visual.Placeholder.SitShare, Is.GreaterThan(0.99f));
            Assert.That(visual.Placeholder.CurrentHipHeight, Is.EqualTo(PlaceholderAvatarVisual.SeatClearance).Within(0.01f), "hips on the seat");
            Assert.That(visual.NameTag.AnchorHeight, Is.LessThan(standingTag - 0.5f), "the tag comes down");
        }

        // ---------------------------------------------------------------- the local avatar

        private (LocalAvatar avatar, ScriptedAvatarInput input, List<ulong> stands) SeatedLocal(Vector3 seatTop, float yaw, out GameObject chair)
        {
            scene.Ground();
            // A solid chair: the cushion (the seat) and a back behind it.
            chair = scene.Box(new Vector3(seatTop.x, seatTop.y * 0.5f, seatTop.z), new Vector3(0.5f, seatTop.y, 0.5f), "Cushion");
            chair.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            var back = scene.Box(seatTop + Quaternion.Euler(0f, yaw, 0f) * new Vector3(0f, 0.4f, -0.28f), new Vector3(0.5f, 0.8f, 0.06f), "Back");
            back.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            Physics.SyncTransforms();
            var (avatar, input) = scene.Local(seatTop + Quaternion.Euler(0f, yaw, 0f) * new Vector3(0f, -seatTop.y, 0.9f), yaw + 180f);
            var stands = new List<ulong>();
            avatar.StandRequested += stands.Add;
            avatar.SitOn(42, SeatPose(seatTop, yaw));
            return (avatar, input, stands);
        }

        [UnityTest]
        public IEnumerator SeatedTheLocalAvatarStaysOnTheSeatWithoutSimulating()
        {
            var seat = new Vector3(1f, 0.45f, 2f);
            var (avatar, _, stands) = SeatedLocal(seat, 90f, out _);
            yield return Frames(90);
            Assert.That(avatar.IsSeated, Is.True);
            Assert.That(avatar.SeatedOn, Is.EqualTo(42UL));
            Assert.That(avatar.transform.position, Is.EqualTo(seat), "no gravity, no push-out from the solid cushion");
            Assert.That(avatar.Controller.enabled, Is.False, "the collider is off while seated");
            Assert.That(Mathf.DeltaAngle(avatar.CurrentPose.Yaw, 90f), Is.EqualTo(0f).Within(0.01f), "faces the seat's way");
            var pose = avatar.CurrentPose;
            Assert.That(pose.Animation, Is.EqualTo(AvatarAnimations.Sit));
            Assert.That(pose.SeatedOn, Is.EqualTo(42UL));
            Assert.That(pose.Position, Is.EqualTo(seat), "the periodic report is the seat point");
            Assert.That(pose.Velocity, Is.EqualTo(Vector3.zero));
            Assert.That(avatar.IsMoving, Is.False);
            Assert.That(stands, Is.Empty);
            Assert.That(((HumanAvatarVisual)avatar.Visual).Figure.SitShare, Is.EqualTo(1f).Within(1e-3f), "drawn sitting");
        }

        [UnityTest]
        public IEnumerator AMoveKeyStandsUpAndStepsOutInFrontOfTheSeat()
        {
            var seat = new Vector3(0f, 0.45f, 0f);
            var (avatar, input, stands) = SeatedLocal(seat, 0f, out var cushion);
            yield return Frames(10);
            input.Move = new Vector2(1f, 0f); // sideways: still out in front, the only way not through the chair
            yield return null;
            Assert.That(stands, Is.EqualTo(new ulong[] { 42 }), "Stand once");
            Assert.That(avatar.IsSeated, Is.False);
            Assert.That(avatar.IsSteppingOut, Is.True);
            input.Move = Vector2.zero;
            float maxSpeed = 0f;
            for (int i = 0; i < 120 && avatar.IsSteppingOut; i++)
            {
                var before = avatar.transform.position;
                yield return null;
                var d = avatar.transform.position - before;
                maxSpeed = Mathf.Max(maxSpeed, new Vector2(d.x, d.z).magnitude / Time.deltaTime);
                Assert.That(avatar.CurrentPose.SeatedOn, Is.EqualTo(0UL));
                Assert.That(avatar.CurrentPose.Animation, Is.Not.EqualTo(AvatarAnimations.Sit));
            }
            Assert.That(avatar.IsSteppingOut, Is.False);
            Assert.That(maxSpeed, Is.LessThanOrEqualTo(avatar.Limits.WalkSpeed), "within the walking limit");
            yield return Frames(30);
            var p = avatar.transform.position;
            Assert.That(avatar.Controller.enabled, Is.True);
            Assert.That(avatar.IsGrounded, Is.True, "on the floor");
            Assert.That(p.y, Is.EqualTo(0f).Within(0.05f));
            Assert.That(p.z, Is.GreaterThan(0.45f), "in front of the seat");
            Assert.That(Vector3.Distance(new Vector3(p.x, 0f, p.z), Vector3.zero), Is.LessThan(1.3f), "next to it");
            var b = cushion.GetComponent<Collider>().bounds;
            Assert.That(b.Intersects(avatar.Controller.bounds), Is.False, "not stuck in the chair");

            // And then it walks on normally.
            var start = avatar.transform.position;
            input.Move = Vector2.up;
            yield return Frames(45);
            Assert.That(avatar.transform.position.z - start.z, Is.GreaterThan(1f));
        }

        [UnityTest]
        public IEnumerator CapsLockWhileSeatedSetsTheRunLockWithoutStandingUp()
        {
            var seat = new Vector3(0f, 0.45f, 0f);
            var (avatar, input, stands) = SeatedLocal(seat, 0f, out _);
            yield return Frames(5);
            input.ToggleRunLock();
            yield return Frames(5);
            Assert.That(avatar.RunLocked, Is.True);
            Assert.That(avatar.IsSeated, Is.True, "still seated");
            Assert.That(stands, Is.Empty);
        }

        [UnityTest]
        public IEnumerator JumpAndTheFlyToggleStandUpToo()
        {
            var seat = new Vector3(0f, 0.45f, 0f);
            var (avatar, input, stands) = SeatedLocal(seat, 180f, out _);
            yield return Frames(5);
            input.Jump();
            yield return null;
            Assert.That(stands.Count, Is.EqualTo(1), "jump stands up");
            yield return Frames(60);
            Assert.That(avatar.transform.position.z, Is.LessThan(-0.45f), "in front of a seat facing -Z");

            avatar.SitOn(42, SeatPose(seat, 180f));
            yield return Frames(5);
            Assert.That(avatar.IsSeated, Is.True);
            input.ToggleFly();
            yield return null;
            Assert.That(stands.Count, Is.EqualTo(2), "the fly toggle stands up");
            yield return Frames(60);
            Assert.That(avatar.IsFlying, Is.True, "and takes off once out of the seat");
        }

        [UnityTest]
        public IEnumerator NoInputWhileTypingKeepsTheAvatarSeated()
        {
            var (avatar, input, stands) = SeatedLocal(new Vector3(0f, 0.45f, 0f), 0f, out _);
            avatar.InputEnabled = false;
            input.Move = Vector2.up;
            yield return Frames(20);
            Assert.That(avatar.IsSeated, Is.True);
            Assert.That(stands, Is.Empty);
        }

        [UnityTest]
        public IEnumerator TheAvatarFollowsAMovingSeat_AndStandsWhenItGoes()
        {
            var (avatar, _, stands) = SeatedLocal(new Vector3(0f, 0.45f, 0f), 0f, out var cushion);
            yield return Frames(5);
            var moved = new Vector3(2f, 0.6f, 1f);
            avatar.SitOn(42, SeatPose(moved, 45f));
            yield return Frames(5);
            Assert.That(avatar.transform.position, Is.EqualTo(moved));
            Assert.That(Mathf.DeltaAngle(avatar.CurrentPose.Yaw, 45f), Is.EqualTo(0f).Within(0.01f));
            Assert.That(avatar.IsSeated, Is.True);

            // The seat is deleted: the server stands the avatar up; it drops to the floor.
            Object.Destroy(cushion);
            yield return null;
            avatar.LeaveSeat();
            Assert.That(avatar.IsSeated, Is.False);
            yield return Frames(90);
            Assert.That(stands, Is.Empty, "the server stood us up: nothing to send");
            Assert.That(avatar.IsGrounded, Is.True);
            Assert.That(avatar.transform.position.y, Is.EqualTo(0f).Within(0.05f));
            Assert.That(avatar.CurrentPose.Animation, Is.Not.EqualTo(AvatarAnimations.Sit));
        }

        [UnityTest]
        public IEnumerator ATeleportEndsSitting()
        {
            var (avatar, _, _) = SeatedLocal(new Vector3(0f, 0.45f, 0f), 0f, out _);
            yield return null;
            avatar.Teleport(new AvatarPose(new Vector3(5f, 0f, 5f), 0f));
            Assert.That(avatar.IsSeated, Is.False);
            Assert.That(avatar.Controller.enabled, Is.True);
            yield return Frames(10);
            Assert.That(avatar.transform.position.x, Is.EqualTo(5f).Within(0.01f));
        }

        [Test]
        public void AStandingSpotAvoidsTheTableInFront()
        {
            scene.Ground();
            var seat = new Vector3(0f, 0.45f, 0f);
            scene.Box(new Vector3(0f, 0.225f, 0f), new Vector3(0.45f, 0.45f, 0.45f), "Cushion");
            // A table right in front (its top above the seat) and the chair's back behind.
            scene.Box(new Vector3(0f, 0.72f, 1.0f), new Vector3(3f, 0.06f, 1.2f), "Table top");
            scene.Box(new Vector3(0f, 0.85f, -0.26f), new Vector3(0.45f, 0.8f, 0.06f), "Back");
            var spot = LocalAvatar.FindStandingSpot(seat, 0f, Vector3.zero);
            Assert.That(spot.HasValue, Is.True);
            Assert.That(spot.Value.y, Is.EqualTo(0f).Within(0.01f), "on the floor, not on the table");
            Assert.That(Mathf.Abs(spot.Value.x), Is.GreaterThan(0.3f), "beside the chair, clear of the table");
        }

        [UnityTest]
        public IEnumerator TheCameraOrbitsTheSeatedAvatarFromALowerPivot()
        {
            var (avatar, _, _) = SeatedLocal(new Vector3(0f, 0.45f, 0f), 0f, out _);
            var cam = new GameObject("Cam").AddComponent<Camera>();
            spawned.Add(cam.gameObject);
            var orbit = OrbitCamera.Create(cam);
            orbit.Follow(avatar);
            yield return Frames(30);
            Assert.That(orbit.CurrentPivotHeight, Is.EqualTo(orbit.PivotHeight - orbit.SeatedPivotDrop).Within(1e-4f));
            Assert.That(orbit.IsFirstPerson, Is.False, "the chair's back does not pull the camera in");
            Assert.That(orbit.CurrentDistance, Is.GreaterThan(3f));
            avatar.Teleport(new AvatarPose(new Vector3(3f, 0f, 3f), 0f));
            yield return null;
            Assert.That(orbit.CurrentPivotHeight, Is.EqualTo(orbit.PivotHeight).Within(1e-4f), "standing: the usual pivot");
        }
    }
}
