using CardboardXR.UI;
using TMPro;
using UnityEngine;

namespace CardboardXR.Demos.Workshop
{
    // What shows until the workbench is down: a card ahead of the user saying to place it, which
    // follows their gaze lazily, and, where the device finds the table itself (the Quest, the editor),
    // the bench's outline where it would go, pulsing, with "here" over it. A select puts the bench on
    // the outline. On the phone Core's placer shows its own reticle, so only the card shows.
    public class BenchGuide : MonoBehaviour
    {
        static readonly int s_BaseColor = Shader.PropertyToID("_BaseColor");
        static readonly Color k_Outline = new(0.3f, 0.85f, 1f);
        const float k_CardDistance = 0.9f;
        // The card sits a little above the eyes, out of the way of pointing down at a table.
        const float k_CardPitch = 8f;
        // It swings round to the middle of the view once the head turns this far from it.
        const float k_FollowDegrees = 22f;
        const float k_FollowSpeed = 4f;

        Transform m_Head;
        RectTransform m_Card;
        TMP_Text m_Body;
        Transform m_Ghost;
        LineRenderer m_Outline;
        Material m_OutlineMaterial;
        TextMeshPro m_Label;
        float m_CardYaw;
        bool m_CardPlaced;
        bool m_Following;

        public void Init(Transform head, Material lineMaterial, Material gridMaterial)
        {
            m_Head = head;

            // M3's canvas without GazeCanvas: the pointers go through it, as it's only a sign.
            m_Card = M3.Canvas("Bench Guide", transform, new Vector2(460f, 150f), k_CardDistance, M3Theme.SurfaceContainerHigh);
            M3.Text("Title", m_Card, "Place your workbench", M3Theme.Type.HeadlineSmall, new Vector2(0f, 38f), new Vector2(420f, 36f),
                M3Theme.Primary);
            m_Body = M3.Text("Body", m_Card, "", M3Theme.Type.BodyLarge, new Vector2(0f, -22f), new Vector2(420f, 70f));

            m_Ghost = new GameObject("Bench Preview").transform;
            m_Ghost.SetParent(transform, false);
            WorkshopBench.BuildPlate(m_Ghost, gridMaterial);
            m_OutlineMaterial = lineMaterial != null ? new Material(lineMaterial) : null;
            m_Outline = new GameObject("Outline").AddComponent<LineRenderer>();
            m_Outline.transform.SetParent(m_Ghost, false);
            m_Outline.sharedMaterial = m_OutlineMaterial;
            m_Outline.useWorldSpace = false;
            m_Outline.loop = true;
            m_Outline.widthMultiplier = 0.004f;
            m_Outline.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            m_Outline.receiveShadows = false;
            var half = WorkshopBench.PlateSizeMm * 0.5f * CadUnits.MetresPerMm;
            m_Outline.positionCount = 4;
            m_Outline.SetPositions(new[]
            {
                new Vector3(-half, 0.002f, -half), new Vector3(half, 0.002f, -half),
                new Vector3(half, 0.002f, half), new Vector3(-half, 0.002f, half),
            });

            m_Label = new GameObject("Label").AddComponent<TextMeshPro>();
            m_Label.transform.SetParent(m_Ghost, false);
            m_Label.alignment = TextAlignmentOptions.Center;
            m_Label.textWrappingMode = TextWrappingModes.NoWrap;
            m_Label.fontStyle = FontStyles.Bold;
            m_Label.fontSize = 10f;
            m_Label.color = Color.white;
            m_Label.rectTransform.sizeDelta = new Vector2(40f, 4f);
            Hide();
        }

        // Shows the card with what to do, and the outline at spot (none: no outline), labelled.
        public void Show(string instructions, Pose? spot, string label)
        {
            if (!m_Card.gameObject.activeSelf)
            {
                m_Card.gameObject.SetActive(true);
                m_CardPlaced = false;
            }
            m_Body.text = instructions;
            PlaceCard();

            var hasSpot = spot.HasValue;
            if (m_Ghost.gameObject.activeSelf != hasSpot)
                m_Ghost.gameObject.SetActive(hasSpot);
            if (!hasSpot)
                return;
            m_Ghost.SetPositionAndRotation(spot.Value.position, spot.Value.rotation);
            var pulse = 0.6f + 0.4f * Mathf.Sin(Time.unscaledTime * 5f);
            if (m_OutlineMaterial != null)
                m_OutlineMaterial.SetColor(s_BaseColor, k_Outline * pulse);

            var distance = Vector3.Distance(m_Head.position, spot.Value.position);
            m_Label.text = label;
            var position = spot.Value.position + Vector3.up * Mathf.Max(0.04f, distance * 0.06f);
            m_Label.transform.SetPositionAndRotation(position, Quaternion.LookRotation(position - m_Head.position, Vector3.up));
            m_Label.transform.localScale = Vector3.one * distance * 0.03f;
        }

        public void Hide()
        {
            m_Card.gameObject.SetActive(false);
            m_Ghost.gameObject.SetActive(false);
        }

        // Ahead of the head; once the head turns far enough away, it swings round to follow.
        void PlaceCard()
        {
            var flat = Vector3.ProjectOnPlane(m_Head.forward, Vector3.up);
            if (flat.sqrMagnitude < 1e-4f)
                return;
            var headYaw = Quaternion.LookRotation(flat.normalized).eulerAngles.y;
            if (!m_CardPlaced)
            {
                m_CardYaw = headYaw;
                m_CardPlaced = true;
            }
            else
            {
                var off = Mathf.Abs(Mathf.DeltaAngle(m_CardYaw, headYaw));
                if (off > k_FollowDegrees)
                    m_Following = true;
                if (m_Following)
                {
                    m_CardYaw = Mathf.MoveTowardsAngle(m_CardYaw, headYaw, Mathf.Max(30f, off * k_FollowSpeed) * Time.unscaledDeltaTime);
                    m_Following = off > 2f;
                }
            }
            var position = m_Head.position + Quaternion.Euler(-k_CardPitch, m_CardYaw, 0f) * Vector3.forward * k_CardDistance;
            m_Card.SetPositionAndRotation(position, Quaternion.LookRotation(position - m_Head.position, Vector3.up));
        }
    }
}
