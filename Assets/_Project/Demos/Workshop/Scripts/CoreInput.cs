using CardboardXR.Hands;
using UnityEngine;
using UnityEngine.InputSystem;

namespace CardboardXR.Demos.Workshop
{
    // The Workshop's input on CardboardXR's Core: the phone in a Cardboard, and the Unity editor.
    // One pointer (Right), which is, in order: the tracked hand's ray (HandPointer), the mouse (in the
    // editor), or the gaze. Selects come from:
    //   - a pinch, through Core's PinchRouter, which clicks buttons first (this is its Handler);
    //   - a gamepad's A (south) button, a Bluetooth one paired to the phone or one on the computer,
    //     through the same router, as a pinch without a hand;
    //   - the left mouse button, in the editor: Core's pointer already clicks buttons with it (as a
    //     screen tap), so only clicks off buttons come here.
    // A gamepad's stick is the dial and its other buttons the Workshop's (Y confirm, B cancel,
    // shoulders undo and redo), and it buzzes for haptics. The keyboard does the same in the editor
    // (Enter, Escape, Ctrl+Z, Ctrl+Y, arrows) and the mouse wheel steps the dial. Runs after
    // HandPointer and before Core acts on a pinch, so the mouse ray is in place when it does.
    [DefaultExecutionOrder(-111)]
    public class CoreInput : WorkshopInput, IPinchHandler
    {
        // Hand tracking out for longer than this isn't "just lost": the user has put it down.
        const float k_LostWindowSeconds = 2f;

        CoreServices m_Core;
        HandPointer m_Pointer;
        bool m_PinchClaimed;
        // Whether the current select came from the hand, which can also grab by reaching.
        bool m_SelectByHand = true;
        bool m_MouseClaimed;
        bool m_MouseRay;
        bool m_PadSelect;
        float m_LastTracked = float.NegativeInfinity;
        float m_RumbleUntil;
        bool m_Rumbling;
        Object m_LastStuck;

        public void Init(CoreServices core, Material lineMaterial)
        {
            m_Core = core;
            m_Pointer = new GameObject("Hand Pointer").AddComponent<HandPointer>();
            m_Pointer.transform.SetParent(transform, false);
            m_Pointer.Init(core, lineMaterial);
            PinchRouter.Handler = this;
        }

        public override Transform Head => m_Core.Head;

        public override string PointerName =>
            m_Pointer.Active ? "hand" : Gamepad.current != null ? "gamepad" : m_MouseRay ? "mouse" : "gaze";

        public override string SelectVerb =>
            m_Pointer.Active ? "pinch" : Gamepad.current != null ? "press A" : m_MouseRay ? "click" : "pinch";

        public override bool TryGetRay(Hand hand, out Ray ray)
        {
            ray = default;
            if (hand != Hand.Right || m_Core == null)
                return false;
            if (m_Pointer.Active)
                ray = m_Pointer.Ray;
            else if (m_MouseRay && m_Core.Gaze.RayOverride.HasValue)
                ray = m_Core.Gaze.RayOverride.Value;
            else
                ray = new Ray(m_Core.Head.position, m_Core.Head.forward);
            return true;
        }

        public override bool TryGetGrip(Hand hand, out Vector3 point)
        {
            point = default;
            if (hand != Hand.Right || !HandTracked() || !m_SelectByHand)
                return false;
            point = m_Core.HandTracker.PinchPoint;
            return true;
        }

        public override GameObject Target(Hand hand) => hand == Hand.Right ? m_Core.Gaze.Target : null;

        public override float TargetDistance(Hand hand) => m_Core.Gaze.TargetDistance;

        public override bool IsSelectHeld(Hand hand)
        {
            if (hand != Hand.Right)
                return false;
            var pad = Gamepad.current;
            var mouse = Mouse.current;
            return (m_Core.HandRig != null && m_Core.HandRig.IsPinching) ||
                   (pad != null && pad.buttonSouth.isPressed) ||
                   (Application.isEditor && mouse != null && mouse.leftButton.isPressed);
        }

        public override bool IsLost(Hand hand) =>
            hand == Hand.Right && !HandTracked() && Time.unscaledTime - m_LastTracked < k_LostWindowSeconds;

        bool HandTracked()
        {
            var tracker = m_Core.HandTracker;
            return tracker != null && tracker.isActiveAndEnabled && tracker.IsTracking;
        }

        public override bool WasPressed(WorkshopButton button)
        {
            var pad = Gamepad.current;
            var keys = Keyboard.current;
            var ctrl = keys != null && (keys.leftCtrlKey.isPressed || keys.rightCtrlKey.isPressed);
            switch (button)
            {
                case WorkshopButton.Confirm:
                    return (pad != null && pad.buttonNorth.wasPressedThisFrame) ||
                           (keys != null && (keys.enterKey.wasPressedThisFrame || keys.numpadEnterKey.wasPressedThisFrame));
                case WorkshopButton.Cancel:
                    return (pad != null && pad.buttonEast.wasPressedThisFrame) || (keys != null && keys.escapeKey.wasPressedThisFrame);
                case WorkshopButton.Undo:
                    return (pad != null && pad.leftShoulder.wasPressedThisFrame) ||
                           (ctrl && keys.zKey.wasPressedThisFrame && !keys.shiftKey.isPressed);
                case WorkshopButton.Redo:
                    return (pad != null && pad.rightShoulder.wasPressedThisFrame) ||
                           (ctrl && (keys.yKey.wasPressedThisFrame || (keys.zKey.wasPressedThisFrame && keys.shiftKey.isPressed)));
                default:
                    return false;
            }
        }

        public override Vector2 Dial
        {
            get
            {
                var value = Vector2.zero;
                var pad = Gamepad.current;
                if (pad != null)
                {
                    var right = pad.rightStick.ReadValue();
                    var left = pad.leftStick.ReadValue();
                    value = right.sqrMagnitude >= left.sqrMagnitude ? right : left;
                }
                var keys = Keyboard.current;
                if (keys != null && Application.isEditor)
                {
                    if (keys.upArrowKey.isPressed) value.y = 1f;
                    if (keys.downArrowKey.isPressed) value.y = -1f;
                    if (keys.rightArrowKey.isPressed) value.x = 1f;
                    if (keys.leftArrowKey.isPressed) value.x = -1f;
                }
                return value;
            }
        }

        public override int DialSteps
        {
            get
            {
                var mouse = Mouse.current;
                if (mouse == null)
                    return 0;
                var scroll = mouse.scroll.ReadValue().y;
                return scroll > 0f ? 1 : scroll < 0f ? -1 : 0;
            }
        }

        public override void Haptic(Hand hand, float amplitude, float seconds)
        {
            var pad = Gamepad.current;
            if (pad == null)
                return;
            pad.SetMotorSpeeds(amplitude * 0.5f, amplitude);
            m_Rumbling = true;
            m_RumbleUntil = Time.unscaledTime + seconds;
        }

        // On the phone Core's placer finds the table. The editor has no AR to find one with: the bench
        // goes where the pointer meets a pretend table, 45 cm below the eyes.
        public override bool TryFindBenchSpot(Ray ray, out Pose pose)
        {
            pose = default;
            return Application.isEditor && SpotOnLevel(ray, Head.position.y - 0.45f, Head.position, 3f, out pose);
        }

        public override void SetRayEnd(Hand hand, float? distance) => m_Pointer.SetEnd(distance);

        public override void SetPressed(Hand hand, bool pressed) => m_Pointer.Pressed = pressed;

        public override void Release()
        {
            m_Pointer.Release();
            if (m_MouseRay && m_Core != null && m_Core.Gaze != null)
                m_Core.Gaze.RayOverride = null;
            m_MouseRay = false;
            if (ReferenceEquals(PinchRouter.Handler, this))
                PinchRouter.Clear();
            StopRumble();
        }

        void OnDisable() => StopRumble();

        void StopRumble()
        {
            if (!m_Rumbling)
                return;
            m_Rumbling = false;
            Gamepad.current?.SetMotorSpeeds(0f, 0f);
        }

        // ---------- Core's pinches ----------

        public bool TryBeginPinch(GameObject gazeTarget, PinchSource source)
        {
            m_SelectByHand = source == PinchSource.Hand;
            m_PinchClaimed = Handler != null && Handler.TryBeginSelect(Hand.Right, gazeTarget);
            m_SelectByHand = true;
            return m_PinchClaimed;
        }

        public void EndPinch()
        {
            if (!m_PinchClaimed)
                return;
            m_PinchClaimed = false;
            Handler?.EndSelect(Hand.Right, IsLost(Hand.Right));
        }

        // ---------- every frame ----------

        void Update()
        {
            if (m_Core == null)
                return;
            var now = Time.unscaledTime;
            if (HandTracked())
                m_LastTracked = now;

            UpdateMouse();
            UpdatePad();

            // A tick as the ray snaps onto a button.
            var stuck = m_Pointer.Stuck;
            if (stuck != null && stuck != m_LastStuck)
                Haptic(Hand.Right, 0.25f, 0.03f);
            m_LastStuck = stuck;

            if (m_Rumbling && now >= m_RumbleUntil)
                StopRumble();
        }

        // In the editor, the mouse points where the hand isn't: a ray through it from whichever eye's
        // view it's over.
        void UpdateMouse()
        {
            var mouse = Mouse.current;
            var ray = default(Ray);
            var useMouse = Application.isEditor && mouse != null && !m_Pointer.Active && TryMouseRay(mouse, out ray);
            if (useMouse)
            {
                m_Core.Gaze.RayOverride = ray;
            }
            else if (m_MouseRay && !m_Pointer.Active)
            {
                m_Core.Gaze.RayOverride = null;
            }
            m_MouseRay = useMouse;
            if (!useMouse)
                return;

            if (mouse.leftButton.wasPressedThisFrame && !m_MouseClaimed)
            {
                var target = m_Core.Gaze.Target;
                // Core's pointer clicks buttons with the mouse itself.
                if (!PinchRouter.IsButton(target) && Handler != null && Handler.TryBeginSelect(Hand.Right, target))
                    m_MouseClaimed = true;
            }
            if (mouse.leftButton.wasReleasedThisFrame && m_MouseClaimed)
            {
                m_MouseClaimed = false;
                Handler?.EndSelect(Hand.Right, false);
            }
        }

        static bool TryMouseRay(Mouse mouse, out Ray ray)
        {
            ray = default;
            var position = mouse.position.ReadValue();
            foreach (var camera in Camera.allCameras)
            {
                if (camera.targetTexture == null && camera.pixelRect.Contains(position))
                {
                    ray = camera.ScreenPointToRay(position);
                    return true;
                }
            }
            return false;
        }

        // A gamepad's A is a pinch without a hand: Core's router clicks a button under the pointer,
        // or passes it here.
        void UpdatePad()
        {
            var pad = Gamepad.current;
            if (pad == null)
            {
                if (m_PadSelect)
                {
                    m_PadSelect = false;
                    PinchRouter.End();
                }
                return;
            }
            if (pad.buttonSouth.wasPressedThisFrame && !m_PadSelect)
            {
                m_PadSelect = true;
                PinchRouter.Begin(PinchSource.Camera, m_Core.Gaze, false);
            }
            else if (pad.buttonSouth.wasReleasedThisFrame && m_PadSelect)
            {
                m_PadSelect = false;
                PinchRouter.End();
            }
        }
    }
}
