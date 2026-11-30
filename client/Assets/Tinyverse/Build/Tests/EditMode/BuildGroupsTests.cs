using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Tinyverse.World;
using UnityEngine;

namespace Tinyverse.Building.Tests
{
    public class BuildGroupsTests
    {
        // Prim ids 1..5; 1 and 2 are group 7, 3 and 4 are group 9, 5 is loose.
        static readonly Dictionary<ulong, ulong> Groups = new Dictionary<ulong, ulong> { { 1, 7 }, { 2, 7 }, { 3, 9 }, { 4, 9 }, { 5, 0 } };

        static List<PrimData> All() => Groups.Keys.Select(id => new PrimData { Id = id, Position = new Vector3(id, 0, 0) }).ToList();
        static ulong GroupOf(PrimData d) => Groups[d.Id];
        static ulong GroupOfId(ulong id) => Groups.TryGetValue(id, out var g) ? g : 0;

        [Test]
        public void PickingAMemberSelectsTheWholeGroup()
        {
            Assert.That(BuildGroups.MembersOf(All(), GroupOf, 2), Is.EquivalentTo(new ulong[] { 1, 2 }));
            Assert.That(BuildGroups.MembersOf(All(), GroupOf, 2)[0], Is.EqualTo(2UL), "the pick comes first");
        }

        [Test]
        public void PickingALooseObjectSelectsOnlyIt()
        {
            Assert.That(BuildGroups.MembersOf(All(), GroupOf, 5), Is.EqualTo(new ulong[] { 5 }));
        }

        [Test]
        public void MembersOfAnUnknownIdIsEmpty()
        {
            Assert.That(BuildGroups.MembersOf(All(), GroupOf, 99), Is.Empty);
        }

        [Test]
        public void ExpandJoinsPicksAndDoesNotRepeat()
        {
            var ids = BuildGroups.Expand(All(), GroupOf, new ulong[] { 1, 5, 4, 2 });
            Assert.That(ids, Is.EquivalentTo(new ulong[] { 1, 2, 3, 4, 5 }));
            Assert.That(ids.Distinct().Count(), Is.EqualTo(ids.Count));
        }

        [Test]
        public void ExpandOfNoPicksIsEmpty()
        {
            Assert.That(BuildGroups.Expand(All(), GroupOf, new ulong[0]), Is.Empty);
        }

        [Test]
        public void TogglingAddsAnUnselectedObject()
        {
            var picks = new List<ulong> { 5 };
            Assert.That(BuildGroups.TogglePick(picks, 3, GroupOfId), Is.True);
            Assert.That(picks, Is.EqualTo(new ulong[] { 5, 3 }));
        }

        [Test]
        public void TogglingRemovesAPickedObject()
        {
            var picks = new List<ulong> { 5, 3 };
            Assert.That(BuildGroups.TogglePick(picks, 5, GroupOfId), Is.False);
            Assert.That(picks, Is.EqualTo(new ulong[] { 3 }));
        }

        [Test]
        public void TogglingAnotherMemberRemovesTheWholeGroupsPick()
        {
            var picks = new List<ulong> { 5, 1 };
            Assert.That(BuildGroups.TogglePick(picks, 2, GroupOfId), Is.False);
            Assert.That(picks, Is.EqualTo(new ulong[] { 5 }));
        }

        [Test]
        public void IsSingleGroupNeedsTwoMembersOfOneGroup()
        {
            Assert.That(BuildGroups.IsSingleGroup(new ulong[] { 1, 2 }, GroupOfId), Is.True);
            Assert.That(BuildGroups.IsSingleGroup(new ulong[] { 1 }, GroupOfId), Is.False);
            Assert.That(BuildGroups.IsSingleGroup(new ulong[] { 1, 3 }, GroupOfId), Is.False);
            Assert.That(BuildGroups.IsSingleGroup(new ulong[] { 5, 5 }, GroupOfId), Is.False, "loose objects are not a group");
        }

        [Test]
        public void UnitsAreOneIdPerGroupOrLooseObject()
        {
            Assert.That(BuildGroups.Units(new ulong[] { 2, 1, 5, 3, 4 }, GroupOfId), Is.EqualTo(new ulong[] { 2, 5, 3 }));
        }

        [Test]
        public void GroupMoveOffsetAppliesToEveryMember()
        {
            var offset = BuildGroups.MoveOffset(new Vector3(1, 0.5f, 2), new Vector3(3, 0.5f, 1));
            Assert.That(offset, Is.EqualTo(new Vector3(2, 0, -1)));
            var min = new Vector3(-10, -1, -10);
            var max = new Vector3(10, 10, 10);
            Assert.That(BuildGroups.MovedPosition(new Vector3(4, 1, 4), offset, min, max), Is.EqualTo(new Vector3(6, 1, 3)));
            Assert.That(BuildGroups.MovedPosition(new Vector3(9, 1, 4), offset, min, max), Is.EqualTo(new Vector3(10, 1, 3)), "kept in bounds");
        }
    }
}
