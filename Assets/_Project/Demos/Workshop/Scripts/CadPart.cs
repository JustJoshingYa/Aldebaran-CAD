using System;
using UnityEngine;

namespace CardboardXR.Demos.Workshop
{
    /// <summary>Plain data for one part, in millimetres and degrees, relative to the workspace.</summary>
    [Serializable]
    public struct PartData
    {
        public int id;
        public PartShape shape;
        public Vector3 positionMm;
        public Vector3 rotationDeg;
        public Vector3 sizeMm;
        public int colorIndex;
        // Extrusion only: the sketched outline, scaled to fit [-0.5, 0.5] in x and z. Never changed in
        // place: copies of the data share it.
        public Vector2[] profile;
        // Bodies taken away from the part (Cut), in its unit space, so they move, turn and scale
        // with it. Never changed in place.
        public CutData[] cuts;
        // Mesh only (merged parts): unit-space triangles.
        public Vector3[] meshVertices;
        public Vector3[] meshNormals;
        public int[] meshTriangles;
    }

    /// <summary>A body cut from a part: a shape (and outline), placed in the part's unit space by a matrix.</summary>
    [Serializable]
    public struct CutData
    {
        public PartShape shape;
        public Vector2[] profile;
        public Vector3[] meshVertices;
        public Vector3[] meshNormals;
        public int[] meshTriangles;
        // The matrix's columns: JsonUtility keeps these where it wouldn't keep a Matrix4x4.
        public Vector4 c0, c1, c2, c3;

        public Matrix4x4 Matrix
        {
            get => new Matrix4x4(c0, c1, c2, c3);
            set
            {
                c0 = value.GetColumn(0);
                c1 = value.GetColumn(1);
                c2 = value.GetColumn(2);
                c3 = value.GetColumn(3);
            }
        }

        public bool SameAs(CutData other) =>
            shape == other.shape && c0 == other.c0 && c1 == other.c1 && c2 == other.c2 && c3 == other.c3 &&
            CadPart.SameOutline(profile, other.profile) && CadPart.SameMesh(meshVertices, other.meshVertices);
    }

    /// <summary>
    /// A primitive in the model. The <see cref="Data"/> is the source of truth; the transform is
    /// derived from it, so snapping, undo and export all work on exact millimetre values.
    /// </summary>
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer), typeof(MeshCollider))]
    public class CadPart : MonoBehaviour
    {
        public static readonly Color[] Palette =
        {
            new Color(0.93f, 0.93f, 0.95f),
            new Color(0.27f, 0.55f, 0.95f),
            new Color(0.95f, 0.45f, 0.25f),
            new Color(0.35f, 0.78f, 0.45f),
            new Color(0.98f, 0.80f, 0.25f),
            new Color(0.62f, 0.42f, 0.88f),
        };

        static readonly int s_BaseColor = Shader.PropertyToID("_BaseColor");

        PartData m_Data;
        MaterialPropertyBlock m_Block;
        Mesh m_OwnMesh;
        bool m_Selected;

        public PartData Data => m_Data;
        public int Id => m_Data.id;

        public static CadPart Create(Transform parent, Material material, PartData data)
        {
            var go = new GameObject($"{data.shape} #{data.id}");
            go.transform.SetParent(parent, false);
            var part = go.AddComponent<CadPart>();
            go.GetComponent<MeshRenderer>().sharedMaterial = material;
            part.SetData(data);
            return part;
        }

        public void SetData(PartData data)
        {
            var shapeChanged = m_Block == null || data.shape != m_Data.shape ||
                               (data.shape == PartShape.Extrusion && !SameOutline(data.profile, m_Data.profile)) ||
                               (data.shape == PartShape.Mesh && !SameMesh(data.meshVertices, m_Data.meshVertices)) ||
                               !SameCuts(data.cuts, m_Data.cuts);
            m_Data = data;

            if (shapeChanged)
            {
                if (m_OwnMesh != null)
                    Destroy(m_OwnMesh);
                m_OwnMesh = CadMeshes.NeedsOwnMesh(data) ? CadMeshes.Build(data) : null;
                var mesh = m_OwnMesh != null ? m_OwnMesh : CadMeshes.Get(data.shape);
                GetComponent<MeshFilter>().sharedMesh = mesh;
                GetComponent<MeshCollider>().sharedMesh = mesh;
                name = $"{data.shape} #{data.id}";
            }

            transform.localPosition = data.positionMm * CadUnits.MetresPerMm;
            transform.localRotation = Quaternion.Euler(data.rotationDeg);
            transform.localScale = data.sizeMm * CadUnits.MetresPerMm;
            ApplyColor();
        }

        public static bool SameMesh(Vector3[] a, Vector3[] b)
        {
            if (ReferenceEquals(a, b))
                return true;
            if (a == null || b == null || a.Length != b.Length)
                return false;
            for (var i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i])
                    return false;
            }
            return true;
        }

        static bool SameCuts(CutData[] a, CutData[] b)
        {
            var countA = a?.Length ?? 0;
            var countB = b?.Length ?? 0;
            if (countA != countB)
                return false;
            for (var i = 0; i < countA; i++)
            {
                if (!a[i].SameAs(b[i]))
                    return false;
            }
            return true;
        }

        public static bool SameOutline(Vector2[] a, Vector2[] b)
        {
            if (ReferenceEquals(a, b))
                return true;
            // JsonUtility brings back null arrays as empty ones.
            if ((a == null || a.Length == 0) && (b == null || b.Length == 0))
                return true;
            if (a == null || b == null || a.Length != b.Length)
                return false;
            for (var i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i])
                    return false;
            }
            return true;
        }

        void OnDestroy()
        {
            if (m_OwnMesh != null)
                Destroy(m_OwnMesh);
        }

        public void SetSelected(bool selected)
        {
            if (m_Selected == selected)
                return;
            m_Selected = selected;
            ApplyColor();
        }

        void ApplyColor()
        {
            m_Block ??= new MaterialPropertyBlock();
            var color = Palette[Mathf.Abs(m_Data.colorIndex) % Palette.Length];
            // Selected parts are drawn lighter; the selection box and label do the rest.
            m_Block.SetColor(s_BaseColor, m_Selected ? Color.Lerp(color, Color.white, 0.45f) : color);
            GetComponent<MeshRenderer>().SetPropertyBlock(m_Block);
        }
    }

    public static class CadUnits
    {
        public const float MetresPerMm = 0.001f;
        public const float MmPerMetre = 1000f;

        /// <summary>A part's (or cut body's) unit space to the bench's millimetres.</summary>
        public static Matrix4x4 PartToMm(PartData data) => Matrix4x4.TRS(data.positionMm, Quaternion.Euler(data.rotationDeg), data.sizeMm);

        public static string Mm(float value) => value.ToString(Mathf.Approximately(value, Mathf.Round(value)) ? "0" : "0.#");
    }

    /// <summary>Snapping settings shared by touch, buttons and typed values.</summary>
    public static class CadSnap
    {
        public static readonly float[] GridSteps = { 1f, 5f, 10f };
        public const float AngleStep = 15f;
        public const float MinSizeMm = 1f;

        static int s_GridIndex = 1;

        public static bool Enabled { get; set; } = true;
        public static float GridMm => GridSteps[s_GridIndex];

        public static void CycleGrid() => s_GridIndex = (s_GridIndex + 1) % GridSteps.Length;

        public static float Length(float mm) => Enabled ? Mathf.Round(mm / GridMm) * GridMm : Mathf.Round(mm * 10f) / 10f;

        public static float Size(float mm) => Mathf.Max(Enabled ? GridMm : MinSizeMm, Length(mm));

        public static float Angle(float deg)
        {
            var snapped = Enabled ? Mathf.Round(deg / AngleStep) * AngleStep : Mathf.Round(deg);
            return Mathf.Repeat(snapped, 360f);
        }

        public static Vector3 Position(Vector3 mm) => new Vector3(Length(mm.x), Length(mm.y), Length(mm.z));
    }
}
