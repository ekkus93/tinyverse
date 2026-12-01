using System;
using UnityEngine;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// <c>--demo-inventory</c>: once in the world, and a little after the inventory list has been asked for, opens
    /// the inventory panel the way the I key does, and raises <see cref="DemoScript.ShotWanted"/> with
    /// <c>inventory-open</c> a moment later, once the panel is drawn. Mouse and keyboard are left alone, so the
    /// panel shows whatever the server holds for this user: create items and wear some first (tv-mcp, or
    /// <c>tv-cli</c>) and join with the same token.
    /// </summary>
    public sealed class DemoInventory
    {
        const float OpenAfter = 2f;
        const float ShotAfter = 2.5f;

        readonly WorldSession session;
        float t = -1f;
        bool opened;
        bool shot;

        public DemoInventory(WorldSession session)
        {
            this.session = session ?? throw new ArgumentNullException(nameof(session));
            session.Ready += () => { if (t < 0f) t = 0f; };
        }

        /// <summary>Whether the panel has been opened by the demo.</summary>
        public bool Opened => opened;

        public void Tick(float dt)
        {
            if (t < 0f || shot) return;
            t += dt;
            var panel = session.Inventory;
            if (panel == null) return;
            if (!opened && t >= OpenAfter)
            {
                panel.Show();
                opened = true;
                Debug.Log($"[DemoInventory] panel open with {panel.Count} item(s)");
            }
            if (opened && t >= ShotAfter)
            {
                shot = true;
                DemoScript.RaiseShot("inventory-open");
            }
        }
    }
}
