using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace CardboardXR.Demos.Workshop
{
    [Serializable]
    public class PluginInfo
    {
        public string id;
        public string name;
        public string url;
        public bool enabled = true;
    }

    // Installed plugins: Lua files plus a list, on the device.
    public sealed class PluginStore
    {
        public const int k_MaxBytes = 256 * 1024;
        public const string k_CodeUrl = "https://aldebaran.ink/api/plugins/";
        const string k_Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
        const string k_ListFile = "plugins.json";

        [Serializable]
        class PluginList
        {
            public List<PluginInfo> plugins = new List<PluginInfo>();
        }

        string m_Folder;
        PluginList m_List = new PluginList();

        public PluginStore(string folder = null)
        {
            m_Folder = folder;
        }

        public IReadOnlyList<PluginInfo> Plugins => m_List.plugins;

        // Looked up late: Unity forbids it during construction.
        string Folder => m_Folder ??= Path.Combine(Application.persistentDataPath, "Plugins");

        public void Load()
        {
            var path = Path.Combine(Folder, k_ListFile);
            m_List = File.Exists(path) ? JsonUtility.FromJson<PluginList>(File.ReadAllText(path)) ?? new PluginList() : new PluginList();
            m_List.plugins.RemoveAll(p => p == null || string.IsNullOrEmpty(p.id) || !File.Exists(CodePath(p.id)));
        }

        public void Save()
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Folder, k_ListFile), JsonUtility.ToJson(m_List, true));
        }

        public string ReadCode(PluginInfo info) => File.ReadAllText(CodePath(info.id));

        // Same URL replaces the old copy, so reinstalling updates.
        public PluginInfo Add(string url, string name, string code)
        {
            var info = m_List.plugins.Find(p => p.url == url);
            if (info == null)
            {
                info = new PluginInfo { id = IdFor(url), url = url };
                m_List.plugins.Add(info);
            }
            info.name = name;
            info.enabled = true;
            Directory.CreateDirectory(Folder);
            File.WriteAllText(CodePath(info.id), code);
            Save();
            return info;
        }

        public void Remove(PluginInfo info)
        {
            m_List.plugins.Remove(info);
            var path = CodePath(info.id);
            if (File.Exists(path))
                File.Delete(path);
            Save();
        }

        string CodePath(string id) => Path.Combine(Folder, id + ".lua");

        // File name plus a hash, safe for paths.
        public static string IdFor(string url)
        {
            var file = Path.GetFileNameWithoutExtension(new Uri(url).AbsolutePath);
            var safe = new StringBuilder();
            foreach (var c in file)
                safe.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
            if (safe.Length == 0)
                safe.Append("plugin");
            if (safe.Length > 40)
                safe.Length = 40;
            var hash = 17;
            foreach (var c in url)
                hash = hash * 31 + c;
            return $"{safe}-{hash & 0xffffff:x6}";
        }

        // A link, or a share code like "K7Q-F9X", to a download URL.
        public static string Resolve(string input)
        {
            input = input?.Trim() ?? "";
            if (IsValidUrl(input))
                return input;
            var code = NormalizeCode(input);
            return code == null ? null : k_CodeUrl + code;
        }

        // Crockford rules: case-insensitive, O→0, I/L→1, dashes ignored.
        public static string NormalizeCode(string input)
        {
            var code = new StringBuilder();
            foreach (var raw in input ?? "")
            {
                if (raw == '-' || raw == ' ')
                    continue;
                var c = char.ToUpperInvariant(raw);
                c = c == 'O' ? '0' : c == 'I' || c == 'L' ? '1' : c;
                if (k_Alphabet.IndexOf(c) < 0)
                    return null;
                code.Append(c);
            }
            return code.Length >= 4 && code.Length <= 12 ? code.ToString() : null;
        }

        public static bool IsValidUrl(string url) =>
            Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

        // Calls done(code, null) or done(null, error).
        public static IEnumerator Download(string url, Action<string, string> done)
        {
            if (!IsValidUrl(url))
            {
                done(null, "Needs a plugin code or an https:// link");
                yield break;
            }
            using (var request = UnityWebRequest.Get(url.Trim()))
            {
                request.timeout = 20;
                yield return request.SendWebRequest();
                if (request.responseCode == 404)
                    done(null, "No plugin found for that code or link");
                else if (request.result != UnityWebRequest.Result.Success)
                    done(null, $"Download failed: {request.error}");
                else if (request.downloadHandler.data.Length > k_MaxBytes)
                    done(null, "Plugin is too big (256 KB max)");
                else
                    done(request.downloadHandler.text, null);
            }
        }
    }
}
