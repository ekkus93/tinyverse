using System;
using System.Collections.Generic;
using Tinyverse.World;
using UnityEngine;
using UnityEngine.Rendering;

namespace Tinyverse.Building
{
    // Gizmo layout, picking and placement (BuildController is split across BuildController*.cs).
    public sealed partial class BuildController
    {
        // ------------------------------------------------------------------ gizmo layout

        // ------------------------------------------------------------------ picking

        // ------------------------------------------------------------------ placement

        internal int RequestCreate(PrimData d)
        {
            d.Id = 0;
            int token = nextToken++;
            createTokens[token] = d;
            CreateRequested?.Invoke(d, token);
            return token;
        }

    }
}
