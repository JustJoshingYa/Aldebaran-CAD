using System.IO;
using System.Xml;
using UnityEditor.Android;

namespace ProjectBootstrap
{
    // What a Quest build's manifest declares on top of what OpenXR's Meta features add, in case they
    // don't: hand tracking (wanted, not required, as the controllers do everything) and the room's
    // planes (USE_SCENE, which QuestHost asks the user for). Passthrough is wanted, not required.
    // Only for the Quest (QuestSetup.IsQuest); each entry is added once.
    class QuestManifest : IPostGenerateGradleAndroidProject
    {
        const string k_AndroidNamespace = "http://schemas.android.com/apk/res/android";

        public int callbackOrder => 1;

        // path is the generated unityLibrary module.
        public void OnPostGenerateGradleAndroidProject(string path)
        {
            if (!QuestSetup.IsQuest)
                return;
            var manifestPath = Path.Combine(path, "src", "main", "AndroidManifest.xml");
            var document = new XmlDocument();
            document.Load(manifestPath);
            var manifest = document.DocumentElement;
            Add(document, manifest, "uses-permission", "com.oculus.permission.HAND_TRACKING", null);
            Add(document, manifest, "uses-permission", "com.oculus.permission.USE_SCENE", null);
            Add(document, manifest, "uses-feature", "oculus.software.handtracking", false);
            Add(document, manifest, "uses-feature", "com.oculus.feature.PASSTHROUGH", false);
            document.Save(manifestPath);
        }

        static void Add(XmlDocument document, XmlElement manifest, string tag, string name, bool? required)
        {
            foreach (XmlElement existing in manifest.GetElementsByTagName(tag))
            {
                if (existing.GetAttribute("name", k_AndroidNamespace) == name)
                    return;
            }
            var element = document.CreateElement(tag);
            element.SetAttribute("name", k_AndroidNamespace, name);
            if (required.HasValue)
                element.SetAttribute("required", k_AndroidNamespace, required.Value ? "true" : "false");
            manifest.PrependChild(element);
        }
    }
}
