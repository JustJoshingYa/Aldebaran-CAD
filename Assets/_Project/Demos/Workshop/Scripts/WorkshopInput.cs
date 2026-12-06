using UnityEngine;

namespace CardboardXR.Demos.Workshop
{
    // Which of the user's two pointers: a hand, or the controller in it. The Cardboard has one
    // (Right: the tracked hand, a gamepad, the mouse or the gaze); a Quest has both.
    public enum Hand
    {
        Right = 0,
        Left = 1,
    }

    // Buttons with one meaning on every device. Select (trigger, pinch, gamepad A, mouse) isn't one:
    // it goes through the handler, since a device clicks buttons itself first.
    public enum WorkshopButton
    {
        // Finish what's being drawn, or leave the sketch: controller A, gamepad Y, Enter.
        Confirm,
        // Drop what's being drawn, or clear the selection: controller B, gamepad B, Escape.
        Cancel,
        // Controller X, gamepad left shoulder, Ctrl+Z.
        Undo,
        // Controller Y, gamepad right shoulder, Ctrl+Y.
        Redo,
    }

    // What the Workshop does with a select (a pinch, trigger or click) that didn't land on a button.
    public interface IWorkshopInteraction
    {
        // A select began, pointing at target (or nothing): true to take it, false to let it go on
        // (to Core's placer, say).
        bool TryBeginSelect(Hand hand, GameObject target);

        // The select it took ended. lost: the hand or controller went out of tracking rather than
        // letting go, so the user may still be holding it.
        void EndSelect(Hand hand, bool lost);
    }

    // The Workshop's input, the same on every device, so the CAD code doesn't depend on any one of
    // them: rays to point with, a select that clicks, places and drags, a place to grab from, a few
    // buttons, a dial (a thumbstick, or the mouse wheel) to change numbers with, and haptics. Each
    // device has its own: CoreInput for the Cardboard and the editor, made by Create, and QuestInput
    // (CardboardXR.Quest), which the Quest's host makes. Devices click UI buttons themselves, as each has its own way, and pass the Workshop
    // only selects that didn't land on one.
    public abstract class WorkshopInput : MonoBehaviour
    {
        // Gets the selects that weren't on a button.
        public IWorkshopInteraction Handler { get; set; }

        // Where the user's eyes are, and which way they look.
        public abstract Transform Head { get; }

        // The ray a pointer aims with, in world space; false if that pointer isn't there.
        public abstract bool TryGetRay(Hand hand, out Ray ray);

        // Where a hand or controller holds things, for grabbing a part by reaching for it; false if
        // it can't (the gaze, the mouse).
        public abstract bool TryGetGrip(Hand hand, out Vector3 point);

        // What the pointer's ray is on (a button, a part, a surface), and how far along it, as the
        // device found it this frame.
        public abstract GameObject Target(Hand hand);
        public abstract float TargetDistance(Hand hand);

        // Whether a select is held now.
        public abstract bool IsSelectHeld(Hand hand);

        // Whether the pointer's hand or controller is out of tracking just now.
        public abstract bool IsLost(Hand hand);

        // Went down this frame.
        public abstract bool WasPressed(WorkshopButton button);

        // A thumbstick or the like, -1 to 1 on each axis; the mouse wheel adds Steps instead.
        public abstract Vector2 Dial { get; }

        // Whole clicks of a stepped dial (the mouse wheel) this frame, up positive.
        public virtual int DialSteps => 0;

        // A short buzz, where the device can: a tick when a value or the ray snaps.
        public virtual void Haptic(Hand hand, float amplitude, float seconds) { }

        // Where the drawn ray should end, in meters along it, when the Workshop knows better than
        // what it hit (the sketch plane has no collider); null for what it hit.
        public virtual void SetRayEnd(Hand hand, float? distance) { }

        // Shows the pointer as pressed, while a select the Workshop took is held.
        public virtual void SetPressed(Hand hand, bool pressed) { }

        // Hands everything back to the device's defaults, on leaving the Workshop.
        public abstract void Release();

        // The pointer the user is using now, which the Workshop follows between selects: on the Quest,
        // the controller (or hand) that last pulled its trigger or moved its stick.
        public virtual Hand PrimaryHand => Hand.Right;

        // Where the bench goes when a select with no bench yet points along ray: on a table the
        // device found there, facing the user. False to leave it to Core's placer (on the phone), or
        // when there's nothing to put it on.
        public virtual bool TryFindBenchSpot(Ray ray, out Pose pose)
        {
            pose = default;
            return false;
        }

        // Where ray meets a level surface at height y, within maxDistance, turned to face from there
        // towards head.
        public static bool SpotOnLevel(Ray ray, float y, Vector3 head, float maxDistance, out Pose pose)
        {
            pose = default;
            if (!WorkshopMath.RayToPlane(ray.origin, ray.direction, y, maxDistance, out var distance))
                return false;
            var point = ray.GetPoint(distance);
            pose = new Pose(point, FacingFrom(point, head));
            return true;
        }

        // Level, with +Z from point towards head.
        public static Quaternion FacingFrom(Vector3 point, Vector3 head)
        {
            var toUser = Vector3.ProjectOnPlane(head - point, Vector3.up);
            return toUser.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(toUser.normalized) : Quaternion.identity;
        }

        // For the hint: what the user points and clicks with, such as "hand" or "controller".
        public virtual string PointerName => "hand";

        // For the hints: what selecting is, as an instruction, such as "pinch" or "pull the trigger".
        public virtual string SelectVerb => "pinch";

        // Controllers: a grab button moves parts; select doesn't.
        public virtual bool HasGrabButton(Hand hand) => false;

        // Whether the current select began with the grab button.
        public virtual bool IsGrab(Hand hand) => false;

        // The input for the device the app is running on.
        public static WorkshopInput Create(CoreServices core, Transform parent, Material lineMaterial)
        {
            var input = new GameObject("Workshop Input").AddComponent<CoreInput>();
            input.transform.SetParent(parent, false);
            input.Init(core, lineMaterial);
            return input;
        }
    }

    // A dial turned into steps, as a key repeats: one step as the stick passes k_Threshold, then
    // another every k_RepeatSeconds while it's held over, every k_FastSeconds after k_FastAfter.
    // Pure, for the EditMode tests.
    public class DialStepper
    {
        public const float k_Threshold = 0.5f;
        // Back under this and it's let go.
        public const float k_Release = 0.3f;
        public const float k_RepeatSeconds = 0.3f;
        public const float k_FastSeconds = 0.1f;
        public const float k_FastAfter = 1.2f;

        int m_Direction;
        float m_HeldSince;
        float m_NextStep;

        // Whether the stick is held over, mid-turn.
        public bool Held => m_Direction != 0;

        // The steps (−1, 0 or +1) for the axis's value at a time.
        public int Update(float value, float now)
        {
            var direction = value > k_Threshold ? 1 : value < -k_Threshold ? -1 : 0;
            if (m_Direction != 0 && Mathf.Abs(value) < k_Release)
            {
                m_Direction = 0;
                return 0;
            }
            if (direction == 0 || (m_Direction != 0 && direction != m_Direction))
            {
                if (direction == 0)
                    return 0;
                m_Direction = 0; // flicked straight across: start again that way
            }
            if (m_Direction == 0)
            {
                m_Direction = direction;
                m_HeldSince = now;
                m_NextStep = now + k_RepeatSeconds;
                return direction;
            }
            if (now < m_NextStep)
                return 0;
            m_NextStep = now + (now - m_HeldSince >= k_FastAfter ? k_FastSeconds : k_RepeatSeconds);
            return m_Direction;
        }
    }
}
