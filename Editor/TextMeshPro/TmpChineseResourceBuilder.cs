using System;
using UnityEditor;
using UnityEngine;

namespace NonsensicalKit.Core.Editor.Tools
{
    /// <summary>
    /// 生成项目用的中文 TMP 配置。
    /// 默认字体保持 Dynamic，一张图集大约放五百个字，装满后交给 Fallback。
    /// Fallback 也是 Dynamic，可以继续加图集，打包时清空。
    /// 已有引用仍指向 Essential Resources 的那两份字体时，就地重建，GUID 不变。
    /// </summary>
    public partial class TmpChineseResourceBuilder : EditorWindow
    {
        private const string SettingsPath = "Assets/TextMesh Pro/Resources/TMP Settings.asset";
        private const string LeadingPath = "Assets/TextMesh Pro/Resources/LineBreaking Leading Characters.txt";
        private const string FollowingPath = "Assets/TextMesh Pro/Resources/LineBreaking Following Characters.txt";
        private const string ShaderFolder = "Assets/TextMesh Pro/Shaders";
        private const string MobileSdfShaderPath = "Assets/TextMesh Pro/Shaders/TMP_SDF-Mobile.shader";
        private const string FontMaterialsFolder = "Assets/TextMesh Pro/Resources/Fonts & Materials";
        private const string LegacyFontAssetPath = "Assets/TextMesh Pro/Resources/Fonts & Materials/LiberationSans SDF.asset";
        private const string LegacyFallbackAssetPath = "Assets/TextMesh Pro/Resources/Fonts & Materials/LiberationSans SDF - Fallback.asset";
        private const string EssentialPackageName = "TMP Essential Resources";
        private const string PendingKey = "NonsensicalKit.TmpChinese.Pending";
        private const string MobileSdfShaderName = "TextMeshPro/Mobile/Distance Field";
        private const string UrpMarker = "// NonsensicalKit.TmpUrp";

        private const string PrefSourceFont = "NonsensicalKit.TmpChinese.SourceFont";
        private const int PrimaryAtlasSize = 2048;
        private const int PrimaryPointSize = 80;
        private const int PrimaryPadding = 8;
        private const int FallbackAtlasSize = 4096;
        private const int FallbackPointSize = 32;
        private const int FallbackPadding = 4;

        // 不能出现在行尾。不含空格，普通英文仍按空格换行。
        private const string LeadingCharacters = "([\uFF5B\u3014\u3008\u300A\u300C\u300E\u3010\u3018\u3016\u301D\u2018\u201C\uFF5F\u00AB$\u2014\u2026\u2025\u3033\u3034\u3035\u005C\uFF3B\uFF08{\u00A3\u00A5\u0022\u3005\u3007\uFF04\uFFE5\uFFE6";

        // 不能出现在行首。覆盖写入 TMP 的换行表，不再在官方文件后面追加。
        private const string FollowingCharacters = ")]\uFF5D\u3015\u3009\u300B\u300D\u300F\u3011\u3019\u3017\u301F\u2019\u201D\uFF60\u00BB\u30FD\u30FE\u30FC\u30A1\u30A3\u30A5\u30A7\u30A9\u30C3\u30E3\u30E5\u30E7\u30EE\u30F5\u30F6\u3041\u3043\u3045\u3047\u3049\u3063\u3083\u3085\u3087\u308E\u3095\u3096\u31F0\u31F1\u31F2\u31F3\u31F4\u31F5\u31F6\u31F7\u31F8\u31F9\u31FA\u31FB\u31FC\u31FD\u31FE\u31FF\u3005\u303B\u2010\u30A0\u2013\u301C?!\u203C\u2047\u2048\u2049\u30FB\u3001%,.:;\u3002\uFF01\uFF1F\uFF3D\uFF09\uFF1A\uFF1B\uFF1D}\u00A2\u00B0\u0022\u2020\u2021\u2103\u3006\uFF05\uFF0C\uFF0E";

        private static readonly string[] SdfShaderFileNames =
        {
            "TMP_SDF.shader",
            "TMP_SDF-Mobile.shader",
            "TMP_SDF Overlay.shader",
            "TMP_SDF-Mobile Overlay.shader",
            "TMP_SDF-Mobile Masking.shader",
            "TMP_SDF SSD.shader",
            "TMP_SDF-Mobile SSD.shader"
        };

        private Font _sourceFont;

        [Serializable]
        private class PendingRequest
        {
            public string sourceFontPath;
        }

        [MenuItem("Tools/NonsensicalKit/TMP 中文配置重建")]
        public static void Open()
        {
            var window = GetWindow<TmpChineseResourceBuilder>("TMP 中文配置");
            window.minSize = new Vector2(360, 72);
        }

        private void OnEnable()
        {
            _sourceFont = LoadPref<Font>(PrefSourceFont);
            if (_sourceFont == null && Selection.activeObject is Font font)
                _sourceFont = font;
        }

        private void OnDisable()
        {
            SavePrefs();
        }

        private void OnGUI()
        {
            _sourceFont = (Font)EditorGUILayout.ObjectField("源字体", _sourceFont, typeof(Font), false);

            var waiting = HasPendingImport() && !EssentialsReady();
            if (waiting)
                EditorGUILayout.HelpBox("正在导入 TMP Essential Resources…", MessageType.Warning);

            if (Event.current.type == EventType.Layout && waiting)
                Repaint();

            using (new EditorGUI.DisabledScope(waiting || _sourceFont == null))
            {
                if (GUILayout.Button("生成"))
                    StartGenerate();
            }

            if (waiting && GUILayout.Button("取消"))
                ClearPendingImport();
        }

        private PendingRequest BuildRequest()
        {
            return new PendingRequest
            {
                sourceFontPath = AssetDatabase.GetAssetPath(_sourceFont)
            };
        }

        private void StartGenerate()
        {
            SavePrefs();
            var request = BuildRequest();
            if (!ValidateRequest(request, out var error))
            {
                EditorUtility.DisplayDialog("TMP 中文配置", error, "确定");
                return;
            }

            if (!EssentialsReady())
            {
                BeginEssentialImport(request);
                return;
            }

            Generate(request);
        }

        private void SavePrefs()
        {
            SavePref(PrefSourceFont, _sourceFont);
        }

        private static void SavePref(string key, UnityEngine.Object asset)
        {
            var path = asset == null ? string.Empty : AssetDatabase.GetAssetPath(asset);
            var guid = string.IsNullOrEmpty(path) ? string.Empty : AssetDatabase.AssetPathToGUID(path);
            EditorPrefs.SetString(key, guid ?? string.Empty);
        }

        private static T LoadPref<T>(string key) where T : UnityEngine.Object
        {
            var guid = EditorPrefs.GetString(key, string.Empty);
            if (string.IsNullOrEmpty(guid))
                return null;

            return AssetDatabase.LoadAssetAtPath<T>(AssetDatabase.GUIDToAssetPath(guid));
        }
    }
}
