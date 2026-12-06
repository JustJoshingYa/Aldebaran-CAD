using CardboardXR.Demos;
using CardboardXR.Demos.Workshop;
using UnityEditor;
using UnityEngine;

namespace ProjectBootstrap
{
    // Workshop: its app library entry and its starter scene (see DemoSetup). The build adds the
    // entry and makes the scene once, then never overwrites either.
    class WorkshopSetup : DemoSetup
    {
        // As Core's placed cube uses, so the variant is already in the build.
        const string PartShaderName = "Universal Render Pipeline/Simple Lit";

        public override string Name => "Workshop";

        public override DemoCatalog.Entry Entry => new()
        {
            Id = "workshop",
            Title = "Workshop",
            Description = "Build simple parts on your table to the millimetre, then export them as an STL file for 3D printing.",
            Tagline = "Build parts to the millimetre, export for 3D printing",
            Icon = "view_in_ar",
            Tint = new Color(0.25f, 0.45f, 0.85f), // They dont like this? ***TODO***
            Requirements = new DemoRequirements { SixDof = Need.On, Passthrough = Need.On, Hands = Need.On, ScanSurfaces = true },
        };

        public override void BuildScene(string folder)
        {
            // Parts: lit, tinted per part. The selection box: unlit. The bench grid: additive, so only
            // its lines show over the room.
            var part = StereoBuilder.CreateMaterial("Workshop Part", Shader.Find(PartShaderName), Color.white, null, 1f, folder);
            part.SetFloat("_Cull", 2f); // closed solids: back faces never show
            var line = StereoBuilder.CreateMaterial("Workshop Line", DemoAssets.Unlit, Color.white, null, 1f, folder);
            var gridTexture = StereoBuilder.SaveAsset(WorkshopBench.MakeGridTexture(), $"{folder}/Bench Grid.asset");
            var gridMaterial = StereoBuilder.CreateMaterial("Workshop Bench Grid", DemoAssets.Unlit, Color.white, gridTexture, 1f, folder);
            DemoAssets.MakeAdditive(gridMaterial);

            // What Core's Placer puts on the table: an empty root the demo builds the bench under.
            var benchObject = new GameObject("Workshop Bench");
            var bench = PrefabUtility.SaveAsPrefabAsset(benchObject, $"{folder}/Workshop Bench.prefab");
            Object.DestroyImmediate(benchObject);

            var demo = new GameObject("Workshop Demo").AddComponent<WorkshopDemo>();
            var serialized = new SerializedObject(demo);
            serialized.FindProperty("m_BenchPrefab").objectReferenceValue = bench;
            serialized.FindProperty("m_PartMaterial").objectReferenceValue = part;
            serialized.FindProperty("m_LineMaterial").objectReferenceValue = line;
            serialized.FindProperty("m_GridMaterial").objectReferenceValue = gridMaterial;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            // What the demo shows in VR, which passthrough hides: a dark floor with a faint grid every
            // half meter, for a sense of space and scale.
            var environment = DemoAssets.Environment();
            var grid = StereoBuilder.SaveAsset(DemoAssets.CreateGridTexture(), $"{folder}/Grid.asset");
            const float floorSize = 30f;
            DemoAssets.Floor(environment.transform,
                StereoBuilder.CreateMaterial("Workshop Floor", DemoAssets.Unlit, Color.white, grid, floorSize / 0.5f, folder), floorSize);
        }
    }
}
