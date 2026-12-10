using System.Collections.Generic;
using NUnit.Framework;
using Tinyverse.World;
using UnityEngine;

namespace Tinyverse.Building.Tests
{
    /// <summary>
    /// A duplicate action that cannot be undone waits for its copies (follow-up C1): when a request fails or times
    /// out its copies never arrive, and the batch must not be kept until the history is cleared.
    /// </summary>
    public class FailedDuplicateTests
    {
        GameObject root, camGo;
        ObjectRegistry reg;
        BuildController c;
        readonly List<(ulong unit, int batch)> requests = new List<(ulong, int)>();

        [SetUp]
        public void SetUp()
        {
            root = new GameObject("FailedDuplicateWorld");
            reg = new ObjectRegistry(root.transform);
            camGo = new GameObject("FailedDuplicateCamera");
            c = BuildController.Create(reg, camGo.AddComponent<Camera>(), new ScriptedBuildInput());
            c.SetLimits(new Vector3(-50, -1, -50), new Vector3(50, 40, 50), 0.01f, 64f);
            c.Enabled = true;
            requests.Clear();
            c.DuplicateRequested += (unit, offset, batch) => requests.Add((unit, batch));
        }

        [TearDown]
        public void TearDown()
        {
            // OnDestroy does not run in edit mode, so the controller still listens: empty the registry first.
            reg.Clear();
            Object.DestroyImmediate(c.gameObject);
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(camGo);
        }

        static PrimData NoTransfer(ulong id, float x, ulong group = 0) => new PrimData
        {
            Id = id, OwnerId = "me", Shape = PrimShape.Box, Material = PrimMaterial.Matte, Position = new Vector3(x, 0, 0),
            Rotation = Quaternion.identity, Scale = Vector3.one, Color = Color.white, Solid = true, LinkGroup = group,
            Origin = new PrimOrigin { CreatorId = "me", Copy = true, Transfer = false, Modify = true },
        };

        static int BatchCount(BuildController controller)
        {
            // The batches are owned by the controller's BuildDuplicates helper.
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var dups = typeof(BuildController).GetField("Dups", flags).GetValue(controller);
            var f = dups.GetType().GetField("nonRestorableDuplicateBatches", flags);
            return ((System.Collections.ICollection)f.GetValue(dups)).Count;
        }

        [Test]
        public void AFailedRequestDropsItsBatch()
        {
            reg.Upsert(NoTransfer(1, 0));
            c.Select(1);
            c.DuplicateSelection();
            Assert.That(requests.Count, Is.EqualTo(1));
            Assert.That(BatchCount(c), Is.EqualTo(1), "its copy is awaited");
            c.NotifyDuplicateFailed(requests[0].batch, requests[0].unit);
            Assert.That(BatchCount(c), Is.EqualTo(0), "the copy will never arrive");
        }

        [Test]
        public void OneFailedUnitOfSeveralKeepsTheBatchForTheOthers()
        {
            reg.Upsert(NoTransfer(1, 0));
            reg.Upsert(NoTransfer(2, 3));
            c.Select(1);
            c.TogglePick(2);
            c.DuplicateSelection();
            Assert.That(requests.Count, Is.EqualTo(2), "one request per loose prim");
            int batch = requests[0].batch;
            c.NotifyDuplicateFailed(batch, requests[0].unit);
            Assert.That(BatchCount(c), Is.EqualTo(1), "the other request's copy is still to come");
            c.NotifyDuplicateFailed(batch, requests[0].unit);
            Assert.That(BatchCount(c), Is.EqualTo(1), "a repeated failure of the same unit counts once");

            var copy = NoTransfer(10, 6);
            reg.Upsert(copy);
            c.NotifyDuplicated(batch, copy);
            Assert.That(BatchCount(c), Is.EqualTo(0));
            Assert.That(c.CanUndo, Is.False, "the copy of a non-restorable batch is not undoable");
        }

        [Test]
        public void AFailureOfAnUnknownBatchChangesNothing()
        {
            reg.Upsert(NoTransfer(1, 0));
            c.Select(1);
            c.DuplicateSelection();
            c.NotifyDuplicateFailed(requests[0].batch + 1, requests[0].unit);
            c.NotifyDuplicateFailed(requests[0].batch, 999);
            Assert.That(BatchCount(c), Is.EqualTo(1));
        }
    }
}
