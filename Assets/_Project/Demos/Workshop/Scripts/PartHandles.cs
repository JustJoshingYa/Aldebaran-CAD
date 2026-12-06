using UnityEngine;

namespace CardboardXR.Demos.Workshop
{
    // What a handle on the selected part changes.
    public enum HandleKind
    {
        // Arrows out of the part's right side, front and top: its width, depth and height.
        Width,
        Depth,
        Height,
        // The cube on its top front corner: all three at once, keeping its proportions.
        Scale,
        // The knob on the ring round its base: turning it.
        Turn,
    }

    // The handles drawn on the selected part, to resize and turn it by hand: touch one with the
    // controller (or fingers) and squeeze, or point at one and select, then drag. The arrows are
    // red, blue and green for width, depth and height (X, Z, Y, as in most CAD tools), the corner cube
    // white, and the turning ring and its knob yellow. Lives under the parts root, so its positions
    // are the bench's millimetres; the geometry (HandleMath) is pure, for the tests.
    public class PartHandles : MonoBehaviour
    {
        static readonly int s_BaseColor = Shader.PropertyToID("_BaseColor");
        static readonly Color k_Hover = new(1f, 1f, 1f);
        const int k_RingSegments = 64;

        class Handle
        {
            public HandleKind Kind;
            public Transform Root;
            public Transform Grab;
            public Material Material;
            public Color Color;
        }

        readonly Handle[] m_Handles = new Handle[5];
        LineRenderer m_Ring;
        Material m_RingMaterial;
        static Mesh s_Cone;

        // The part the handles are on; null hides them.
        public CadPart Part { get; set; }
        // Lit up: under the pointer or the fingers, or being dragged.
        public HandleKind? Hover { get; set; }

        public void Init(Material lineMaterial)
        {
            m_Handles[(int)HandleKind.Width] = Arrow(HandleKind.Width, new Color(0.95f, 0.3f, 0.3f), lineMaterial);
            m_Handles[(int)HandleKind.Depth] = Arrow(HandleKind.Depth, new Color(0.3f, 0.55f, 1f), lineMaterial);
            m_Handles[(int)HandleKind.Height] = Arrow(HandleKind.Height, new Color(0.35f, 0.9f, 0.4f), lineMaterial);

            var scale = NewHandle(HandleKind.Scale, Color.white, lineMaterial);
            Solid(PrimitiveType.Cube, scale, Vector3.zero, Vector3.one * HandleMath.CubeMm * CadUnits.MetresPerMm);
            m_Handles[(int)HandleKind.Scale] = scale;

            var turn = NewHandle(HandleKind.Turn, new Color(1f, 0.8f, 0.2f), lineMaterial);
            Solid(PrimitiveType.Sphere, turn, Vector3.zero, Vector3.one * HandleMath.KnobMm * 2f * CadUnits.MetresPerMm);
            m_Handles[(int)HandleKind.Turn] = turn;
            m_RingMaterial = lineMaterial != null ? new Material(lineMaterial) : null;
            m_Ring = new GameObject("Turn Ring").AddComponent<LineRenderer>();
            m_Ring.transform.SetParent(transform, false);
            m_Ring.sharedMaterial = m_RingMaterial;
            m_Ring.useWorldSpace = false;
            m_Ring.loop = true;
            m_Ring.positionCount = k_RingSegments;
            m_Ring.widthMultiplier = 0.0015f;
            m_Ring.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            m_Ring.receiveShadows = false;
            SetColor(m_RingMaterial, turn.Color);
            SetVisible(false);
        }

        // Which handle a pointer's target is, if it's one of these.
        public bool TryGet(GameObject target, out HandleKind kind)
        {
            kind = default;
            if (target == null || Part == null || !target.transform.IsChildOf(transform))
                return false;
            foreach (var handle in m_Handles)
            {
                if (target.transform.IsChildOf(handle.Root))
                {
                    kind = handle.Kind;
                    return true;
                }
            }
            return false;
        }

        // The handle nearest a point (bench mm) within reachMm, for grabbing one by touching it.
        public bool TryNearest(Vector3 pointMm, float reachMm, out HandleKind kind)
        {
            kind = default;
            if (Part == null)
                return false;
            var best = reachMm * reachMm;
            var found = false;
            for (var i = 0; i < m_Handles.Length; i++)
            {
                var d = (HandleMath.GrabPoint(Part.Data, (HandleKind)i) - pointMm).sqrMagnitude;
                if (d <= best)
                {
                    best = d;
                    kind = (HandleKind)i;
                    found = true;
                }
            }
            return found;
        }

        void LateUpdate()
        {
            var show = Part != null && Part.gameObject.activeInHierarchy;
            SetVisible(show);
            if (!show)
                return;
            var data = Part.Data;
            foreach (var handle in m_Handles)
            {
                var kind = handle.Kind;
                var lit = Hover == kind;
                SetColor(handle.Material, lit ? k_Hover : handle.Color);
                handle.Grab.localScale = Vector3.one * (lit ? 1.3f : 1f);
                if (kind == HandleKind.Turn)
                {
                    handle.Root.SetLocalPositionAndRotation(HandleMath.GrabPoint(data, kind) * CadUnits.MetresPerMm, Quaternion.identity);
                    continue;
                }
                var start = HandleMath.Start(data, kind) * CadUnits.MetresPerMm;
                var axis = HandleMath.Axis(data, kind);
                handle.Root.SetLocalPositionAndRotation(start, kind == HandleKind.Scale
                    ? Quaternion.Euler(data.rotationDeg)
                    : Quaternion.FromToRotation(Vector3.up, axis));
                if (kind == HandleKind.Scale)
                    handle.Grab.localPosition = Quaternion.Inverse(Quaternion.Euler(data.rotationDeg)) * axis * HandleMath.ScaleGapMm * CadUnits.MetresPerMm;
            }

            // The ring: level, round the part's base.
            var radius = HandleMath.RingRadiusMm(data) * CadUnits.MetresPerMm;
            m_Ring.transform.localPosition = (data.positionMm + Vector3.up * 0.5f) * CadUnits.MetresPerMm;
            for (var i = 0; i < k_RingSegments; i++)
            {
                var a = i * Mathf.PI * 2f / k_RingSegments;
                m_Ring.SetPosition(i, new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * radius);
            }
            SetColor(m_RingMaterial, Hover == HandleKind.Turn ? k_Hover : m_Handles[(int)HandleKind.Turn].Color);
        }

        void SetVisible(bool visible)
        {
            foreach (var handle in m_Handles)
            {
                if (handle.Root.gameObject.activeSelf != visible)
                    handle.Root.gameObject.SetActive(visible);
            }
            m_Ring.enabled = visible;
        }

        static void SetColor(Material material, Color color)
        {
            if (material != null)
                material.SetColor(s_BaseColor, color);
        }

        // ---------- building ----------

        Handle NewHandle(HandleKind kind, Color color, Material lineMaterial)
        {
            var root = new GameObject($"{kind} Handle").transform;
            root.SetParent(transform, false);
            var grab = new GameObject("Grab").transform;
            grab.SetParent(root, false);
            // Generous, so it's easy to point at: the pointers find handles by their colliders.
            var collider = grab.gameObject.AddComponent<SphereCollider>();
            collider.radius = HandleMath.PointReachMm * CadUnits.MetresPerMm;
            var material = lineMaterial != null ? new Material(lineMaterial) : null;
            SetColor(material, color);
            return new Handle { Kind = kind, Root = root, Grab = grab, Material = material, Color = color };
        }

        // An arrow from the face out along +Y of its root: a thin shaft, then a cone, grabbed at the cone.
        Handle Arrow(HandleKind kind, Color color, Material lineMaterial)
        {
            var handle = NewHandle(kind, color, lineMaterial);
            const float m = CadUnits.MetresPerMm;
            var shaftLength = HandleMath.ArrowMm - HandleMath.TipMm * 0.5f;
            var shaft = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            Object.Destroy(shaft.GetComponent<Collider>());
            shaft.name = "Shaft";
            shaft.transform.SetParent(handle.Root, false);
            shaft.transform.localPosition = Vector3.up * shaftLength * 0.5f * m;
            // Unity's cylinder is 2 units tall.
            shaft.transform.localScale = new Vector3(1.6f * m, shaftLength * 0.5f * m, 1.6f * m);
            Style(shaft, handle.Material);

            handle.Grab.localPosition = Vector3.up * (HandleMath.ArrowMm - HandleMath.TipMm * 0.5f) * m;
            var tip = new GameObject("Tip", typeof(MeshFilter), typeof(MeshRenderer));
            tip.transform.SetParent(handle.Grab, false);
            tip.transform.localPosition = Vector3.down * HandleMath.TipMm * 0.5f * m;
            tip.transform.localScale = new Vector3(HandleMath.TipRadiusMm * m, HandleMath.TipMm * m, HandleMath.TipRadiusMm * m);
            tip.GetComponent<MeshFilter>().sharedMesh = Cone();
            Style(tip, handle.Material);
            return handle;
        }

        static void Solid(PrimitiveType type, Handle handle, Vector3 position, Vector3 size)
        {
            var solid = GameObject.CreatePrimitive(type);
            Object.Destroy(solid.GetComponent<Collider>());
            solid.transform.SetParent(handle.Grab, false);
            solid.transform.localPosition = position;
            solid.transform.localScale = size;
            Style(solid, handle.Material);
        }

        static void Style(GameObject go, Material material)
        {
            var renderer = go.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }

        // A cone of radius 1 and height 1, base at y = 0, point up.
        static Mesh Cone()
        {
            if (s_Cone != null)
                return s_Cone;
            const int sides = 16;
            var vertices = new Vector3[sides + 2];
            var triangles = new int[sides * 6];
            vertices[sides] = Vector3.up;
            vertices[sides + 1] = Vector3.zero;
            for (var i = 0; i < sides; i++)
            {
                var a = i * Mathf.PI * 2f / sides;
                vertices[i] = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                var next = (i + 1) % sides;
                triangles[i * 6 + 0] = i;
                triangles[i * 6 + 1] = sides;
                triangles[i * 6 + 2] = next;
                triangles[i * 6 + 3] = i;
                triangles[i * 6 + 4] = next;
                triangles[i * 6 + 5] = sides + 1;
            }
            s_Cone = new Mesh { name = "Handle Cone", vertices = vertices, triangles = triangles };
            s_Cone.RecalculateNormals();
            s_Cone.RecalculateBounds();
            return s_Cone;
        }
    }

    // Where the handles are on a part, and what dragging one does to it, in the bench's millimetres.
    // Pure, for the EditMode tests.
    public static class HandleMath
    {
        // From the face to the arrow's tip.
        public const float GapMm = 6f;
        public const float ArrowMm = 26f;
        public const float TipMm = 9f;
        public const float TipRadiusMm = 4.5f;
        public const float CubeMm = 8f;
        public const float ScaleGapMm = 10f;
        public const float KnobMm = 6f;
        // How near a pointer's ray, or the fingers, must come to a handle.
        public const float PointReachMm = 12f;
        public const float TouchReachMm = 22f;

        static readonly Vector3 k_KnobDirection = new Vector3(-1f, 0f, -1f).normalized;

        public static Vector3 Center(PartData data) =>
            data.positionMm + Quaternion.Euler(data.rotationDeg) * Vector3.up * (data.sizeMm.y * 0.5f);

        // Which way a handle drags (outwards), for the arrows and the corner.
        public static Vector3 Axis(PartData data, HandleKind kind)
        {
            var turn = Quaternion.Euler(data.rotationDeg);
            var s = data.sizeMm;
            return kind switch
            {
                HandleKind.Width => turn * Vector3.right,
                HandleKind.Depth => turn * Vector3.back, // the front, which faces the user
                HandleKind.Height => turn * Vector3.up,
                HandleKind.Scale => (turn * new Vector3(s.x, s.y, -s.z)).normalized,
                _ => Vector3.up,
            };
        }

        // Where an arrow starts, on the part's face; the corner itself for Scale.
        public static Vector3 Start(PartData data, HandleKind kind)
        {
            var turn = Quaternion.Euler(data.rotationDeg);
            var s = data.sizeMm;
            var center = Center(data);
            return kind switch
            {
                HandleKind.Width => center + turn * Vector3.right * (s.x * 0.5f + GapMm),
                HandleKind.Depth => center + turn * Vector3.back * (s.z * 0.5f + GapMm),
                HandleKind.Height => data.positionMm + turn * Vector3.up * (s.y + GapMm),
                HandleKind.Scale => center + turn * new Vector3(s.x * 0.5f, s.y * 0.5f, -s.z * 0.5f),
                _ => GrabPoint(data, kind),
            };
        }

        public static float RingRadiusMm(PartData data) =>
            0.5f * new Vector2(data.sizeMm.x, data.sizeMm.z).magnitude + GapMm + 6f;

        // Where a handle is grabbed: an arrow's tip, the corner's cube, the ring's knob (on the
        // part's front left, turning with it).
        public static Vector3 GrabPoint(PartData data, HandleKind kind) => kind switch
        {
            HandleKind.Scale => Start(data, kind) + Axis(data, kind) * ScaleGapMm,
            HandleKind.Turn => data.positionMm + Vector3.up * 0.5f +
                               Quaternion.Euler(0f, data.rotationDeg.y, 0f) * k_KnobDirection * RingRadiusMm(data),
            _ => Start(data, kind) + Axis(data, kind) * (ArrowMm - TipMm * 0.5f),
        };

        // The part after dragging a handle from grabMm to nowMm, from how it was when grabbed. The
        // arrows move their face with the pointer (width and depth grow on both sides, so the part
        // stays centred; height grows upwards), the corner scales the whole part about its middle,
        // and the knob turns it about its base. Sizes snap to the grid, angles to the angle step.
        public static PartData Drag(HandleKind kind, PartData start, Vector3 grabMm, Vector3 nowMm)
        {
            var data = start;
            var along = Vector3.Dot(nowMm - grabMm, Axis(start, kind));
            switch (kind)
            {
                case HandleKind.Width:
                    data.sizeMm.x = CadSnap.Size(start.sizeMm.x + 2f * along);
                    break;
                case HandleKind.Depth:
                    data.sizeMm.z = CadSnap.Size(start.sizeMm.z + 2f * along);
                    break;
                case HandleKind.Height:
                    data.sizeMm.y = CadSnap.Size(start.sizeMm.y + along);
                    break;
                case HandleKind.Scale:
                {
                    var axis = Axis(start, kind);
                    var center = Center(start);
                    var from = Vector3.Dot(grabMm - center, axis);
                    var to = Vector3.Dot(nowMm - center, axis);
                    if (from < 1f)
                        break;
                    var factor = Mathf.Max(0.05f, to / from);
                    // The largest side snaps to the grid; the others keep their proportion to it.
                    var largest = Mathf.Max(start.sizeMm.x, Mathf.Max(start.sizeMm.y, start.sizeMm.z));
                    factor = CadSnap.Size(largest * factor) / largest;
                    data.sizeMm = new Vector3(Tenth(start.sizeMm.x * factor), Tenth(start.sizeMm.y * factor), Tenth(start.sizeMm.z * factor));
                    break;
                }
                case HandleKind.Turn:
                {
                    var from = Vector3.ProjectOnPlane(grabMm - start.positionMm, Vector3.up);
                    var to = Vector3.ProjectOnPlane(nowMm - start.positionMm, Vector3.up);
                    if (from.sqrMagnitude < 1f || to.sqrMagnitude < 1f)
                        break;
                    data.rotationDeg.y = CadSnap.Angle(start.rotationDeg.y + Vector3.SignedAngle(from, to, Vector3.up));
                    break;
                }
            }
            return data;
        }

        static float Tenth(float mm) => Mathf.Max(CadSnap.MinSizeMm, Mathf.Round(mm * 10f) / 10f);

        // The point on the line through point along direction (unit) nearest a ray, for dragging an
        // arrow by pointing: false if the ray runs along the line, or the point is behind it.
        public static bool ClosestOnLine(Vector3 point, Vector3 direction, Vector3 rayOrigin, Vector3 rayDirection, out Vector3 closest)
        {
            closest = point;
            var w = point - rayOrigin;
            var b = Vector3.Dot(direction, rayDirection);
            var d = Vector3.Dot(direction, w);
            var e = Vector3.Dot(rayDirection, w);
            var denominator = 1f - b * b;
            if (denominator < 1e-3f)
                return false;
            var s = (b * e - d) / denominator;
            var t = (e - b * d) / denominator;
            if (t <= 0f)
                return false;
            closest = point + direction * s;
            return true;
        }

        // What the readout says while a handle is dragged.
        public static string Describe(HandleKind kind, PartData data) => kind switch
        {
            HandleKind.Width => $"Width {CadUnits.Mm(data.sizeMm.x)} mm",
            HandleKind.Depth => $"Depth {CadUnits.Mm(data.sizeMm.z)} mm",
            HandleKind.Height => $"Height {CadUnits.Mm(data.sizeMm.y)} mm",
            HandleKind.Scale => $"{CadUnits.Mm(data.sizeMm.x)} × {CadUnits.Mm(data.sizeMm.z)} × {CadUnits.Mm(data.sizeMm.y)} mm",
            _ => $"Turned {CadUnits.Mm(data.rotationDeg.y)}°",
        };
    }
}
