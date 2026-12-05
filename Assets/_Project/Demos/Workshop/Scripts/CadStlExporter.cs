using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace CardboardXR.Demos.Workshop
{
    /// <summary>
    /// Writes the model as a binary STL in millimetres, Z up, right-handed, which is what slicers
    /// (Cura, PrusaSlicer, Bambu Studio) expect. Overlapping parts are written as separate shells;
    /// slicers union them when slicing.
    /// </summary>
    public static class CadStlExporter
    {
        public static string ExportDirectory => Path.Combine(Application.persistentDataPath, "Exports");

        /// <returns>The path written, or null if there was nothing to export.</returns>
        public static string Export(IReadOnlyList<CadPart> parts, Transform workspace)
        {
            if (parts.Count == 0)
                return null;

            Directory.CreateDirectory(ExportDirectory);
            var path = Path.Combine(ExportDirectory, $"model_{DateTime.Now:yyyyMMdd_HHmmss}.stl");
            File.WriteAllBytes(path, ToBinaryStl(parts, workspace));
            return path;
        }

        public static byte[] ToBinaryStl(IReadOnlyList<CadPart> parts, Transform workspace)
        {
            // Measure in workspace space so the view zoom and the AR anchor don't affect the file.
            var toWorkspace = workspace.worldToLocalMatrix;
            var triangles = new List<(Vector3 n, Vector3 a, Vector3 b, Vector3 c)>();
            foreach (var part in parts)
            {
                var mesh = part.GetComponent<MeshFilter>().sharedMesh;
                var matrix = toWorkspace * part.transform.localToWorldMatrix;
                var vertices = mesh.vertices;
                var indices = mesh.triangles;
                for (var i = 0; i < indices.Length; i += 3)
                {
                    if (TryFacet(matrix.MultiplyPoint3x4(vertices[indices[i]]), matrix.MultiplyPoint3x4(vertices[indices[i + 1]]),
                            matrix.MultiplyPoint3x4(vertices[indices[i + 2]]), out var facet))
                        triangles.Add(facet);
                }
            }

            using var stream = new MemoryStream(84 + triangles.Count * 50);
            using var writer = new BinaryWriter(stream);
            var header = new byte[80];
            Encoding.ASCII.GetBytes("CardboardXR Workshop export, units: mm").CopyTo(header, 0);
            writer.Write(header);
            writer.Write((uint)triangles.Count);
            foreach (var (n, a, b, c) in triangles)
            {
                Write(writer, n);
                Write(writer, a);
                Write(writer, b);
                Write(writer, c);
                writer.Write((ushort)0);
            }
            writer.Flush();
            return stream.ToArray();
        }

        // One Unity triangle (front face where cross(b - a, c - a) points, in metres) as an STL facet.
        // Swapping Y and Z mirrors handedness, which reverses winding: the facet is a, c, b so it stays
        // counter-clockwise seen from outside, with its normal pointing out. False for a degenerate one.
        public static bool TryFacet(Vector3 a, Vector3 b, Vector3 c, out (Vector3 n, Vector3 a, Vector3 b, Vector3 c) facet)
        {
            var sa = ToStl(a);
            var sb = ToStl(b);
            var sc = ToStl(c);
            var n = Vector3.Cross(sc - sa, sb - sa);
            facet = (n.sqrMagnitude > 1e-12f ? n.normalized : Vector3.zero, sa, sc, sb);
            return n.sqrMagnitude > 1e-12f;
        }

        // Unity: metres, Y up, left-handed. STL: millimetres, Z up, right-handed.
        public static Vector3 ToStl(Vector3 p) => new Vector3(p.x, p.z, p.y) * CadUnits.MmPerMetre;

        static void Write(BinaryWriter writer, Vector3 v)
        {
            writer.Write(v.x);
            writer.Write(v.y);
            writer.Write(v.z);
        }
    }
}
