using System;
using System.Collections.Generic;
using UnityEngine;

namespace CardboardXR.Demos.Workshop
{
    public enum SketchKind
    {
        Line = 0,
        Rectangle = 1,
        Circle = 2,
        // A regular polygon: centre A, a corner at B, `sides` corners.
        Polygon = 3,
    }

    // One sketch entity, on the sketch plane, in millimetres of the bench (x, z): a line from A to B, a
    // rectangle with corners A and B, a circle with its centre at A passing through B, or a regular
    // polygon with its centre at A and a corner at B.
    [Serializable]
    public struct SketchEntity
    {
        public const int DefaultSides = 6;

        public SketchKind kind;
        public Vector2 a;
        public Vector2 b;
        // Polygon only; 0 (as saved before polygons) is a hexagon.
        public int sides;

        public SketchEntity(SketchKind kind, Vector2 a, Vector2 b, int sides = 0)
        {
            this.kind = kind;
            this.a = a;
            this.b = b;
            this.sides = sides;
        }

        // A rectangle drawn from its centre out to a corner.
        public static SketchEntity CenterRectangle(Vector2 centre, Vector2 corner) =>
            new(SketchKind.Rectangle, 2f * centre - corner, corner);

        public float Radius => Vector2.Distance(a, b);

        public int Sides => sides >= 3 ? sides : DefaultSides;

        // A polygon's corners, counter-clockwise from B.
        public List<Vector2> Corners()
        {
            var corners = new List<Vector2>(Sides);
            var start = Mathf.Atan2(b.y - a.y, b.x - a.x);
            for (var i = 0; i < Sides; i++)
            {
                var angle = start + i * Mathf.PI * 2f / Sides;
                corners.Add(a + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * Radius);
            }
            return corners;
        }

        // "Hexagon" and the like.
        public static string PolygonName(int sides) => sides switch
        {
            3 => "Triangle",
            4 => "Square",
            5 => "Pentagon",
            6 => "Hexagon",
            7 => "Heptagon",
            8 => "Octagon",
            _ => $"{sides}-gon",
        };

        // Too small to keep: a click without a drag.
        public bool IsDegenerate => kind switch
        {
            SketchKind.Rectangle => Mathf.Abs(b.x - a.x) < 0.5f || Mathf.Abs(b.y - a.y) < 0.5f,
            _ => Vector2.Distance(a, b) < 0.5f,
        };

        // What it measures, for the label while drawing.
        public string Describe() => kind switch
        {
            SketchKind.Line => $"{CadUnits.Mm(Vector2.Distance(a, b))} mm",
            SketchKind.Rectangle => $"{CadUnits.Mm(Mathf.Abs(b.x - a.x))} × {CadUnits.Mm(Mathf.Abs(b.y - a.y))} mm",
            SketchKind.Polygon => $"{PolygonName(Sides)}, {CadUnits.Mm(Radius * 2f * Mathf.Cos(Mathf.PI / Sides))} mm across flats",
            _ => $"Ø {CadUnits.Mm(Radius * 2f)} mm",
        };
    }

    // Where the sketch lies: a plane through originMm (bench mm), turned by rotation. In the plane's
    // own frame the sketch's 2D (x, y) is (x, z), and +y is the plane's normal, out of the face it was
    // put on: extruding goes that way and cutting the other. The bench's plane has its origin in the
    // bench's middle and no turn, so sketch coordinates there are bench coordinates.
    [Serializable]
    public struct SketchPlane
    {
        public Vector3 originMm;
        public Quaternion rotation;

        public static SketchPlane Bench => new() { originMm = Vector3.zero, rotation = Quaternion.identity };

        // A saved plane from before planes existed, or a default struct, has a zero quaternion.
        public Quaternion Rotation
        {
            get
            {
                var q = rotation;
                var length = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
                return length < 1e-4f ? Quaternion.identity : new Quaternion(q.x / length, q.y / length, q.z / length, q.w / length);
            }
        }

        public Vector3 Normal => Rotation * Vector3.up;

        // On the bench's surface, facing up (wherever its origin is on it).
        public bool IsBench => Mathf.Abs(originMm.y) < 1e-3f && Vector3.Angle(Normal, Vector3.up) < 0.1f;

        // A point in the plane's frame (sketch x, height off the plane, sketch y) in bench mm.
        public Vector3 ToBench(Vector2 sketch, float up = 0f) => originMm + Rotation * new Vector3(sketch.x, up, sketch.y);

        // How far a bench point is off the plane, along its normal.
        public float Height(Vector3 benchMm) => Vector3.Dot(benchMm - originMm, Normal);

        // A part built in the plane's frame (such as by SketchMath.ToPart), placed on the bench.
        public PartData ToBench(PartData local)
        {
            local.positionMm = originMm + Rotation * local.positionMm;
            local.rotationDeg = (Rotation * Quaternion.Euler(local.rotationDeg)).eulerAngles;
            return local;
        }

        public bool SameAs(SketchPlane other) =>
            Vector3.Distance(originMm, other.originMm) < 1e-3f && Quaternion.Angle(Rotation, other.Rotation) < 0.01f;
    }

    // A closed region of the sketch that Extrude turns into a part: a rectangle, a circle, or lines
    // that join end to end into a loop. Entities are the sketch indices it is made of.
    public class SketchProfile
    {
        public SketchKind Kind;
        public List<int> Entities = new();
        // The outline's corners, counter-clockwise in (x, z), for Kind == Line or Polygon.
        public List<Vector2> Points = new();
        public SketchEntity Shape;
        // Areas cut out of this one, each counter-clockwise.
        public List<SketchProfile> Holes = new();
    }

    // The sketch's rules as pure functions, for the EditMode tests.
    public static class SketchMath
    {
        // Line ends this close (in mm) are the same point.

        // Where a pointer at rawMm draws: an existing end, corner or centre within reachMm, else the grid.
        public static Vector2 Snap(Vector2 rawMm, IReadOnlyList<SketchEntity> entities, float reachMm, out bool onPoint)
        {
            onPoint = false;
            var best = rawMm;
            var bestDistance = reachMm;
            foreach (var e in entities)
            {
                foreach (var p in KeyPoints(e))
                {
                    var d = Vector2.Distance(p, rawMm);
                    if (d <= bestDistance)
                    {
                        best = p;
                        bestDistance = d;
                        onPoint = true;
                    }
                }
            }
            return onPoint ? best : new Vector2(CadSnap.Length(rawMm.x), CadSnap.Length(rawMm.y));
        }

        static IEnumerable<Vector2> KeyPoints(SketchEntity e)
        {
            switch (e.kind)
            {
                case SketchKind.Line:
                    yield return e.a;
                    yield return e.b;
                    break;
                case SketchKind.Rectangle:
                    yield return e.a;
                    yield return e.b;
                    yield return new Vector2(e.a.x, e.b.y);
                    yield return new Vector2(e.b.x, e.a.y);
                    break;
                case SketchKind.Circle:
                    yield return e.a;
                    break;
                case SketchKind.Polygon:
                    yield return e.a;
                    foreach (var corner in e.Corners())
                        yield return corner;
                    break;
            }
        }

        // The points to draw an entity with, as one strip.
        public static List<Vector2> Outline(SketchEntity e, int circleSegments = 48)
        {
            var points = new List<Vector2>();
            switch (e.kind)
            {
                case SketchKind.Line:
                    points.Add(e.a);
                    points.Add(e.b);
                    break;
                case SketchKind.Rectangle:
                    points.Add(e.a);
                    points.Add(new Vector2(e.b.x, e.a.y));
                    points.Add(e.b);
                    points.Add(new Vector2(e.a.x, e.b.y));
                    points.Add(e.a);
                    break;
                case SketchKind.Polygon:
                    points.AddRange(e.Corners());
                    points.Add(points[0]);
                    break;
                case SketchKind.Circle:
                    var r = e.Radius;
                    for (var i = 0; i <= circleSegments; i++)
                    {
                        var angle = i * Mathf.PI * 2f / circleSegments;
                        points.Add(e.a + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * r);
                    }
                    break;
            }
            return points;
        }

        // Every enclosed area, from all lines together.
        public static List<SketchProfile> Profiles(IReadOnlyList<SketchEntity> entities) =>
            SketchRegions.Build(entities).Faces;

        // The closed region a point is in (the smallest, where one lies inside another), as an index
        // into profiles, or -1.
        public static int ProfileAt(IReadOnlyList<SketchProfile> profiles, Vector2 pointMm)
        {
            var best = -1;
            var bestArea = float.MaxValue;
            for (var i = 0; i < profiles.Count; i++)
            {
                if (!InProfile(profiles[i], pointMm))
                    continue;
                var area = Mathf.Abs(SignedArea(profiles[i].Points));
                if (area < bestArea)
                {
                    best = i;
                    bestArea = area;
                }
            }
            return best;
        }

        // Inside the outline and not in a hole.
        public static bool InProfile(SketchProfile profile, Vector2 pointMm)
        {
            bool inside;
            switch (profile.Kind)
            {
                case SketchKind.Rectangle:
                {
                    var min = Vector2.Min(profile.Shape.a, profile.Shape.b);
                    var max = Vector2.Max(profile.Shape.a, profile.Shape.b);
                    inside = pointMm.x >= min.x && pointMm.x <= max.x && pointMm.y >= min.y && pointMm.y <= max.y;
                    break;
                }
                case SketchKind.Circle:
                    inside = Vector2.Distance(pointMm, profile.Shape.a) <= profile.Shape.Radius;
                    break;
                default:
                    inside = InPolygon(pointMm, profile.Points);
                    break;
            }
            if (!inside)
                return false;
            foreach (var hole in profile.Holes)
            {
                if (InProfile(hole, pointMm))
                    return false;
            }
            return true;
        }

        // Even-odd: whether a point is inside a closed polygon.
        public static bool InPolygon(Vector2 p, IReadOnlyList<Vector2> points)
        {
            var inside = false;
            for (int i = 0, j = points.Count - 1; i < points.Count; j = i++)
            {
                var a = points[i];
                var b = points[j];
                if ((a.y > p.y) != (b.y > p.y) && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x)
                    inside = !inside;
            }
            return inside;
        }

        // A profile's outline, closed, in sketch mm.
        // Outline then each hole, all closed.
        public static List<List<Vector2>> ProfileLoops(SketchProfile profile)
        {
            var loops = new List<List<Vector2>> { ProfileOutline(profile) };
            foreach (var hole in profile.Holes)
                loops.Add(ProfileOutline(hole));
            return loops;
        }

        // One outline with slits to each hole, for filling.
        public static List<Vector2> Bridge(SketchProfile profile)
        {
            var poly = new List<Vector2>(OpenOutline(profile));
            if (SignedArea(poly) < 0f)
                poly.Reverse();
            var holes = new List<List<Vector2>>();
            foreach (var hole in profile.Holes)
            {
                var points = new List<Vector2>(OpenOutline(hole));
                if (SignedArea(points) > 0f)
                    points.Reverse();
                holes.Add(points);
            }
            holes.Sort((p, q) => MaxX(q).CompareTo(MaxX(p)));
            for (var k = 0; k < holes.Count; k++)
            {
                var hole = holes[k];
                var m = 0;
                for (var i = 1; i < hole.Count; i++)
                {
                    if (hole[i].x > hole[m].x)
                        m = i;
                }
                var from = hole[m];
                var best = -1;
                var bestDistance = float.MaxValue;
                var fallback = 0;
                var fallbackDistance = float.MaxValue;
                for (var i = 0; i < poly.Count; i++)
                {
                    var d = (poly[i] - from).sqrMagnitude;
                    if (d < fallbackDistance)
                    {
                        fallback = i;
                        fallbackDistance = d;
                    }
                    if (d < bestDistance && Visible(from, poly[i], poly, holes, k))
                    {
                        best = i;
                        bestDistance = d;
                    }
                }
                if (best < 0)
                    best = fallback;
                var joined = new List<Vector2>(poly.Count + hole.Count + 2);
                for (var i = 0; i <= best; i++)
                    joined.Add(poly[i]);
                for (var i = 0; i <= hole.Count; i++)
                    joined.Add(hole[(m + i) % hole.Count]);
                for (var i = best; i < poly.Count; i++)
                    joined.Add(poly[i]);
                poly = joined;
            }
            return poly;
        }

        static List<Vector2> OpenOutline(SketchProfile profile)
        {
            var points = ProfileOutline(profile);
            if (points.Count > 1 && (points[0] - points[points.Count - 1]).sqrMagnitude < 1e-6f)
                points.RemoveAt(points.Count - 1);
            return points;
        }

        static float MaxX(List<Vector2> points)
        {
            var max = float.MinValue;
            foreach (var p in points)
                max = Mathf.Max(max, p.x);
            return max;
        }

        static bool Visible(Vector2 a, Vector2 b, List<Vector2> poly, List<List<Vector2>> holes, int from)
        {
            if (Crosses(a, b, poly))
                return false;
            for (var k = from; k < holes.Count; k++)
            {
                if (Crosses(a, b, holes[k]))
                    return false;
            }
            return true;
        }

        static bool Crosses(Vector2 a, Vector2 b, List<Vector2> loop)
        {
            for (var i = 0; i < loop.Count; i++)
            {
                var c = loop[i];
                var d = loop[(i + 1) % loop.Count];
                if (Same(c, a) || Same(c, b) || Same(d, a) || Same(d, b))
                    continue;
                var d1 = Cross(b - a, c - a);
                var d2 = Cross(b - a, d - a);
                var d3 = Cross(d - c, a - c);
                var d4 = Cross(d - c, b - c);
                if (d1 * d2 < 0f && d3 * d4 < 0f)
                    return true;
            }
            return false;
        }

        static bool Same(Vector2 p, Vector2 q) => (p - q).sqrMagnitude < 1e-8f;

        public static List<Vector2> ProfileOutline(SketchProfile profile)
        {
            if (profile.Kind is SketchKind.Rectangle or SketchKind.Circle)
                return Outline(profile.Shape);
            var points = new List<Vector2>(profile.Points) { profile.Points[0] };
            return points;
        }

        // The entity whose outline passes nearest a point, within reachMm (-1 for none), for erasing.
        public static int Nearest(IReadOnlyList<SketchEntity> entities, Vector2 pointMm, float reachMm)
        {
            var best = -1;
            var bestDistance = reachMm;
            for (var i = 0; i < entities.Count; i++)
            {
                var outline = Outline(entities[i]);
                for (var j = 0; j + 1 < outline.Count; j++)
                {
                    var d = DistanceToSegment(pointMm, outline[j], outline[j + 1]);
                    if (d <= bestDistance)
                    {
                        best = i;
                        bestDistance = d;
                    }
                }
            }
            return best;
        }

        public static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
        {
            var ab = b - a;
            var length = ab.sqrMagnitude;
            var t = length < 1e-8f ? 0f : Mathf.Clamp01(Vector2.Dot(p - a, ab) / length);
            return Vector2.Distance(p, a + ab * t);
        }

        // The polygon's area, positive when its points run counter-clockwise in (x, z).
        public static float SignedArea(IReadOnlyList<Vector2> points)
        {
            var area = 0f;
            for (var i = 0; i < points.Count; i++)
            {
                var p = points[i];
                var q = points[(i + 1) % points.Count];
                area += p.x * q.y - q.x * p.y;
            }
            return area * 0.5f;
        }

        // Drops corners that lie on the straight line between their neighbours, such as where two
        // lines were drawn end to end in the same direction.
        public static void RemoveCollinear(List<Vector2> points)
        {
            for (var i = 0; i < points.Count && points.Count > 3;)
            {
                var a = points[(i + points.Count - 1) % points.Count];
                var b = points[i];
                var c = points[(i + 1) % points.Count];
                if (Mathf.Abs(Cross(b - a, c - b)) < 1e-3f * Mathf.Max(1f, (b - a).magnitude * (c - b).magnitude))
                    points.RemoveAt(i);
                else
                    i++;
            }
        }

        static float Cross(Vector2 u, Vector2 v) => u.x * v.y - u.y * v.x;

        // Splits a simple polygon into triangles by clipping ears: indices into points, three a
        // triangle, each counter-clockwise like the polygon (which is reversed first if it isn't).
        public static List<int> Triangulate(IReadOnlyList<Vector2> points)
        {
            var triangles = new List<int>();
            var n = points.Count;
            if (n < 3)
                return triangles;
            var remaining = new List<int>(n);
            for (var i = 0; i < n; i++)
                remaining.Add(i);
            if (SignedArea(points) < 0f)
                remaining.Reverse();

            var guard = n * n;
            while (remaining.Count > 3 && guard-- > 0)
            {
                var clipped = false;
                for (var i = 0; i < remaining.Count; i++)
                {
                    var ia = remaining[(i + remaining.Count - 1) % remaining.Count];
                    var ib = remaining[i];
                    var ic = remaining[(i + 1) % remaining.Count];
                    var a = points[ia];
                    var b = points[ib];
                    var c = points[ic];
                    if (Cross(b - a, c - b) <= 1e-6f)
                        continue; // reflex or flat: not an ear
                    var empty = true;
                    foreach (var j in remaining)
                    {
                        // Bridged holes repeat corners: those don't block.
                        var pj = points[j];
                        if (j != ia && j != ib && j != ic && !Same(pj, a) && !Same(pj, b) && !Same(pj, c) && InTriangle(pj, a, b, c))
                        {
                            empty = false;
                            break;
                        }
                    }
                    if (!empty)
                        continue;
                    triangles.Add(ia);
                    triangles.Add(ib);
                    triangles.Add(ic);
                    remaining.RemoveAt(i);
                    clipped = true;
                    break;
                }
                if (!clipped)
                    break; // self-crossing: give up on the rest
            }
            if (remaining.Count == 3)
            {
                triangles.Add(remaining[0]);
                triangles.Add(remaining[1]);
                triangles.Add(remaining[2]);
            }
            return triangles;
        }

        static bool InTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c) =>
            Cross(b - a, p - a) >= 0f && Cross(c - b, p - b) >= 0f && Cross(a - c, p - c) >= 0f;

        // The part Extrude makes from a profile drawn heightMm above the bench, extrudedMm tall: a box
        // for a rectangle, a cylinder for a circle, an extrusion of the outline otherwise (a loop of
        // lines, a polygon).
        public static PartData ToPart(SketchProfile profile, float planeMm, float extrudedMm)
        {
            var data = new PartData { rotationDeg = Vector3.zero };
            switch (profile.Kind)
            {
                case SketchKind.Rectangle:
                {
                    var e = profile.Shape;
                    var centre = (e.a + e.b) * 0.5f;
                    data.shape = PartShape.Box;
                    data.positionMm = new Vector3(centre.x, planeMm, centre.y);
                    data.sizeMm = new Vector3(Mathf.Abs(e.b.x - e.a.x), extrudedMm, Mathf.Abs(e.b.y - e.a.y));
                    break;
                }
                case SketchKind.Circle:
                {
                    var e = profile.Shape;
                    var d = e.Radius * 2f;
                    data.shape = PartShape.Cylinder;
                    data.positionMm = new Vector3(e.a.x, planeMm, e.a.y);
                    data.sizeMm = new Vector3(d, extrudedMm, d);
                    break;
                }
                default:
                {
                    var min = profile.Points[0];
                    var max = profile.Points[0];
                    foreach (var p in profile.Points)
                    {
                        min = Vector2.Min(min, p);
                        max = Vector2.Max(max, p);
                    }
                    var size = max - min;
                    var centre = (min + max) * 0.5f;
                    var unit = new Vector2[profile.Points.Count];
                    for (var i = 0; i < unit.Length; i++)
                    {
                        var p = profile.Points[i] - centre;
                        unit[i] = new Vector2(p.x / size.x, p.y / size.y);
                    }
                    data.shape = PartShape.Extrusion;
                    data.profile = unit;
                    data.positionMm = new Vector3(centre.x, planeMm, centre.y);
                    data.sizeMm = new Vector3(size.x, extrudedMm, size.y);
                    break;
                }
            }
            return data;
        }
    }
}
