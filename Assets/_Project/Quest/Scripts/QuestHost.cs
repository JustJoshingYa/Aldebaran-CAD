using System.Collections;
using CardboardXR.Demos.Workshop;
using CardboardXR.Stereo;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.XR.ARFoundation;

namespace CardboardXR.Quest
{
    // The Quest build's start: its scene (Quest.unity, made by QuestSetup) has an XR Origin whose
    // camera OpenXR tracks, passthrough (Meta's camera feature, with the camera cleared to clear
    // black), plane detection and this. It loads the Workshop's scene on top, as Core's DemoManager
    // does on the phone, and starts it with the Quest's input (QuestInput) instead of Core's. None of
    // Core (the Cardboard's stereo rig, head tracking, camera hand tracking) is in the Quest build.
    // Planes need the user's permission to read their room (Meta's scene data); without it, or before
    // the room is set up in the headset's settings, the bench goes on a pretend table. Logs [Quest].
    public class QuestHost : MonoBehaviour
    {
        // Meta's permission for the room's planes, meshes and anchors.
        const string k_ScenePermission = "com.oculus.permission.USE_SCENE";

        [SerializeField] string m_WorkshopScene = "Assets/_Project/Demos/Workshop/Workshop.unity";
        [SerializeField] XROrigin m_Origin;
        [SerializeField] ARPlaneManager m_Planes;
        [SerializeField] ARRaycastManager m_Raycaster;

        WorkshopDemo m_Demo;

        IEnumerator Start()
        {
            Application.targetFrameRate = -1; // the headset paces frames
            SetUpPassthrough();
            // Passthrough is the room; the Workshop's virtual floor would cover it.
            VirtualEnvironment.SetAllHidden(true);
            RequestScenePermission();

            var loading = SceneManager.LoadSceneAsync(m_WorkshopScene, LoadSceneMode.Additive);
            if (loading == null)
            {
                Debug.LogError($"[Quest] Couldn't load {m_WorkshopScene}: is it in the build?");
                yield break;
            }
            yield return loading;
            var scene = SceneManager.GetSceneByPath(m_WorkshopScene);
            SceneManager.SetActiveScene(scene);
            foreach (var root in scene.GetRootGameObjects())
            {
                m_Demo = root.GetComponentInChildren<WorkshopDemo>();
                if (m_Demo != null)
                    break;
            }
            if (m_Demo == null)
            {
                Debug.LogError("[Quest] The Workshop scene has no WorkshopDemo");
                yield break;
            }

            var input = new GameObject("Quest Input").AddComponent<QuestInput>();
            input.transform.SetParent(transform, false);
            input.Init(m_Origin, m_Raycaster, m_Planes, m_Demo.LineMaterial);
            m_Demo.Begin(input, null);
            Debug.Log("[Quest] Workshop started");
        }

        void OnDestroy()
        {
            if (m_Demo != null)
                m_Demo.End();
        }

        // Passthrough shows wherever the app leaves its image clear: the camera clears to transparent
        // black and renders without HDR (whose buffer has no alpha, so passthrough would be black),
        // and Meta's camera feature turns passthrough on while the camera's ARCameraManager is enabled.
        // Set here as well as in the scene, so a Quest.unity built before this still works.
        void SetUpPassthrough()
        {
            var camera = m_Origin != null ? m_Origin.Camera : Camera.main;
            if (camera == null)
            {
                Debug.LogError("[Quest] No camera for passthrough");
                return;
            }
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.clear;
            camera.allowHDR = false;
            var cameraManager = camera.GetComponent<ARCameraManager>();
            if (cameraManager == null)
                cameraManager = camera.gameObject.AddComponent<ARCameraManager>();
            cameraManager.enabled = true;
            Debug.Log("[Quest] Passthrough on");
        }

        // Planes start once the user allows the app to read their room.
        void RequestScenePermission()
        {
            if (m_Planes == null)
                return;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (UnityEngine.Android.Permission.HasUserAuthorizedPermission(k_ScenePermission))
            {
                StartPlanes();
                return;
            }
            var callbacks = new UnityEngine.Android.PermissionCallbacks();
            callbacks.PermissionGranted += _ => StartPlanes();
            callbacks.PermissionDenied += _ => Debug.Log("[Quest] No permission to read the room: the bench goes on a pretend table");
            UnityEngine.Android.Permission.RequestUserPermission(k_ScenePermission, callbacks);
#else
            StartPlanes();
#endif
        }

        void StartPlanes()
        {
            m_Planes.enabled = true;
            Debug.Log("[Quest] Reading the room's planes");
        }
    }
}
