using System.Collections.Generic;
using System.Linq;
using CardboardXR.Demos;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace ProjectBootstrap
{
    // Makes Unity's own Build / Build And Run buttons and Play mode work like Tools/build_and_run.sh.
    // The app is Core plus the lobby and the demos, loaded on top of it by path (DemoManager), and
    // SceneManager only loads scenes that are in the build. The script passes that list itself; the
    // Build Profiles window uses the project's scene list instead, which held only Core, so the lobby and
    // every demo failed to load and nothing happened when one was picked.
    //   - Building from the window: rebuilds Core and the demo scenes as the script does
    //     (StereoBuilder.BuildScenes), saves the full list into the project's scene list, then builds.
    //   - For the Meta Quest (CardboardXR > Platform > Meta Quest, see QuestSetup) the build is
    //     Quest.unity and the Workshop instead.
    //   - Entering Play mode: adds any of Core, the lobby or the catalog's demos missing from the list.
    [InitializeOnLoad]
    static class EditorBuildScenes
    {
        static EditorBuildScenes()
        {
            BuildPlayerWindow.RegisterBuildPlayerHandler(BuildFromWindow);
            EditorApplication.playModeStateChanged += state =>
            {
                if (state != PlayModeStateChange.ExitingEditMode)
                    return;
                Sync(AppScenes());
                // Play always starts from Core, whatever scene is open: a demo scene played on its own
                // has no Core (head tracking, hands, DemoManager) and does nothing.
                EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>(StereoBuilder.CoreScene);
            };
        }

        [MenuItem("CardboardXR/Sync Build Scene List")]
        static void SyncMenu()
        {
            var scenes = AppScenes();
            Sync(scenes);
            Debug.Log($"[Build] Scene list: {string.Join(", ", scenes)}");
        }

        static void BuildFromWindow(BuildPlayerOptions options)
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                return;
            var setup = EditorSceneManager.GetSceneManagerSetup();
            // Checked first: StereoBuilder.BuildScenes quits Unity when a demo's setup is wrong, which is
            // right for the batch-mode script but not here.
            if (!DemoScenes.EnsureAll())
            {
                Debug.LogError("[Build] Not building: a demo's setup is wrong (see the [DemoScenes] errors above).");
                return;
            }

            string[] scenes;
            try
            {
                scenes = StereoBuilder.BuildScenes(); // rebuilds Core.unity, as every scripted build does
            }
            finally
            {
                if (setup.Length > 0)
                    EditorSceneManager.RestoreSceneManagerSetup(setup);
            }

            // The Quest's build is its own scene and the Workshop (QuestSetup), made after the demo
            // scenes are, so the Workshop's is current.
            if (options.target == BuildTarget.Android && QuestSetup.IsQuest)
                scenes = QuestSetup.BuildScenes();

            Sync(scenes, replace: true);
            options.scenes = scenes;
            Debug.Log($"[Build] Building with {string.Join(", ", scenes)}");
            BuildPlayerWindow.DefaultBuildMethods.BuildPlayer(options);
        }

        // Core first (the app starts in it), then the lobby and the catalog's demos.
        static string[] AppScenes()
        {
            var scenes = new List<string> { StereoBuilder.CoreScene };
            var catalog = AssetDatabase.LoadAssetAtPath<DemoCatalog>(DemoScenes.CatalogPath);
            if (catalog == null)
                return scenes.ToArray();
            scenes.Add(catalog.LobbyScenePath);
            scenes.AddRange(catalog.Demos.Select(entry => entry.ScenePath));
            return scenes.Where(path => !string.IsNullOrEmpty(path) && AssetDatabase.LoadAssetAtPath<SceneAsset>(path) != null)
                .Distinct().ToArray();
        }

        // replace: the list becomes exactly these scenes; otherwise missing ones are added after Core.
        static void Sync(string[] scenes, bool replace = false)
        {
            var current = EditorBuildSettings.scenes.ToList();
            List<EditorBuildSettingsScene> next;
            if (replace)
            {
                next = scenes.Select(path => new EditorBuildSettingsScene(path, true)).ToList();
            }
            else
            {
                next = scenes.Select(path => current.FirstOrDefault(s => s.path == path) ?? new EditorBuildSettingsScene(path, true))
                    .ToList();
                foreach (var scene in next)
                    scene.enabled = true;
                next.AddRange(current.Where(s => !scenes.Contains(s.path)));
            }

            if (next.Select(s => (s.path, s.enabled)).SequenceEqual(current.Select(s => (s.path, s.enabled))))
                return;
            EditorBuildSettings.scenes = next.ToArray();
            Debug.Log($"[Build] Updated the project's scene list: {string.Join(", ", next.Where(s => s.enabled).Select(s => s.path))}");
        }
    }
}
