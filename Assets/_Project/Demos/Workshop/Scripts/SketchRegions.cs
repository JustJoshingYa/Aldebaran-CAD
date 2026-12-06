using System.Collections.Generic;
using UnityEngine;

namespace CardboardXR.Demos.Workshop
{
    // Every enclosed area of a sketch, from all its lines together.
    public sealed class SketchRegions
    {
        const float k_SamePoint = 0.05f;

        readonly IReadOnlyList<SketchEntity> m_Entities;
        readonly int[] m_SegmentCount;
        readonly List<Vector2> m_Vertices = new();
        readonly Dictionary<Vector2Int, List<int>> m_Grid = new();
        readonly List<int> m_EdgeA = new();
        readonly List<int> m_EdgeB = new();
        readonly List<List<int>> m_EdgeEntities = new();
        readonly HashSet<int> m_LooseEntities = new();
        int[] m_Next;
        int[] m_Face;

        // One per area; index is the face id.
        public List<SketchProfile> Faces { get; } = new();

        SketchRegions(IReadOnlyList<SketchEntity> entities)
        {
            m_Entities = entities;
            m_SegmentCount = new int[entities.Count];
        }

        public static SketchRegions Build(IReadOnlyList<SketchEntity> entities)
        {
            var regions = new SketchRegions(entities);
            regions.Run();
            return regions;
        }

        // Half-edge h runs along edge h/2; odd ones run backwards.
        int From(int h) => (h & 1) == 0 ? m_EdgeA[h >> 1] : m_EdgeB[h >> 1];
        int To(int h) => From(h ^ 1);

        void Run()
        {
            var segA = new List<Vector2>();
            var segB = new List<Vector2>();
            var segEntity = new List<int>();
            for (var i = 0; i < m_Entities.Count; i++)
            {
                if (m_Entities[i].IsDegenerate)
                    continue;
                var points = SketchMath.Outline(m_Entities[i]);
                for (var k = 0; k + 1 < points.Count; k++)
                {
                    if ((points[k + 1] - points[k]).sqrMagnitude <= k_SamePoint * k_SamePoint)
                        continue;
                    segA.Add(points[k]);
                    segB.Add(points[k + 1]);
                    segEntity.Add(i);
                    m_SegmentCount[i]++;
                }
            }

            var count = segA.Count;
            var splits = new List<float>[count];
            for (var i = 0; i < count; i++)
                splits[i] = new List<float> { 0f, 1f };
            for (var i = 0; i < count; i++)
            {
                for (var j = i + 1; j < count; j++)
                    Intersect(segA[i], segB[i], splits[i], segA[j], segB[j], splits[j]);
            }

            var edgeIndex = new Dictionary<long, int>();
            for (var i = 0; i < count; i++)
            {
                var ts = splits[i];
                ts.Sort();
                var previous = -1;
                foreach (var t in ts)
                {
                    var v = VertexAt(Vector2.LerpUnclamped(segA[i], segB[i], t));
                    if (previous >= 0 && v != previous)
                        AddEdge(previous, v, segEntity[i], edgeIndex);
                    previous = v;
                }
            }
            PruneLoose();
            BuildFaces();
        }

        static void Intersect(Vector2 a, Vector2 b, List<float> onAB, Vector2 c, Vector2 d, List<float> onCD)
        {
            var min1 = Vector2.Min(a, b) - Vector2.one * k_SamePoint;
            var max1 = Vector2.Max(a, b) + Vector2.one * k_SamePoint;
            if (Mathf.Max(c.x, d.x) < min1.x || Mathf.Min(c.x, d.x) > max1.x ||
                Mathf.Max(c.y, d.y) < min1.y || Mathf.Min(c.y, d.y) > max1.y)
                return;
            // Ends touching the other segment (T joins, shared sides).
            AddIfOn(a, b, c, onAB);
            AddIfOn(a, b, d, onAB);
            AddIfOn(c, d, a, onCD);
            AddIfOn(c, d, b, onCD);
            var r = b - a;
            var s = d - c;
            var denominator = Cross(r, s);
            if (Mathf.Abs(denominator) <= 1e-9f * r.magnitude * s.magnitude)
                return;
            var t = Cross(c - a, s) / denominator;
            var u = Cross(c - a, r) / denominator;
            if (t > 0f && t < 1f && u > 0f && u < 1f)
            {
                onAB.Add(t);
                onCD.Add(u);
            }
        }

        static void AddIfOn(Vector2 a, Vector2 b, Vector2 p, List<float> splits)
        {
            var ab = b - a;
            var t = Vector2.Dot(p - a, ab) / ab.sqrMagnitude;
            if (t <= 0f || t >= 1f)
                return;
            if ((a + ab * t - p).sqrMagnitude <= k_SamePoint * k_SamePoint)
                splits.Add(t);
        }

        int VertexAt(Vector2 p)
        {
            var cell = new Vector2Int(Mathf.FloorToInt(p.x / k_SamePoint), Mathf.FloorToInt(p.y / k_SamePoint));
            for (var dx = -1; dx <= 1; dx++)
            {
                for (var dy = -1; dy <= 1; dy++)
                {
                    if (!m_Grid.TryGetValue(cell + new Vector2Int(dx, dy), out var list))
                        continue;
                    foreach (var v in list)
                    {
                        if ((m_Vertices[v] - p).sqrMagnitude <= k_SamePoint * k_SamePoint)
                            return v;
                    }
                }
            }
            m_Vertices.Add(p);
            if (!m_Grid.TryGetValue(cell, out var here))
                m_Grid[cell] = here = new List<int>();
            here.Add(m_Vertices.Count - 1);
            return m_Vertices.Count - 1;
        }

        void AddEdge(int u, int v, int entity, Dictionary<long, int> edgeIndex)
        {
            var key = ((long)Mathf.Min(u, v) << 32) | (uint)Mathf.Max(u, v);
            if (edgeIndex.TryGetValue(key, out var existing))
            {
                if (!m_EdgeEntities[existing].Contains(entity))
                    m_EdgeEntities[existing].Add(entity);
                return;
            }
            edgeIndex[key] = m_EdgeA.Count;
            m_EdgeA.Add(u);
            m_EdgeB.Add(v);
            m_EdgeEntities.Add(new List<int> { entity });
        }

        // Dead-end lines bound nothing; their entities are noted.
        void PruneLoose()
        {
            var degree = new int[m_Vertices.Count];
            for (var e = 0; e < m_EdgeA.Count; e++)
            {
                degree[m_EdgeA[e]]++;
                degree[m_EdgeB[e]]++;
            }
            var removed = new bool[m_EdgeA.Count];
            bool changed;
            do
            {
                changed = false;
                for (var e = 0; e < m_EdgeA.Count; e++)
                {
                    if (removed[e] || (degree[m_EdgeA[e]] > 1 && degree[m_EdgeB[e]] > 1))
                        continue;
                    removed[e] = true;
                    degree[m_EdgeA[e]]--;
                    degree[m_EdgeB[e]]--;
                    m_LooseEntities.UnionWith(m_EdgeEntities[e]);
                    changed = true;
                }
            } while (changed);
            for (var e = m_EdgeA.Count - 1; e >= 0; e--)
            {
                if (!removed[e])
                    continue;
                m_EdgeA.RemoveAt(e);
                m_EdgeB.RemoveAt(e);
                m_EdgeEntities.RemoveAt(e);
            }
        }

        void BuildFaces()
        {
            var halfEdges = m_EdgeA.Count * 2;
            m_Next = new int[halfEdges];
            m_Face = new int[halfEdges];
            var outgoing = new List<int>[m_Vertices.Count];
            for (var v = 0; v < outgoing.Length; v++)
                outgoing[v] = new List<int>();
            for (var h = 0; h < halfEdges; h++)
                outgoing[From(h)].Add(h);
            var position = new int[halfEdges];
            foreach (var list in outgoing)
            {
                list.Sort((p, q) => Angle(p).CompareTo(Angle(q)));
                for (var k = 0; k < list.Count; k++)
                    position[list[k]] = k;
            }
            // Face on the left: next edge is clockwise from the way back.
            for (var h = 0; h < halfEdges; h++)
            {
                var list = outgoing[To(h)];
                m_Next[h] = list[(position[h ^ 1] - 1 + list.Count) % list.Count];
            }

            var component = Components();
            var visited = new bool[halfEdges];
            var outers = new List<List<int>>();
            var inners = new List<List<int>>();
            for (var h = 0; h < halfEdges; h++)
            {
                if (visited[h])
                    continue;
                var loop = Trace(h, m_Next, visited);
                if (LoopArea(loop) > 1e-3f)
                    outers.Add(loop);
                else
                    inners.Add(loop);
            }

            var outerPoints = new List<List<Vector2>>();
            var outerAreas = new List<float>();
            for (var f = 0; f < outers.Count; f++)
            {
                foreach (var h in outers[f])
                    m_Face[h] = f;
                outerPoints.Add(LoopPoints(outers[f]));
                outerAreas.Add(LoopArea(outers[f]));
            }
            var holes = new List<List<int>>[outers.Count];
            for (var f = 0; f < outers.Count; f++)
                holes[f] = new List<List<int>>();
            foreach (var loop in inners)
            {
                var p = m_Vertices[From(loop[0])];
                var own = component[From(loop[0])];
                var best = -1;
                for (var f = 0; f < outers.Count; f++)
                {
                    if (component[From(outers[f][0])] == own || !SketchMath.InPolygon(p, outerPoints[f]))
                        continue;
                    if (best < 0 || outerAreas[f] < outerAreas[best])
                        best = f;
                }
                foreach (var h in loop)
                    m_Face[h] = best;
                if (best >= 0)
                    holes[best].Add(loop);
            }

            for (var f = 0; f < outers.Count; f++)
            {
                var face = MakeProfile(outers[f]);
                foreach (var hole in holes[f])
                {
                    var profile = MakeProfile(hole);
                    face.Holes.Add(profile);
                    foreach (var e in profile.Entities)
                    {
                        if (!face.Entities.Contains(e))
                            face.Entities.Add(e);
                    }
                }
                Faces.Add(face);
            }
        }

        float Angle(int h)
        {
            var d = m_Vertices[To(h)] - m_Vertices[From(h)];
            return Mathf.Atan2(d.y, d.x);
        }

        int[] Components()
        {
            var parent = new int[m_Vertices.Count];
            for (var v = 0; v < parent.Length; v++)
                parent[v] = v;
            int Root(int v)
            {
                while (parent[v] != v)
                    v = parent[v] = parent[parent[v]];
                return v;
            }
            for (var e = 0; e < m_EdgeA.Count; e++)
                parent[Root(m_EdgeA[e])] = Root(m_EdgeB[e]);
            for (var v = 0; v < parent.Length; v++)
                parent[v] = Root(v);
            return parent;
        }

        static List<int> Trace(int start, int[] next, bool[] visited)
        {
            var loop = new List<int>();
            var h = start;
            var guard = next.Length + 1;
            do
            {
                visited[h] = true;
                loop.Add(h);
                h = next[h];
            } while (h != start && guard-- > 0);
            return loop;
        }

        List<Vector2> LoopPoints(List<int> loop)
        {
            var points = new List<Vector2>(loop.Count);
            foreach (var h in loop)
                points.Add(m_Vertices[From(h)]);
            return points;
        }

        float LoopArea(List<int> loop) => SketchMath.SignedArea(LoopPoints(loop));

        // Whole circles, rectangles and polygons keep their shape.
        SketchProfile MakeProfile(List<int> loop)
        {
            var points = LoopPoints(loop);
            if (SketchMath.SignedArea(points) < 0f)
                points.Reverse();
            var counts = new Dictionary<int, int>();
            foreach (var h in loop)
            {
                foreach (var e in m_EdgeEntities[h >> 1])
                    counts[e] = counts.TryGetValue(e, out var n) ? n + 1 : 1;
            }
            var profile = new SketchProfile { Kind = SketchKind.Line, Points = points };
            foreach (var pair in counts)
            {
                profile.Entities.Add(pair.Key);
                var entity = m_Entities[pair.Key];
                if (entity.kind != SketchKind.Line && pair.Value == loop.Count && m_SegmentCount[pair.Key] == loop.Count)
                {
                    profile.Kind = entity.kind;
                    profile.Shape = entity;
                }
            }
            profile.Entities.Sort();
            if (profile.Kind == SketchKind.Line)
                SketchMath.RemoveCollinear(points);
            return profile;
        }

        // Picked faces joined: touching ones merge, holes kept.
        public List<SketchProfile> Union(ICollection<int> picked)
        {
            var result = new List<SketchProfile>();
            var boundary = new HashSet<int>();
            for (var h = 0; h < m_Face.Length; h++)
            {
                if (picked.Contains(m_Face[h]) && !picked.Contains(m_Face[h ^ 1]))
                    boundary.Add(h);
            }
            var visited = new HashSet<int>();
            var outers = new List<SketchProfile>();
            var holes = new List<SketchProfile>();
            foreach (var start in boundary)
            {
                if (visited.Contains(start))
                    continue;
                var loop = new List<int>();
                var h = start;
                var guard = m_Face.Length + 1;
                do
                {
                    visited.Add(h);
                    loop.Add(h);
                    var next = m_Next[h];
                    var turns = m_Face.Length;
                    while (!boundary.Contains(next) && turns-- > 0)
                        next = m_Next[next ^ 1];
                    h = next;
                } while (h != start && guard-- > 0);
                var profile = MakeProfile(loop);
                if (LoopArea(loop) > 0f)
                    outers.Add(profile);
                else
                    holes.Add(profile);
            }
            foreach (var hole in holes)
            {
                SketchProfile best = null;
                foreach (var outer in outers)
                {
                    if (!SketchMath.InPolygon(hole.Points[0], outer.Points))
                        continue;
                    if (best == null || Mathf.Abs(SketchMath.SignedArea(outer.Points)) < Mathf.Abs(SketchMath.SignedArea(best.Points)))
                        best = outer;
                }
                best?.Holes.Add(hole);
            }
            result.AddRange(outers);
            return result;
        }

        // Entities only bordering picked faces; others stay.
        public HashSet<int> UsedUp(ICollection<int> picked)
        {
            var touched = new HashSet<int>();
            var keep = new HashSet<int>(m_LooseEntities);
            for (var e = 0; e < m_EdgeA.Count; e++)
            {
                var f1 = m_Face[2 * e];
                var f2 = m_Face[2 * e + 1];
                var bordersPicked = picked.Contains(f1) || picked.Contains(f2);
                var bordersOther = (f1 >= 0 && !picked.Contains(f1)) || (f2 >= 0 && !picked.Contains(f2));
                foreach (var entity in m_EdgeEntities[e])
                {
                    if (bordersPicked)
                        touched.Add(entity);
                    if (bordersOther || !bordersPicked)
                        keep.Add(entity);
                }
            }
            touched.ExceptWith(keep);
            return touched;
        }

        public List<int> AllFaces()
        {
            var all = new List<int>();
            for (var f = 0; f < Faces.Count; f++)
                all.Add(f);
            return all;
        }

        static float Cross(Vector2 u, Vector2 v) => u.x * v.y - u.y * v.x;
    }
}
