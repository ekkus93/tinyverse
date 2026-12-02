using NUnit.Framework;
using UnityEngine;
using P = Tinyverse.Proto;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>The pure rules of touching worn items: who gets colliders, who is sent.</summary>
    public sealed class WornTouchGlueTests
    {
        [Test]
        public void OnlyTouchableItemsAreSentAndGetColliders()
        {
            var plain = new P.InventoryItem { Id = 1 };
            var scripted = new P.InventoryItem { Id = 2, HasScript = true };
            var touchable = new P.InventoryItem { Id = 3, HasScript = true, Touchable = true };
            Assert.IsFalse(WornAvatars.CanTouch(null));
            Assert.IsFalse(WornAvatars.CanTouch(plain));
            Assert.IsFalse(WornAvatars.CanTouch(scripted), "a script that does not react to touches");
            Assert.IsTrue(WornAvatars.CanTouch(touchable));
            Assert.IsFalse(WornAvatars.HasColliders(plain));
            Assert.IsFalse(WornAvatars.HasColliders(scripted));
            Assert.IsTrue(WornAvatars.HasColliders(touchable));
        }

        [Test]
        public void AnUnknownColliderIsNoWornItem()
        {
            var worn = new WornAvatars();
            Assert.IsFalse(worn.TryResolve(null, out var id, out _, out _));
            Assert.AreEqual(0UL, id);
            var go = new GameObject("c");
            try
            {
                Assert.IsFalse(worn.TryResolve(go.AddComponent<BoxCollider>(), out _, out _, out _));
                Assert.IsNull(worn.FindWorn(5));
            }
            finally { Object.DestroyImmediate(go); }
        }
    }
}
