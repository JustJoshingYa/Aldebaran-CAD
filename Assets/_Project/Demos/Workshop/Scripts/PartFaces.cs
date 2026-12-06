using System;
using System.Collections.Generic;
using UnityEngine;

namespace CardboardXR.Demos.Workshop
{
    // A face of a part, in its own frame: the six sides of its box (a part's front, -Z, faces the
    // user), or a cylinder's round side.
    public enum PartFace
    {
        Top,
        Bottom,
        Right,
        Left,
        Front,
        Back,
        Side,
    }

    // Faces as pure functions, for the EditMode tests: which one a ray points at, where it is, what
    // pushing or pulling it does, and hollowing a part with some of them left open.
    public static class FaceMath
    {
        // Where a face's outline is drawn, off the surface so it isn't hidden in it.
        const float k_LiftMm = 0.4f;

        public static int Bit(PartFace face) => 1 << (int)face;

        public static bool Has(int faces, PartFace face) => (faces & Bit(face)) != 0;

        public static string Name(PartFace face) => face switch
        {
            PartFace.Right => "right side",
            PartFace.Left => "left side",
            PartFace.Side => "round side",
            _ => face.ToString().ToLowerInvariant(),
        };

        // The faces named in a mask, as "top and front".
        public static string Names(int faces)
        {
            var names = new List<string>();
            for (var face = PartFace.Top; face <= PartFace.Side; face++)
            {
                if (Has(faces, face))
                    names.Add(Name(face));
            }
            return names.Count == 0 ? "none" : names.Count == 1 ? names[0]
                : string.Join(", ", names.GetRange(0, names.Count - 1)) + " and " + names[names.Count - 1];
        }

        // Outwards from the face, in the part's frame (unit), before it's turned.
        static Vector3 LocalNormal(PartFace face) => face switch
        {
            PartFace.Top => Vector3.up,
            PartFace.Bottom => Vector3.down,
            PartFace.Right => Vector3.right,
            PartFace.Left => Vector3.left,
            PartFace.Front => Vector3.back,
            PartFace.Back => Vector3.forward,
            _ => Vector3.zero,
        };

        // Outwards from a flat face, on the bench.
        public static Vector3 Normal(PartData data, PartFace face) => Quaternion.Euler(data.rotationDeg) * LocalNormal(face);

        // The face a ray (bench mm, direction unit) enters the part's box by, how far along the ray
        // that is (mm), and its outward normal there. On a cylinder, entering through a side of its
        // box is its round side, whose normal points out from its axis. False if the ray misses.
        public static bool RayToFace(PartData data, Vector3 origin, Vector3 direction, out PartFace face, out float distance, out Vector3 normal)
        {
            face = PartFace.Top;
            distance = 0f;
            normal = Vector3.up;
            var toUnit = CadUnits.PartToMm(data).inverse;
            var o = toUnit.MultiplyPoint3x4(origin);
            var d = toUnit.MultiplyVector(direction);
            var min = new Vector3(-0.5f, 0f, -0.5f);
            var max = new Vector3(0.5f, 1f, 0.5f);
            var enter = float.NegativeInfinity;
            var exit = float.PositiveInfinity;
            var axis = -1;
            var sign = 0f;
            for (var i = 0; i < 3; i++)
            {
                if (Mathf.Abs(d[i]) < 1e-9f)
                {
                    if (o[i] < min[i] || o[i] > max[i])
                        return false;
                    continue;
                }
                var t0 = (min[i] - o[i]) / d[i];
                var t1 = (max[i] - o[i]) / d[i];
                var near = Mathf.Min(t0, t1);
                if (near > enter)
                {
                    enter = near;
                    axis = i;
                    sign = d[i] > 0f ? -1f : 1f; // in through the side it comes from
                }
                exit = Mathf.Min(exit, Mathf.Max(t0, t1));
            }
            if (axis < 0 || enter > exit || enter <= 0f)
                return false;
            distance = enter;
            face = axis switch
            {
                0 => sign > 0f ? PartFace.Right : PartFace.Left,
                1 => sign > 0f ? PartFace.Top : PartFace.Bottom,
                _ => sign > 0f ? PartFace.Back : PartFace.Front,
            };
            if (data.shape == PartShape.Cylinder && axis != 1)
            {
                face = PartFace.Side;
                var p = o + d * enter;
                normal = Quaternion.Euler(data.rotationDeg) * new Vector3(p.x, 0f, p.z).normalized;
            }
            else
            {
                normal = Normal(data, face);
            }
            return true;
        }

        // Whether hollowing can leave the face open: any side of a box; only the ends of anything
        // round or sketched, whose sides aren't flat.
        public static bool CanOpen(PartData data, PartFace face) =>
            data.shape != PartShape.Mesh &&
            (data.shape == PartShape.Box ? face != PartFace.Side : face is PartFace.Top or PartFace.Bottom);

        // Hollows a box, cylinder or extruded shape: the same shape, wallMm in from every face, cut out
        // through the open faces (a mask of PartFace bits; closed all round leaves a hidden hollow).
        // False for other shapes, or a wall too thick for the part.
        public static bool TryShell(PartData part, float wallMm, int openFaces, out PartData shelled)
        {
            shelled = part;
            if (part.shape is not (PartShape.Box or PartShape.Cylinder or PartShape.Extrusion) || wallMm <= 0f)
                return false;
            var s = part.sizeMm;
            var outerMin = new Vector3(-s.x * 0.5f, 0f, -s.z * 0.5f);
            var outerMax = new Vector3(s.x * 0.5f, s.y, s.z * 0.5f);
            var min = outerMin + Vector3.one * wallMm;
            var max = outerMax - Vector3.one * wallMm;
            if (max.x - min.x < 1f || max.y - min.y < 1f || max.z - min.z < 1f)
                return false;
            // Out past each open face, so the cut opens it.
            void Open(PartFace face, ref float bound, float outer, float outwards)
            {
                if (Has(openFaces, face) && CanOpen(part, face))
                    bound = outer + outwards;
            }
            Open(PartFace.Top, ref max.y, outerMax.y, 1f);
            Open(PartFace.Bottom, ref min.y, outerMin.y, -1f);
            Open(PartFace.Right, ref max.x, outerMax.x, 1f);
            Open(PartFace.Left, ref min.x, outerMin.x, -1f);
            Open(PartFace.Back, ref max.z, outerMax.z, 1f);
            Open(PartFace.Front, ref min.z, outerMin.z, -1f);

            var tool = part;
            tool.cuts = null;
            tool.sizeMm = max - min;
            var centre = (min + max) * 0.5f;
            tool.positionMm = part.positionMm + Quaternion.Euler(part.rotationDeg) * new Vector3(centre.x, min.y, centre.z);
            shelled = CutMath.WithCut(part, tool);
            return true;
        }

        // The part with one face pushed out (positive) or pulled in by deltaMm, the face opposite
        // staying where it is; the new size snaps to the grid. A cylinder's round side changes its
        // diameter about its axis.
        public static PartData Push(PartData start, PartFace face, float deltaMm)
        {
            var data = start;
            var s = start.sizeMm;
            if (face == PartFace.Side)
            {
                var diameter = CadSnap.Size(s.x + 2f * deltaMm);
                data.sizeMm = new Vector3(diameter, s.y, diameter);
                return data;
            }
            float grown;
            switch (face)
            {
                case PartFace.Top:
                case PartFace.Bottom:
                    data.sizeMm.y = CadSnap.Size(s.y + deltaMm);
                    grown = data.sizeMm.y - s.y;
                    break;
                case PartFace.Right:
                case PartFace.Left:
                    data.sizeMm.x = CadSnap.Size(s.x + deltaMm);
                    grown = data.sizeMm.x - s.x;
                    break;
                default:
                    data.sizeMm.z = CadSnap.Size(s.z + deltaMm);
                    grown = data.sizeMm.z - s.z;
                    break;
            }
            // The part's position is its base's middle: a side moves it half as far as it grows, the
            // bottom the whole way, the top not at all.
            var shift = face == PartFace.Top ? 0f : face == PartFace.Bottom ? 1f : 0.5f;
            data.positionMm = start.positionMm + Normal(start, face) * (grown * shift);
            return data;
        }

        // Whether Extrude can grow a new part out of the face: any flat side of a box, the ends of a
        // cylinder or extruded shape.
        public static bool CanExtrude(PartData data, PartFace face) => CanOpen(data, face) && data.shape != PartShape.Sphere &&
                                                                        data.shape != PartShape.Wedge;

        // The middle of a flat face, in bench mm.
        public static Vector3 Center(PartData data, PartFace face)
        {
            var n = LocalNormal(face);
            var unit = new Vector3(n.x * 0.5f, face == PartFace.Top ? 1f : face == PartFace.Bottom ? 0f : 0.5f, n.z * 0.5f);
            return CadUnits.PartToMm(data).MultiplyPoint3x4(unit);
        }

        // A new part grown depthMm out of a face: the face's own shape (a box's side, a cylinder's
        // circle, a sketched outline), turned like the part, with no cuts.
        public static PartData ExtrudeFace(PartData data, PartFace face, float depthMm)
        {
            var part = data;
            part.cuts = null;
            var turn = Quaternion.Euler(data.rotationDeg);
            var s = data.sizeMm;
            switch (face)
            {
                case PartFace.Top:
                    part.positionMm = data.positionMm + turn * Vector3.up * s.y;
                    part.sizeMm.y = depthMm;
                    break;
                case PartFace.Bottom:
                    part.positionMm = data.positionMm - turn * Vector3.up * depthMm;
                    part.sizeMm.y = depthMm;
                    break;
                default:
                {
                    var n = LocalNormal(face);
                    var half = Mathf.Abs(n.x) > 0.5f ? s.x * 0.5f : s.z * 0.5f;
                    part.positionMm = data.positionMm + turn * n * (half + depthMm * 0.5f);
                    if (Mathf.Abs(n.x) > 0.5f)
                        part.sizeMm.x = depthMm;
                    else
                        part.sizeMm.z = depthMm;
                    break;
                }
            }
            return part;
        }

        // The part moved to stand on a surface: its base at pointMm, its up along the surface's
        // outward normal (upright on a top, sideways on a side), keeping its turn about that.
        public static PartData PlaceOn(PartData part, Vector3 pointMm, Vector3 normal)
        {
            var turn = Quaternion.Euler(part.rotationDeg);
            var placed = part;
            placed.rotationDeg = (Quaternion.FromToRotation(turn * Vector3.up, normal.normalized) * turn).eulerAngles;
            placed.rotationDeg = new Vector3(Tidy(placed.rotationDeg.x), Tidy(placed.rotationDeg.y), Tidy(placed.rotationDeg.z));
            placed.positionMm = pointMm;
            return placed;
        }

        // Rounding noise off an angle, so 89.9999 reads as 90.
        static float Tidy(float degrees) => Mathf.Repeat(Mathf.Round(degrees * 100f) / 100f, 360f);

        // A hole's tool: a cylinder diameterMm wide from just outside a surface at pointMm, going in
        // (against the outward normal) lengthMm.
        public static PartData HoleTool(Vector3 pointMm, Vector3 normal, float diameterMm, float lengthMm)
        {
            var n = normal.normalized;
            return new PartData
            {
                shape = PartShape.Cylinder,
                positionMm = pointMm + n,
                rotationDeg = Quaternion.FromToRotation(Vector3.up, -n).eulerAngles,
                sizeMm = new Vector3(diameterMm, lengthMm + 1f, diameterMm),
            };
        }

        // A face's outline as one strip, in bench mm, just off the surface.
        public static List<Vector3> Outline(PartData data, PartFace face)
        {
            var unit = new List<Vector3>();
            switch (face)
            {
                case PartFace.Top:
                case PartFace.Bottom:
                {
                    var y = face == PartFace.Top ? 1f : 0f;
                    foreach (var p in FlatOutline(data))
                        unit.Add(new Vector3(p.x, y, p.y));
                    break;
                }
                case PartFace.Side:
                    foreach (var y in new[] { 1f, 0f })
                    {
                        for (var i = 0; i <= 32; i++)
                        {
                            var a = i * Mathf.PI * 2f / 32;
                            unit.Add(new Vector3(Mathf.Cos(a) * 0.5f, y, Mathf.Sin(a) * 0.5f));
                        }
                    }
                    break;
                default:
                {
                    var n = LocalNormal(face);
                    // Across the face: the other level axis, then up.
                    var across = Mathf.Abs(n.x) > 0.5f ? Vector3.forward : Vector3.right;
                    var c = new Vector3(n.x * 0.5f, 0f, n.z * 0.5f);
                    unit.Add(c - across * 0.5f);
                    unit.Add(c + across * 0.5f);
                    unit.Add(c + across * 0.5f + Vector3.up);
                    unit.Add(c - across * 0.5f + Vector3.up);
                    unit.Add(c - across * 0.5f);
                    break;
                }
            }
            var toMm = CadUnits.PartToMm(data);
            var lift = face == PartFace.Side ? Vector3.zero : Normal(data, face) * k_LiftMm;
            var points = new List<Vector3>(unit.Count);
            foreach (var p in unit)
                points.Add(toMm.MultiplyPoint3x4(p) + lift);
            return points;
        }

        // The part's outline seen from above, closed, in its unit space (x, z).
        static List<Vector2> FlatOutline(PartData data)
        {
            var points = new List<Vector2>();
            if (data.shape is PartShape.Cylinder or PartShape.Sphere)
            {
                for (var i = 0; i <= 32; i++)
                {
                    var a = i * Mathf.PI * 2f / 32;
                    points.Add(new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * 0.5f);
                }
                return points;
            }
            if (data.shape == PartShape.Extrusion && data.profile is { Length: >= 3 })
            {
                points.AddRange(data.profile);
                points.Add(data.profile[0]);
                return points;
            }
            points.Add(new Vector2(-0.5f, -0.5f));
            points.Add(new Vector2(0.5f, -0.5f));
            points.Add(new Vector2(0.5f, 0.5f));
            points.Add(new Vector2(-0.5f, 0.5f));
            points.Add(new Vector2(-0.5f, -0.5f));
            return points;
        }
    }

    // Faces drawn as outlines under the parts root (in bench mm): the one under the pointer, the ones
    // chosen. Each frame: Begin, Add each, End.
    public class FaceHighlights : MonoBehaviour
    {
        static readonly int s_BaseColor = Shader.PropertyToID("_BaseColor");

        readonly List<(LineRenderer line, Material material)> m_Lines = new();
        readonly List<(MeshRenderer renderer, Mesh mesh, Material material)> m_Fills = new();
        Material m_LineMaterial;
        Material m_FillMaterial;
        int m_Used;
        int m_FillsUsed;

        // fillMaterial: additive, double-sided, for see-through regions.
        public void Init(Material lineMaterial, Material fillMaterial = null)
        {
            m_LineMaterial = lineMaterial;
            m_FillMaterial = fillMaterial;
        }

        public void Begin()
        {
            m_Used = 0;
            m_FillsUsed = 0;
        }

        // A flat convex loop in bench mm, filled as a fan.
        public void AddFillLoop(IReadOnlyList<Vector3> pointsMm, Color color)
        {
            if (pointsMm.Count < 3)
                return;
            var normal = Vector3.zero;
            for (var i = 0; i < pointsMm.Count; i++)
                normal += Vector3.Cross(pointsMm[i], pointsMm[(i + 1) % pointsMm.Count]);
            if (normal.sqrMagnitude < 1e-8f)
                return;
            var rotation = Quaternion.Inverse(Quaternion.LookRotation(normal.normalized));
            var flat = new List<Vector2>(pointsMm.Count);
            foreach (var p in pointsMm)
                flat.Add(rotation * p);
            var depth = (rotation * pointsMm[0]).z;
            var back = Quaternion.Inverse(rotation);
            AddFill(flat, p => back * new Vector3(p.x, p.y, depth), color);
        }

        // A filled outline; additive, so dim colours look see-through.
        public void AddFill(IReadOnlyList<Vector2> outline, Func<Vector2, Vector3> toBenchMm, Color color)
        {
            if (m_FillMaterial == null)
                return;
            var count = outline.Count;
            if (count > 1 && (outline[0] - outline[count - 1]).sqrMagnitude < 1e-6f)
                count--;
            var corners = new List<Vector2>(count);
            for (var i = 0; i < count; i++)
                corners.Add(outline[i]);
            var triangles = SketchMath.Triangulate(corners);
            if (triangles.Count == 0)
                return;
            if (m_FillsUsed == m_Fills.Count)
            {
                var go = new GameObject("Region Fill");
                go.transform.SetParent(transform, false);
                var mesh = new Mesh { name = "Region Fill" };
                mesh.MarkDynamic();
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = go.AddComponent<MeshRenderer>();
                var material = new Material(m_FillMaterial) { mainTexture = null };
                renderer.sharedMaterial = material;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                m_Fills.Add((renderer, mesh, material));
            }
            var (fill, fillMesh, fillMaterial) = m_Fills[m_FillsUsed++];
            var vertices = new Vector3[count];
            for (var i = 0; i < count; i++)
                vertices[i] = toBenchMm(corners[i]) * CadUnits.MetresPerMm;
            fillMesh.Clear();
            fillMesh.vertices = vertices;
            fillMesh.SetTriangles(triangles, 0);
            fillMesh.RecalculateBounds();
            fillMaterial.SetColor(s_BaseColor, color);
            fill.enabled = true;
        }

        public void Add(PartData data, PartFace face, Color color, float widthMm = 1.5f) =>
            AddLoop(FaceMath.Outline(data, face), color, widthMm);

        // Any outline, in bench mm.
        public void AddLoop(IReadOnlyList<Vector3> pointsMm, Color color, float widthMm = 1.5f)
        {
            if (m_Used == m_Lines.Count)
            {
                var line = new GameObject("Face Outline").AddComponent<LineRenderer>();
                line.transform.SetParent(transform, false);
                var material = m_LineMaterial != null ? new Material(m_LineMaterial) : null;
                line.sharedMaterial = material;
                line.useWorldSpace = false;
                line.numCornerVertices = 2;
                line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                line.receiveShadows = false;
                m_Lines.Add((line, material));
            }
            var (renderer, mat) = m_Lines[m_Used++];
            renderer.positionCount = pointsMm.Count;
            for (var i = 0; i < pointsMm.Count; i++)
                renderer.SetPosition(i, pointsMm[i] * CadUnits.MetresPerMm);
            renderer.widthMultiplier = widthMm * CadUnits.MetresPerMm;
            if (mat != null)
                mat.SetColor(s_BaseColor, color);
            renderer.enabled = true;
        }

        public void End()
        {
            for (var i = m_Used; i < m_Lines.Count; i++)
                m_Lines[i].line.enabled = false;
            for (var i = m_FillsUsed; i < m_Fills.Count; i++)
                m_Fills[i].renderer.enabled = false;
        }
    }
}
