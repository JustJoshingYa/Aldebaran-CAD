using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace CardboardXR.Demos.Workshop
{
    // Draws the sketch on its plane, in the bench's space so it moves with the bench: closed regions
    // (what Extrude takes) in blue, open lines in grey, the entity being drawn in yellow, and in sketch
    // mode a cursor where the pointer would draw, green on an existing point, with a label for what's
    // being drawn or where the cursor is. The origin of the entity being drawn (its start, corner or
    // centre, placed by the first click) is marked with short red (x) and blue (z) axes.
    public class SketchView : MonoBehaviour
    {
        static readonly Color k_Closed = new Color(0.35f, 0.75f, 1f);
        static readonly Color k_Open = new Color(0.75f, 0.78f, 0.82f);
        static readonly Color k_Preview = new Color(1f, 0.85f, 0.2f);
        static readonly Color k_Cursor = Color.white;
        static readonly Color k_OnPoint = new Color(0.3f, 1f, 0.5f);
        static readonly Color k_AxisX = new Color(1f, 0.35f, 0.3f);
        static readonly Color k_AxisZ = new Color(0.35f, 0.55f, 1f);
        static readonly int s_BaseColor = Shader.PropertyToID("_BaseColor");

        // Just above the plane, so lines aren't lost in the grid or a part's top.
        const float k_LiftMetres = 0.0008f;
        const float k_LineWidth = 0.0015f;
        const float k_CursorMm = 4f;
        const float k_AxisMm = 15f;

        Transform m_Head;
        Material m_Closed, m_Open, m_Preview, m_Cursor, m_OnPoint, m_AxisXMaterial, m_AxisZMaterial;
        LineRenderer m_AxisX, m_AxisZ;
        readonly List<LineRenderer> m_Lines = new();
        int m_Used;
        LineRenderer m_PreviewLine, m_CursorRing, m_CursorCross;
        TextMeshPro m_Label;

        public void Init(Transform head, Material lineMaterial)
        {
            m_Head = head;
            Material Tinted(Color color)
            {
                if (lineMaterial == null)
                    return null;
                var material = new Material(lineMaterial);
                material.SetColor(s_BaseColor, color);
                return material;
            }
            m_Closed = Tinted(k_Closed);
            m_Open = Tinted(k_Open);
            m_Preview = Tinted(k_Preview);
            m_Cursor = Tinted(k_Cursor);
            m_OnPoint = Tinted(k_OnPoint);
            m_AxisXMaterial = Tinted(k_AxisX);
            m_AxisZMaterial = Tinted(k_AxisZ);
            m_AxisX = NewLine("Origin X", m_AxisXMaterial);
            m_AxisZ = NewLine("Origin Z", m_AxisZMaterial);
            m_AxisX.enabled = m_AxisZ.enabled = false;

            m_PreviewLine = NewLine("Preview", m_Preview);
            m_CursorRing = NewLine("Cursor Ring", m_Cursor);
            m_CursorCross = NewLine("Cursor Cross", m_Cursor);
            m_PreviewLine.enabled = m_CursorRing.enabled = m_CursorCross.enabled = false;

            m_Label = new GameObject("Sketch Label").AddComponent<TextMeshPro>();
            m_Label.transform.SetParent(transform, false);
            m_Label.alignment = TextAlignmentOptions.Center;
            m_Label.textWrappingMode = TextWrappingModes.NoWrap;
            m_Label.fontStyle = FontStyles.Bold;
            m_Label.fontSize = 10f;
            m_Label.rectTransform.sizeDelta = new Vector2(20f, 3f);
            m_Label.gameObject.SetActive(false);
        }

        LineRenderer NewLine(string name, Material material)
        {
            var line = new GameObject(name).AddComponent<LineRenderer>();
            line.transform.SetParent(transform, false);
            line.useWorldSpace = false;
            line.sharedMaterial = material;
            line.widthMultiplier = k_LineWidth;
            line.numCornerVertices = 2;
            line.numCapVertices = 2;
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.receiveShadows = false;
            return line;
        }

        // Puts the view on a sketch plane: everything after is drawn in its frame. The view must be a
        // child of the bench's parts root.
        public void SetPlane(SketchPlane plane)
        {
            transform.SetLocalPositionAndRotation(plane.originMm * CadUnits.MetresPerMm, plane.Rotation);
        }

        // Redraws every entity: on any change to the document.
        public void SetSketch(IReadOnlyList<SketchEntity> entities, SketchPlane plane)
        {
            SetPlane(plane);
            var closed = new HashSet<int>();
            foreach (var profile in SketchMath.Profiles(entities))
                closed.UnionWith(profile.Entities);

            m_Used = 0;
            for (var i = 0; i < entities.Count; i++)
            {
                if (m_Used == m_Lines.Count)
                    m_Lines.Add(NewLine($"Sketch {m_Lines.Count}", m_Open));
                var line = m_Lines[m_Used++];
                line.enabled = true;
                line.sharedMaterial = closed.Contains(i) ? m_Closed : m_Open;
                Draw(line, SketchMath.Outline(entities[i]));
            }
            for (var i = m_Used; i < m_Lines.Count; i++)
                m_Lines[i].enabled = false;
        }

        // The entity being drawn, or null.
        public void SetPreview(SketchEntity? entity)
        {
            m_PreviewLine.enabled = entity.HasValue;
            if (entity.HasValue)
                Draw(m_PreviewLine, SketchMath.Outline(entity.Value));
        }

        // The origin of the entity being drawn, or null.
        public void SetOrigin(Vector2? pointMm)
        {
            m_AxisX.enabled = m_AxisZ.enabled = pointMm.HasValue;
            if (!pointMm.HasValue)
                return;
            var p = pointMm.Value;
            Draw(m_AxisX, new List<Vector2> { p, p + Vector2.right * k_AxisMm });
            Draw(m_AxisZ, new List<Vector2> { p, p + Vector2.up * k_AxisMm });
        }

        // The cursor at pointMm, or hidden for null, with label text beside it.
        public void SetCursor(Vector2? pointMm, bool onPoint, string label)
        {
            var show = pointMm.HasValue;
            m_CursorRing.enabled = m_CursorCross.enabled = show;
            m_Label.gameObject.SetActive(show && !string.IsNullOrEmpty(label));
            if (!show)
                return;

            var p = pointMm.Value;
            var material = onPoint ? m_OnPoint : m_Cursor;
            m_CursorRing.sharedMaterial = m_CursorCross.sharedMaterial = material;
            Draw(m_CursorRing, SketchMath.Outline(new SketchEntity(SketchKind.Circle, p, p + Vector2.right * k_CursorMm), 20));
            var s = k_CursorMm * 1.8f;
            Draw(m_CursorCross, new List<Vector2> { p + new Vector2(-s, 0f), p + new Vector2(s, 0f), p, p + new Vector2(0f, -s), p + new Vector2(0f, s) });

            if (!m_Label.gameObject.activeSelf || m_Head == null)
                return;
            m_Label.text = label;
            var world = transform.TransformPoint(ToLocal(p));
            var distance = Vector3.Distance(m_Head.position, world);
            // Off the plane, toward the viewer, and up a little.
            var position = world + transform.up * 0.01f + Vector3.up * Mathf.Max(0.02f, distance * 0.05f);
            m_Label.transform.position = position;
            m_Label.transform.rotation = Quaternion.LookRotation(position - m_Head.position, Vector3.up);
            m_Label.transform.localScale = Vector3.one * distance * 0.03f;
        }

        void Draw(LineRenderer line, List<Vector2> points)
        {
            line.positionCount = points.Count;
            for (var i = 0; i < points.Count; i++)
                line.SetPosition(i, ToLocal(points[i]));
        }

        // In the plane's frame, just off it on the side it faces.
        Vector3 ToLocal(Vector2 mm) => new Vector3(mm.x * CadUnits.MetresPerMm, k_LiftMetres, mm.y * CadUnits.MetresPerMm);
    }
}
