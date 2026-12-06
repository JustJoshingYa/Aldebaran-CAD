using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.SceneManagement;

namespace CardboardXR.Telemetry
{
    // Sends device readings to aldebaran.ink, one session per launch.
    public sealed class TelemetryClient : MonoBehaviour
    {
        const string k_BaseUrl = "https://aldebaran.ink/api";
        const string k_Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
        const float k_UploadSeconds = 30f;
        const float k_SampleSeconds = 5f;
        const float k_MaxBackoffSeconds = 300f;
        const int k_MaxBatch = 1000;
        const int k_MaxQueued = 20000;
        const int k_MaxMessage = 500;
        public const int k_MaxModelBytes = 26214400;

        static TelemetryClient s_Instance;

        // Shown to the user, e.g. "K7QF-9XM2-PR4D"; null until registered.
        public static string Display { get; private set; }

        // The raw code, for links; null until registered.
        public static string Code => s_Instance != null && s_Instance.m_Ready ? s_Instance.m_Code : null;

        // The server refused model uploads (409): session over.
        public static bool SessionEnded => s_Instance != null && s_Instance.m_Ended;

        public static bool CanUploadModel => s_Instance != null && s_Instance.m_Ready && !s_Instance.m_Ended && !s_Instance.m_Rejected;

        public enum ModelResult { Uploaded, BadFile, KeyRejected, Ended, TooLarge, RateLimited, Failed }

        readonly List<string> m_Points = new List<string>();
        string m_Code;
        string m_WriteKey;
        bool m_Ready;
        bool m_Uploading;
        bool m_Rejected;
        bool m_Ended;
        float m_NextUpload;
        float m_NextSample;
        float m_Backoff;
        int m_Frames;
        float m_SampleStart;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Boot()
        {
            if (Application.isBatchMode || s_Instance != null)
                return;
            var go = new GameObject("Telemetry");
            DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideInHierarchy;
            go.AddComponent<TelemetryClient>();
        }

        public static void Record(string metric, float value) => s_Instance?.Add(metric, value, null);

        public static void Event(string type, string detail = null)
        {
            var data = detail == null
                ? $"{{\"type\":{Json(type)}}}"
                : $"{{\"type\":{Json(type)},\"detail\":{Json(detail)}}}";
            s_Instance?.Add("event", null, data);
        }

        void Awake()
        {
            s_Instance = this;
            m_WriteKey = Hex(RandomBytes(32));
            Application.logMessageReceived += OnLog;
            SceneManager.sceneLoaded += OnSceneLoaded;
            m_SampleStart = Time.unscaledTime;
            m_NextSample = m_SampleStart + k_SampleSeconds;
            m_NextUpload = m_SampleStart + k_UploadSeconds;
            Event("app_open");
            StartCoroutine(StartSession());
        }

        void OnDestroy()
        {
            Application.logMessageReceived -= OnLog;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            if (s_Instance == this)
                s_Instance = null;
        }

        void Update()
        {
            m_Frames++;
            var now = Time.unscaledTime;
            if (now >= m_NextSample)
                Sample(now);
            if (now >= m_NextUpload)
                TryUpload();
        }

        void OnApplicationPause(bool paused)
        {
            Event(paused ? "pause" : "resume");
            if (paused)
                TryUpload();
        }

        void OnApplicationQuit()
        {
            Event("app_quit");
            TryUpload();
            EndSession();
        }

        // Best effort: fired without waiting on the reply.
        void EndSession()
        {
            if (!m_Ready || m_Ended)
                return;
            m_Ended = true;
            var request = new UnityWebRequest($"{k_BaseUrl}/sessions/{m_Code}/end", UnityWebRequest.kHttpVerbPOST)
            {
                downloadHandler = new DownloadHandlerBuffer(),
                timeout = 5,
                disposeDownloadHandlerOnDispose = true,
            };
            request.SetRequestHeader("Authorization", "Bearer " + m_WriteKey);
            request.SendWebRequest().completed += _ => request.Dispose();
        }

        // Sends a binary STL; done gets the result and a message.
        public static bool UploadModel(byte[] stl, Action<float> progress, Action<ModelResult, string> done)
        {
            if (!CanUploadModel || stl == null)
                return false;
            s_Instance.StartCoroutine(s_Instance.PutModel(stl, progress, done));
            return true;
        }

        IEnumerator PutModel(byte[] stl, Action<float> progress, Action<ModelResult, string> done)
        {
            if (stl.Length > k_MaxModelBytes)
            {
                done?.Invoke(ModelResult.TooLarge, "The model is too large to upload (25 MB max).");
                yield break;
            }
            using (var request = new UnityWebRequest($"{k_BaseUrl}/sessions/{m_Code}/model", UnityWebRequest.kHttpVerbPUT)
            {
                uploadHandler = new UploadHandlerRaw(stl) { contentType = "application/octet-stream" },
                downloadHandler = new DownloadHandlerBuffer(),
                timeout = 120,
            })
            {
                request.SetRequestHeader("Content-Type", "application/octet-stream");
                request.SetRequestHeader("Authorization", "Bearer " + m_WriteKey);
                var operation = request.SendWebRequest();
                while (!operation.isDone)
                {
                    progress?.Invoke(request.uploadProgress);
                    yield return null;
                }
                var status = request.responseCode;
                var body = request.downloadHandler?.text;
                switch (status)
                {
                    case 200:
                        var triangles = ReadNumber(body, "triangles");
                        done?.Invoke(ModelResult.Uploaded, triangles.HasValue ? $"{triangles.Value:N0} triangles" : "");
                        break;
                    case 400:
                        done?.Invoke(ModelResult.BadFile, ReadError(body) ?? "The server says the file isn't a valid binary STL.");
                        break;
                    case 401:
                    case 403:
                        m_Rejected = true;
                        done?.Invoke(ModelResult.KeyRejected, "The server didn't accept this session's key.");
                        break;
                    case 409:
                        m_Ended = true;
                        done?.Invoke(ModelResult.Ended, "This session has ended, so models can't be uploaded to it.");
                        break;
                    case 413:
                        done?.Invoke(ModelResult.TooLarge, "The model is too large to upload (25 MB max).");
                        break;
                    case 415:
                        done?.Invoke(ModelResult.BadFile, "The server refused the file type.");
                        break;
                    case 429:
                        done?.Invoke(ModelResult.RateLimited, "Too many uploads: wait a minute, then Retry.");
                        break;
                    default:
                        done?.Invoke(ModelResult.Failed, status >= 500
                            ? $"The server had a problem ({status})."
                            : $"Couldn't reach the server: {request.error}");
                        break;
                }
            }
        }

        static long? ReadNumber(string json, string key)
        {
            var match = Regex.Match(json ?? "", "\"" + key + "\"\\s*:\\s*(\\d+)");
            return match.Success && long.TryParse(match.Groups[1].Value, out var n) ? n : (long?)null;
        }

        static string ReadError(string json)
        {
            var match = Regex.Match(json ?? "", "\"error\"\\s*:\\s*\"([^\"]+)\"");
            return match.Success ? match.Groups[1].Value : null;
        }

        void Sample(float now)
        {
            var elapsed = now - m_SampleStart;
            if (elapsed > 0f)
                Add("fps", m_Frames / elapsed, null);
            var battery = SystemInfo.batteryLevel;
            if (battery >= 0f)
                Add("battery_pct", battery * 100f, null);
            Add("memory_mb", UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong() / (1024f * 1024f), null);
            m_Frames = 0;
            m_SampleStart = now;
            m_NextSample = now + k_SampleSeconds;
        }

        void OnLog(string message, string stack, LogType type)
        {
            if (type != LogType.Error && type != LogType.Exception && type != LogType.Assert)
                return;
            if (message.Length > k_MaxMessage)
                message = message.Substring(0, k_MaxMessage);
            Event(type == LogType.Exception ? "exception" : "error", message);
        }

        void OnSceneLoaded(Scene scene, LoadSceneMode mode) => Event("scene_load", scene.name);

        void Add(string metric, float? value, string dataJson)
        {
            var time = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
            var number = value.HasValue && !float.IsNaN(value.Value) && !float.IsInfinity(value.Value)
                ? value.Value.ToString("R", CultureInfo.InvariantCulture)
                : "null";
            var point = $"{{\"time\":\"{time}\",\"metric\":{Json(metric)},\"value\":{number}";
            point += dataJson == null ? "}" : $",\"data\":{dataJson}}}";
            m_Points.Add(point);
            // Drops the oldest when offline too long.
            if (m_Points.Count > k_MaxQueued)
                m_Points.RemoveRange(0, m_Points.Count - k_MaxQueued);
        }

        IEnumerator StartSession()
        {
            var delay = 2f;
            while (true)
            {
                m_Code = NewCode();
                var body = $"{{\"code\":\"{m_Code}\",\"writeKey\":\"{m_WriteKey}\",\"device\":{DeviceJson()}}}";
                using (var request = Post($"{k_BaseUrl}/sessions", body, false))
                {
                    yield return request.SendWebRequest();
                    var status = request.responseCode;
                    if (status == 201)
                    {
                        Display = ReadDisplay(request.downloadHandler.text) ?? Format(m_Code);
                        m_Ready = true;
                        Debug.Log($"[Telemetry] Session {Display}");
                        m_NextUpload = Time.unscaledTime + 1f;
                        yield break;
                    }
                    if (status == 409)
                        continue;
                    if (status == 400)
                    {
                        Debug.LogWarning("[Telemetry] Server rejected the session request");
                        yield break;
                    }
                }
                yield return new WaitForSecondsRealtime(delay);
                delay = Mathf.Min(delay * 2f, k_MaxBackoffSeconds);
            }
        }

        void TryUpload()
        {
            m_NextUpload = Time.unscaledTime + k_UploadSeconds;
            if (!m_Ready || m_Uploading || m_Rejected || m_Points.Count == 0)
                return;
            StartCoroutine(Upload());
        }

        IEnumerator Upload()
        {
            m_Uploading = true;
            var count = Mathf.Min(m_Points.Count, k_MaxBatch);
            var body = "{\"points\":[" + string.Join(",", m_Points.GetRange(0, count)) + "]}";
            using (var request = Post($"{k_BaseUrl}/sessions/{m_Code}/telemetry", body, true))
            {
                yield return request.SendWebRequest();
                var status = request.responseCode;
                if (status == 202)
                {
                    m_Points.RemoveRange(0, count);
                    m_Backoff = 0f;
                    if (m_Points.Count > 0)
                        m_NextUpload = Time.unscaledTime + 1f;
                }
                else if (status == 401 || status == 403)
                {
                    m_Rejected = true;
                    Debug.LogWarning($"[Telemetry] Upload refused ({status}), stopping");
                }
                else if (status == 400)
                {
                    m_Points.RemoveRange(0, count);
                    Debug.LogWarning("[Telemetry] Dropped a malformed batch");
                }
                else
                {
                    // 429 or offline: keep points, wait longer.
                    m_Backoff = Mathf.Clamp(m_Backoff * 2f, 5f, k_MaxBackoffSeconds);
                    m_NextUpload = Time.unscaledTime + m_Backoff;
                }
            }
            m_Uploading = false;
        }

        UnityWebRequest Post(string url, string json, bool authorize)
        {
            var request = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST)
            {
                uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json)),
                downloadHandler = new DownloadHandlerBuffer(),
                timeout = 20,
            };
            request.SetRequestHeader("Content-Type", "application/json");
            if (authorize)
                request.SetRequestHeader("Authorization", "Bearer " + m_WriteKey);
            return request;
        }

        static string DeviceJson() =>
            $"{{\"model\":{Json(SystemInfo.deviceModel)},\"os\":{Json(SystemInfo.operatingSystem)}," +
            $"\"app\":{Json(Application.version)},\"platform\":{Json(Application.platform.ToString())}}}";

        static string ReadDisplay(string json)
        {
            var match = Regex.Match(json ?? "", "\"display\"\\s*:\\s*\"([^\"]+)\"");
            return match.Success ? match.Groups[1].Value : null;
        }

        public static string Format(string code)
        {
            var parts = new List<string>();
            for (var i = 0; i < code.Length; i += 4)
                parts.Add(code.Substring(i, Math.Min(4, code.Length - i)));
            return string.Join("-", parts);
        }

        public static string NewCode()
        {
            var bytes = RandomBytes(12);
            var chars = new char[12];
            for (var i = 0; i < chars.Length; i++)
                chars[i] = k_Alphabet[bytes[i] & 31];
            return new string(chars);
        }

        static byte[] RandomBytes(int count)
        {
            var bytes = new byte[count];
            using (var rng = RandomNumberGenerator.Create())
                rng.GetBytes(bytes);
            return bytes;
        }

        static string Hex(byte[] bytes)
        {
            var text = new StringBuilder(bytes.Length * 2);
            foreach (var b in bytes)
                text.Append(b.ToString("x2"));
            return text.ToString();
        }

        public static string Json(string value)
        {
            if (value == null)
                return "null";
            var text = new StringBuilder(value.Length + 2).Append('"');
            foreach (var c in value)
            {
                switch (c)
                {
                    case '"': text.Append("\\\""); break;
                    case '\\': text.Append("\\\\"); break;
                    case '\n': text.Append("\\n"); break;
                    case '\r': text.Append("\\r"); break;
                    case '\t': text.Append("\\t"); break;
                    default:
                        if (c < ' ')
                            text.Append("\\u").Append(((int)c).ToString("x4"));
                        else
                            text.Append(c);
                        break;
                }
            }
            return text.Append('"').ToString();
        }
    }
}
