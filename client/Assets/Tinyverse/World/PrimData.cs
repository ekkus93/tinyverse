using System;
using UnityEngine;

namespace Tinyverse.World
{
    /// <summary>Primitive shapes. Each fits a 1 m cube centred on its origin before scaling.</summary>
    public enum PrimShape
    {
        Box,
        Sphere,
        /// <summary>Axis along Y.</summary>
        Cylinder,
        /// <summary>Apex at +Y, base at -Y.</summary>
        Cone,
        /// <summary>A box cut along its diagonal: full height at -Z, sloping to zero at +Z.</summary>
        Wedge,
        /// <summary>A 1 x 1 m quad in the XZ plane facing +Y, visible from both sides. Y scale is ignored.</summary>
        Plane,
    }

    /// <summary>Surface presets. Each maps to one shared material asset.</summary>
    public enum PrimMaterial
    {
        Matte,
        Glossy,
        Metal,
        Glass,
        Emissive,
    }

    /// <summary>Server-owned creator and permission snapshot; null on legacy objects.</summary>
    [Serializable]
    public struct PrimOrigin
    {
        public string CreatorId;
        public bool Copy, Transfer, Modify;
    }

    /// <summary>Plain description of one prim, independent of the protocol types.</summary>
    [Serializable]
    public struct PrimData
    {
        public ulong Id;
        public string OwnerId;
        // Unity cannot serialize Nullable; PrimData is never serialized by Unity.
        [NonSerialized] public PrimOrigin? Origin;
        public PrimOrigin EffectiveOrigin => Origin ?? new PrimOrigin
        {
            CreatorId = OwnerId, Copy = true, Transfer = true, Modify = true
        };
        public string Name;
        public PrimShape Shape;
        public PrimMaterial Material;
        /// <summary>Centre of the object, world space, metres.</summary>
        public Vector3 Position;
        /// <summary>An all-zero quaternion is treated as identity.</summary>
        public Quaternion Rotation;
        /// <summary>Size per axis in metres.</summary>
        public Vector3 Scale;
        /// <summary>
        /// sRGB RGBA, each channel 0..1: the protocol's convention, the same as a hex code or a
        /// Unity Color from a colour picker. Alpha is linear coverage. The registry linearises
        /// RGB for the shader when the project renders in linear space.
        /// </summary>
        public Color Color;

        /// <summary>The asset on the surface (SPEC 21), empty for none. The colour tints it.</summary>
        public string Texture;

        /// <summary>The mesh asset drawn instead of the shape (SPEC 22), empty for the shape.</summary>
        public string Mesh;
        /// <summary>Avatars collide with it. A non-solid prim still has a trigger collider for picking.</summary>
        public bool Solid;
        public bool Locked;
        /// <summary>Floating text drawn above the object; null or empty means none.</summary>
        public string Text;
        /// <summary>The object has a script, running or failed. Set by the server only.</summary>
        public bool Scripted;
        /// <summary>Its script is running and reacts to a touch (a click outside build mode).</summary>
        public bool Touchable;
        /// <summary>Avatars can sit on it (a click outside build mode); one at a time.</summary>
        public bool Seat;
        /// <summary>
        /// Water (SPEC 18): it never blocks avatars, whatever <see cref="Solid"/> says (its collider is a trigger),
        /// and avatars swim at its top. It looks as its colour and material say.
        /// </summary>
        public bool Water;
        /// <summary>
        /// Linked group (SPEC 19.2): objects with the same non-zero id form one group. 0 means not linked. Set by
        /// the server only; the client changes it with ObjectLink and ObjectUnlink.
        /// </summary>
        public ulong LinkGroup;

        /// <summary>Whether avatars collide with it: solid and not water.</summary>
        public bool Blocks => Solid && !Water;
    }
}
