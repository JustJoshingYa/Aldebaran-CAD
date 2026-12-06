using System.Collections.Generic;
using UnityEngine;

namespace CardboardXR.Demos.Workshop
{
    // Solid booleans on triangle meshes with BSP trees, after Evan Wallace's csg.js (MIT): enough to
    // subtract a cut's body from a part. Meshes go in as triangles whose front face points outward
    // (cross(b - a, c - a), as CadMeshes builds them) and come out the same way, flat polygons
    // fanned back into triangles, carrying vertex normals through. Pure C#, no Unity objects, so it
    // can be tested and run off the main thread.
    public class Csg
    {
        const float k_Epsilon = 1e-5f;

        struct Vertex
        {
            public Vector3 Position;
            public Vector3 Normal;

            public Vertex(Vector3 position, Vector3 normal)
            {
                Position = position;
                Normal = normal;
            }

            public Vertex Flipped => new(Position, -Normal);

            public Vertex Lerp(Vertex other, float t) =>
                new(Vector3.Lerp(Position, other.Position, t), Vector3.Lerp(Normal, other.Normal, t));
        }

        struct Plane
        {
            public Vector3 Normal;
            public float W;

            public static bool TryFromPoints(Vector3 a, Vector3 b, Vector3 c, out Plane plane)
            {
                var n = Vector3.Cross(b - a, c - a);
                plane = default;
                if (n.sqrMagnitude < 1e-20f)
                    return false;
                n.Normalize();
                plane = new Plane { Normal = n, W = Vector3.Dot(n, a) };
                return true;
            }

            public Plane Flipped => new() { Normal = -Normal, W = -W };
        }

        class Polygon
        {
            public List<Vertex> Vertices;
            public Plane Plane;

            public Polygon(List<Vertex> vertices, Plane plane)
            {
                Vertices = vertices;
                Plane = plane;
            }

            public Polygon Flipped()
            {
                var flipped = new List<Vertex>(Vertices.Count);
                for (var i = Vertices.Count - 1; i >= 0; i--)
                    flipped.Add(Vertices[i].Flipped);
                return new Polygon(flipped, Plane.Flipped);
            }
        }

        const int k_Coplanar = 0, k_Front = 1, k_Back = 2, k_Spanning = 3;

        // Sorts a polygon against the plane, splitting it where it spans.
        static void Split(Plane plane, Polygon polygon, List<Polygon> coplanarFront, List<Polygon> coplanarBack,
            List<Polygon> front, List<Polygon> back)
        {
            var type = 0;
            var count = polygon.Vertices.Count;
            var types = new int[count];
            for (var i = 0; i < count; i++)
            {
                var t = Vector3.Dot(plane.Normal, polygon.Vertices[i].Position) - plane.W;
                var side = t < -k_Epsilon ? k_Back : t > k_Epsilon ? k_Front : k_Coplanar;
                type |= side;
                types[i] = side;
            }

            switch (type)
            {
                case k_Coplanar:
                    (Vector3.Dot(plane.Normal, polygon.Plane.Normal) > 0f ? coplanarFront : coplanarBack).Add(polygon);
                    break;
                case k_Front:
                    front.Add(polygon);
                    break;
                case k_Back:
                    back.Add(polygon);
                    break;
                default:
                    var f = new List<Vertex>();
                    var b = new List<Vertex>();
                    for (var i = 0; i < count; i++)
                    {
                        var j = (i + 1) % count;
                        int ti = types[i], tj = types[j];
                        Vertex vi = polygon.Vertices[i], vj = polygon.Vertices[j];
                        if (ti != k_Back)
                            f.Add(vi);
                        if (ti != k_Front)
                            b.Add(vi);
                        if ((ti | tj) == k_Spanning)
                        {
                            var t = (plane.W - Vector3.Dot(plane.Normal, vi.Position)) /
                                    Vector3.Dot(plane.Normal, vj.Position - vi.Position);
                            var v = vi.Lerp(vj, t);
                            f.Add(v);
                            b.Add(v);
                        }
                    }
                    if (f.Count >= 3)
                        front.Add(new Polygon(f, polygon.Plane));
                    if (b.Count >= 3)
                        back.Add(new Polygon(b, polygon.Plane));
                    break;
            }
        }

        class Node
        {
            Plane m_Plane;
            bool m_HasPlane;
            Node m_Front, m_Back;
            readonly List<Polygon> m_Polygons = new();

            public Node(List<Polygon> polygons)
            {
                if (polygons != null)
                    Build(polygons);
            }

            // Solid becomes space and space solid.
            public void Invert()
            {
                for (var i = 0; i < m_Polygons.Count; i++)
                    m_Polygons[i] = m_Polygons[i].Flipped();
                m_Plane = m_Plane.Flipped;
                m_Front?.Invert();
                m_Back?.Invert();
                (m_Front, m_Back) = (m_Back, m_Front);
            }

            // What of the polygons is outside this solid.
            public List<Polygon> Clip(List<Polygon> polygons)
            {
                if (!m_HasPlane)
                    return new List<Polygon>(polygons);
                var front = new List<Polygon>();
                var back = new List<Polygon>();
                foreach (var polygon in polygons)
                    Split(m_Plane, polygon, front, back, front, back);
                front = m_Front != null ? m_Front.Clip(front) : front;
                back = m_Back != null ? m_Back.Clip(back) : new List<Polygon>();
                front.AddRange(back);
                return front;
            }

            // Removes everything in this tree that's inside the other's solid.
            public void ClipTo(Node other)
            {
                var kept = other.Clip(m_Polygons);
                m_Polygons.Clear();
                m_Polygons.AddRange(kept);
                m_Front?.ClipTo(other);
                m_Back?.ClipTo(other);
            }

            public void CollectPolygons(List<Polygon> into)
            {
                into.AddRange(m_Polygons);
                m_Front?.CollectPolygons(into);
                m_Back?.CollectPolygons(into);
            }

            public void Build(List<Polygon> polygons)
            {
                if (polygons.Count == 0)
                    return;
                if (!m_HasPlane)
                {
                    m_Plane = polygons[0].Plane;
                    m_HasPlane = true;
                }
                var front = new List<Polygon>();
                var back = new List<Polygon>();
                foreach (var polygon in polygons)
                    Split(m_Plane, polygon, m_Polygons, m_Polygons, front, back);
                if (front.Count > 0)
                {
                    m_Front ??= new Node(null);
                    m_Front.Build(front);
                }
                if (back.Count > 0)
                {
                    m_Back ??= new Node(null);
                    m_Back.Build(back);
                }
            }
        }

        readonly List<Polygon> m_Polygons;

        Csg(List<Polygon> polygons) => m_Polygons = polygons;

        // A solid from triangles (three indices each), each vertex moved by matrix; normals follow.
        public static Csg FromTriangles(IReadOnlyList<Vector3> vertices, IReadOnlyList<Vector3> normals, IReadOnlyList<int> triangles,
            Matrix4x4? matrix = null)
        {
            var m = matrix ?? Matrix4x4.identity;
            var normalMatrix = matrix.HasValue ? m.inverse.transpose : Matrix4x4.identity;
            var polygons = new List<Polygon>(triangles.Count / 3);
            for (var i = 0; i + 2 < triangles.Count; i += 3)
            {
                var list = new List<Vertex>(3);
                for (var k = 0; k < 3; k++)
                {
                    var index = triangles[i + k];
                    list.Add(new Vertex(m.MultiplyPoint3x4(vertices[index]), normalMatrix.MultiplyVector(normals[index]).normalized));
                }
                if (Plane.TryFromPoints(list[0].Position, list[1].Position, list[2].Position, out var plane))
                    polygons.Add(new Polygon(list, plane));
            }
            return new Csg(polygons);
        }

        // This solid with the other's taken away.
        public Csg Subtract(Csg other)
        {
            var a = new Node(new List<Polygon>(m_Polygons));
            var b = new Node(new List<Polygon>(other.m_Polygons));
            a.Invert();
            a.ClipTo(b);
            b.ClipTo(a);
            b.Invert();
            b.ClipTo(a);
            b.Invert();
            var rest = new List<Polygon>();
            b.CollectPolygons(rest);
            a.Build(rest);
            a.Invert();
            var result = new List<Polygon>();
            a.CollectPolygons(result);
            return new Csg(result);
        }

        // Both solids as one.
        public Csg Union(Csg other)
        {
            var a = new Node(new List<Polygon>(m_Polygons));
            var b = new Node(new List<Polygon>(other.m_Polygons));
            a.ClipTo(b);
            b.ClipTo(a);
            b.Invert();
            b.ClipTo(a);
            b.Invert();
            var rest = new List<Polygon>();
            b.CollectPolygons(rest);
            a.Build(rest);
            var result = new List<Polygon>();
            a.CollectPolygons(result);
            return new Csg(result);
        }

        public int PolygonCount => m_Polygons.Count;

        // Back to triangles: each (convex) polygon as a fan.
        public void ToTriangles(List<Vector3> vertices, List<Vector3> normals, List<int> triangles)
        {
            foreach (var polygon in m_Polygons)
            {
                var start = vertices.Count;
                foreach (var v in polygon.Vertices)
                {
                    vertices.Add(v.Position);
                    var n = v.Normal.sqrMagnitude > 1e-12f ? v.Normal.normalized : polygon.Plane.Normal;
                    normals.Add(n);
                }
                for (var i = 1; i + 1 < polygon.Vertices.Count; i++)
                {
                    triangles.Add(start);
                    triangles.Add(start + i);
                    triangles.Add(start + i + 1);
                }
            }
        }

        // The enclosed volume of triangles whose fronts face out, for checking results.
        public static float Volume(IReadOnlyList<Vector3> vertices, IReadOnlyList<int> triangles)
        {
            var volume = 0f;
            for (var i = 0; i + 2 < triangles.Count; i += 3)
                volume += Vector3.Dot(vertices[triangles[i]], Vector3.Cross(vertices[triangles[i + 1]], vertices[triangles[i + 2]]));
            return volume / 6f;
        }
    }
}
