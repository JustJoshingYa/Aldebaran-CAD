using TMPro;
using UnityEngine;

namespace CardboardXR.Demos.Workshop
{
    // The workbench's visuals: a 300 mm plate with a 10 mm grid, built under the placed bench, and the
    // box and "W x D x H mm" label drawn around the selected part.
    public static class WorkshopBench
    {
        public const float PlateSizeMm = 300f;
        const float k_GridTileMm = 50f; // one texture tile: 50 mm, with 10 mm minor lines

        public static GameObject BuildPlate(Transform bench, Material gridMaterial)
        {
            var plate = GameObject.CreatePrimitive(PrimitiveType.Quad);
            plate.name = "Grid Plate";
            Object.Destroy(plate.GetComponent<Collider>());
            plate.transform.SetParent(bench, false);
            plate.transform.localRotation = Quaternion.Euler(90, 0, 0);
            plate.transform.localPosition = new Vector3(0, 0.0005f, 0); // just above the table, under the parts
            plate.transform.localScale = Vector3.one * PlateSizeMm * CadUnits.MetresPerMm;
            var renderer = plate.GetComponent<MeshRenderer>();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            if (gridMaterial != null)
            {
                var tiles = PlateSizeMm / k_GridTileMm;
                var material = new Material(gridMaterial) { name = "Grid (instance)", mainTextureScale = new Vector2(tiles, tiles) };
                renderer.sharedMaterial = material;
            }
            return plate;
        }

        // Additive: black adds nothing, so only the lines show over the room.
        public static Texture2D MakeGridTexture()
        {
            const int size = 250; // 5 px per mm
            const int minorEvery = 50; // 10 mm
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, true)
            {
                name = "Workshop Grid",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 8,
            };
            var background = new Color(0.03f, 0.04f, 0.06f, 1f);
            var minor = new Color(0.25f, 0.35f, 0.5f, 1f);
            var major = new Color(0.55f, 0.75f, 1f, 1f);
            var pixels = new Color[size * size];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var c = background;
                    if (x % minorEvery == 0 || y % minorEvery == 0)
                        c = minor;
                    if (x < 2 || y < 2)
                        c = major;
                    pixels[y * size + x] = c;
                }
            }
            texture.SetPixels(pixels);
            texture.Apply(true);
            return texture;
        }
    }

    // The box and dimension label around the selected part.
    public class SelectionView : MonoBehaviour
    {
        static readonly Vector3[] s_UnitCorners =
        {
            new Vector3(-.5f, 0, -.5f), new Vector3(.5f, 0, -.5f), new Vector3(.5f, 0, .5f), new Vector3(-.5f, 0, .5f),
            new Vector3(-.5f, 1, -.5f), new Vector3(.5f, 1, -.5f), new Vector3(.5f, 1, .5f), new Vector3(-.5f, 1, .5f),
        };

        // Walks all 12 edges of a box as one line strip (some edges are drawn twice).
        static readonly int[] s_Path = { 0, 1, 2, 3, 0, 4, 5, 6, 7, 4, 5, 1, 2, 6, 7, 3 };

        static readonly Color k_Selected = new Color(1f, 0.85f, 0.2f);
        static readonly Color k_Dragging = new Color(0.3f, 1f, 0.5f);
        static readonly int s_BaseColor = Shader.PropertyToID("_BaseColor");

        LineRenderer m_Line;
        TextMeshPro m_Label;
        Transform m_Head;
        readonly Vector3[] m_Points = new Vector3[s_Path.Length];

        public CadPart Part { get; set; }
        public bool Dragging { get; set; }

        public void Init(Transform head, Material lineMaterial)
        {
            m_Head = head;
            m_Line = new GameObject("Selection Box").AddComponent<LineRenderer>();
            m_Line.transform.SetParent(transform, false);
            // URP's Unlit ignores vertex colors, so the line gets its own material to tint.
            m_Line.sharedMaterial = lineMaterial != null ? new Material(lineMaterial) : null;
            m_Line.useWorldSpace = true;
            m_Line.positionCount = s_Path.Length;
            m_Line.numCornerVertices = 2;
            m_Line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            m_Line.receiveShadows = false;

            m_Label = new GameObject("Dimension Label").AddComponent<TextMeshPro>();
            m_Label.transform.SetParent(transform, false);
            m_Label.alignment = TextAlignmentOptions.Center;
            m_Label.textWrappingMode = TextWrappingModes.NoWrap;
            m_Label.fontStyle = FontStyles.Bold;
            m_Label.color = Color.white;
            m_Label.fontSize = 10f;
            m_Label.rectTransform.sizeDelta = new Vector2(20f, 3f);
            SetVisible(false);
        }

        void SetVisible(bool visible)
        {
            m_Line.enabled = visible;
            m_Label.gameObject.SetActive(visible);
        }

        void LateUpdate()
        {
            if (Part == null || m_Head == null || !Part.gameObject.activeInHierarchy)
            {
                SetVisible(false);
                return;
            }
            SetVisible(true);

            var t = Part.transform;
            for (var i = 0; i < s_Path.Length; i++)
                m_Points[i] = t.TransformPoint(s_UnitCorners[s_Path[i]]);
            m_Line.SetPositions(m_Points);
            if (m_Line.sharedMaterial != null)
                m_Line.sharedMaterial.SetColor(s_BaseColor, Dragging ? k_Dragging : k_Selected);

            var bounds = Part.GetComponent<Renderer>().bounds;
            var distance = Vector3.Distance(m_Head.position, bounds.center);
            m_Line.widthMultiplier = Mathf.Clamp(distance * 0.003f, 0.0008f, 0.008f);

            var data = Part.Data;
            m_Label.text = $"{CadUnits.Mm(data.sizeMm.x)} × {CadUnits.Mm(data.sizeMm.z)} × {CadUnits.Mm(data.sizeMm.y)} mm";
            var position = new Vector3(bounds.center.x, bounds.max.y, bounds.center.z) + Vector3.up * Mathf.Max(0.015f, distance * 0.04f);
            m_Label.transform.position = position;
            m_Label.transform.rotation = Quaternion.LookRotation(position - m_Head.position, Vector3.up);
            // TextMeshPro: about fontSize / 10 world units tall at scale 1.
            m_Label.transform.localScale = Vector3.one * distance * 0.03f;
        }
    }
}
