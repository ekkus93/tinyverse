using System;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Tinyverse.World
{
    /// <summary>One frame of pointer input for <see cref="TouchController"/>.</summary>
    public struct TouchInputFrame
    {
        /// <summary>A pointer exists and is free (not locked by mouse-look).</summary>
        public bool HasPointer;
        /// <summary>Pointer position in screen pixels, origin bottom-left.</summary>
        public Vector2 Pointer;
        /// <summary>The left button went down this frame.</summary>
        public bool PrimaryPressed;
    }

    public interface ITouchInput
    {
        TouchInputFrame Poll();
    }

    /// <summary>
    /// The mouse through the Input System, with actions created in code. While the cursor is locked (the orbit
    /// camera's mouse-look) the pointer is reported as absent.
    /// </summary>
    public sealed class InputSystemTouchInput : ITouchInput, IDisposable
    {
        readonly InputAction point;
        readonly InputAction primary;

        public InputSystemTouchInput()
        {
            point = new InputAction("TouchPoint", InputActionType.Value, "<Pointer>/position", expectedControlType: "Vector2");
            primary = new InputAction("TouchPrimary", InputActionType.Button, "<Mouse>/leftButton");
            point.Enable();
            primary.Enable();
        }

        public TouchInputFrame Poll() => new TouchInputFrame
        {
            HasPointer = Pointer.current != null && Cursor.lockState != CursorLockMode.Locked,
            Pointer = point.ReadValue<Vector2>(),
            PrimaryPressed = primary.WasPressedThisFrame(),
        };

        public void Dispose()
        {
            point.Dispose();
            primary.Dispose();
        }
    }

    /// <summary>Input set from code, for tests. A click is delivered by the next <see cref="Poll"/> only.</summary>
    public sealed class ScriptedTouchInput : ITouchInput
    {
        bool clickQueued;

        public bool HasPointer { get; set; } = true;
        public Vector2 Pointer { get; set; }

        /// <summary>Presses the left button; it counts as pressed in the next poll only.</summary>
        public void Click() => clickQueued = true;

        public TouchInputFrame Poll()
        {
            var f = new TouchInputFrame { HasPointer = HasPointer, Pointer = Pointer, PrimaryPressed = clickQueued };
            clickQueued = false;
            return f;
        }
    }
}
