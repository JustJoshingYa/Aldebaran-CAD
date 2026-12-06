using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CardboardXR.Quest;
using Unity.XR.CoreUtils;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.Management;
using Object = UnityEngine.Object;

namespace ProjectBootstrap
{
    // Switches the Android build between the phone in a Cardboard and the Meta Quest. Both are
    // Android, so they share Unity's Android settings; what differs is set here:
    //   - Cardboard: ARCore is Android's XR loader, minimum API 29, and the build is Core plus the
    //     lobby and demos (EditorBuildScenes).
    //   - Quest: OpenXR is the loader, with Meta Quest support, the Touch controllers, hand tracking,
    //     and Meta's passthrough, planes, raycasts and anchors (OpenXR: Meta); minimum API 32, as
    //     Horizon OS asks; and the build is Quest.unity (QuestHost) plus the Workshop.
    // Which one is on is read back from the Android loader, so it's in the project, not this machine.
    // OpenXR's own types are reached by name, so this compiles before its packages have imported.
    // The editor's Play mode always runs the Cardboard app from Core, which works with the mouse.
    static class QuestSetup
    {
        const string k_OpenXrLoader = "UnityEngine.XR.OpenXR.OpenXRLoader";
        const string k_ArCoreLoader = "UnityEngine.XR.ARCore.ARCoreLoader";
        internal const string QuestScene = "Assets/_Project/Quest/Quest.unity";
        internal const string WorkshopScene = "Assets/_Project/Demos/Workshop/Workshop.unity";
        const string k_QuestMenu = "CardboardXR/Platform/Meta Quest";
        const string k_CardboardMenu = "CardboardXR/Platform/Cardboard (phone)";

        // OpenXR features to turn on for the Quest, by type name: Meta Quest support, the Quest 3's
        // Touch Plus controllers and the older Touch, hand tracking (XR Hands), and Meta's providers
        // for AR Foundation.
        static readonly string[] k_QuestFeatures =
        {
            "MetaQuestFeature",
            "MetaQuestTouchPlusControllerProfile",
            "OculusTouchControllerProfile",
            "HandTracking",
            "ARSessionFeature",
            "ARCameraFeature",
            "ARPlaneFeature",
            "ARRaycastFeature",
            "ARAnchorFeature",
        };

        // Whether the Android build is for the Quest: its loader is OpenXR.
        internal static bool IsQuest
        {
            get
            {
                var manager = AndroidManager(create: false);
                return manager != null && manager.activeLoaders.Any(loader => loader != null && loader.GetType().FullName == k_OpenXrLoader);
            }
        }

        [MenuItem(k_QuestMenu, false, 100)]
        static void SwitchToQuest()
        {
            if (Type.GetType($"{k_OpenXrLoader}, Unity.XR.OpenXR") == null)
            {
                EditorUtility.DisplayDialog("Meta Quest",
                    "OpenXR isn't installed yet. Let Unity finish importing the OpenXR and OpenXR: Meta packages " +
                    "(in Packages/manifest.json), then try again.", "OK");
                return;
            }
            var manager = AndroidManager(create: true);
            XRPackageMetadataStore.RemoveLoader(manager, k_ArCoreLoader, BuildTargetGroup.Android);
            if (!XRPackageMetadataStore.AssignLoader(manager, k_OpenXrLoader, BuildTargetGroup.Android))
            {
                Debug.LogError("[Quest] Couldn't make OpenXR Android's XR loader");
                return;
            }
            EnableOpenXrFeatures(BuildTargetGroup.Android, k_QuestFeatures);
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel32;
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
                EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Android, BuildTarget.Android);
            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(QuestScene) == null)
                BuildQuestScene();
            EditorUtility.SetDirty(manager);
            AssetDatabase.SaveAssets();
            Debug.Log("[Quest] The Android build is now for the Meta Quest: OpenXR, minimum API 32, Quest.unity and the Workshop. " +
                      "Check Project Settings > XR Plug-in Management > Project Validation for anything left to fix.");
        }

        [MenuItem(k_CardboardMenu, false, 101)]
        static void SwitchToCardboard()
        {
            var manager = AndroidManager(create: true);
            XRPackageMetadataStore.RemoveLoader(manager, k_OpenXrLoader, BuildTargetGroup.Android);
            if (!XRPackageMetadataStore.AssignLoader(manager, k_ArCoreLoader, BuildTargetGroup.Android))
            {
                Debug.LogError("[Quest] Couldn't make ARCore Android's XR loader");
                return;
            }
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel29;
            EditorUtility.SetDirty(manager);
            AssetDatabase.SaveAssets();
            Debug.Log("[Quest] The Android build is now for the phone in a Cardboard: ARCore, minimum API 29, Core and the demos");
        }

        [MenuItem(k_QuestMenu, true)]
        static bool QuestChecked()
        {
            Menu.SetChecked(k_QuestMenu, IsQuest);
            return true;
        }

        [MenuItem(k_CardboardMenu, true)]
        static bool CardboardChecked()
        {
            Menu.SetChecked(k_CardboardMenu, !IsQuest);
            return true;
        }

        [MenuItem("CardboardXR/Platform/Rebuild Quest Scene", false, 120)]
        static void RebuildQuestScene()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                return;
            BuildQuestScene();
        }

        // The scenes a Quest build has: its own first, then the Workshop.
        internal static string[] BuildScenes()
        {
            // The Material UI's fonts, with any icons named since they were made (Core's build does this
            // for the phone).
            MaterialAssets.Ensure();
            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(QuestScene) == null)
                BuildQuestScene();
            return new[] { QuestScene, WorkshopScene };
        }

        static XRManagerSettings AndroidManager(bool create)
        {
            if (!EditorBuildSettings.TryGetConfigObject(XRGeneralSettings.settingsKey, out XRGeneralSettingsPerBuildTarget perTarget) ||
                perTarget == null)
                return null;
            var settings = perTarget.SettingsForBuildTarget(BuildTargetGroup.Android);
            if (settings == null || (settings.Manager == null && !create))
                return settings?.Manager;
            if (settings.Manager == null)
            {
                var manager = ScriptableObject.CreateInstance<XRManagerSettings>();
                manager.name = "Android Providers";
                AssetDatabase.AddObjectToAsset(manager, perTarget);
                settings.Manager = manager;
            }
            settings.InitManagerOnStart = true;
            EditorUtility.SetDirty(settings);
            return settings.Manager;
        }

        // Turns on OpenXR features by their types' names, through OpenXR's settings, found by name.
        static void EnableOpenXrFeatures(BuildTargetGroup group, IReadOnlyCollection<string> names)
        {
            var helpers = Type.GetType("UnityEditor.XR.OpenXR.Features.FeatureHelpers, Unity.XR.OpenXR.Editor");
            helpers?.GetMethod("RefreshFeatures", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(BuildTargetGroup) }, null)
                ?.Invoke(null, new object[] { group });

            var settingsType = Type.GetType("UnityEngine.XR.OpenXR.OpenXRSettings, Unity.XR.OpenXR");
            var settings = settingsType?.GetMethod("GetSettingsForBuildTargetGroup", BindingFlags.Public | BindingFlags.Static)
                ?.Invoke(null, new object[] { group });
            var getFeatures = settingsType?.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(method => method.Name == "GetFeatures" && !method.IsGenericMethod && method.GetParameters().Length == 0);
            if (settings == null || getFeatures?.Invoke(settings, null) is not IEnumerable features)
            {
                Debug.LogError("[Quest] Couldn't read OpenXR's features: turn them on in Project Settings > XR Plug-in Management > OpenXR " +
                               $"({string.Join(", ", names)})");
                return;
            }

            var found = new HashSet<string>();
            foreach (var feature in features)
            {
                var type = feature.GetType();
                if (!names.Contains(type.Name))
                    continue;
                type.GetProperty("enabled")?.SetValue(feature, true);
                EditorUtility.SetDirty((Object)feature);
                found.Add(type.Name);
            }
            EditorUtility.SetDirty((Object)settings);
            Debug.Log($"[Quest] OpenXR features on: {string.Join(", ", found)}");
            var missing = names.Where(name => !found.Contains(name)).ToArray();
            if (missing.Length > 0)
                Debug.LogWarning($"[Quest] OpenXR features not found, to turn on by hand if they're there: {string.Join(", ", missing)}");
        }

        // Quest.unity: an XR Origin on the floor with the tracked camera, cleared to clear black so
        // passthrough shows; the AR session, planes (started by QuestHost once the user allows) and
        // raycasts; an event system for the UI's events; a light; and the host.
        internal static void BuildQuestScene()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var session = new GameObject("AR Session");
            session.AddComponent<ARSession>();
            session.AddComponent<ARInputManager>();

            var origin = new GameObject("XR Origin").AddComponent<XROrigin>();
            origin.RequestedTrackingOriginMode = XROrigin.TrackingOriginMode.Floor;
            var offset = new GameObject("Camera Offset");
            offset.transform.SetParent(origin.transform, false);
            origin.CameraFloorOffsetObject = offset;
            origin.CameraYOffset = 0f;

            var cameraObject = new GameObject("Main Camera") { tag = "MainCamera" };
            cameraObject.transform.SetParent(offset.transform, false);
            var camera = cameraObject.AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0f, 0f, 0f, 0f);
            // HDR renders through a buffer with no alpha, which turns passthrough black.
            camera.allowHDR = false;
            camera.nearClipPlane = 0.03f;
            camera.farClipPlane = 50f;
            cameraObject.AddComponent<AudioListener>();
            var cameraData = cameraObject.AddComponent<UniversalAdditionalCameraData>();
            cameraData.renderPostProcessing = false;
            // Meta's camera feature turns passthrough on while an ARCameraManager is enabled.
            cameraObject.AddComponent<ARCameraManager>();
            var pose = cameraObject.AddComponent<TrackedPoseDriver>();
            pose.positionInput = new InputActionProperty(
                new InputAction("Position", binding: "<XRHMD>/centerEyePosition", expectedControlType: "Vector3"));
            pose.rotationInput = new InputActionProperty(
                new InputAction("Rotation", binding: "<XRHMD>/centerEyeRotation", expectedControlType: "Quaternion"));
            pose.trackingStateInput = new InputActionProperty(
                new InputAction("Tracking State", binding: "<XRHMD>/trackingState", expectedControlType: "Integer"));
            origin.Camera = camera;

            var planes = origin.gameObject.AddComponent<ARPlaneManager>();
            planes.enabled = false;
            var raycaster = origin.gameObject.AddComponent<ARRaycastManager>();

            new GameObject("EventSystem").AddComponent<EventSystem>();

            var light = new GameObject("Directional Light").AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1f;
            light.transform.rotation = Quaternion.Euler(50f, -30f, 0f);

            var host = new GameObject("Quest Host").AddComponent<QuestHost>();
            var serialized = new SerializedObject(host);
            serialized.FindProperty("m_WorkshopScene").stringValue = WorkshopScene;
            serialized.FindProperty("m_Origin").objectReferenceValue = origin;
            serialized.FindProperty("m_Planes").objectReferenceValue = planes;
            serialized.FindProperty("m_Raycaster").objectReferenceValue = raycaster;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            var folder = System.IO.Path.GetDirectoryName(QuestScene)!.Replace('\\', '/');
            if (!AssetDatabase.IsValidFolder(folder))
                AssetDatabase.CreateFolder("Assets/_Project", "Quest");
            EditorSceneManager.SaveScene(scene, QuestScene);
            Debug.Log($"[Quest] Built {QuestScene}");
        }
    }
}
