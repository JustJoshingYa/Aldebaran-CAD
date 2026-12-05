using System.Collections.Generic;
using CardboardXR.Interaction;
using CardboardXR.Hands;
using UnityEngine;
using UnityEngine.UI;

namespace CardboardXR.Demos.Workshop
{
    // The hand as a mouse: a ray from the shoulder through the palm, drawn as a line from the hand to
    // what it points at, with a dot there. While the hand is tracked it replaces the gaze as Core's
    // pointer (GazePointer.RayOverride), so pinching clicks what the ray is on (the ring's tools, the
    // panel's buttons) and the Workshop gets the ray's target as the pinch's target, the way a mouse
    // click goes to what's under the cursor. The ray starts at the palm rather than the fingertips,
    // which move as the fingers pinch, and is smoothed, so it stays put while clicking. A shoulder is
    // guessed from the head (on the hand's side of it), which makes the ray point where the arm
    // points. Losing the hand for more than a moment hands pointing back to the gaze.
    //
    // Two things make clicking steadier, since closing the fingers moves the hand (the ray by a median
    // 5.6 degrees on the phone; see AimHistory) and the tracker is noisy:
    //   - Steady clicks: when a pinch starts, the ray is turned back to where it pointed k_AimLookback
    //     seconds before, and Core's pointer looks again along it, so the click goes to what was being
    //     pointed at before the fingers closed. The turn holds while the pinch does (so a drag doesn't
    //     jump) and eases off after. This runs between Core's pinch detection (HandSubsystemFeed) and
    //     Core acting on the pinch (HandInteractorRig), hence the execution order.
    //   - Sticky targets: a ray within k_StickDegrees of a button's middle snaps onto it, and stays
    //     on it until k_UnstickDegrees, so small tools on the ring are easy to hit and hold. Not while a
    //     pinch is held, so drags and drawing go where the hand does.
    [DefaultExecutionOrder(-112)]
    public class HandPointer : MonoBehaviour
    {
        static readonly Color k_Ready = new Color(0.85f, 0.9f, 1f);
        static readonly Color k_Pressed = new Color(1f, 0.85f, 0.2f);
        static readonly int s_BaseColor = Shader.PropertyToID("_BaseColor");

        const float k_LostSeconds = 0.25f;
        const float k_DefaultLength = 1.2f;
        const float k_CursorDegrees = 0.7f;
        // As Core's rig: aim from before the fingers started closing.
        const float k_AimLookback = 0.2f;
        const float k_AimReturnSeconds = 0.1f;
        const float k_StickDegrees = 3.5f;
        const float k_UnstickDegrees = 5f;
        const float k_ButtonScanSeconds = 0.5f;

        // MediaPipe's hand joints: the wrist and the index and middle knuckles make the palm.
        const int k_Wrist = 0, k_IndexKnuckle = 5, k_MiddleKnuckle = 9;

        CoreServices m_Core;
        LineRenderer m_Line;
        Transform m_Cursor;
        Material m_Material;
        readonly OneEuroFilter m_Origin = new(1.5f, 0.8f);
        readonly OneEuroFilter m_Direction = new(1.2f, 0.6f);
        float m_Side = 1f;
        float m_LastSeen = float.NegativeInfinity;
        bool m_Pointing;
        float? m_EndOverride;
        HandSubsystemFeed m_Feed;
        readonly AimHistory m_History = new(0.5f);
        Quaternion m_AimTurn = Quaternion.identity;
        bool m_Holding;
        readonly List<Selectable> m_Buttons = new();
        readonly List<Selectable> m_Scratch = new();
        float m_NextScan;
        Selectable m_Stuck;
        readonly List<Selectable> m_Usable = new();
        readonly List<Vector3> m_Centres = new();

        // Whether the hand is pointing now (else the gaze is).
        public bool Active => m_Pointing;
        // Where it points from and which way, in world space; valid while Active.
        public Ray Ray { get; private set; }
        // Shows the ray as pressed (yellow), while a pinch it began is held.
        public bool Pressed { get; set; }
        // The button the ray is stuck to, or null.
        public Selectable Stuck => m_Stuck;

        public void Init(CoreServices core, Material lineMaterial)
        {
            m_Core = core;
            // Core's pinch detection, to see a pinch start before Core acts on it.
            m_Feed = FindAnyObjectByType<HandSubsystemFeed>();
            m_Line = new GameObject("Hand Ray").AddComponent<LineRenderer>();
            m_Line.transform.SetParent(transform, false);
            m_Line.useWorldSpace = true;
            m_Line.positionCount = 2;
            m_Line.numCapVertices = 2;
            m_Line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            m_Line.receiveShadows = false;
            // A taper from the hand, so it reads as coming out of it.
            m_Line.widthCurve = new AnimationCurve(new Keyframe(0f, 0.004f), new Keyframe(1f, 0.0015f));
            if (lineMaterial != null)
                m_Material = m_Line.sharedMaterial = new Material(lineMaterial);

            var cursor = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            cursor.name = "Hand Ray Cursor";
            Destroy(cursor.GetComponent<Collider>());
            cursor.transform.SetParent(transform, false);
            var renderer = cursor.GetComponent<Renderer>();
            renderer.sharedMaterial = m_Material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            m_Cursor = cursor.transform;
            Show(false);
        }

        // Where the ray ends this frame, in meters along it, when the caller knows better than what
        // Core's pointer hit (such as the sketch plane, which has no collider). Null: what it hit.
        public void SetEnd(float? distance) => m_EndOverride = distance;

        void OnDisable() => Release();

        // Pointing goes back to the gaze.
        public void Release()
        {
            if (m_Core != null && m_Core.Gaze != null)
                m_Core.Gaze.RayOverride = null;
            m_Pointing = false;
            m_Holding = false;
            m_Stuck = null;
            m_AimTurn = Quaternion.identity;
            m_History.Clear();
            Show(false);
        }

        void Show(bool show)
        {
            if (m_Line != null)
                m_Line.enabled = show;
            if (m_Cursor != null)
                m_Cursor.gameObject.SetActive(show);
        }

        // After Core's pinch detection and before Core acts on a pinch (see the execution order).
        void Update()
        {
            if (m_Core == null)
                return;
            var tracker = m_Core.HandTracker;
            var tracking = tracker != null && tracker.isActiveAndEnabled && tracker.IsTracking;
            var now = Time.unscaledTime;
            if (tracking)
            {
                if (!m_Pointing)
                {
                    m_Origin.Reset();
                    m_Direction.Reset();
                }
                m_LastSeen = now;
                m_Pointing = true;
                var joints = tracker.Joints;
                var palm = (joints[k_Wrist] + joints[k_IndexKnuckle] + joints[k_MiddleKnuckle]) / 3f;
                var live = Smooth(PointerMath.ArmRay(m_Core.Head, palm, ref m_Side));
                m_History.Add(now, live);

                var pinching = m_Feed != null ? m_Feed.IsPinching : m_Core.HandRig != null && m_Core.HandRig.IsPinching;
                var begins = pinching && !m_Holding;
                if (begins && m_History.TryGetAt(now - k_AimLookback, out var before))
                    m_AimTurn = Quaternion.FromToRotation(live.direction, before.direction);
                else if (!pinching)
                    m_AimTurn = Quaternion.Slerp(m_AimTurn, Quaternion.identity, 1f - Mathf.Exp(-Time.unscaledDeltaTime / k_AimReturnSeconds));
                m_Holding = pinching;

                var ray = new Ray(live.origin, m_AimTurn * live.direction);
                if (!pinching || begins)
                    ray = Stick(ray, now);
                Ray = ray;
                m_Core.Gaze.RayOverride = ray;
                // Core clicks what its pointer is on, which it last found a frame ago: look again now.
                if (begins)
                    m_Core.Gaze.UpdateGaze();
            }
            else if (m_Pointing && now - m_LastSeen > k_LostSeconds)
            {
                Release();
            }
        }

        // The ray snapped onto a button near it, if there is one.
        Ray Stick(Ray ray, float now)
        {
            if (now >= m_NextScan)
            {
                m_NextScan = now + k_ButtonScanSeconds;
                m_Buttons.Clear();
                foreach (var canvas in GazeCanvas.Active)
                {
                    canvas.GetComponentsInChildren(false, m_Scratch);
                    m_Buttons.AddRange(m_Scratch);
                }
            }

            m_Centres.Clear();
            m_Usable.Clear();
            var stuckIndex = -1;
            foreach (var button in m_Buttons)
            {
                if (button == null || !button.isActiveAndEnabled || !button.IsInteractable())
                    continue;
                if (button == m_Stuck)
                    stuckIndex = m_Usable.Count;
                m_Usable.Add(button);
                m_Centres.Add(button.transform.position);
            }
            var index = PointerMath.StickTo(ray, m_Centres, stuckIndex, k_StickDegrees, k_UnstickDegrees);
            m_Stuck = index >= 0 ? m_Usable[index] : null;
            return index >= 0 ? new Ray(ray.origin, (m_Centres[index] - ray.origin).normalized) : ray;
        }

        Ray Smooth(Ray ray)
        {
            var time = Time.unscaledTimeAsDouble;
            var origin = m_Origin.Filter(ray.origin, time);
            var direction = m_Direction.Filter(ray.direction, time);
            return new Ray(origin, direction.sqrMagnitude > 1e-8f ? direction.normalized : ray.direction);
        }

        // Drawn after Core's pointer has found what the ray is on this frame.
        void LateUpdate()
        {
            if (!m_Pointing)
                return;
            Show(true);
            var gaze = m_Core.Gaze;
            var length = m_EndOverride ?? (gaze.Target != null ? gaze.TargetDistance : k_DefaultLength);
            var end = Ray.GetPoint(length);
            m_Line.SetPosition(0, Ray.origin);
            m_Line.SetPosition(1, end);
            if (m_Material != null)
                m_Material.SetColor(s_BaseColor, Pressed || m_Holding ? k_Pressed : k_Ready);
            var distance = Vector3.Distance(m_Core.Head.position, end);
            m_Cursor.position = end;
            m_Cursor.localScale = Vector3.one * (2f * distance * Mathf.Tan(k_CursorDegrees * 0.5f * Mathf.Deg2Rad));
        }
    }

    public static class PointerMath
    {
        // From the head to a shoulder, in meters: down, and out to the side.
        const float k_ShoulderDrop = 0.17f;
        const float k_ShoulderWidth = 0.17f;
        // Within this of the head's middle (meters) the hand keeps the side it was on.
        const float k_SideDeadZone = 0.04f;

        // From a shoulder guessed from the head, through the palm, starting at the palm. side: +1 for
        // the right shoulder, -1 for the left, kept while the palm is near the head's middle.
        // Which target (by its middle) a ray snaps to: the nearest in angle within stickDegrees, or
        // within unstickDegrees for the one it's already on (stuckIndex), so it doesn't flick off at
        // the edge. -1 for none.
        public static int StickTo(Ray ray, IReadOnlyList<Vector3> centres, int stuckIndex, float stickDegrees, float unstickDegrees)
        {
            var best = -1;
            var bestAngle = float.MaxValue;
            for (var i = 0; i < centres.Count; i++)
            {
                var angle = Vector3.Angle(ray.direction, centres[i] - ray.origin);
                if (angle > (i == stuckIndex ? unstickDegrees : stickDegrees) || angle >= bestAngle)
                    continue;
                best = i;
                bestAngle = angle;
            }
            return best;
        }

        public static Ray ArmRay(Transform head, Vector3 palm, ref float side) =>
            ArmRay(head.position, head.forward, palm, ref side);

        public static Ray ArmRay(Vector3 headPosition, Vector3 headForward, Vector3 palm, ref float side)
        {
            var flat = Vector3.ProjectOnPlane(headForward, Vector3.up);
            if (flat.sqrMagnitude < 1e-6f)
                flat = Vector3.forward;
            var right = Vector3.Cross(Vector3.up, flat.normalized);
            var across = Vector3.Dot(palm - headPosition, right);
            if (Mathf.Abs(across) > k_SideDeadZone)
                side = Mathf.Sign(across);
            var shoulder = headPosition + Vector3.down * k_ShoulderDrop + right * (k_ShoulderWidth * side);
            var direction = palm - shoulder;
            return new Ray(palm, direction.sqrMagnitude > 1e-8f ? direction.normalized : flat.normalized);
        }
    }
}
