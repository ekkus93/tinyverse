using System;
using Tinyverse.Avatars;
using Tinyverse.World;
using UnityEngine;
using P = Tinyverse.Proto;

namespace Tinyverse.Bootstrap
{
    /// <summary>
    /// The ground under the world: fetches the terrain (SPEC 23) and holds the local avatar until its surface is ready,
    /// and tells the avatars where there is water to swim in (SPEC 18).
    /// </summary>
    internal sealed class TerrainGlue
    {
        readonly WorldEnvironment environment;
        readonly ObjectRegistry objects;
        readonly AssetGlue assets;
        readonly ISessionView view;
        readonly Action ready;
        readonly Action<string> failed;
        Func<Vector3, bool> waterTest;
        Func<Vector3, float?> waterSurface;

        /// <param name="ready">The terrain arrived after the snapshot was complete: the world is ready now.</param>
        /// <param name="failed">The terrain could not be loaded: the session ends with this message.</param>
        public TerrainGlue(WorldEnvironment environment, ObjectRegistry objects, AssetGlue assets, ISessionView view,
            Action ready, Action<string> failed)
        {
            this.environment = environment;
            this.objects = objects;
            this.assets = assets;
            this.view = view;
            this.ready = ready;
            this.failed = failed;
        }

        /// <summary>The world's terrain is on its way: the local avatar waits for it.</summary>
        public bool Pending { get; private set; }

        /// <summary>
        /// Where avatars swim (every avatar, from its position: bots report "walk"). On flat ground: in the sea of a
        /// "water" ground, and in water objects (SPEC 18) at their surface, where the ground is land unless it is the
        /// sea. Over terrain (SPEC 23.2): water objects with the terrain as land, and the sea's surface at y = 0 where
        /// the terrain lies deep enough under it.
        /// </summary>
        public void SetUpWater()
        {
            var terrain = environment.Terrain;
            bool sea = environment.Current.Ground == OpenWater.WaterGround;
            if (terrain == null)
            {
                waterTest = OpenWater.For(environment.Current.Ground, objects);
                waterSurface = OpenWater.SurfaceFor(objects, waterTest == null ? environment.Ground : null);
            }
            else
            {
                waterTest = null;
                waterSurface = OpenWater.SurfaceOverTerrain(objects, terrain, sea, environment.IsGround);
            }
            AvatarWater.Test = waterTest;
            AvatarWater.Surface = waterSurface;
        }

        /// <summary>Fetch required terrain first and hold the avatar until its surface is ready.</summary>
        public void Welcomed(P.Welcome w)
        {
            string name = w.World?.Terrain ?? "";
            int welcome = view.WelcomeCount;
            Pending = name.Length > 0;
            if (view.LocalAvatar != null) view.LocalAvatar.WaitingForGround = Pending;
            if (!Pending) return;
            float size = environment.Current.GroundSize;
            assets.Queue(name, true,
                payload =>
                {
                    if (welcome != view.WelcomeCount) return;
                    if (!TerrainMap.TryDecode(payload.Bytes, size, out var map, out string error))
                    {
                        Failed(name, error);
                        return;
                    }
                    environment.SetTerrain(map);
                    SetUpWater();
                    Pending = false;
                    if (view.LocalAvatar != null) view.LocalAvatar.WaitingForGround = false;
                    if (view.SnapshotComplete) ready();
                },
                failure => Failed(name, failure.Message));
        }

        void Failed(string name, string reason)
        {
            string message = $"Terrain {name} could not be loaded: {reason} Try joining again.";
            Debug.LogWarning("[Session] " + message);
            // Keep WaitingForGround set. The app ends the session and offers the connect screen.
            assets.Reset(clearDecoded: false, newConnection: true);
            failed(message);
        }

        /// <summary>Takes this world's water tests back out of the avatars' hands, if they are still ours.</summary>
        public void Dispose()
        {
            if (waterTest != null && AvatarWater.Test == waterTest) AvatarWater.Test = null;
            waterTest = null;
            if (waterSurface != null && AvatarWater.Surface == waterSurface) AvatarWater.Surface = null;
            waterSurface = null;
        }
    }
}
