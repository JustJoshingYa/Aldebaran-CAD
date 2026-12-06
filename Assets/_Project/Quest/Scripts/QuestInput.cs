using System.Collections.Generic;
using CardboardXR.Demos.Workshop;
using CardboardXR.Hands;
using CardboardXR.Interaction;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.XR;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;
using UnityEngine.XR.Hands;

namespace CardboardXR.Quest
{
    // The Workshop's input on a Quest: two pointers, one per hand, each the controller in it or, with
    // the controller put down, the tracked hand itself.
    //   - Controllers: the ray comes from the controller's aim pose. Trigger selects; grip, aimed
    //     at or touching a part, moves it. A confirms, B cancels, X undoes and
    //     Y redoes. Either stick is the dial. Ticks on the controller as its ray reaches a button
    //     and as the dial steps.
    //   - Hands: the ray runs from a shoulder guessed from the head through the hand (as the phone's
    //     HandPointer does), smoothed; a pinch selects, and grabs a part the fingers are at.
    // Each pointer clicks UI buttons itself, through a GazePointer of its own (Core's world-UI pointer,
    // which sends the UI's events), and passes the Workshop only selects that weren't on a button.
    // The Workshop follows the pointer last used (PrimaryHand). Runs before the GazePointers, so each
    // has its ray for the frame.
    [DefaultExecutionOrder(-111)]
    public class QuestInput : WorkshopInput
    {
        // Trigger and grip: pressed past the first, let go under the second.
        const float k_PressAxis = 0.55f;
        const float k_ReleaseAxis = 0.35f;
        // Fingertips this close (meters) pinch; this far apart let go.
        const float k_PinchClose = 0.015f;
        const float k_PinchOpen = 0.03f;
        // A hand out of tracking for less than this is lost, not put away.
        const float k_LostWindowSeconds = 1f;
        // As Core's PinchRouter: a hand's pinch seen twice in a blink clicks once.
        const float k_ClickLockoutSeconds = 0.35f;
        // How far a ray draws when it's on nothing.
        const float k_IdleRayMetres = 1.2f;
        // A pretend table this high off the floor, without the room's planes.
        const float k_TableMetres = 0.74f;
        const float k_MaxBenchMetres = 3f;
        // A controller touches things this far ahead of its aim point.
        const float k_TouchAheadMetres = 0.02f;

        static readonly List<XRHandSubsystem> s_HandSubsystems = new();
        static readonly List<ARRaycastHit> s_Hits = new();

        class Pointer
        {
            public Hand Hand;
            public GazePointer Ui;
            public LineRenderer Line;
            public Transform Cursor;
            // From a controller (true) or a hand (false), this frame.
            public bool Controller;
            public bool Tracked;
            public Ray Ray;
            public Vector3 Grip;
            public bool Held;
            public bool TriggerHeld;
            public bool GripHeld;
            // This select began with grip alone.
            public bool Grabbing;
            public bool Claimed;
            public bool Pressed;
            public float? RayEnd;
            public float LastTracked = float.NegativeInfinity;
            public float LastClick = float.NegativeInfinity;
            public Object LastTarget;
            // The hand's ray: smoothed, from the shoulder on its side.
            public readonly OneEuroFilter Smoothing = new(1.5f, 2f);
            public float Side;
        }

        XROrigin m_Origin;
        ARRaycastManager m_Raycaster;
        ARPlaneManager m_Planes;
        readonly Pointer[] m_Pointers = new Pointer[2];
        Hand m_Primary = Hand.Right;
        bool m_Released;
        string m_LastSpot;

        public void Init(XROrigin origin, ARRaycastManager raycaster, ARPlaneManager planes, Material lineMaterial)
        {
            m_Origin = origin;
            m_Raycaster = raycaster;
            m_Planes = planes;
            m_Pointers[(int)Hand.Right] = MakePointer(Hand.Right, lineMaterial);
            m_Pointers[(int)Hand.Left] = MakePointer(Hand.Left, lineMaterial);
        }

        Pointer MakePointer(Hand hand, Material material)
        {
            var root = new GameObject($"{hand} Pointer");
            root.transform.SetParent(transform, false);
            var line = root.AddComponent<LineRenderer>();
            line.sharedMaterial = material;
            line.useWorldSpace = true;
            line.positionCount = 2;
            line.widthCurve = new AnimationCurve(new Keyframe(0f, 0.0015f), new Keyframe(1f, 0.004f));
            line.numCapVertices = 2;
            line.enabled = false;

            var cursor = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Destroy(cursor.GetComponent<Collider>());
            cursor.name = "Cursor";
            cursor.transform.SetParent(root.transform, false);
            cursor.transform.localScale = Vector3.one * 0.008f;
            cursor.GetComponent<MeshRenderer>().sharedMaterial = material;
            cursor.SetActive(false);

            var ui = new GameObject("UI Pointer").AddComponent<GazePointer>();
            ui.transform.SetParent(root.transform, false);
            return new Pointer { Hand = hand, Ui = ui, Line = line, Cursor = cursor.transform, Side = hand == Hand.Right ? 1f : -1f };
        }

        Transform TrackingSpace => m_Origin.CameraFloorOffsetObject != null ? m_Origin.CameraFloorOffsetObject.transform : m_Origin.transform;

        public override Transform Head => m_Origin.Camera.transform;

        public override Hand PrimaryHand => m_Primary;

        public override string PointerName => m_Pointers[(int)m_Primary].Controller ? "controller" : "hand";

        public override string SelectVerb => m_Pointers[(int)m_Primary].Controller ? "pull the trigger" : "pinch";

        public override bool HasGrabButton(Hand hand) => m_Pointers[(int)hand].Controller;

        public override bool IsGrab(Hand hand) => m_Pointers[(int)hand].Controller && m_Pointers[(int)hand].Grabbing;

        public override bool TryGetRay(Hand hand, out Ray ray)
        {
            var pointer = m_Pointers[(int)hand];
            ray = pointer.Ray;
            return pointer.Tracked;
        }

        public override bool TryGetGrip(Hand hand, out Vector3 point)
        {
            var pointer = m_Pointers[(int)hand];
            point = pointer.Grip;
            return pointer.Tracked;
        }

        public override GameObject Target(Hand hand) => m_Pointers[(int)hand].Ui.Target;

        public override float TargetDistance(Hand hand) => m_Pointers[(int)hand].Ui.TargetDistance;

        public override bool IsSelectHeld(Hand hand) => m_Pointers[(int)hand].Held;

        public override bool IsLost(Hand hand)
        {
            var pointer = m_Pointers[(int)hand];
            return !pointer.Tracked && Time.unscaledTime - pointer.LastTracked < k_LostWindowSeconds;
        }

        public override bool WasPressed(WorkshopButton button) => button switch
        {
            WorkshopButton.Confirm => Pressed(XRController.rightHand, "primaryButton"),
            WorkshopButton.Cancel => Pressed(XRController.rightHand, "secondaryButton"),
            WorkshopButton.Undo => Pressed(XRController.leftHand, "primaryButton"),
            WorkshopButton.Redo => Pressed(XRController.leftHand, "secondaryButton"),
            _ => false,
        };

        static bool Pressed(InputDevice device, string control) =>
            device != null && device.TryGetChildControl<ButtonControl>(control) is { } button && button.wasPressedThisFrame;

        // The stick pushed furthest, of the two.
        public override Vector2 Dial
        {
            get
            {
                var right = Stick(XRController.rightHand);
                var left = Stick(XRController.leftHand);
                return right.sqrMagnitude >= left.sqrMagnitude ? right : left;
            }
        }

        static Vector2 Stick(InputDevice device) =>
            device != null && device.TryGetChildControl<Vector2Control>("thumbstick") is { } stick ? stick.ReadValue() : Vector2.zero;

        public override void Haptic(Hand hand, float amplitude, float seconds)
        {
            if (Device(hand) is XRControllerWithRumble rumble)
                rumble.SendImpulse(amplitude, seconds);
        }

        public override void SetRayEnd(Hand hand, float? distance) => m_Pointers[(int)hand].RayEnd = distance;

        public override void SetPressed(Hand hand, bool pressed) => m_Pointers[(int)hand].Pressed = pressed;

        public override void Release()
        {
            m_Released = true;
            foreach (var pointer in m_Pointers)
            {
                if (pointer == null)
                    continue;
                pointer.Line.enabled = false;
                pointer.Cursor.gameObject.SetActive(false);
                pointer.Ui.enabled = false;
            }
        }

        // On a horizontal plane of the room, where the ray meets it; without one (no permission, or
        // the room isn't set up), on a pretend table at a table's height.
        public override bool TryFindBenchSpot(Ray ray, out Pose pose)
        {
            var head = Head.position;
            if (m_Raycaster != null && m_Planes != null && m_Planes.enabled &&
                m_Raycaster.Raycast(ray, s_Hits, TrackableType.PlaneWithinPolygon))
            {
                foreach (var hit in s_Hits)
                {
                    var plane = m_Planes.GetPlane(hit.trackableId);
                    if (plane == null || plane.alignment != PlaneAlignment.HorizontalUp || hit.distance > k_MaxBenchMetres)
                        continue;
                    pose = new Pose(hit.pose.position, FacingFrom(hit.pose.position, head));
                    LogSpot($"on a {plane.classifications} plane");
                    return true;
                }
            }
            // The origin is on the floor (floor tracking), so a table is at a fixed height above it.
            var floor = TrackingSpace.position.y;
            var tableY = head.y - floor > 1f ? floor + k_TableMetres : head.y - 0.45f;
            if (!SpotOnLevel(ray, tableY, head, k_MaxBenchMetres, out pose))
                return false;
            LogSpot("on a pretend table (no plane there)");
            return true;
        }

        // The Workshop asks every frame, for its outline: logs only when the answer changes.
        void LogSpot(string spot)
        {
            if (spot == m_LastSpot)
                return;
            m_LastSpot = spot;
            Debug.Log($"[Quest] The bench would go {spot}");
        }

        static XRController Device(Hand hand) => hand == Hand.Right ? XRController.rightHand : XRController.leftHand;

        // ---------- every frame ----------

        void Update()
        {
            if (m_Released || m_Origin == null)
                return;
            var hands = RunningHands();
            var now = Time.unscaledTime;
            foreach (var pointer in m_Pointers)
            {
                var wasHeld = pointer.Held;
                var held = Track(pointer, hands, now);
                pointer.Ui.RayOverride = pointer.Tracked ? pointer.Ray : new Ray(Vector3.down * 1000f, Vector3.down);
                pointer.Ui.UpdateGaze();

                if (held && !wasHeld)
                    BeginSelect(pointer, now);
                else if (!held && wasHeld)
                    EndSelect(pointer, lost: !pointer.Tracked);
                pointer.Held = held;

                if (pointer.Controller && Stick(Device(pointer.Hand)).sqrMagnitude > 0.25f)
                    m_Primary = pointer.Hand;

                // A tick as the ray reaches a button.
                var target = pointer.Ui.Target;
                if (target != null && target != pointer.LastTarget && PinchRouter.IsButton(target))
                    Haptic(pointer.Hand, 0.2f, 0.02f);
                pointer.LastTarget = target;

                Draw(pointer);
            }
        }

        // Where the pointer is this frame, from its controller or else its hand, and whether its select
        // is held.
        bool Track(Pointer pointer, XRHandSubsystem hands, float now)
        {
            var space = TrackingSpace;
            var device = Device(pointer.Hand);
            if (device != null && IsTracked(device) &&
                TryPose(device, "pointerPosition", "pointerRotation", out var aimPosition, out var aimRotation))
            {
                pointer.Controller = true;
                pointer.Tracked = true;
                pointer.LastTracked = now;
                pointer.Ray = new Ray(space.TransformPoint(aimPosition), space.rotation * aimRotation * Vector3.forward);
                // What touches things is the controller's nose, just ahead of its aim point, not the
                // middle of the handle in the palm.
                pointer.Grip = pointer.Ray.GetPoint(k_TouchAheadMetres);
                pointer.TriggerHeld = Axis(device, "trigger", pointer.TriggerHeld);
                pointer.GripHeld = Axis(device, "grip", pointer.GripHeld);
                if (!pointer.Held)
                    pointer.Grabbing = pointer.GripHeld && !pointer.TriggerHeld;
                return pointer.TriggerHeld || pointer.GripHeld;
            }

            pointer.Controller = false;
            pointer.Grabbing = false;
            var hand = hands == null ? default : pointer.Hand == Hand.Right ? hands.rightHand : hands.leftHand;
            if (hands != null && hand.isTracked &&
                hand.GetJoint(XRHandJointID.IndexTip).TryGetPose(out var index) &&
                hand.GetJoint(XRHandJointID.ThumbTip).TryGetPose(out var thumb))
            {
                var indexTip = space.TransformPoint(index.position);
                var thumbTip = space.TransformPoint(thumb.position);
                var pinchPoint = (indexTip + thumbTip) * 0.5f;
                var palm = hand.GetJoint(XRHandJointID.Palm).TryGetPose(out var palmPose) ? space.TransformPoint(palmPose.position) : pinchPoint;
                if (!pointer.Tracked)
                    pointer.Smoothing.Reset();
                var smoothed = pointer.Smoothing.Filter(palm, Time.unscaledTimeAsDouble);
                var ray = PointerMath.ArmRay(Head, smoothed, ref pointer.Side);
                pointer.Tracked = true;
                pointer.LastTracked = now;
                pointer.Ray = new Ray(pinchPoint, ray.direction);
                pointer.Grip = pinchPoint;
                var gap = Vector3.Distance(indexTip, thumbTip);
                return pointer.Held ? gap < k_PinchOpen : gap < k_PinchClose;
            }

            pointer.Tracked = false;
            return false;
        }

        // Buttons click as the select starts, as a pinch does on the phone; anything else goes to the
        // Workshop.
        void BeginSelect(Pointer pointer, float now)
        {
            m_Primary = pointer.Hand;
            var target = pointer.Ui.Target;
            // Grip grabs parts; it doesn't press buttons.
            if (PinchRouter.IsButton(target) && !pointer.Grabbing)
            {
                pointer.Claimed = false;
                if (!pointer.Controller && now - pointer.LastClick < k_ClickLockoutSeconds)
                    return;
                pointer.LastClick = now;
                pointer.Ui.TriggerDown();
                pointer.Ui.TriggerUp();
                Haptic(pointer.Hand, 0.5f, 0.03f);
                return;
            }
            pointer.Claimed = Handler != null && Handler.TryBeginSelect(pointer.Hand, target);
        }

        void EndSelect(Pointer pointer, bool lost)
        {
            if (!pointer.Claimed)
                return;
            pointer.Claimed = false;
            Handler?.EndSelect(pointer.Hand, lost);
        }

        void Draw(Pointer pointer)
        {
            var show = pointer.Tracked;
            pointer.Line.enabled = show;
            pointer.Cursor.gameObject.SetActive(show);
            if (!show)
                return;
            var onSomething = pointer.Ui.Target != null;
            var length = pointer.RayEnd ?? (onSomething ? pointer.Ui.TargetDistance : k_IdleRayMetres);
            var end = pointer.Ray.GetPoint(length);
            pointer.Line.SetPosition(0, pointer.Ray.origin);
            pointer.Line.SetPosition(1, end);
            var color = pointer.Pressed || pointer.Held ? new Color(0.55f, 0.75f, 1f) : new Color(1f, 1f, 1f, 0.8f);
            pointer.Line.startColor = new Color(color.r, color.g, color.b, 0.15f);
            pointer.Line.endColor = color;
            pointer.Cursor.position = end;
            pointer.Cursor.gameObject.SetActive(onSomething || pointer.RayEnd.HasValue);
        }

        // ---------- devices ----------

        static XRHandSubsystem RunningHands()
        {
            SubsystemManager.GetSubsystems(s_HandSubsystems);
            foreach (var subsystem in s_HandSubsystems)
            {
                if (subsystem.running)
                    return subsystem;
            }
            return null;
        }

        static bool IsTracked(InputDevice device) =>
            device.TryGetChildControl<ButtonControl>("isTracked") is not { } tracked || tracked.isPressed;

        static bool TryPose(InputDevice device, string position, string rotation, out Vector3 p, out Quaternion r)
        {
            p = default;
            r = Quaternion.identity;
            if (device.TryGetChildControl<Vector3Control>(position) is not { } positionControl ||
                device.TryGetChildControl<QuaternionControl>(rotation) is not { } rotationControl)
                return false;
            p = positionControl.ReadValue();
            r = rotationControl.ReadValue();
            return true;
        }

        // A trigger or grip, with a gap between pressing and letting go so it doesn't chatter.
        static bool Axis(InputDevice device, string control, bool wasHeld) =>
            device.TryGetChildControl<AxisControl>(control) is { } axis &&
            axis.ReadValue() > (wasHeld ? k_ReleaseAxis : k_PressAxis);
    }
}
