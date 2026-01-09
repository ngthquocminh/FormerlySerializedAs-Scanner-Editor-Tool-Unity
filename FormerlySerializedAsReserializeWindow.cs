using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Serialization;

namespace UnityUtils
{
    /// <summary>
    /// Scans prefabs/scenes for legacy serialized field names that rely on [FormerlySerializedAs].
    /// After a reserialize pass reports should go to 0, at which point removing the attributes is safe.
    /// </summary>
    public class FormerlySerializedAsReserializeWindow : EditorWindow
    {
        [Serializable]
        private struct Rename
        {
            public string TypeFullName;
            public string NewFieldName;
            public string OldFieldName;
        }

        [Serializable]
        private class Hit
        {
            public string AssetPath;
            public string OldFieldName;
            public string NewFieldName;
            public string DeclaringType;
            public int Line;
            public UnityEngine.Object Asset;

            public string Summary => $"{Path.GetFileName(AssetPath)}  ->  '{OldFieldName}' → '{NewFieldName}'";
            public string Details => $"{AssetPath}\nType: {DeclaringType}\nLine: {Line}";
        }

        private Vector2 _scroll;
        private bool _includeScriptableObjects;
        private bool _onlyMainFolder = true;
        private string _folderPrefix = "Assets/_Main";

        private bool _isScanning;
        private readonly List<Hit> _hits = new List<Hit>();
        private List<Rename> _renamesCache;

        [MenuItem("Tools/Serialization/FormerlySerializedAs Scanner")]
        public static void ShowWindow()
        {
            var w = GetWindow<FormerlySerializedAsReserializeWindow>(false, "FormerlySerializedAs Scanner", true);
            w.minSize = new Vector2(700, 350);
        }

        private void OnGUI()
        {
            GUILayout.Space(6);

            using (new EditorGUILayout.VerticalScope("box"))
            {
                EditorGUILayout.LabelField("Scope", EditorStyles.boldLabel);

                _includeScriptableObjects = EditorGUILayout.ToggleLeft("Include ScriptableObjects (.asset)", _includeScriptableObjects);

                _onlyMainFolder = EditorGUILayout.ToggleLeft("Limit to folder prefix", _onlyMainFolder);
                using (new EditorGUI.DisabledScope(!_onlyMainFolder))
                {
                    _folderPrefix = EditorGUILayout.TextField("Folder", _folderPrefix);
                }

                EditorGUILayout.HelpBox(
                    "This scans YAML text files for legacy serialized keys (old field names). " +
                    "It only works reliably when ProjectSettings/Editor/Asset Serialization is set to Force Text.",
                    MessageType.Info);
            }

            GUILayout.Space(6);
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Scan Prefabs")) ScanPrefabs();
            if (GUILayout.Button("Scan Scenes")) ScanScenes();
            if (GUILayout.Button("Scan Everything")) ScanEverything();
            if (GUILayout.Button("Force Reserialize (flagged assets)")) ForceReserializeFlagged();
            if (GUILayout.Button("Clear")) _hits.Clear();
            EditorGUILayout.EndHorizontal();

            GUILayout.Space(6);
            EditorGUILayout.LabelField($"Hits: {_hits.Count}", EditorStyles.boldLabel);

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            for (int i = 0; i < _hits.Count; i++)
            {
                var h = _hits[i];
                using (new EditorGUILayout.VerticalScope("box"))
                {
                    EditorGUILayout.LabelField(h.Summary, EditorStyles.label);
                    EditorGUILayout.LabelField(h.Details, EditorStyles.miniLabel);

                    using (new EditorGUILayout.HorizontalScope())
                    {
                        if (GUILayout.Button("Ping"))
                        {
                            if (h.Asset == null && !string.IsNullOrEmpty(h.AssetPath))
                                h.Asset = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(h.AssetPath);

                            if (h.Asset != null)
                            {
                                EditorGUIUtility.PingObject(h.Asset);
                                Selection.activeObject = h.Asset;
                            }
                        }

                        if (GUILayout.Button("Select"))
                        {
                            if (h.Asset == null && !string.IsNullOrEmpty(h.AssetPath))
                                h.Asset = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(h.AssetPath);
                            if (h.Asset != null) Selection.activeObject = h.Asset;
                        }

                        if (h.AssetPath != null && h.AssetPath.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
                        {
                            if (GUILayout.Button("Open Scene"))
                                EditorSceneManager.OpenScene(h.AssetPath, OpenSceneMode.Single);
                        }
                    }
                }
            }
            EditorGUILayout.EndScrollView();
        }

        private void ScanEverything()
        {
            _hits.Clear();
            ScanPrefabs();
            ScanScenes();
            if (_includeScriptableObjects) ScanScriptableObjects();
            Repaint();
        }

        private void ScanPrefabs()
        {
            ScanAssets(findFilter: "t:Prefab", title: "Scanning Prefabs");
        }

        private void ScanScenes()
        {
            // Scenes are assets too; the YAML approach works without loading scenes.
            ScanAssets(findFilter: "t:Scene", title: "Scanning Scenes");
        }

        private void ScanScriptableObjects()
        {
            ScanAssets(findFilter: "t:ScriptableObject", title: "Scanning ScriptableObjects");
        }

        private void ForceReserializeFlagged()
        {
            if (_hits.Count == 0) return;

            var paths = _hits.Select(h => h.AssetPath)
                .Where(p => !string.IsNullOrEmpty(p))
                .Distinct()
                .ToArray();

            if (paths.Length == 0) return;

            try
            {
                AssetDatabase.StartAssetEditing();
                // Unity reserializes and writes with current field names.
                AssetDatabase.ForceReserializeAssets(paths, ForceReserializeAssetsOptions.ReserializeAssets);
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();
            }

            // Re-scan for quick feedback.
            ScanEverything();
        }

        private void ScanAssets(string findFilter, string title)
        {
            if (_isScanning) return;
            try
            {
                _isScanning = true;

                var renames = GetRenames();
                if (renames.Count == 0)
                {
                    EditorUtility.DisplayDialog("FormerlySerializedAs Scanner", "No [FormerlySerializedAs] fields found in loaded assemblies.", "OK");
                    return;
                }

                var guids = AssetDatabase.FindAssets(findFilter);
                var total = guids.Length;

                for (int i = 0; i < total; i++)
                {
                    var path = AssetDatabase.GUIDToAssetPath(guids[i]);
                    if (string.IsNullOrEmpty(path)) continue;

                    if (_onlyMainFolder && !path.Replace('\\', '/').StartsWith(_folderPrefix.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase))
                        continue;

                    EditorUtility.DisplayProgressBar("FormerlySerializedAs Scanner", title, (float)i / Math.Max(1, total));

                    // Only YAML text assets can be searched this way.
                    // Prefabs and scenes are usually yaml. ScriptableObjects may be binary if serialization isn't forced.
                    if (!File.Exists(path)) continue;

                    string text;
                    try
                    {
                        text = File.ReadAllText(path);
                    }
                    catch
                    {
                        // unreadable asset (locked, binary, etc)
                        continue;
                    }

                    // Cheap quick reject.
                    if (text.IndexOf(":", StringComparison.Ordinal) < 0) continue;

                    foreach (var r in renames)
                    {
                        // YAML key match. We keep it conservative to reduce false positives.
                        // Example line: "  oldFieldName: "
                        var needle = "\n" + r.OldFieldName + ":";
                        var idx = text.IndexOf(needle, StringComparison.Ordinal);
                        if (idx < 0)
                        {
                            // Also check if the key is indented (prefab/scene YAML)
                            needle = "\n  " + r.OldFieldName + ":";
                            idx = text.IndexOf(needle, StringComparison.Ordinal);
                        }

                        if (idx >= 0)
                        {
                            var line = 1 + CountNewlines(text, idx);
                            _hits.Add(new Hit
                            {
                                AssetPath = path,
                                OldFieldName = r.OldFieldName,
                                NewFieldName = r.NewFieldName,
                                DeclaringType = r.TypeFullName,
                                Line = line,
                                Asset = null
                            });
                        }
                    }
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                _isScanning = false;
            }
        }

        private static int CountNewlines(string s, int upToIndex)
        {
            int count = 0;
            for (int i = 0; i < upToIndex && i < s.Length; i++)
                if (s[i] == '\n') count++;
            return count;
        }

        private List<Rename> GetRenames()
        {
            if (_renamesCache != null) return _renamesCache;

            var list = new List<Rename>(256);

            // We only have access to compiled assemblies in the Editor.
            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            foreach (var asm in assemblies)
            {
                // Skip dynamic/system assemblies for speed.
                var name = asm.GetName().Name;
                if (name.StartsWith("System", StringComparison.Ordinal) ||
                    name.StartsWith("mscorlib", StringComparison.Ordinal) ||
                    name.StartsWith("Unity", StringComparison.Ordinal))
                {
                    // NOTE: user scripts might still be in Assembly-CSharp, so we don't skip all Unity.
                    // We only skip Unity.* to avoid scanning large UnityEditor internals.
                    if (name.StartsWith("Unity.", StringComparison.Ordinal)) continue;
                }

                Type[] types;
                try
                {
                    types = asm.GetTypes();
                }
                catch (ReflectionTypeLoadException e)
                {
                    types = e.Types.Where(t => t != null).ToArray();
                }
                catch
                {
                    continue;
                }

                foreach (var t in types)
                {
                    if (t == null) continue;
                    if (t.IsAbstract) continue;

                    // Only types that Unity can serialize onto assets.
                    if (!typeof(UnityEngine.Object).IsAssignableFrom(t) && !typeof(MonoBehaviour).IsAssignableFrom(t))
                        continue;

                    var fields = t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    foreach (var f in fields)
                    {
                        var attrs = f.GetCustomAttributes(typeof(FormerlySerializedAsAttribute), inherit: true)
                            .Cast<FormerlySerializedAsAttribute>()
                            .ToArray();
                        if (attrs.Length == 0) continue;

                        foreach (var a in attrs)
                        {
                            if (string.IsNullOrWhiteSpace(a.oldName)) continue;
                            list.Add(new Rename
                            {
                                TypeFullName = t.FullName,
                                NewFieldName = f.Name,
                                OldFieldName = a.oldName
                            });
                        }
                    }
                }
            }

            // Deduplicate
            _renamesCache = list
                .GroupBy(r => (r.TypeFullName, r.NewFieldName, r.OldFieldName))
                .Select(g => g.First())
                .OrderBy(r => r.TypeFullName)
                .ThenBy(r => r.NewFieldName)
                .ThenBy(r => r.OldFieldName)
                .ToList();

            return _renamesCache;
        }
    }
}

