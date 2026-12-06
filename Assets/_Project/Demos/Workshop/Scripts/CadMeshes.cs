using System.Collections.Generic;
using UnityEngine;

namespace CardboardXR.Demos.Workshop
{
    public enum PartShape
    {
        Box = 0,
        Cylinder = 1,
        Sphere = 2,
        Wedge = 3,
        // A sketched outline pushed up (PartData.profile); each part has its own mesh.
        Extrusion = 4,
        // Merged parts: stored triangles (PartData.mesh*).
        Mesh = 5,
    }

    /// <summary>
    /// Procedural unit meshes (1 x 1 x 1 m) with the pivot at the bottom centre:
    /// x and z span [-0.5, 0.5], y spans [0, 1]. A part's transform scale is its size in metres,
    /// so the same mesh serves every part and the STL exporter just applies the transform.
    /// </summary>
    public static class CadMeshes
    {
        static readonly Dictionary<PartShape, Mesh> s_Cache = new Dictionary<PartShape, Mesh>();

        public static Mesh Get(PartShape shape)
        {
            if (s_Cache.TryGetValue(shape, out var mesh) && mesh != null)
                return mesh;

            mesh = Shape(shape, null).ToMesh(shape.ToString());
            s_Cache[shape] = mesh;
            return mesh;
        }

        static readonly Vector2[] s_UnitSquare =
        {
            new Vector2(-.5f, -.5f), new Vector2(.5f, -.5f), new Vector2(.5f, .5f), new Vector2(-.5f, .5f),
        };

        static Builder Shape(PartShape shape, IReadOnlyList<Vector2> outline,
            Vector3[] meshVertices = null, Vector3[] meshNormals = null, int[] meshTriangles = null)
        {
            var b = new Builder();
            switch (shape)
            {
                case PartShape.Mesh:
                    if (meshVertices == null || meshTriangles == null)
                    {
                        BuildBox(b);
                        break;
                    }
                    b.Vertices.AddRange(meshVertices);
                    if (meshNormals != null && meshNormals.Length == meshVertices.Length)
                        b.Normals.AddRange(meshNormals);
                    else
                        foreach (var _ in meshVertices)
                            b.Normals.Add(Vector3.up);
                    b.Triangles.AddRange(meshTriangles);
                    break;
                case PartShape.Box: BuildBox(b); break;
                case PartShape.Cylinder: BuildCylinder(b, 48); break;
                case PartShape.Sphere: BuildSphere(b, 32, 16); break;
                case PartShape.Wedge: BuildWedge(b); break;
                case PartShape.Extrusion: BuildExtrusion(b, outline == null || outline.Count < 3 ? s_UnitSquare : outline); break;
            }
            return b;
        }

        /// <summary>Whether a part needs a mesh of its own rather than its shape's shared one.</summary>
        public static bool NeedsOwnMesh(PartData data) =>
            data.shape is PartShape.Extrusion or PartShape.Mesh || (data.cuts != null && data.cuts.Length > 0);

        /// <summary>
        /// A new unit mesh for a part: its shape (or outline), less each of its cuts. The caller owns it.
        /// </summary>
        public static Mesh Build(PartData data)
        {
            var name = data.cuts is { Length: > 0 } ? $"{data.shape} with {data.cuts.Length} cuts" : data.shape.ToString();
            return Solid(data).ToMesh(name);
        }

        // The part's shape less its cuts, in unit space.
        static Builder Solid(PartData data)
        {
            var b = Shape(data.shape, data.profile, data.meshVertices, data.meshNormals, data.meshTriangles);
            if (data.cuts == null || data.cuts.Length == 0)
                return b;
            var solid = Csg.FromTriangles(b.Vertices, b.Normals, b.Triangles);
            foreach (var cut in data.cuts)
            {
                var tool = Shape(cut.shape, cut.profile, cut.meshVertices, cut.meshNormals, cut.meshTriangles);
                solid = solid.Subtract(Csg.FromTriangles(tool.Vertices, tool.Normals, tool.Triangles, cut.Matrix));
            }
            var result = new Builder();
            solid.ToTriangles(result.Vertices, result.Normals, result.Triangles);
            return result;
        }

        // Parts joined into one Mesh part, standing at its bounds' bottom centre.
        public static PartData Merge(IReadOnlyList<PartData> parts)
        {
            Csg joined = null;
            foreach (var part in parts)
            {
                var b = Solid(part);
                var solid = Csg.FromTriangles(b.Vertices, b.Normals, b.Triangles, CadUnits.PartToMm(part));
                joined = joined == null ? solid : joined.Union(solid);
            }
            var vertices = new List<Vector3>();
            var normals = new List<Vector3>();
            var triangles = new List<int>();
            joined?.ToTriangles(vertices, normals, triangles);
            if (vertices.Count == 0)
                return parts.Count > 0 ? parts[0] : default;
            var min = vertices[0];
            var max = vertices[0];
            foreach (var v in vertices)
            {
                min = Vector3.Min(min, v);
                max = Vector3.Max(max, v);
            }
            var size = Vector3.Max(max - min, Vector3.one * 0.01f);
            var position = new Vector3((min.x + max.x) * 0.5f, min.y, (min.z + max.z) * 0.5f);
            var unit = new Vector3[vertices.Count];
            var unitNormals = new Vector3[vertices.Count];
            for (var i = 0; i < unit.Length; i++)
            {
                var v = vertices[i] - position;
                unit[i] = new Vector3(v.x / size.x, v.y / size.y, v.z / size.z);
                // Normals scale the other way to positions.
                unitNormals[i] = Vector3.Scale(normals[i], size).normalized;
            }
            return new PartData
            {
                shape = PartShape.Mesh,
                positionMm = position,
                sizeMm = size,
                colorIndex = parts[0].colorIndex,
                meshVertices = unit,
                meshNormals = unitNormals,
                meshTriangles = triangles.ToArray(),
            };
        }

        /// <summary>
        /// A new unit mesh for an extrusion: the outline (x, z within [-0.5, 0.5]) from y = 0 to 1, with
        /// flat sides. The caller owns it. Falls back to a square for an outline that can't be filled.
        /// </summary>
        public static Mesh Extrusion(IReadOnlyList<Vector2> outline)
        {
            var b = new Builder();
            BuildExtrusion(b, outline == null || outline.Count < 3 ? s_UnitSquare : outline);
            return b.ToMesh(PartShape.Extrusion.ToString());
        }

        static void BuildExtrusion(Builder b, IReadOnlyList<Vector2> outline)
        {
            var points = new List<Vector2>(outline);
            if (SketchMath.SignedArea(points) < 0f)
                points.Reverse();
            var triangles = SketchMath.Triangulate(points);
            if (triangles.Count == 0)
            {
                points = new List<Vector2>(s_UnitSquare);
                triangles = SketchMath.Triangulate(points);
            }

            Vector3 Bottom(Vector2 p) => new Vector3(p.x, 0f, p.y);
            Vector3 Top(Vector2 p) => new Vector3(p.x, 1f, p.y);
            for (var i = 0; i < triangles.Count; i += 3)
            {
                var p0 = points[triangles[i]];
                var p1 = points[triangles[i + 1]];
                var p2 = points[triangles[i + 2]];
                b.Tri(Bottom(p0), Bottom(p1), Bottom(p2), Vector3.down);
                b.Tri(Top(p0), Top(p1), Top(p2), Vector3.up);
            }
            // Counter-clockwise in (x, z): each side's outside is to the right of the edge.
            for (var i = 0; i < points.Count; i++)
            {
                var p = points[i];
                var q = points[(i + 1) % points.Count];
                var edge = q - p;
                if (edge.sqrMagnitude < 1e-10f)
                    continue;
                var outward = new Vector3(edge.y, 0f, -edge.x).normalized;
                b.Quad(Bottom(p), Bottom(q), Top(q), Top(p), outward);
            }
        }

        static void BuildBox(Builder b)
        {
            var p = new[]
            {
                new Vector3(-.5f, 0, -.5f), new Vector3(.5f, 0, -.5f), new Vector3(.5f, 0, .5f), new Vector3(-.5f, 0, .5f),
                new Vector3(-.5f, 1, -.5f), new Vector3(.5f, 1, -.5f), new Vector3(.5f, 1, .5f), new Vector3(-.5f, 1, .5f),
            };
            b.Quad(p[0], p[1], p[2], p[3], Vector3.down);
            b.Quad(p[4], p[5], p[6], p[7], Vector3.up);
            b.Quad(p[0], p[1], p[5], p[4], Vector3.back);
            b.Quad(p[3], p[2], p[6], p[7], Vector3.forward);
            b.Quad(p[0], p[3], p[7], p[4], Vector3.left);
            b.Quad(p[1], p[2], p[6], p[5], Vector3.right);
        }

        static void BuildCylinder(Builder b, int segments)
        {
            var bottomCentre = Vector3.zero;
            var topCentre = Vector3.up;
            for (var i = 0; i < segments; i++)
            {
                var a0 = i * Mathf.PI * 2f / segments;
                var a1 = (i + 1) * Mathf.PI * 2f / segments;
                var d0 = new Vector3(Mathf.Cos(a0), 0, Mathf.Sin(a0));
                var d1 = new Vector3(Mathf.Cos(a1), 0, Mathf.Sin(a1));
                var b0 = d0 * .5f;
                var b1 = d1 * .5f;
                var t0 = b0 + Vector3.up;
                var t1 = b1 + Vector3.up;

                // Smooth side.
                var outward = (d0 + d1).normalized;
                b.Tri(b0, b1, t1, d0, d1, d1, outward);
                b.Tri(b0, t1, t0, d0, d1, d0, outward);
                // Flat caps.
                b.Tri(bottomCentre, b0, b1, Vector3.down);
                b.Tri(topCentre, t0, t1, Vector3.up);
            }
        }

        static void BuildSphere(Builder b, int longitude, int latitude)
        {
            var centre = new Vector3(0, .5f, 0);
            Vector3 Point(int lon, int lat)
            {
                var theta = lat * Mathf.PI / latitude; // 0 at top
                var phi = lon * Mathf.PI * 2f / longitude;
                return new Vector3(Mathf.Sin(theta) * Mathf.Cos(phi), Mathf.Cos(theta), Mathf.Sin(theta) * Mathf.Sin(phi));
            }

            for (var lat = 0; lat < latitude; lat++)
            {
                for (var lon = 0; lon < longitude; lon++)
                {
                    var n00 = Point(lon, lat);
                    var n10 = Point(lon + 1, lat);
                    var n01 = Point(lon, lat + 1);
                    var n11 = Point(lon + 1, lat + 1);
                    var outward = (n00 + n10 + n01 + n11).normalized;
                    if (lat != 0)
                        b.Tri(centre + n00 * .5f, centre + n10 * .5f, centre + n11 * .5f, n00, n10, n11, outward);
                    if (lat != latitude - 1)
                        b.Tri(centre + n00 * .5f, centre + n11 * .5f, centre + n01 * .5f, n00, n11, n01, outward);
                }
            }
        }

        static void BuildWedge(Builder b)
        {
            // A ramp: full height at the back (+z), zero at the front (-z).
            var a = new Vector3(-.5f, 0, -.5f);
            var bb = new Vector3(.5f, 0, -.5f);
            var c = new Vector3(.5f, 0, .5f);
            var d = new Vector3(-.5f, 0, .5f);
            var e = new Vector3(-.5f, 1, .5f);
            var f = new Vector3(.5f, 1, .5f);
            b.Quad(a, bb, c, d, Vector3.down);
            b.Quad(d, c, f, e, Vector3.forward);
            b.Quad(a, bb, f, e, new Vector3(0, 1, -1).normalized);
            b.Tri(a, d, e, Vector3.left);
            b.Tri(bb, c, f, Vector3.right);
        }

        /// <summary>Collects triangles and orients each one so its front face points along the given outward direction.</summary>
        class Builder
        {
            readonly List<Vector3> m_Vertices = new List<Vector3>();
            readonly List<Vector3> m_Normals = new List<Vector3>();
            readonly List<int> m_Triangles = new List<int>();

            public List<Vector3> Vertices => m_Vertices;
            public List<Vector3> Normals => m_Normals;
            public List<int> Triangles => m_Triangles;

            public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal)
            {
                Tri(a, b, c, normal);
                Tri(a, c, d, normal);
            }

            public void Tri(Vector3 a, Vector3 b, Vector3 c, Vector3 normal) => Tri(a, b, c, normal, normal, normal, normal);

            public void Tri(Vector3 a, Vector3 b, Vector3 c, Vector3 na, Vector3 nb, Vector3 nc, Vector3 outward)
            {
                // Unity treats a triangle as front-facing where cross(b - a, c - a) points.
                if (Vector3.Dot(Vector3.Cross(b - a, c - a), outward) < 0)
                {
                    (b, c) = (c, b);
                    (nb, nc) = (nc, nb);
                }

                var i = m_Vertices.Count;
                m_Vertices.Add(a); m_Vertices.Add(b); m_Vertices.Add(c);
                m_Normals.Add(na); m_Normals.Add(nb); m_Normals.Add(nc);
                m_Triangles.Add(i); m_Triangles.Add(i + 1); m_Triangles.Add(i + 2);
            }

            public Mesh ToMesh(string name)
            {
                var mesh = new Mesh { name = "CAD " + name };
                if (m_Vertices.Count > 65000)
                    mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
                mesh.SetVertices(m_Vertices);
                mesh.SetNormals(m_Normals);
                mesh.SetTriangles(m_Triangles, 0);
                mesh.RecalculateBounds();
                return mesh;
            }
        }
    }
}
