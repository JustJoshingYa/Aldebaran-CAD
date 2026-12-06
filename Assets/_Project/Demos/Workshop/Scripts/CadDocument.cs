using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace CardboardXR.Demos.Workshop
{
    [Serializable]
    class DocumentData
    {
        public int nextId = 1;
        public List<PartData> parts = new List<PartData>();
        // The sketch: entities on one plane.
        public SketchPlane sketchPlane = SketchPlane.Bench;
        public List<SketchEntity> sketch = new List<SketchEntity>();
    }

    /// <summary>
    /// The model: every part under the workspace, the sketch, plus selection and undo.
    /// Undo keeps whole-document snapshots (JSON). Models here are tiny, so this is cheaper to get
    /// right in a hackathon than per-command undo, and it can't drift out of sync.
    /// Wrap every edit in <see cref="BeginChange"/> / <see cref="EndChange"/>.
    /// </summary>
    public class CadDocument : MonoBehaviour
    {
        const int k_MaxUndo = 100;

        readonly List<CadPart> m_Parts = new List<CadPart>();
        readonly List<SketchEntity> m_Sketch = new List<SketchEntity>();
        SketchPlane m_SketchPlane = SketchPlane.Bench;
        readonly List<string> m_Undo = new List<string>();
        readonly List<string> m_Redo = new List<string>();

        Transform m_PartsRoot;
        Material m_Material;
        int m_NextId = 1;
        string m_Pending;
        int m_ChangeDepth;
        CadPart m_Selected;

        /// <summary>Raised whenever a part, the selection or the undo state changes.</summary>
        public event Action Changed;

        public IReadOnlyList<CadPart> Parts => m_Parts;
        public CadPart Selected => m_Selected;
        public bool CanUndo => m_Undo.Count > 0;
        public bool CanRedo => m_Redo.Count > 0;
        public Transform PartsRoot => m_PartsRoot;
        public IReadOnlyList<SketchEntity> Sketch => m_Sketch;
        public SketchPlane SketchPlane => m_SketchPlane;

        public static string SaveDirectory => Path.Combine(Application.persistentDataPath, "Models");

        public void Init(Transform partsRoot, Material material)
        {
            m_PartsRoot = partsRoot;
            m_Material = material;
        }

        // ---------- editing ----------

        public void BeginChange()
        {
            if (m_ChangeDepth++ == 0)
                m_Pending = Serialize();
        }

        public void EndChange()
        {
            if (m_ChangeDepth == 0 || --m_ChangeDepth > 0)
                return;
            if (Serialize() != m_Pending)
            {
                m_Undo.Add(m_Pending);
                if (m_Undo.Count > k_MaxUndo)
                    m_Undo.RemoveAt(0);
                m_Redo.Clear();
            }
            m_Pending = null;
            RaiseChanged();
        }

        public CadPart Add(PartShape shape, Vector3 positionMm)
        {
            var size = shape switch
            {
                PartShape.Box => new Vector3(40, 20, 30),
                PartShape.Cylinder => new Vector3(30, 40, 30),
                PartShape.Sphere => new Vector3(30, 30, 30),
                _ => new Vector3(40, 20, 30),
            };

            BeginChange();
            var part = CadPart.Create(m_PartsRoot, m_Material, new PartData
            {
                id = m_NextId++,
                shape = shape,
                positionMm = CadSnap.Position(positionMm),
                sizeMm = size,
                colorIndex = (m_NextId - 2) % CadPart.Palette.Length,
            });
            m_Parts.Add(part);
            Select(part);
            EndChange();
            return part;
        }

        /// <summary>Adds a part made elsewhere (such as by Extrude), giving it an id and a colour.</summary>
        public CadPart AddPart(PartData data, bool keepColor = false)
        {
            BeginChange();
            data.id = m_NextId++;
            if (!keepColor)
                data.colorIndex = (data.id - 1) % CadPart.Palette.Length;
            var part = CadPart.Create(m_PartsRoot, m_Material, data);
            m_Parts.Add(part);
            Select(part);
            EndChange();
            return part;
        }

        // ---------- the sketch ----------

        public void AddSketch(SketchEntity entity)
        {
            BeginChange();
            m_Sketch.Add(entity);
            EndChange();
        }

        /// <summary>Moves the sketch plane; only while the sketch is empty, since what's drawn stays put.</summary>
        public bool SetSketchPlane(SketchPlane plane)
        {
            if (plane.SameAs(m_SketchPlane))
                return true;
            if (m_Sketch.Count > 0)
                return false;
            BeginChange();
            m_SketchPlane = plane;
            EndChange();
            return true;
        }

        public void RemoveSketch(int index)
        {
            if (index < 0 || index >= m_Sketch.Count)
                return;
            BeginChange();
            m_Sketch.RemoveAt(index);
            EndChange();
        }

        public void ClearSketch()
        {
            if (m_Sketch.Count == 0)
                return;
            BeginChange();
            m_Sketch.Clear();
            EndChange();
        }

        // Picked areas (all when null) become parts; touching ones merge.
        public List<CadPart> Extrude(float extrudedMm, ICollection<int> only = null)
        {
            var made = new List<CadPart>();
            var regions = SketchRegions.Build(m_Sketch);
            if (regions.Faces.Count == 0)
                return made;
            var picked = only ?? regions.AllFaces();
            BeginChange();
            foreach (var data in PlanExtrude(regions, extrudedMm, picked))
                made.Add(AddPart(data));
            RemoveSketchEntities(regions.UsedUp(picked));
            EndChange();
            return made;
        }

        // Cuts picked areas from parts; returns how many parts changed.
        public int Cut(float? depthMm = null, ICollection<int> only = null)
        {
            var cut = PlanCut(depthMm, out var consumed, only);
            if (cut.Count == 0)
                return 0;

            BeginChange();
            foreach (var pair in cut)
                pair.Key.SetData(pair.Value);
            RemoveSketchEntities(consumed);
            EndChange();
            return cut.Count;
        }

        void RemoveSketchEntities(HashSet<int> consumed)
        {
            for (var i = m_Sketch.Count - 1; i >= 0; i--)
            {
                if (consumed.Contains(i))
                    m_Sketch.RemoveAt(i);
            }
        }

        // Preview of Extrude's parts, on the bench.
        public List<PartData> PlanExtrude(float extrudedMm, ICollection<int> only = null)
        {
            var regions = SketchRegions.Build(m_Sketch);
            return PlanExtrude(regions, extrudedMm, only ?? regions.AllFaces());
        }

        List<PartData> PlanExtrude(SketchRegions regions, float extrudedMm, ICollection<int> picked)
        {
            var parts = new List<PartData>();
            foreach (var profile in regions.Union(picked))
            {
                var data = m_SketchPlane.ToBench(SketchMath.ToPart(profile, 0f, extrudedMm));
                // Holes go through, a little past each end.
                foreach (var hole in profile.Holes)
                    data = CutMath.WithCut(data, m_SketchPlane.ToBench(SketchMath.ToPart(hole, -1f, extrudedMm + 2f)));
                parts.Add(data);
            }
            return parts;
        }

        // Preview of Cut; consumed: sketch entities used up.
        public Dictionary<CadPart, PartData> PlanCut(float? depthMm, out HashSet<int> consumed, ICollection<int> only = null)
        {
            var cut = new Dictionary<CadPart, PartData>();
            consumed = new HashSet<int>();
            var regions = SketchRegions.Build(m_Sketch);
            if (regions.Faces.Count == 0)
                return cut;
            var picked = only ?? regions.AllFaces();
            var (bottom, top) = CutMath.Depth(m_SketchPlane, m_Parts, depthMm);
            foreach (var profile in regions.Union(picked))
            {
                // Holes stay: cut with one outline slit to them.
                var shape = profile.Holes.Count == 0 ? profile
                    : new SketchProfile { Kind = SketchKind.Line, Points = SketchMath.Bridge(profile) };
                var tool = m_SketchPlane.ToBench(SketchMath.ToPart(shape, bottom, top - bottom));
                var toolBounds = CutMath.BoundsMm(tool);
                foreach (var part in m_Parts)
                {
                    var data = cut.TryGetValue(part, out var pending) ? pending : part.Data;
                    if (CutMath.BoundsMm(data).Intersects(toolBounds))
                        cut[part] = CutMath.WithCut(data, tool);
                }
            }
            if (cut.Count > 0)
                consumed = regions.UsedUp(picked);
            return cut;
        }

        // ---------- parts ----------

        public void Modify(CadPart part, Func<PartData, PartData> edit)
        {
            if (part == null)
                return;
            BeginChange();
            part.SetData(edit(part.Data));
            EndChange();
        }

        /// <summary>Changes a part without recording undo; use inside an open BeginChange during drags.</summary>
        public void ModifyLive(CadPart part, PartData data)
        {
            part.SetData(data);
            RaiseChanged();
        }

        public void Delete(CadPart part)
        {
            if (part == null)
                return;
            BeginChange();
            if (m_Selected == part)
                m_Selected = null;
            m_Parts.Remove(part);
            Destroy(part.gameObject);
            EndChange();
        }

        /// <summary>
        /// Takes the tool part out of every part it overlaps (as a hole or notch of its shape), then
        /// removes the tool itself, as one undo step. Returns how many parts it cut; none changes nothing.
        /// </summary>
        public int Subtract(CadPart tool)
        {
            if (tool == null)
                return 0;
            var toolData = tool.Data;
            var toolBounds = CutMath.BoundsMm(toolData);
            var cut = new List<CadPart>();
            foreach (var part in m_Parts)
            {
                if (part != tool && CutMath.BoundsMm(part.Data).Intersects(toolBounds))
                    cut.Add(part);
            }
            if (cut.Count == 0)
                return 0;
            BeginChange();
            foreach (var part in cut)
                part.SetData(CutMath.WithCut(part.Data, toolData));
            Delete(tool);
            Select(cut[0]);
            EndChange();
            return cut.Count;
        }

        // Joins parts into one body, as one undo step.
        public CadPart Merge(CadPart target, IReadOnlyList<CadPart> others)
        {
            if (target == null || others == null || others.Count == 0)
                return null;
            var all = new List<PartData> { target.Data };
            foreach (var part in others)
                all.Add(part.Data);
            var merged = CadMeshes.Merge(all);
            BeginChange();
            foreach (var part in others)
                Delete(part);
            Delete(target);
            var made = AddPart(merged, keepColor: true);
            EndChange();
            return made;
        }

        public CadPart Duplicate(CadPart part)
        {
            if (part == null)
                return null;
            BeginChange();
            var data = part.Data;
            data.id = m_NextId++;
            data.positionMm += new Vector3(Mathf.Max(CadSnap.GridMm, 10f), 0, 0) + Vector3.right * data.sizeMm.x;
            data.positionMm = CadSnap.Position(data.positionMm);
            var copy = CadPart.Create(m_PartsRoot, m_Material, data);
            m_Parts.Add(copy);
            Select(copy);
            EndChange();
            return copy;
        }

        public void Clear()
        {
            BeginChange();
            foreach (var part in m_Parts)
                Destroy(part.gameObject);
            m_Parts.Clear();
            m_Selected = null;
            EndChange();
        }

        public void Select(CadPart part)
        {
            if (m_Selected == part)
                return;
            if (m_Selected != null)
                m_Selected.SetSelected(false);
            m_Selected = part;
            if (m_Selected != null)
                m_Selected.SetSelected(true);
            RaiseChanged();
        }

        // ---------- undo ----------

        public void Undo() => Step(m_Undo, m_Redo);
        public void Redo() => Step(m_Redo, m_Undo);

        void Step(List<string> from, List<string> to)
        {
            if (from.Count == 0 || m_ChangeDepth > 0)
                return;
            to.Add(Serialize());
            var json = from[from.Count - 1];
            from.RemoveAt(from.Count - 1);
            Restore(json);
        }

        // ---------- persistence ----------

        public string Serialize()
        {
            var doc = new DocumentData { nextId = m_NextId, sketchPlane = m_SketchPlane };
            doc.sketch.AddRange(m_Sketch);
            foreach (var part in m_Parts)
                doc.parts.Add(part.Data);
            return JsonUtility.ToJson(doc);
        }

        void Restore(string json)
        {
            var selectedId = m_Selected != null ? m_Selected.Id : -1;
            foreach (var part in m_Parts)
                Destroy(part.gameObject);
            m_Parts.Clear();
            m_Selected = null;

            var doc = JsonUtility.FromJson<DocumentData>(json) ?? new DocumentData();
            m_NextId = doc.nextId;
            m_SketchPlane = doc.sketchPlane;
            m_Sketch.Clear();
            if (doc.sketch != null)
                m_Sketch.AddRange(doc.sketch);
            CadPart toSelect = null;
            foreach (var data in doc.parts)
            {
                var part = CadPart.Create(m_PartsRoot, m_Material, data);
                m_Parts.Add(part);
                if (data.id == selectedId)
                    toSelect = part;
                m_NextId = Mathf.Max(m_NextId, data.id + 1);
            }
            Select(toSelect);
            RaiseChanged();
        }

        public const string k_SaveFile = "model.json";
        public const string k_AutosaveFile = "autosave.json";

        public static bool HasFile(string fileName) => File.Exists(Path.Combine(SaveDirectory, fileName));

        public struct SaveInfo
        {
            public string FileName;
            public DateTime Time;
            public int Parts;
            public bool IsAutosave;
        }

        // Saved models, newest first.
        public static List<SaveInfo> ListSaves(int max = 100)
        {
            var saves = new List<SaveInfo>();
            if (!Directory.Exists(SaveDirectory))
                return saves;
            foreach (var path in Directory.GetFiles(SaveDirectory, "*.json"))
            {
                var info = new SaveInfo
                {
                    FileName = Path.GetFileName(path),
                    Time = File.GetLastWriteTime(path),
                    IsAutosave = Path.GetFileName(path) == k_AutosaveFile,
                    Parts = -1,
                };
                try
                {
                    info.Parts = JsonUtility.FromJson<DocumentData>(File.ReadAllText(path))?.parts?.Count ?? 0;
                }
                catch (Exception e) when (e is IOException || e is ArgumentException || e is UnauthorizedAccessException)
                {
                    // Listed anyway; opening it will say it can't.
                }
                saves.Add(info);
            }
            saves.Sort((a, b) => b.Time.CompareTo(a.Time));
            if (saves.Count > max)
                saves.RemoveRange(max, saves.Count - max);
            return saves;
        }

        // A fresh file name for each Save.
        public static string NewSaveName()
        {
            var name = $"model_{DateTime.Now:yyyyMMdd_HHmmss}";
            var fileName = name + ".json";
            for (var i = 2; HasFile(fileName); i++)
                fileName = $"{name}_{i}.json";
            return fileName;
        }

        public static bool DeleteSave(string fileName)
        {
            var path = Path.Combine(SaveDirectory, Path.GetFileName(fileName));
            if (!File.Exists(path))
                return false;
            File.Delete(path);
            return true;
        }

        // Writes a temp file first so a crash can't corrupt saves.
        public string SaveToFile(string fileName = k_SaveFile)
        {
            Directory.CreateDirectory(SaveDirectory);
            var path = Path.Combine(SaveDirectory, fileName);
            var temp = path + ".tmp";
            File.WriteAllText(temp, Serialize());
            if (File.Exists(path))
                File.Delete(path);
            File.Move(temp, path);
            return path;
        }

        // Undoable unless restoring at launch. False if missing or unreadable.
        public bool LoadFromFile(string fileName = k_SaveFile, bool undoable = true)
        {
            var path = Path.Combine(SaveDirectory, fileName);
            if (!File.Exists(path))
                return false;
            string json;
            try
            {
                json = File.ReadAllText(path);
                if (JsonUtility.FromJson<DocumentData>(json) == null)
                    return false;
            }
            catch (Exception e) when (e is IOException || e is ArgumentException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Workshop] Couldn't read {path}: {e.Message}");
                return false;
            }
            if (undoable)
                BeginChange();
            Restore(json);
            if (undoable)
                EndChange();
            return true;
        }

        void RaiseChanged() => Changed?.Invoke();
    }

    // Cutting as pure functions, for the EditMode tests.
    public static class CutMath
    {
        static readonly Vector3[] s_UnitCorners =
        {
            new Vector3(-.5f, 0, -.5f), new Vector3(.5f, 0, -.5f), new Vector3(.5f, 0, .5f), new Vector3(-.5f, 0, .5f),
            new Vector3(-.5f, 1, -.5f), new Vector3(.5f, 1, -.5f), new Vector3(.5f, 1, .5f), new Vector3(-.5f, 1, .5f),
        };

        /// <summary>The box around a part (or cut body) in the bench's millimetres.</summary>
        public static Bounds BoundsMm(PartData data)
        {
            var m = CadUnits.PartToMm(data);
            var bounds = new Bounds(m.MultiplyPoint3x4(s_UnitCorners[0]), Vector3.zero);
            for (var i = 1; i < s_UnitCorners.Length; i++)
                bounds.Encapsulate(m.MultiplyPoint3x4(s_UnitCorners[i]));
            return bounds;
        }

        /// <summary>
        /// How far a cut from the plane reaches, as heights off it (mm): from a part's face, into it
        /// (below the plane) past every part behind it; from the bench, up past every part. A
        /// millimetre past each end, so the cut never shares a face with what it cuts.
        /// </summary>
        public static (float bottom, float top) Depth(SketchPlane plane, IReadOnlyList<CadPart> parts, float? depthMm = null)
        {
            var datas = new List<PartData>(parts.Count);
            foreach (var part in parts)
                datas.Add(part.Data);
            return Depth(plane, datas, depthMm);
        }

        /// <summary>
        /// A blind cut, depthMm deep: into the face from a part's face, up from the bench. Through all
        /// (as above) when depthMm is null. A millimetre past the plane, so it opens out of the face.
        /// </summary>
        public static (float bottom, float top) Depth(SketchPlane plane, IReadOnlyList<PartData> parts, float? depthMm)
        {
            if (!depthMm.HasValue)
                return Depth(plane, parts);
            return plane.IsBench ? (-1f, depthMm.Value) : (-depthMm.Value, 1f);
        }

        public static (float bottom, float top) Depth(SketchPlane plane, IReadOnlyList<PartData> parts)
        {
            var reach = 0f;
            var up = plane.IsBench;
            foreach (var data in parts)
            {
                var m = CadUnits.PartToMm(data);
                foreach (var corner in s_UnitCorners)
                {
                    var height = plane.Height(m.MultiplyPoint3x4(corner));
                    reach = Mathf.Max(reach, up ? height : -height);
                }
            }
            return up ? (-1f, reach + 1f) : (-reach - 1f, 1f);
        }

        /// <summary>The part with the tool's body (placed like a part, in mm) added to its cuts.</summary>
        public static PartData WithCut(PartData part, PartData tool)
        {
            var cuts = new List<CutData>();
            if (part.cuts != null)
                cuts.AddRange(part.cuts);
            cuts.Add(new CutData
            {
                shape = tool.shape,
                profile = tool.profile,
                meshVertices = tool.meshVertices,
                meshNormals = tool.meshNormals,
                meshTriangles = tool.meshTriangles,
                Matrix = CadUnits.PartToMm(part).inverse * CadUnits.PartToMm(tool),
            });
            part.cuts = cuts.ToArray();
            return part;
        }
    }
}
