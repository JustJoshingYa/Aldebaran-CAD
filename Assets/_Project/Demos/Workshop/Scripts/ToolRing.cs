using System;
using System.Collections.Generic;
using CardboardXR.UI;
using UnityEngine;
using UnityEngine.Events;

namespace CardboardXR.Demos.Workshop
{
    // The Workshop's menu bar, as a ring orbiting the user: a faint circle around them at a fixed
    // pitch, with the current toolbar's groups of tools on an arc of it, facing in, centred on where
    // they're working (the bench once it's down, otherwise where they look, re-centring once they've
    // turned well away). Like Onshape's toolbar there's one bar per mode (the part studio's, the
    // sketch's) and Show switches between them; tools are grouped with gaps between groups. Each
    // group is its own flat panel on the ring, so the arc curves with the ring. Other panels can ride
    // along on it (Attach), so they stay put relative to the tools. Tools are clicked like any button:
    // look and pinch.
    public class ToolRing : MonoBehaviour
    {
        public const float k_ItemWidthDp = 76f;
        const float k_PaddingDp = 8f;
        const float k_HeightDp = 92f;
        const float k_GroupGapDegrees = 2.5f;
        // Without a work point the ring turns to the head once it's this far away.
        const float k_RecentreDegrees = 35f;
        const int k_CircleSegments = 96;

        public struct Tool
        {
            public string Id;
            public string Icon;
            public string Label;
            public UnityAction OnClick;

            public Tool(string id, string icon, string label, UnityAction onClick)
            {
                Id = id;
                Icon = icon;
                Label = label;
                OnClick = onClick;
            }
        }

        class Bar
        {
            public GameObject Root;
            public readonly List<RectTransform> Groups = new();
            public float[] Yaws = Array.Empty<float>();
            public float HalfArcDegrees;
        }

        class Attached
        {
            public Transform Panel;
            public float Yaw, Pitch, Distance;
        }

        [SerializeField] float m_Radius = 0.9f;
        [Tooltip("Degrees above (+) or below (-) the eyes.")]
        [SerializeField] float m_Pitch = -4f;

        Transform m_Head;
        readonly Dictionary<string, Bar> m_Bars = new();
        readonly Dictionary<string, List<M3Button>> m_Tools = new();
        readonly List<Attached> m_Attached = new();
        Bar m_Current;
        LineRenderer m_Circle, m_Arc;
        Vector3 m_Centre;
        float m_Yaw, m_FreeYaw;
        bool m_Started;

        // Where the user is working, in world space, or null to follow the head.
        public Vector3? WorkPoint { get; set; }
        public string CurrentBar { get; private set; }
        public float Yaw => m_Yaw;

        public void Init(Transform head, Material ringMaterial)
        {
            m_Head = head;
            m_Circle = NewLine("Ring", ringMaterial, new Color(0.10f, 0.13f, 0.20f), 0.002f);
            m_Arc = NewLine("Ring Arc", ringMaterial, new Color(0.45f, 0.55f, 0.95f), 0.003f);
            m_Circle.positionCount = k_CircleSegments;
            m_Circle.loop = true;
        }

        LineRenderer NewLine(string name, Material material, Color color, float width)
        {
            var line = new GameObject(name).AddComponent<LineRenderer>();
            line.transform.SetParent(transform, false);
            line.useWorldSpace = true;
            if (material != null)
            {
                // Additive: dim colours read as faint lines over the room.
                line.sharedMaterial = new Material(material) { mainTexture = null };
                line.sharedMaterial.SetColor("_BaseColor", color);
            }
            line.widthMultiplier = width;
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.receiveShadows = false;
            return line;
        }

        // A toolbar, from its groups of tools, left to right. Hidden until shown.
        public void AddBar(string name, params Tool[][] groups)
        {
            var bar = new Bar { Root = new GameObject($"{name} Bar") };
            bar.Root.transform.SetParent(transform, false);
            var widths = new List<float>();
            for (var g = 0; g < groups.Length; g++)
            {
                var tools = groups[g];
                var widthDp = tools.Length * k_ItemWidthDp + 2f * k_PaddingDp;
                var panel = WorldUi.Panel($"{name} Group {g}", bar.Root.transform, new Vector2(widthDp, k_HeightDp), m_Radius,
                    M3Theme.SurfaceContainer, M3Theme.k_ShapeLarge);
                for (var i = 0; i < tools.Length; i++)
                {
                    var tool = tools[i];
                    var x = -widthDp / 2f + k_PaddingDp + k_ItemWidthDp * (i + 0.5f);
                    var item = M3.ToolbarItem(tool.Label, panel, tool.Icon, tool.Label, new Vector2(x, 0f), k_ItemWidthDp, tool.OnClick);
                    if (!m_Tools.TryGetValue(tool.Id, out var list))
                        m_Tools[tool.Id] = list = new List<M3Button>();
                    list.Add(item);
                }
                bar.Groups.Add(panel);
                widths.Add(M3Theme.DpToMeters(widthDp, m_Radius));
            }
            var horizontal = m_Radius * Mathf.Cos(m_Pitch * Mathf.Deg2Rad);
            bar.Yaws = Layout(widths, horizontal * k_GroupGapDegrees * Mathf.Deg2Rad, horizontal, out var arc);
            bar.HalfArcDegrees = arc / 2f;
            bar.Root.SetActive(false);
            m_Bars[name] = bar;
        }

        public void RemoveBar(string name)
        {
            if (!m_Bars.TryGetValue(name, out var bar))
                return;
            foreach (var list in m_Tools.Values)
                list.RemoveAll(button => button == null || button.transform.IsChildOf(bar.Root.transform));
            if (m_Current == bar)
            {
                m_Current = null;
                CurrentBar = null;
            }
            m_Bars.Remove(name);
            Destroy(bar.Root);
        }

        public void Show(string name)
        {
            if (!m_Bars.TryGetValue(name, out var bar) || bar == m_Current)
                return;
            if (m_Current != null)
                m_Current.Root.SetActive(false);
            m_Current = bar;
            CurrentBar = name;
            bar.Root.SetActive(true);
            Place();
        }

        // Every button for a tool id, in whichever bars it is.
        public IReadOnlyList<M3Button> Buttons(string id) =>
            m_Tools.TryGetValue(id, out var list) ? list : (IReadOnlyList<M3Button>)Array.Empty<M3Button>();

        public void SetInteractable(string id, bool interactable)
        {
            foreach (var button in Buttons(id))
            {
                if (button.Interactable != interactable)
                    button.Interactable = interactable;
            }
        }

        public void SetSelected(string id, bool selected)
        {
            foreach (var button in Buttons(id))
            {
                if (button.Selected != selected)
                    button.Selected = selected;
            }
        }

        public void SetLabel(string id, string label)
        {
            foreach (var button in Buttons(id))
            {
                if (button.Text != label)
                    button.Text = label;
            }
        }

        // Keeps a panel yawDegrees round the ring from its middle and pitchDegrees from the eyes,
        // distance away, facing the user.
        public void Attach(Transform panel, float yawDegrees, float pitchDegrees, float distance) =>
            m_Attached.Add(new Attached { Panel = panel, Yaw = yawDegrees, Pitch = pitchDegrees, Distance = distance });

        // Where each group's middle goes, in degrees round the ring from its middle (negative to the
        // left), for groups widthsMetres wide with gapMetres between them on a circle of radius metres.
        // arcDegrees: how much of the circle they take. Pure, for testing.
        public static float[] Layout(IReadOnlyList<float> widthsMetres, float gapMetres, float radius, out float arcDegrees)
        {
            var total = 0f;
            foreach (var w in widthsMetres)
                total += w;
            total += gapMetres * Mathf.Max(0, widthsMetres.Count - 1);
            arcDegrees = total / radius * Mathf.Rad2Deg;

            var yaws = new float[widthsMetres.Count];
            var x = -total / 2f;
            for (var i = 0; i < yaws.Length; i++)
            {
                yaws[i] = (x + widthsMetres[i] / 2f) / radius * Mathf.Rad2Deg;
                x += widthsMetres[i] + gapMetres;
            }
            return yaws;
        }

        static float FlatYaw(Vector3 direction)
        {
            var flat = Vector3.ProjectOnPlane(direction, Vector3.up);
            return flat.sqrMagnitude < 1e-6f ? float.NaN : Mathf.Atan2(flat.x, flat.z) * Mathf.Rad2Deg;
        }

        void LateUpdate()
        {
            if (m_Head == null)
                return;
            var headYaw = FlatYaw(m_Head.forward);
            if (!m_Started)
            {
                m_Started = true;
                m_Centre = m_Head.position;
                m_Yaw = m_FreeYaw = float.IsNaN(headYaw) ? 0f : headYaw;
            }
            var dt = Time.unscaledDeltaTime;
            m_Centre = Vector3.Lerp(m_Centre, m_Head.position, 1f - Mathf.Exp(-5f * dt));

            var target = float.NaN;
            if (WorkPoint.HasValue)
                target = FlatYaw(WorkPoint.Value - m_Head.position);
            if (float.IsNaN(target))
            {
                if (!float.IsNaN(headYaw) && Mathf.Abs(Mathf.DeltaAngle(headYaw, m_FreeYaw)) > k_RecentreDegrees)
                    m_FreeYaw = headYaw;
                target = m_FreeYaw;
            }
            else
            {
                m_FreeYaw = target;
            }
            m_Yaw = Mathf.LerpAngle(m_Yaw, target, 1f - Mathf.Exp(-4f * dt));
            Place();
        }

        Vector3 OnRing(float yaw, float pitch, float distance) =>
            m_Centre + Quaternion.Euler(-pitch, m_Yaw + yaw, 0f) * Vector3.forward * distance;

        void Face(Transform panel, Vector3 position) =>
            panel.SetPositionAndRotation(position, Quaternion.LookRotation(position - m_Centre, Vector3.up));

        void Place()
        {
            if (!m_Started)
                return;
            if (m_Current != null)
            {
                for (var i = 0; i < m_Current.Groups.Count; i++)
                    Face(m_Current.Groups[i], OnRing(m_Current.Yaws[i], m_Pitch, m_Radius));
            }
            foreach (var attached in m_Attached)
            {
                if (attached.Panel != null)
                    Face(attached.Panel, OnRing(attached.Yaw, attached.Pitch, attached.Distance));
            }

            // The ring itself, just behind the panels, brighter along the bar.
            var ringRadius = m_Radius + 0.02f;
            for (var i = 0; i < k_CircleSegments; i++)
                m_Circle.SetPosition(i, OnRing(i * 360f / k_CircleSegments, m_Pitch, ringRadius));
            var half = (m_Current != null ? m_Current.HalfArcDegrees : 0f) + 6f;
            const int arcSegments = 32;
            m_Arc.positionCount = arcSegments + 1;
            for (var i = 0; i <= arcSegments; i++)
                m_Arc.SetPosition(i, OnRing(Mathf.Lerp(-half, half, i / (float)arcSegments), m_Pitch, ringRadius));
        }
    }
}
