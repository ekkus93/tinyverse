using System;
using System.IO;
using NUnit.Framework;
using Tinyverse.Building;
using Tinyverse.World;
using UnityEngine;
using P = Tinyverse.Proto;

namespace Tinyverse.Bootstrap.Tests
{
    /// <summary>The water flag (SPEC 18) and the appearance's outfit through the glue that needs no session.</summary>
    public sealed class WaterGlueTests
    {
        static PrimData Pond(bool water) => new PrimData
        {
            Id = 12, OwnerId = "u1", Name = "pond", Shape = PrimShape.Cylinder, Material = PrimMaterial.Glass,
            Position = new Vector3(1, 0.3f, 3), Rotation = Quaternion.identity, Scale = new Vector3(4f, 0.6f, 4f),
            Color = new Color(0.2f, 0.45f, 0.8f, 0.6f), Solid = true, Water = water,
        };

        [Test]
        public void Water_RoundTripsThroughTheSpec()
        {
            foreach (var water in new[] { true, false })
            {
                var spec = ProtoConvert.ToSpec(Pond(water));
                Assert.AreEqual(water, spec.Water);
                Assert.AreEqual(water, ProtoConvert.ToPrim(new P.ObjectInfo { Id = 12, Spec = spec }).Water);
                Assert.AreEqual(water, ProtoConvert.ToFullUpdate(Pond(water)).Water);
                Assert.IsTrue(ProtoConvert.ToFullUpdate(Pond(water)).HasWater);
            }
            Assert.IsFalse(ProtoConvert.ToPrim(new P.ObjectInfo { Id = 1 }).Water, "no spec: not water");
        }

        [Test]
        public void Update_CarriesWaterOnlyWhenItChanged()
        {
            var u = ProtoConvert.ToUpdate(Pond(false), Pond(true));
            Assert.IsTrue(u.HasWater);
            Assert.IsTrue(u.Water);
            Assert.IsFalse(u.HasSeat);
            Assert.IsFalse(u.HasSolid);
            Assert.IsFalse(ProtoConvert.ToUpdate(Pond(true), Pond(true)).HasWater);
            var off = ProtoConvert.ToUpdate(Pond(true), Pond(false));
            Assert.IsTrue(off.HasWater);
            Assert.IsFalse(off.Water, "an explicit false");
        }

        [Test]
        public void WaterNeverBlocks_AndCountsAsState()
        {
            Assert.IsTrue(Pond(false).Blocks, "a solid object blocks");
            Assert.IsFalse(Pond(true).Blocks, "solid water does not");
            var notSolid = Pond(false);
            notSolid.Solid = false;
            Assert.IsFalse(notSolid.Blocks);
            Assert.IsFalse(BuildMath.SameState(Pond(true), Pond(false)), "the flag is part of what an edit changes");
            Assert.IsTrue(BuildMath.SameState(Pond(true), Pond(true)));
        }

        [Test]
        public void DemoPond_IsAnOption()
        {
            Assert.IsTrue(CommandLine.Parse(new[] { "--demo-pond" }).DemoPond);
            Assert.IsFalse(CommandLine.Parse(new string[0]).DemoPond);
        }

        [Test]
        public void Outfit_IsCarriedFromTheServer_AndFromTheSettings()
        {
            var look = ProtoConvert.ToLook(new P.Appearance { Outfit = "sailor", HairStyle = "buns" }, "u1");
            Assert.AreEqual("sailor", look.Outfit);
            Assert.AreEqual("", ProtoConvert.ToLook(new P.Appearance(), "u1").Outfit, "empty: the preset's default");
            Assert.AreEqual("", ProtoConvert.ToLook(null, "u1").Outfit ?? "");

            string dir = Path.Combine(Path.GetTempPath(), "tv-outfit-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new SettingsStore(dir);
                store.Load();
                Assert.AreEqual("", store.Current.appearance.outfit);
                store.Current.appearance.outfit = "sailor";
                Assert.IsFalse(store.Current.appearance.IsEmpty, "an outfit alone is a choice");
                store.Save();
                var loaded = new SettingsStore(dir).Load();
                Assert.AreEqual("sailor", loaded.appearance.outfit);
                Assert.AreEqual("sailor", ProtoConvert.ToAppearance(loaded.appearance, null).Outfit, "sent in Hello");

                // A settings file from before outfits reads as "not chosen".
                File.WriteAllText(Path.Combine(dir, SettingsStore.FileName), "{\"appearance\":{\"bodyPreset\":\"feminine\"}}");
                var old = new SettingsStore(dir).Load();
                Assert.AreEqual("", old.appearance.outfit);
                Assert.AreEqual("feminine", old.appearance.bodyPreset);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }
    }
}
