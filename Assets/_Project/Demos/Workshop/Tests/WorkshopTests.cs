using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Utils;

namespace CardboardXR.Demos.Workshop.Tests
{
    public class WorkshopTests
    {
        const float k_Tolerance = 1e-4f;

        [SetUp]
        public void UseFiveMillimetreGrid()
        {
            CadSnap.Enabled = true;
            for (var i = 0; i < CadSnap.GridSteps.Length && !Mathf.Approximately(CadSnap.GridMm, 5f); i++)
                CadSnap.CycleGrid();
            Assume.That(CadSnap.GridMm, Is.EqualTo(5f));
        }

        [Test]
        public void LengthsSnapToTheGrid()
        {
            Assert.That(CadSnap.Length(12.4f), Is.EqualTo(10f));
            Assert.That(CadSnap.Length(12.6f), Is.EqualTo(15f));
            Assert.That(CadSnap.Length(-7.6f), Is.EqualTo(-10f));
        }

        [Test]
        public void SizesNeverSnapBelowOneGridStep()
        {
            Assert.That(CadSnap.Size(1f), Is.EqualTo(5f));
            Assert.That(CadSnap.Size(-20f), Is.EqualTo(5f));
        }

        [Test]
        public void AnglesSnapToFifteenDegreesAndWrap()
        {
            Assert.That(CadSnap.Angle(22f), Is.EqualTo(15f));
            Assert.That(CadSnap.Angle(-15f), Is.EqualTo(345f));
            Assert.That(CadSnap.Angle(361f), Is.EqualTo(0f));
        }

        [Test]
        public void WithSnapOffLengthsKeepATenthOfAMillimetre()
        {
            CadSnap.Enabled = false;
            try
            {
                Assert.That(CadSnap.Length(12.34f), Is.EqualTo(12.3f).Within(k_Tolerance));
            }
            finally
            {
                CadSnap.Enabled = true;
            }
        }

        [Test]
        public void DraggingMovesByTheHandsTravelSnappedAndKeepsHeight()
        {
            var target = WorkshopMath.DragTarget(new Vector3(10f, 20f, 0f), new Vector3(100f, 50f, 100f), new Vector3(123f, 90f, 88f));
            Assert.That(target, Is.EqualTo(new Vector3(35f, 20f, -10f)));
        }

        [Test]
        public void FirstPartGoesInTheMiddle()
        {
            Assert.That(WorkshopMath.FreeSpot(new Vector3[0]), Is.EqualTo(Vector3.zero));
        }

        [Test]
        public void NextPartGoesClearOfTheOthers()
        {
            var spot = WorkshopMath.FreeSpot(new[] { Vector3.zero });
            Assert.That(new Vector2(spot.x, spot.z).magnitude, Is.EqualTo(50f).Within(k_Tolerance));
        }

        [Test]
        public void StlIsMillimetresWithZUp()
        {
            var p = CadStlExporter.ToStl(new Vector3(0.001f, 0.002f, 0.003f));
            Assert.That(p.x, Is.EqualTo(1f).Within(k_Tolerance));
            Assert.That(p.y, Is.EqualTo(3f).Within(k_Tolerance));
            Assert.That(p.z, Is.EqualTo(2f).Within(k_Tolerance));
        }

        [Test]
        public void AnUpwardFacingTriangleBecomesAnUpwardFacingFacet()
        {
            // Front-facing in Unity where cross(b - a, c - a) points: here, up (+Y).
            var a = Vector3.zero;
            var b = new Vector3(0f, 0f, 0.01f);
            var c = new Vector3(0.01f, 0f, 0f);
            Assume.That(Vector3.Cross(b - a, c - a).normalized, Is.EqualTo(Vector3.up));

            Assert.That(CadStlExporter.TryFacet(a, b, c, out var facet), Is.True);
            Assert.That(Vector3.Distance(facet.n, Vector3.forward), Is.LessThan(k_Tolerance), "STL up is +Z");
            // STL facets are counter-clockwise seen from outside: the right-hand rule gives the normal.
            var winding = Vector3.Cross(facet.b - facet.a, facet.c - facet.a).normalized;
            Assert.That(Vector3.Distance(winding, facet.n), Is.LessThan(k_Tolerance));
        }

        [Test]
        public void DegenerateTrianglesAreSkipped()
        {
            Assert.That(CadStlExporter.TryFacet(Vector3.zero, Vector3.right, Vector3.right * 2f, out _), Is.False);
        }

        [Test]
        public void UnitMeshesSitOnTheBench()
        {
            foreach (PartShape shape in System.Enum.GetValues(typeof(PartShape)))
            {
                var bounds = CadMeshes.Get(shape).bounds;
                Assert.That(bounds.min.y, Is.EqualTo(0f).Within(k_Tolerance), shape.ToString());
                Assert.That(bounds.max.y, Is.EqualTo(1f).Within(k_Tolerance), shape.ToString());
                Assert.That(bounds.size.x, Is.EqualTo(1f).Within(k_Tolerance), shape.ToString());
            }
        }

        [Test]
        public void UnitMeshesFaceOutward()
        {
            // Every triangle's front face points away from the shape's middle.
            foreach (PartShape shape in System.Enum.GetValues(typeof(PartShape)))
            {
                var mesh = CadMeshes.Get(shape);
                var centre = mesh.bounds.center;
                var v = mesh.vertices;
                var t = mesh.triangles;
                for (var i = 0; i < t.Length; i += 3)
                {
                    var normal = Vector3.Cross(v[t[i + 1]] - v[t[i]], v[t[i + 2]] - v[t[i]]);
                    var middle = (v[t[i]] + v[t[i + 1]] + v[t[i + 2]]) / 3f;
                    Assert.That(Vector3.Dot(normal, middle - centre), Is.GreaterThanOrEqualTo(-1e-4f), $"{shape} triangle {i / 3}");
                }
            }
        }

        // ---------- sketches ----------

        static SketchEntity Line(float ax, float az, float bx, float bz) =>
            new(SketchKind.Line, new Vector2(ax, az), new Vector2(bx, bz));

        [Test]
        public void ARectangleAndACircleAreEachAProfile()
        {
            var sketch = new[]
            {
                new SketchEntity(SketchKind.Rectangle, new Vector2(0f, 0f), new Vector2(20f, 10f)),
                new SketchEntity(SketchKind.Circle, new Vector2(50f, 0f), new Vector2(60f, 0f)),
            };
            var profiles = SketchMath.Profiles(sketch);
            Assert.That(profiles.Count, Is.EqualTo(2));
        }

        [Test]
        public void LinesJoinedEndToEndMakeALoop()
        {
            // Drawn in any order and direction.
            var sketch = new[] { Line(0, 0, 40, 0), Line(0, 30, 0, 0), Line(40, 30, 40, 0), Line(40, 30, 0, 30) };
            var profiles = SketchMath.Profiles(sketch);
            Assert.That(profiles.Count, Is.EqualTo(1));
            Assert.That(profiles[0].Kind, Is.EqualTo(SketchKind.Line));
            Assert.That(profiles[0].Entities.Count, Is.EqualTo(4));
            Assert.That(SketchMath.SignedArea(profiles[0].Points), Is.EqualTo(1200f).Within(k_Tolerance), "counter-clockwise");
        }

        [Test]
        public void OpenLinesAreNotAProfileButALoopWithATailIs()
        {
            var open = new[] { Line(0, 0, 40, 0), Line(40, 0, 40, 30), Line(40, 30, 0, 30) };
            Assert.That(SketchMath.Profiles(open), Is.Empty);
            var branched = new[] { Line(0, 0, 40, 0), Line(40, 0, 0, 30), Line(0, 30, 0, 0), Line(0, 0, -20, 0) };
            var profiles = SketchMath.Profiles(branched);
            Assert.That(profiles.Count, Is.EqualTo(1), "the triangle; the tail bounds nothing");
            Assert.That(profiles[0].Points.Count, Is.EqualTo(3));
        }

        [Test]
        public void StraightRunsOfLinesBecomeOneSide()
        {
            // The bottom side drawn as two lines: still a four-cornered loop.
            var sketch = new[] { Line(0, 0, 20, 0), Line(20, 0, 40, 0), Line(40, 0, 40, 30), Line(40, 30, 0, 30), Line(0, 30, 0, 0) };
            var profiles = SketchMath.Profiles(sketch);
            Assert.That(profiles.Count, Is.EqualTo(1));
            Assert.That(profiles[0].Points.Count, Is.EqualTo(4));
        }

        [Test]
        public void SketchPointsSnapToEndsBeforeTheGrid()
        {
            var sketch = new[] { Line(0, 0, 12, 7) };
            var p = SketchMath.Snap(new Vector2(14f, 9f), sketch, 6f, out var onPoint);
            Assert.That(onPoint, Is.True);
            Assert.That(p, Is.EqualTo(new Vector2(12f, 7f)));
            p = SketchMath.Snap(new Vector2(31f, 44f), sketch, 6f, out onPoint);
            Assert.That(onPoint, Is.False);
            Assert.That(p, Is.EqualTo(new Vector2(30f, 45f)));
        }

        [Test]
        public void AnLShapeTriangulatesToItsArea()
        {
            var l = new[] { new Vector2(0, 0), new Vector2(30, 0), new Vector2(30, 10), new Vector2(10, 10), new Vector2(10, 30), new Vector2(0, 30) };
            var triangles = SketchMath.Triangulate(l);
            Assert.That(triangles.Count, Is.EqualTo((l.Length - 2) * 3));
            var area = 0f;
            for (var i = 0; i < triangles.Count; i += 3)
            {
                var tri = new[] { l[triangles[i]], l[triangles[i + 1]], l[triangles[i + 2]] };
                var a = SketchMath.SignedArea(tri);
                Assert.That(a, Is.GreaterThan(0f), "every triangle counter-clockwise");
                area += a;
            }
            Assert.That(area, Is.EqualTo(500f).Within(k_Tolerance));
        }

        [Test]
        public void ExtrudingARectangleMakesABoxOnThePlane()
        {
            var profile = SketchMath.Profiles(new[] { new SketchEntity(SketchKind.Rectangle, new Vector2(30f, 10f), new Vector2(-10f, -10f)) })[0];
            var part = SketchMath.ToPart(profile, 20f, 10f);
            Assert.That(part.shape, Is.EqualTo(PartShape.Box));
            Assert.That(part.positionMm, Is.EqualTo(new Vector3(10f, 20f, 0f)));
            Assert.That(part.sizeMm, Is.EqualTo(new Vector3(40f, 10f, 20f)));
        }

        [Test]
        public void ExtrudingALoopKeepsItsOutlineInAUnitSquare()
        {
            var sketch = new[] { Line(0, 0, 40, 0), Line(40, 0, 0, 30), Line(0, 30, 0, 0) };
            var part = SketchMath.ToPart(SketchMath.Profiles(sketch)[0], 0f, 15f);
            Assert.That(part.shape, Is.EqualTo(PartShape.Extrusion));
            Assert.That(part.positionMm, Is.EqualTo(new Vector3(20f, 0f, 15f)));
            Assert.That(part.sizeMm, Is.EqualTo(new Vector3(40f, 15f, 30f)));
            foreach (var p in part.profile)
            {
                Assert.That(Mathf.Abs(p.x), Is.LessThanOrEqualTo(0.5f + k_Tolerance));
                Assert.That(Mathf.Abs(p.y), Is.LessThanOrEqualTo(0.5f + k_Tolerance));
            }
        }

        [Test]
        public void ExtrusionMeshesSitOnTheBenchAndFaceOutward()
        {
            // A hexagon, clockwise, to check it's turned round.
            var outline = new Vector2[6];
            for (var i = 0; i < 6; i++)
                outline[i] = new Vector2(Mathf.Cos(-i * Mathf.PI / 3f), Mathf.Sin(-i * Mathf.PI / 3f)) * 0.5f;
            var mesh = CadMeshes.Extrusion(outline);
            try
            {
                Assert.That(mesh.bounds.min.y, Is.EqualTo(0f).Within(k_Tolerance));
                Assert.That(mesh.bounds.max.y, Is.EqualTo(1f).Within(k_Tolerance));
                var centre = mesh.bounds.center;
                var v = mesh.vertices;
                var t = mesh.triangles;
                Assert.That(t.Length / 3, Is.EqualTo(4 * 2 + 6 * 2), "two caps of four, six sides of two");
                for (var i = 0; i < t.Length; i += 3)
                {
                    var normal = Vector3.Cross(v[t[i + 1]] - v[t[i]], v[t[i + 2]] - v[t[i]]);
                    var middle = (v[t[i]] + v[t[i + 1]] + v[t[i + 2]]) / 3f;
                    Assert.That(Vector3.Dot(normal, middle - centre), Is.GreaterThan(0f), $"triangle {i / 3}");
                }
            }
            finally
            {
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void SketchesGoOnLevelTopsOnly()
        {
            var box = new PartData { shape = PartShape.Box };
            Assert.That(WorkshopMath.HasLevelTop(box), Is.True);
            box.rotationDeg = new Vector3(0f, 45f, 0f);
            Assert.That(WorkshopMath.HasLevelTop(box), Is.True, "turning keeps the top level");
            box.rotationDeg = new Vector3(15f, 0f, 0f);
            Assert.That(WorkshopMath.HasLevelTop(box), Is.False);
            Assert.That(WorkshopMath.HasLevelTop(new PartData { shape = PartShape.Sphere }), Is.False);
        }

        // ---------- the tool ring ----------

        [Test]
        public void TheRingCentresItsGroupsLeftToRight()
        {
            var yaws = ToolRing.Layout(new[] { 0.2f, 0.4f, 0.2f }, 0.05f, 1f, out var arc);
            Assert.That(yaws[1], Is.EqualTo(0f).Within(k_Tolerance));
            Assert.That(yaws[0], Is.EqualTo(-yaws[2]).Within(k_Tolerance));
            Assert.That(yaws[0], Is.LessThan(0f), "first on the left");
            Assert.That(arc, Is.EqualTo(0.9f * Mathf.Rad2Deg).Within(1e-3f));
            Assert.That(yaws[2], Is.EqualTo((0.45f - 0.1f) * Mathf.Rad2Deg).Within(1e-3f));
        }

        // ---------- cuts ----------

        static float MeshVolume(Mesh mesh) => Csg.Volume(mesh.vertices, mesh.triangles);

        [Test]
        public void CuttingAHoleThroughABoxTakesAwayItsVolume()
        {
            var box = new PartData { shape = PartShape.Box, positionMm = new Vector3(5f, 0f, 0f), sizeMm = new Vector3(40f, 10f, 40f) };
            // A 10 mm hole from below the bench to above the box, through its middle.
            var tool = new PartData { shape = PartShape.Cylinder, positionMm = new Vector3(5f, -1f, 0f), sizeMm = new Vector3(10f, 12f, 10f) };
            var cut = CutMath.WithCut(box, tool);
            Assert.That(cut.cuts.Length, Is.EqualTo(1));

            var mesh = CadMeshes.Build(cut);
            try
            {
                // In unit space the box is 1; the hole is a 48-sided prism of the part's height.
                const int sides = 48;
                var holeMm3 = sides / 2f * 5f * 5f * Mathf.Sin(2f * Mathf.PI / sides) * 10f;
                var expected = 1f - holeMm3 / (40f * 10f * 40f);
                Assert.That(MeshVolume(mesh), Is.EqualTo(expected).Within(1e-3f));
                Assert.That(mesh.bounds.size.x, Is.EqualTo(1f).Within(k_Tolerance), "the outside is untouched");
            }
            finally
            {
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void APocketFromTheTopGoesOnlyAsDeepAsTheCut()
        {
            var box = new PartData { shape = PartShape.Box, sizeMm = new Vector3(40f, 20f, 40f) };
            // 20 x 20 from 10 mm up to above the top: a pocket 10 mm deep.
            var tool = new PartData { shape = PartShape.Box, positionMm = new Vector3(0f, 10f, 0f), sizeMm = new Vector3(20f, 11f, 20f) };
            var mesh = CadMeshes.Build(CutMath.WithCut(box, tool));
            try
            {
                Assert.That(MeshVolume(mesh), Is.EqualTo(1f - 20f * 20f * 10f / (40f * 20f * 40f)).Within(1e-4f));
            }
            finally
            {
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void CutsMoveWithThePart()
        {
            var box = new PartData { shape = PartShape.Box, sizeMm = new Vector3(40f, 10f, 40f) };
            var tool = new PartData { shape = PartShape.Box, positionMm = new Vector3(0f, -1f, 0f), sizeMm = new Vector3(10f, 12f, 10f) };
            var cut = CutMath.WithCut(box, tool);
            var moved = cut;
            moved.positionMm = new Vector3(100f, 0f, 50f);
            moved.rotationDeg = new Vector3(0f, 90f, 0f);
            // The cut is kept in the part's own space, so moving the part changes nothing in it.
            Assert.That(moved.cuts[0].Matrix, Is.EqualTo(cut.cuts[0].Matrix));
            var hole = CadUnits.PartToMm(moved) * moved.cuts[0].Matrix;
            Assert.That(Vector3.Distance(hole.MultiplyPoint3x4(Vector3.zero), new Vector3(100f, -1f, 50f)), Is.LessThan(1e-3f));
        }

        [Test]
        public void CutsSurviveSavingAndUndo()
        {
            var box = new PartData { shape = PartShape.Box, sizeMm = new Vector3(40f, 10f, 40f) };
            var tool = new PartData { shape = PartShape.Cylinder, positionMm = new Vector3(3f, -1f, 7f), sizeMm = new Vector3(10f, 12f, 10f) };
            var cut = CutMath.WithCut(box, tool);
            var back = JsonUtility.FromJson<PartData>(JsonUtility.ToJson(cut));
            Assert.That(back.cuts.Length, Is.EqualTo(1));
            Assert.That(back.cuts[0].SameAs(cut.cuts[0]), Is.True);
        }

        [Test]
        public void ToolsBesideAPartDontReachIt()
        {
            var box = new PartData { shape = PartShape.Box, sizeMm = new Vector3(40f, 10f, 40f) };
            var beside = new PartData { shape = PartShape.Box, positionMm = new Vector3(40f, -1f, 0f), sizeMm = new Vector3(10f, 12f, 10f) };
            var over = new PartData { shape = PartShape.Box, positionMm = new Vector3(15f, -1f, 0f), sizeMm = new Vector3(10f, 12f, 10f) };
            Assert.That(CutMath.BoundsMm(box).Intersects(CutMath.BoundsMm(beside)), Is.False);
            Assert.That(CutMath.BoundsMm(box).Intersects(CutMath.BoundsMm(over)), Is.True);
        }

        // ---------- the hand pointer ----------

        [Test]
        public void TheHandsRayPointsFromTheShoulderThroughThePalm()
        {
            var side = 1f;
            // Head at 1.6 m looking ahead (+Z); right hand out in front, low.
            var ray = PointerMath.ArmRay(new Vector3(0f, 1.6f, 0f), Vector3.forward, new Vector3(0.2f, 1.2f, 0.4f), ref side);
            Assert.That(side, Is.EqualTo(1f));
            Assert.That(ray.origin, Is.EqualTo(new Vector3(0.2f, 1.2f, 0.4f)));
            var shoulder = new Vector3(0.17f, 1.43f, 0f);
            var expected = (new Vector3(0.2f, 1.2f, 0.4f) - shoulder).normalized;
            Assert.That(Vector3.Distance(ray.direction, expected), Is.LessThan(1e-4f));
            Assert.That(ray.direction.y, Is.LessThan(0f), "a hand below the shoulder points down at the table");
        }

        [Test]
        public void TheShoulderFollowsTheHandsSideButNotNearTheMiddle()
        {
            var side = 1f;
            PointerMath.ArmRay(Vector3.up, Vector3.forward, new Vector3(-0.2f, 0.7f, 0.4f), ref side);
            Assert.That(side, Is.EqualTo(-1f), "a left hand uses the left shoulder");
            PointerMath.ArmRay(Vector3.up, Vector3.forward, new Vector3(0.02f, 0.7f, 0.4f), ref side);
            Assert.That(side, Is.EqualTo(-1f), "near the middle, it keeps the side it was on");
        }

        [Test]
        public void RaysMeetTheSketchPlaneOnlyInFrontAndInReach()
        {
            var down = new Vector3(0f, -1f, 1f).normalized;
            Assert.That(WorkshopMath.RayToPlane(new Vector3(0f, 0.5f, 0f), down, 0f, 3f, out var d), Is.True);
            Assert.That(d, Is.EqualTo(0.5f * Mathf.Sqrt(2f)).Within(k_Tolerance));
            Assert.That(WorkshopMath.RayToPlane(new Vector3(0f, 0.5f, 0f), -down, 0f, 3f, out _), Is.False, "behind");
            Assert.That(WorkshopMath.RayToPlane(new Vector3(0f, 0.5f, 0f), Vector3.forward, 0f, 3f, out _), Is.False, "level");
            Assert.That(WorkshopMath.RayToPlane(new Vector3(0f, 5f, 0f), down, 0f, 3f, out _), Is.False, "too far");
        }

        // ---------- sketch planes ----------

        static readonly PartData s_Block = new() { shape = PartShape.Box, positionMm = new Vector3(0f, 0f, 0f), sizeMm = new Vector3(40f, 20f, 30f) };

        [Test]
        public void ASketchOnAPartsTopFacesUpWithItsOriginSnappedFromTheMiddle()
        {
            var plane = WorkshopMath.FacePlane(s_Block, new Vector3(12f, 20f, -6f), Vector3.up);
            Assert.That(Vector3.Distance(plane.Normal, Vector3.up), Is.LessThan(1e-4f));
            Assert.That(Vector3.Distance(plane.originMm, new Vector3(10f, 20f, -5f)), Is.LessThan(1e-3f));
            Assert.That(plane.IsBench, Is.False);
            Assert.That(WorkshopMath.FaceName(s_Block, Vector3.up), Is.EqualTo("top"));
        }

        [Test]
        public void ASketchOnASideStandsUpright()
        {
            // The +X side: sketch y runs up the face.
            var plane = WorkshopMath.FacePlane(s_Block, new Vector3(20f, 9f, 2f), Vector3.right);
            Assert.That(Vector3.Distance(plane.Normal, Vector3.right), Is.LessThan(1e-4f));
            Assert.That(Vector3.Distance(plane.ToBench(new Vector2(0f, 1f)) - plane.originMm, Vector3.up), Is.LessThan(1e-4f));
            Assert.That(Vector3.Distance(plane.originMm, new Vector3(20f, 10f, 0f)), Is.LessThan(1e-3f), "from the face's middle, (20, 10, 0)");
            Assert.That(WorkshopMath.FaceName(s_Block, Vector3.right), Is.EqualTo("side"));
        }

        [Test]
        public void ExtrudingFromASideGrowsOutOfIt()
        {
            var plane = WorkshopMath.FacePlane(s_Block, new Vector3(20f, 10f, 0f), Vector3.right);
            var profile = SketchMath.Profiles(new[] { new SketchEntity(SketchKind.Rectangle, new Vector2(-5f, -5f), new Vector2(5f, 5f)) })[0];
            var part = plane.ToBench(SketchMath.ToPart(profile, 0f, 10f));
            var bounds = CutMath.BoundsMm(part);
            Assert.That(bounds.min.x, Is.EqualTo(20f).Within(1e-3f));
            Assert.That(bounds.max.x, Is.EqualTo(30f).Within(1e-3f));
            Assert.That(bounds.center.y, Is.EqualTo(10f).Within(1e-3f));
        }

        [Test]
        public void CutsGoIntoAFaceAndUpFromTheBench()
        {
            var parts = new[] { s_Block };
            var side = WorkshopMath.FacePlane(s_Block, new Vector3(20f, 10f, 0f), Vector3.right);
            var (bottom, top) = CutMath.Depth(side, parts);
            Assert.That(bottom, Is.EqualTo(-41f).Within(1e-3f), "through the 40 mm block and a millimetre more");
            Assert.That(top, Is.EqualTo(1f));
            (bottom, top) = CutMath.Depth(SketchPlane.Bench, parts);
            Assert.That(bottom, Is.EqualTo(-1f));
            Assert.That(top, Is.EqualTo(21f).Within(1e-3f));
        }

        [Test]
        public void TheBenchPlaneIsTheBenchWhereverItsOrigin()
        {
            var plane = SketchPlane.Bench;
            plane.originMm = new Vector3(35f, 0f, -10f);
            Assert.That(plane.IsBench, Is.True);
            Assert.That(default(SketchPlane).Rotation, Is.EqualTo(Quaternion.identity), "an old save's empty rotation");
        }

        [Test]
        public void TheRaySnapsToTheNearestButtonAndHoldsOnAtTheEdge()
        {
            var ray = new Ray(Vector3.zero, Vector3.forward);
            // Middles 2 and 4 degrees off, one meter away.
            Vector3 At(float degrees) => Quaternion.Euler(0f, degrees, 0f) * Vector3.forward;
            var centres = new[] { At(4f), At(-2f) };
            Assert.That(PointerMath.StickTo(ray, centres, -1, 3.5f, 5f), Is.EqualTo(1), "the nearer, within reach");
            Assert.That(PointerMath.StickTo(ray, new[] { At(4f) }, -1, 3.5f, 5f), Is.EqualTo(-1), "too far to snap to");
            Assert.That(PointerMath.StickTo(ray, new[] { At(4f) }, 0, 3.5f, 5f), Is.EqualTo(0), "but already on it, it holds");
            Assert.That(PointerMath.StickTo(ray, new[] { At(6f) }, 0, 3.5f, 5f), Is.EqualTo(-1), "until well off it");
        }

        [Test]
        public void TheDialStepsOnceThenRepeatsThenSpeedsUp()
        {
            var dial = new DialStepper();
            Assert.That(dial.Update(0.4f, 0f), Is.EqualTo(0), "under the threshold");
            Assert.That(dial.Update(0.8f, 0f), Is.EqualTo(1), "a step as it passes");
            Assert.That(dial.Update(0.8f, 0.2f), Is.EqualTo(0), "held, not yet a repeat");
            Assert.That(dial.Update(0.8f, 0.3f), Is.EqualTo(1), "the first repeat");
            Assert.That(dial.Update(0.4f, 0.4f), Is.EqualTo(0), "back under the threshold but over the release: still held");
            Assert.That(dial.Held, Is.True);
            var steps = 0;
            for (var t = 0.45f; t <= 2.0f; t += 0.01f)
                steps += dial.Update(1f, t);
            Assert.That(steps, Is.GreaterThan(5), "faster after a while");
            Assert.That(dial.Update(0.1f, 2.1f), Is.EqualTo(0), "let go");
            Assert.That(dial.Held, Is.False);
            Assert.That(dial.Update(-0.9f, 2.2f), Is.EqualTo(-1), "the other way");
            Assert.That(dial.Update(0.9f, 2.25f), Is.EqualTo(1), "flicked straight across");
        }
    

        static PartData Box40() => new PartData
        {
            shape = PartShape.Box,
            positionMm = Vector3.zero,
            rotationDeg = Vector3.zero,
            sizeMm = new Vector3(40f, 20f, 30f),
        };

        [Test]
        public void TheArrowsMoveTheirFaceWithThePointer()
        {
            var part = Box40();
            var grab = HandleMath.GrabPoint(part, HandleKind.Width);
            var wider = HandleMath.Drag(HandleKind.Width, part, grab, grab + Vector3.right * 10f);
            Assert.That(wider.sizeMm.x, Is.EqualTo(60f).Within(1e-3f), "both sides grow, so the face follows the pointer");
            Assert.That(wider.positionMm, Is.EqualTo(part.positionMm), "it stays centred");

            var taller = HandleMath.Drag(HandleKind.Height, part, HandleMath.GrabPoint(part, HandleKind.Height),
                HandleMath.GrabPoint(part, HandleKind.Height) + Vector3.up * 10f);
            Assert.That(taller.sizeMm.y, Is.EqualTo(30f).Within(1e-3f), "height grows upwards only");

            var deeper = HandleMath.Drag(HandleKind.Depth, part, HandleMath.GrabPoint(part, HandleKind.Depth),
                HandleMath.GrabPoint(part, HandleKind.Depth) + Vector3.back * 5f);
            Assert.That(deeper.sizeMm.z, Is.EqualTo(40f).Within(1e-3f), "the depth arrow points at the user (-Z)");

            var thin = HandleMath.Drag(HandleKind.Width, part, grab, grab + Vector3.left * 100f);
            Assert.That(thin.sizeMm.x, Is.GreaterThan(0f), "never below the smallest size");
        }

        [Test]
        public void TheCornerScalesTheWholePartInProportion()
        {
            var part = Box40();
            var grab = HandleMath.GrabPoint(part, HandleKind.Scale);
            var center = HandleMath.Center(part);
            var bigger = HandleMath.Drag(HandleKind.Scale, part, grab, center + (grab - center) * 2f);
            Assert.That(bigger.sizeMm.x, Is.EqualTo(80f).Within(0.05f));
            Assert.That(bigger.sizeMm.y, Is.EqualTo(40f).Within(0.05f));
            Assert.That(bigger.sizeMm.z, Is.EqualTo(60f).Within(0.05f));
        }

        [Test]
        public void TheKnobTurnsThePartAboutItsBase()
        {
            var part = Box40();
            var grab = HandleMath.GrabPoint(part, HandleKind.Turn);
            var quarter = Quaternion.Euler(0f, 90f, 0f) * grab;
            var turned = HandleMath.Drag(HandleKind.Turn, part, grab, quarter);
            Assert.That(turned.rotationDeg.y, Is.EqualTo(90f).Within(1e-3f));
            Assert.That(turned.sizeMm, Is.EqualTo(part.sizeMm));
            Assert.That(HandleMath.GrabPoint(turned, HandleKind.Turn).x, Is.EqualTo(quarter.x).Within(0.01f), "the knob goes round with it");
        }

        [Test]
        public void PointingAtAnArrowFollowsItsLine()
        {
            // A ray from above, straight down through x = 25 on a line along +X.
            Assert.That(HandleMath.ClosestOnLine(Vector3.zero, Vector3.right, new Vector3(25f, 100f, -50f), new Vector3(0f, -1f, 0.5f).normalized, out var point));
            Assert.That(point.x, Is.EqualTo(25f).Within(1e-3f));
            Assert.That(point.y, Is.EqualTo(0f).Within(1e-3f));
            Assert.That(HandleMath.ClosestOnLine(Vector3.zero, Vector3.right, new Vector3(-10f, 0f, 0f), Vector3.right, out _), Is.False, "along the line");
            Assert.That(HandleMath.ClosestOnLine(Vector3.zero, Vector3.right, new Vector3(0f, 10f, 0f), Vector3.up, out _), Is.False, "behind the ray");
        }

        [Test]
        public void AHexagonIsAClosedProfileThatExtrudesToItsOutline()
        {
            var hexagon = new SketchEntity(SketchKind.Polygon, Vector2.zero, new Vector2(10f, 0f), 6);
            var profiles = SketchMath.Profiles(new[] { hexagon });
            Assert.That(profiles.Count, Is.EqualTo(1));
            Assert.That(profiles[0].Points.Count, Is.EqualTo(6));
            Assert.That(SketchMath.SignedArea(profiles[0].Points), Is.GreaterThan(0f), "counter-clockwise");
            var part = SketchMath.ToPart(profiles[0], 0f, 15f);
            Assert.That(part.shape, Is.EqualTo(PartShape.Extrusion));
            Assert.That(part.sizeMm.x, Is.EqualTo(20f).Within(1e-3f), "corner to corner");
            Assert.That(part.sizeMm.z, Is.EqualTo(20f * Mathf.Cos(Mathf.PI / 6f)).Within(1e-3f), "across flats");
            Assert.That(part.sizeMm.y, Is.EqualTo(15f));
            Assert.That(new SketchEntity(SketchKind.Polygon, Vector2.zero, Vector2.right).Sides, Is.EqualTo(6), "unsaved sides: a hexagon");
        }

        [Test]
        public void ACentreRectangleIsCentredOnItsFirstPoint()
        {
            var e = SketchEntity.CenterRectangle(new Vector2(10f, 5f), new Vector2(20f, 10f));
            Assert.That(e.kind, Is.EqualTo(SketchKind.Rectangle));
            Assert.That((e.a + e.b) * 0.5f, Is.EqualTo(new Vector2(10f, 5f)));
            Assert.That(e.Describe(), Is.EqualTo("20 × 10 mm"));
        }

        [Test]
        public void EraseFindsTheEntityUnderThePointer()
        {
            var sketch = new[]
            {
                new SketchEntity(SketchKind.Line, new Vector2(0f, 0f), new Vector2(50f, 0f)),
                new SketchEntity(SketchKind.Circle, new Vector2(0f, 40f), new Vector2(10f, 40f)),
            };
            Assert.That(SketchMath.Nearest(sketch, new Vector2(25f, 2f), 5f), Is.EqualTo(0));
            Assert.That(SketchMath.Nearest(sketch, new Vector2(0f, 51f), 5f), Is.EqualTo(1), "on the circle's edge");
            Assert.That(SketchMath.Nearest(sketch, new Vector2(0f, 40f), 5f), Is.EqualTo(-1), "the circle's middle isn't on it");
        }

        [Test]
        public void ABlindCutGoesItsDepthIntoTheFace()
        {
            var parts = new[] { Box40() };
            var face = new SketchPlane { originMm = new Vector3(0f, 20f, 0f), rotation = Quaternion.identity };
            Assert.That(CutMath.Depth(face, parts, 5f), Is.EqualTo((-5f, 1f)));
            var bench = SketchPlane.Bench;
            Assert.That(CutMath.Depth(bench, parts, 5f), Is.EqualTo((-1f, 5f)), "up from the bench");
            Assert.That(CutMath.Depth(bench, parts, null), Is.EqualTo(CutMath.Depth(bench, parts)), "null: through all");
        }

        [Test]
        public void ShellLeavesWallsAndAnOpenTop()
        {
            Assert.That(WorkshopMath.TryShell(Box40(), 2f, out var shelled));
            Assert.That(shelled.cuts.Length, Is.EqualTo(1));
            var inner = CadUnits.PartToMm(shelled) * shelled.cuts[0].Matrix;
            var min = inner.MultiplyPoint3x4(new Vector3(-0.5f, 0f, -0.5f));
            var max = inner.MultiplyPoint3x4(new Vector3(0.5f, 1f, 0.5f));
            Assert.That(min.x, Is.EqualTo(-18f).Within(1e-3f));
            Assert.That(min.y, Is.EqualTo(2f).Within(1e-3f), "a 2 mm floor");
            Assert.That(max.y, Is.GreaterThan(20f), "out through the top");
            Assert.That(max.z, Is.EqualTo(13f).Within(1e-3f));

            var sphere = Box40();
            sphere.shape = PartShape.Sphere;
            Assert.That(WorkshopMath.TryShell(sphere, 2f, out _), Is.False);
            var thin = Box40();
            thin.sizeMm = new Vector3(3f, 20f, 30f);
            Assert.That(WorkshopMath.TryShell(thin, 2f, out _), Is.False, "too thin for two walls");
        }

        [Test]
        public void DropSetsAPartOnWhatIsUnderIt()
        {
            var lifted = Box40();
            lifted.positionMm = new Vector3(5f, 50f, 0f);
            Assert.That(WorkshopMath.DropY(lifted, new PartData[0]), Is.EqualTo(0f).Within(1e-3f), "onto the bench");
            Assert.That(WorkshopMath.DropY(lifted, new[] { Box40() }), Is.EqualTo(20f).Within(1e-3f), "onto the box under it");
            var aside = Box40();
            aside.positionMm = new Vector3(200f, 0f, 0f);
            Assert.That(WorkshopMath.DropY(lifted, new[] { aside }), Is.EqualTo(0f).Within(1e-3f), "not onto one beside it");
        }

        [Test]
        public void ARayFindsTheFaceItEntersBy()
        {
            var box = Box40(); // 40 wide, 20 tall, 30 deep, standing on the bench
            Assert.That(FaceMath.RayToFace(box, new Vector3(0f, 100f, 0f), Vector3.down, out var face, out var distance, out var normal));
            Assert.That(face, Is.EqualTo(PartFace.Top));
            Assert.That(distance, Is.EqualTo(80f).Within(1e-3f));
            Assert.That(normal, Is.EqualTo(Vector3.up));
            Assert.That(FaceMath.RayToFace(box, new Vector3(0f, 10f, -100f), Vector3.forward, out face, out _, out _));
            Assert.That(face, Is.EqualTo(PartFace.Front), "the side facing the user is -Z");
            Assert.That(FaceMath.RayToFace(box, new Vector3(100f, 10f, 0f), Vector3.left, out face, out _, out _));
            Assert.That(face, Is.EqualTo(PartFace.Right));
            Assert.That(FaceMath.RayToFace(box, new Vector3(100f, 100f, 0f), Vector3.right, out _, out _, out _), Is.False, "pointing away");

            var cylinder = box;
            cylinder.shape = PartShape.Cylinder;
            Assert.That(FaceMath.RayToFace(cylinder, new Vector3(100f, 10f, 0f), Vector3.left, out face, out _, out normal));
            Assert.That(face, Is.EqualTo(PartFace.Side));
            Assert.That(normal.x, Is.EqualTo(1f).Within(1e-3f), "out from the axis");
        }

        [Test]
        public void PushingAFaceMovesOnlyThatFace()
        {
            var box = Box40();
            var right = FaceMath.Push(box, PartFace.Right, 10f);
            Assert.That(right.sizeMm.x, Is.EqualTo(50f).Within(1e-3f));
            Assert.That(right.positionMm.x - right.sizeMm.x * 0.5f, Is.EqualTo(-20f).Within(1e-3f), "the left side stays put");

            var front = FaceMath.Push(box, PartFace.Front, 5f);
            Assert.That(front.positionMm.z + front.sizeMm.z * 0.5f, Is.EqualTo(15f).Within(1e-3f), "the back stays put");

            var bottom = FaceMath.Push(box, PartFace.Bottom, -5f);
            Assert.That(bottom.sizeMm.y, Is.EqualTo(15f).Within(1e-3f));
            Assert.That(bottom.positionMm.y + bottom.sizeMm.y, Is.EqualTo(20f).Within(1e-3f), "the top stays put");

            var top = FaceMath.Push(box, PartFace.Top, 10f);
            Assert.That(top.sizeMm.y, Is.EqualTo(30f).Within(1e-3f));
            Assert.That(top.positionMm, Is.EqualTo(box.positionMm));

            var cylinder = box;
            cylinder.shape = PartShape.Cylinder;
            cylinder.sizeMm = new Vector3(30f, 20f, 30f);
            var wider = FaceMath.Push(cylinder, PartFace.Side, 5f);
            Assert.That(wider.sizeMm, Is.EqualTo(new Vector3(40f, 20f, 40f)), "the round side changes the diameter");
        }

        [Test]
        public void ShellOpensTheChosenFacesWithTheChosenWall()
        {
            var open = FaceMath.Bit(PartFace.Top) | FaceMath.Bit(PartFace.Front);
            Assert.That(FaceMath.TryShell(Box40(), 3f, open, out var shelled));
            var inner = CadUnits.PartToMm(shelled) * shelled.cuts[0].Matrix;
            var min = inner.MultiplyPoint3x4(new Vector3(-0.5f, 0f, -0.5f));
            var max = inner.MultiplyPoint3x4(new Vector3(0.5f, 1f, 0.5f));
            Assert.That(min.x, Is.EqualTo(-17f).Within(1e-3f), "3 mm walls");
            Assert.That(min.y, Is.EqualTo(3f).Within(1e-3f), "3 mm floor");
            Assert.That(max.y, Is.GreaterThan(20f), "open top");
            Assert.That(min.z, Is.LessThan(-15f), "open front");
            Assert.That(max.z, Is.EqualTo(12f).Within(1e-3f), "closed back");

            Assert.That(FaceMath.TryShell(Box40(), 10f, open, out _), Is.False, "a wall that fills the part");
            var cylinder = Box40();
            cylinder.shape = PartShape.Cylinder;
            Assert.That(FaceMath.CanOpen(cylinder, PartFace.Top));
            Assert.That(FaceMath.CanOpen(cylinder, PartFace.Front), Is.False, "a cylinder has no flat front");
            Assert.That(FaceMath.Names(open), Is.EqualTo("top and front"));
        }

        [Test]
        public void ExtrudingAFaceGrowsANewPartOutOfIt()
        {
            var box = Box40(); // x -20..20, y 0..20, z -15..15
            var up = FaceMath.ExtrudeFace(box, PartFace.Top, 10f);
            var b = CutMath.BoundsMm(up);
            Assert.That(b.min.y, Is.EqualTo(20f).Within(1e-3f));
            Assert.That(b.max.y, Is.EqualTo(30f).Within(1e-3f));
            Assert.That(b.size.x, Is.EqualTo(40f).Within(1e-3f), "the face's own width");

            b = CutMath.BoundsMm(FaceMath.ExtrudeFace(box, PartFace.Right, 8f));
            Assert.That(b.min.x, Is.EqualTo(20f).Within(1e-3f));
            Assert.That(b.max.x, Is.EqualTo(28f).Within(1e-3f));
            Assert.That(b.min.y, Is.EqualTo(0f).Within(1e-3f));
            Assert.That(b.size.z, Is.EqualTo(30f).Within(1e-3f));

            b = CutMath.BoundsMm(FaceMath.ExtrudeFace(box, PartFace.Front, 5f));
            Assert.That(b.min.z, Is.EqualTo(-20f).Within(1e-3f));
            Assert.That(b.max.z, Is.EqualTo(-15f).Within(1e-3f));

            Assert.That(FaceMath.Center(box, PartFace.Right), Is.EqualTo(new Vector3(20f, 10f, 0f)));
            var cylinder = box;
            cylinder.shape = PartShape.Cylinder;
            Assert.That(FaceMath.CanExtrude(cylinder, PartFace.Top));
            Assert.That(FaceMath.CanExtrude(cylinder, PartFace.Side), Is.False);
        }

        [Test]
        public void PlacingStandsAPartOnASurface()
        {
            var part = Box40();
            part.rotationDeg = new Vector3(0f, 30f, 0f);
            var onTop = FaceMath.PlaceOn(part, new Vector3(5f, 20f, 0f), Vector3.up);
            Assert.That(onTop.positionMm, Is.EqualTo(new Vector3(5f, 20f, 0f)));
            Assert.That(onTop.rotationDeg.y, Is.EqualTo(30f).Within(0.01f), "keeps its turn");

            var onSide = FaceMath.PlaceOn(Box40(), new Vector3(20f, 10f, 0f), Vector3.right);
            Assert.That(Quaternion.Euler(onSide.rotationDeg) * Vector3.up, Is.EqualTo(Vector3.right).Using(Vector3EqualityComparer.Instance),
                "standing out of the side");
            Assert.That(CutMath.BoundsMm(onSide).min.x, Is.EqualTo(20f).Within(1e-3f), "its base on the side");
        }

        [Test]
        public void AHoleGoesInAgainstTheSurface()
        {
            var tool = FaceMath.HoleTool(new Vector3(0f, 20f, 0f), Vector3.up, 5f, 30f);
            var b = CutMath.BoundsMm(tool);
            Assert.That(b.size.x, Is.EqualTo(5f).Within(1e-3f));
            Assert.That(b.max.y, Is.EqualTo(21f).Within(1e-3f), "starting just outside");
            Assert.That(b.min.y, Is.EqualTo(-10f).Within(1e-3f), "going down into the part");
        }

        [Test]
        public void PointingPicksTheSmallestShapeUnderIt()
        {
            var profiles = SketchMath.Profiles(new[]
            {
                new SketchEntity(SketchKind.Rectangle, new Vector2(-50f, -50f), new Vector2(50f, 50f)),
                new SketchEntity(SketchKind.Circle, new Vector2(0f, 0f), new Vector2(10f, 0f)),
                new SketchEntity(SketchKind.Polygon, new Vector2(100f, 0f), new Vector2(110f, 0f), 6),
            });
            Assert.That(profiles.Count, Is.EqualTo(3));
            Assert.That(SketchMath.ProfileAt(profiles, new Vector2(2f, 2f)), Is.EqualTo(1), "the circle inside the rectangle");
            Assert.That(SketchMath.ProfileAt(profiles, new Vector2(30f, 30f)), Is.EqualTo(0), "the rectangle, outside the circle");
            Assert.That(profiles[0].Holes.Count, Is.EqualTo(1), "the circle is a hole in the rectangle's area");
            Assert.That(SketchMath.ProfileAt(profiles, new Vector2(103f, 2f)), Is.EqualTo(2), "the hexagon");
            Assert.That(SketchMath.ProfileAt(profiles, new Vector2(200f, 0f)), Is.EqualTo(-1), "nothing there");

            var loop = SketchMath.Profiles(new[]
            {
                Line(0f, 0f, 40f, 0f), Line(40f, 0f, 40f, 40f), Line(40f, 40f, 20f, 10f), Line(20f, 10f, 0f, 0f),
            });
            Assert.That(loop.Count, Is.EqualTo(1));
            Assert.That(SketchMath.ProfileAt(loop, new Vector2(35f, 5f)), Is.EqualTo(0), "inside the drawn loop");
            Assert.That(SketchMath.ProfileAt(loop, new Vector2(10f, 20f)), Is.EqualTo(-1), "in its notch");
            Assert.That(SketchMath.ProfileOutline(loop[0]).Count, Is.EqualTo(5), "closed");
        }

        [Test]
        public void TheDepthFollowsThePointerEvenLookingDownTheLine()
        {
            // A sketch on the bench extrudes up; the user is in front of it, above it.
            var viewer = new Vector3(0f, 450f, -400f);
            Assert.That(WorkshopMath.RayToLinePlane(Vector3.zero, Vector3.up, viewer, new Vector3(0f, 40f, -400f), Vector3.forward, out var hit));
            Assert.That(hit.y, Is.EqualTo(40f).Within(1e-3f), "pointing level at 40 mm up");
            var down = (new Vector3(0f, 25f, 0f) - viewer).normalized;
            Assert.That(WorkshopMath.RayToLinePlane(Vector3.zero, Vector3.up, viewer, viewer, down, out hit));
            Assert.That(hit.y, Is.EqualTo(25f).Within(1e-2f), "pointing down from the eyes");
            Assert.That(WorkshopMath.RayToLinePlane(Vector3.zero, Vector3.up, new Vector3(0f, 500f, 0f), viewer, down, out _), Is.False,
                "the viewer right on the line");
        }

        [Test]
        public void PluginRegistersToolsAndName()
        {
            var plugin = LuaPlugin.Load("p", "name = 'Gears'; tool('Stack', 'layers', function() end); tool('Plain', function() end)", null, null, out var error);
            Assert.That(error, Is.Null);
            Assert.That(plugin.Name, Is.EqualTo("Gears"));
            Assert.That(plugin.Tools.Count, Is.EqualTo(2));
            Assert.That(plugin.Tools[0].Icon, Is.EqualTo("layers"));
            Assert.That(plugin.Tools[1].Icon, Is.EqualTo("extension"));
        }

        [Test]
        public void PluginRunawayLoopIsStopped()
        {
            Assert.That(LuaPlugin.Load("p", "while true do end", null, null, out var error), Is.Null);
            StringAssert.Contains("too long", error);
        }

        [Test]
        public void PluginHasNoFileOrProcessAccess()
        {
            var plugin = LuaPlugin.Load("p", "assert(io == nil and load == nil and (os == nil or os.execute == nil))", null, null, out var error);
            Assert.That(plugin, Is.Not.Null, error);
        }

        [Test]
        public void PluginCannotChangeModelWhileLoading()
        {
            Assert.That(LuaPlugin.Load("p", "cad.add{shape='box'}", null, null, out var error), Is.Null);
            StringAssert.Contains("inside a tool", error);
        }

        [Test]
        public void PluginIdsAreStableAndSafe()
        {
            var id = PluginStore.IdFor("https://example.com/my plugins/gear.lua");
            Assert.That(id, Is.EqualTo(PluginStore.IdFor("https://example.com/my plugins/gear.lua")));
            Assert.That(id, Does.Match("^gear-[0-9a-f]{6}$"));
            Assert.That(PluginStore.IsValidUrl("http://example.com/a.lua"), Is.False);
            Assert.That(PluginStore.IsValidUrl("https://example.com/a.lua"), Is.True);
        }

        [Test]
        public void PluginCodesResolveToTheServer()
        {
            Assert.That(PluginStore.Resolve("k7q-f9x"), Is.EqualTo(PluginStore.k_CodeUrl + "K7QF9X"));
            Assert.That(PluginStore.NormalizeCode("oil-123"), Is.EqualTo("011123"));
            Assert.That(PluginStore.Resolve("https://example.com/a.lua"), Is.EqualTo("https://example.com/a.lua"));
            Assert.That(PluginStore.Resolve("abc"), Is.Null, "too short");
            Assert.That(PluginStore.Resolve("ABCU12"), Is.Null, "U isn't in the alphabet");
        }

        [Test]
        public void TriangulateCoversConcaveOutlines()
        {
            // An L shape, clockwise, closed.
            var outline = new[]
            {
                new Vector2(0, 0), new Vector2(0, 20), new Vector2(10, 20), new Vector2(10, 10),
                new Vector2(20, 10), new Vector2(20, 0),
            };
            var triangles = SketchMath.Triangulate(outline);
            Assert.That(triangles.Count, Is.EqualTo(12), "6 corners make 4 triangles");
            var area = 0f;
            for (var i = 0; i < triangles.Count; i += 3)
                area += SketchMath.SignedArea(new[] { outline[triangles[i]], outline[triangles[i + 1]], outline[triangles[i + 2]] });
            Assert.That(area, Is.EqualTo(300f).Within(1e-3f), "fills the L exactly, all counter-clockwise");
        }

        static SketchEntity Circle(float r) => new(SketchKind.Circle, Vector2.zero, new Vector2(r, 0f));

        [Test]
        public void ConcentricCirclesMakeARingAndADisk()
        {
            var profiles = SketchMath.Profiles(new[] { Circle(5f), Circle(10f) });
            Assert.That(profiles.Count, Is.EqualTo(2));
            var ring = profiles[SketchMath.ProfileAt(profiles, new Vector2(7f, 0f))];
            var disk = profiles[SketchMath.ProfileAt(profiles, new Vector2(2f, 0f))];
            Assert.That(ring, Is.Not.SameAs(disk));
            Assert.That(ring.Kind, Is.EqualTo(SketchKind.Circle));
            Assert.That(ring.Holes.Count, Is.EqualTo(1), "the inner circle is cut out");
            Assert.That(disk.Holes, Is.Empty);
            Assert.That(SketchMath.ToPart(ring, 0f, 10f).shape, Is.EqualTo(PartShape.Cylinder), "still a true cylinder outside");
        }

        [Test]
        public void PickingTouchingAreasMergesThem()
        {
            var regions = SketchRegions.Build(new[] { Circle(5f), Circle(10f) });
            var ring = SketchMath.ProfileAt(regions.Faces, new Vector2(7f, 0f));
            var disk = SketchMath.ProfileAt(regions.Faces, new Vector2(2f, 0f));
            var pipe = regions.Union(new[] { ring });
            Assert.That(pipe.Count, Is.EqualTo(1));
            Assert.That(pipe[0].Holes.Count, Is.EqualTo(1), "a pipe");
            var solid = regions.Union(new[] { ring, disk });
            Assert.That(solid.Count, Is.EqualTo(1));
            Assert.That(solid[0].Holes, Is.Empty, "ring and disk together are one solid");
            Assert.That(solid[0].Kind, Is.EqualTo(SketchKind.Circle));
        }

        [Test]
        public void ExtrudingAnAreaLeavesLinesOtherAreasNeed()
        {
            var regions = SketchRegions.Build(new[] { Circle(5f), Circle(10f) });
            var ring = SketchMath.ProfileAt(regions.Faces, new Vector2(7f, 0f));
            Assert.That(regions.UsedUp(new[] { ring }), Is.EquivalentTo(new[] { 1 }), "the inner circle still bounds the disk");
        }

        [Test]
        public void LinesClosingOnAShapesSideMakeAnArea()
        {
            var sketch = new[]
            {
                new SketchEntity(SketchKind.Rectangle, new Vector2(0f, 0f), new Vector2(10f, 10f)),
                Line(10, 0, 20, 0), Line(20, 0, 20, 10), Line(20, 10, 10, 10),
            };
            var regions = SketchRegions.Build(sketch);
            Assert.That(regions.Faces.Count, Is.EqualTo(2));
            var right = SketchMath.ProfileAt(regions.Faces, new Vector2(15f, 5f));
            Assert.That(right, Is.Not.EqualTo(-1));
            Assert.That(Mathf.Abs(SketchMath.SignedArea(regions.Faces[right].Points)), Is.EqualTo(100f).Within(k_Tolerance));
            Assert.That(regions.UsedUp(new[] { right }), Is.EquivalentTo(new[] { 1, 2, 3 }), "the rectangle stays");
            var both = regions.Union(new[] { 0, 1 });
            Assert.That(both.Count, Is.EqualTo(1));
            Assert.That(Mathf.Abs(SketchMath.SignedArea(both[0].Points)), Is.EqualTo(200f).Within(k_Tolerance));
        }

        [Test]
        public void CrossingShapesSplitIntoAreas()
        {
            var profiles = SketchMath.Profiles(new[]
            {
                new SketchEntity(SketchKind.Rectangle, new Vector2(0f, 0f), new Vector2(20f, 20f)),
                new SketchEntity(SketchKind.Rectangle, new Vector2(10f, 10f), new Vector2(30f, 30f)),
            });
            Assert.That(profiles.Count, Is.EqualTo(3));
            var overlap = profiles[SketchMath.ProfileAt(profiles, new Vector2(15f, 15f))];
            Assert.That(Mathf.Abs(SketchMath.SignedArea(overlap.Points)), Is.EqualTo(100f).Within(k_Tolerance));
        }

        [Test]
        public void ABridgedHoleFillsJustTheRing()
        {
            var square = new SketchEntity(SketchKind.Rectangle, new Vector2(-10f, -10f), new Vector2(10f, 10f));
            var hole = new SketchEntity(SketchKind.Rectangle, new Vector2(-5f, -5f), new Vector2(5f, 5f));
            var frame = SketchMath.Profiles(new[] { square, hole }).Find(p => p.Holes.Count == 1);
            var bridged = SketchMath.Bridge(frame);
            var triangles = SketchMath.Triangulate(bridged);
            var area = 0f;
            for (var i = 0; i < triangles.Count; i += 3)
                area += SketchMath.SignedArea(new[] { bridged[triangles[i]], bridged[triangles[i + 1]], bridged[triangles[i + 2]] });
            Assert.That(area, Is.EqualTo(300f).Within(1e-2f));
        }

        // A unit cube's triangles moved by offset, faces out.
        static Csg Cube(Vector3 offset)
        {
            var v = new List<Vector3>();
            var n = new List<Vector3>();
            var t = new List<int>();
            void Face(Vector3 normal, Vector3 u, Vector3 w)
            {
                var c = offset + Vector3.one * 0.5f + normal * 0.5f;
                var corners = new[] { c - u * 0.5f - w * 0.5f, c + u * 0.5f - w * 0.5f, c + u * 0.5f + w * 0.5f, c - u * 0.5f + w * 0.5f };
                if (Vector3.Dot(Vector3.Cross(corners[1] - corners[0], corners[2] - corners[0]), normal) < 0f)
                    System.Array.Reverse(corners);
                var start = v.Count;
                foreach (var corner in corners)
                {
                    v.Add(corner);
                    n.Add(normal);
                }
                t.AddRange(new[] { start, start + 1, start + 2, start, start + 2, start + 3 });
            }
            Face(Vector3.right, Vector3.up, Vector3.forward);
            Face(Vector3.left, Vector3.up, Vector3.forward);
            Face(Vector3.up, Vector3.right, Vector3.forward);
            Face(Vector3.down, Vector3.right, Vector3.forward);
            Face(Vector3.forward, Vector3.right, Vector3.up);
            Face(Vector3.back, Vector3.right, Vector3.up);
            return Csg.FromTriangles(v, n, t);
        }

        static float VolumeOf(Csg solid)
        {
            var v = new List<Vector3>();
            var n = new List<Vector3>();
            var t = new List<int>();
            solid.ToTriangles(v, n, t);
            return Csg.Volume(v, t);
        }

        [Test]
        public void UnionCountsOverlapOnce()
        {
            Assert.That(VolumeOf(Cube(Vector3.zero)), Is.EqualTo(1f).Within(1e-4f));
            Assert.That(VolumeOf(Cube(Vector3.zero).Union(Cube(new Vector3(0.5f, 0f, 0f)))), Is.EqualTo(1.5f).Within(1e-3f), "overlapping");
            Assert.That(VolumeOf(Cube(Vector3.zero).Union(Cube(new Vector3(1f, 0f, 0f)))), Is.EqualTo(2f).Within(1e-3f), "side by side");
        }

        [Test]
        public void MergingTwoBoxesMakesOneBodyOverBoth()
        {
            var a = new PartData { shape = PartShape.Box, positionMm = Vector3.zero, sizeMm = new Vector3(20f, 10f, 20f) };
            var b = new PartData { shape = PartShape.Box, positionMm = new Vector3(15f, 0f, 0f), sizeMm = new Vector3(20f, 30f, 20f) };
            var merged = CadMeshes.Merge(new[] { a, b });
            Assert.That(merged.shape, Is.EqualTo(PartShape.Mesh));
            Assert.That(merged.sizeMm.x, Is.EqualTo(35f).Within(1e-3f));
            Assert.That(merged.sizeMm.y, Is.EqualTo(30f).Within(1e-3f));
            Assert.That(merged.positionMm.y, Is.EqualTo(0f).Within(1e-3f), "stands on the bench");
            var volume = Csg.Volume(merged.meshVertices, merged.meshTriangles) * merged.sizeMm.x * merged.sizeMm.y * merged.sizeMm.z;
            // 4000 + 12000 less the 5 x 10 x 20 overlap.
            Assert.That(volume, Is.EqualTo(15000f).Within(5f));
        }

        [Test]
        public void MergeNeedsPartsThatTouch()
        {
            var a = new PartData { shape = PartShape.Box, sizeMm = new Vector3(10f, 10f, 10f) };
            var touching = new PartData { shape = PartShape.Box, positionMm = new Vector3(10f, 0f, 0f), sizeMm = new Vector3(10f, 10f, 10f) };
            var chained = new PartData { shape = PartShape.Box, positionMm = new Vector3(20f, 0f, 0f), sizeMm = new Vector3(10f, 10f, 10f) };
            var apart = new PartData { shape = PartShape.Box, positionMm = new Vector3(50f, 0f, 0f), sizeMm = new Vector3(10f, 10f, 10f) };
            Assert.That(WorkshopMath.AllTouch(a, new[] { touching, chained }), Is.True, "through each other");
            Assert.That(WorkshopMath.AllTouch(a, new[] { apart }), Is.False);
        }
    }
}
