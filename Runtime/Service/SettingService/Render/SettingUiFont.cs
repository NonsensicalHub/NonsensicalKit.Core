using System.Collections.Generic;
using UnityEngine;
#if UNITY_EDITOR && UNITY_2021_2_OR_NEWER
using System.Reflection;
#endif
#if UNITY_2021_2_OR_NEWER
using UnityEngine.TextCore.LowLevel;
using UnityEngine.TextCore.Text;
using UnityEngine.UIElements;
#endif

namespace NonsensicalKit.Setting
{
    /// <summary>
        /// 打包后的默认字体没有汉字。面板使用 Resources 里的中文字体，缺字再找示例里的思源黑体。
        /// </summary>
    static class SettingUiFont
    {
        const string ResourcePath = "UIToolkit/SettingPanelFont";
        const string SourceHanResource = "Fonts/SourceHanSansSC-Normal-2";

        static Font _font;
        static bool _tried;

        public static Font Font
        {
            get
            {
                if (!_tried)
                {
                    _tried = true;
                    _font = Resources.Load<Font>(ResourcePath);
                }

                return _font;
            }
        }

#if UNITY_2021_2_OR_NEWER
        static PanelTextSettings _textSettings;

        public static void Apply(PanelSettings panel)
        {
            if (panel == null)
            {
                return;
            }

            PanelTextSettings settings = TextSettings();
            if (settings != null)
            {
                panel.textSettings = settings;
            }
        }

        static PanelTextSettings TextSettings()
        {
            if (_textSettings != null)
            {
                return _textSettings;
            }

            FontAsset main = CreateDynamic(Font);
            if (main == null)
            {
                return null;
            }

            FontAsset sourceHan = CreateDynamic(LoadSourceHan());
            if (sourceHan != null && main.fallbackFontAssetTable != null)
            {
                main.fallbackFontAssetTable.Add(sourceHan);
            }

            _textSettings = ScriptableObject.CreateInstance<PanelTextSettings>();
            _textSettings.hideFlags = HideFlags.HideAndDontSave;
            _textSettings.defaultFontAsset = main;
            List<FontAsset> fallbacks = new List<FontAsset>();
            fallbacks.Add(main);
            if (sourceHan != null)
            {
                fallbacks.Add(sourceHan);
            }

            _textSettings.fallbackFontAssets = fallbacks;
            return _textSettings;
        }

        static FontAsset CreateDynamic(Font font)
        {
            if (font == null)
            {
                return null;
            }

            FontAsset asset = FontAsset.CreateFontAsset(
                font,
                48,
                5,
                UnityEngine.TextCore.LowLevel.GlyphRenderMode.SDFAA,
                1024,
                1024,
                AtlasPopulationMode.Dynamic,
                true);
            if (asset != null)
            {
                asset.hideFlags = HideFlags.HideAndDontSave;
                // 材质和图集默认会被 Resources.UnloadUnusedAssets 卸掉，
                // 字体对象还在，下次域重载 OnValidate 就会报 m_Material 丢失。
                MarkRuntimeOwned(asset);
            }

            return asset;
        }

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
        static void RegisterRuntimeFontCleanup()
        {
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= ReleaseRuntimeFontsForDomainReload;
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += ReleaseRuntimeFontsForDomainReload;
            UnityEditor.EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            UnityEditor.EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        static void OnPlayModeStateChanged(UnityEditor.PlayModeStateChange state)
        {
            if (state == UnityEditor.PlayModeStateChange.ExitingEditMode
                || state == UnityEditor.PlayModeStateChange.ExitingPlayMode)
            {
                ReleaseRuntimeFontsForDomainReload();
            }
        }

        /// <summary>
        /// 域重载会先销毁动态材质，再对仍被引用的 FontAsset 调 OnValidate。
        /// 重载前断开引用并销毁这些运行时对象，避免 MissingReferenceException。
        /// </summary>
        static void ReleaseRuntimeFontsForDomainReload()
        {
            _textSettings = null;

            PanelSettings[] panels = Resources.FindObjectsOfTypeAll<PanelSettings>();
            for (int i = 0; i < panels.Length; i++)
            {
                PanelSettings panel = panels[i];
                if (!IsRuntimeOwned(panel))
                {
                    continue;
                }

                PanelTextSettings settings = panel.textSettings;
                if (settings != null && IsRuntimeOwned(settings))
                {
                    panel.textSettings = null;
                }
            }

            PanelTextSettings[] textSettings = Resources.FindObjectsOfTypeAll<PanelTextSettings>();
            for (int i = 0; i < textSettings.Length; i++)
            {
                if (IsRuntimeOwned(textSettings[i]))
                {
                    Object.DestroyImmediate(textSettings[i]);
                }
            }

            FontAsset[] fonts = Resources.FindObjectsOfTypeAll<FontAsset>();
            for (int i = 0; i < fonts.Length; i++)
            {
                FontAsset asset = fonts[i];
                if (!IsRuntimeOwned(asset))
                {
                    continue;
                }

                ClearDestroyedMaterial(asset);
                Object.DestroyImmediate(asset);
            }
        }

        static bool IsRuntimeOwned(Object obj)
        {
            if (obj == null)
            {
                return false;
            }

            if ((obj.hideFlags & HideFlags.DontSave) == 0)
            {
                return false;
            }

            return !UnityEditor.AssetDatabase.Contains(obj);
        }

        static void ClearDestroyedMaterial(FontAsset asset)
        {
            FieldInfo field = typeof(FontAsset).GetField(
                "m_Material",
                BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null)
            {
                return;
            }

            Material material = field.GetValue(asset) as Material;
            if (material == null)
            {
                field.SetValue(asset, null);
            }
        }
#endif

        static void MarkRuntimeOwned(FontAsset asset)
        {
            Material material = asset.material;
            if (material != null)
            {
                material.hideFlags = HideFlags.HideAndDontSave;
            }

            Texture2D[] atlases = asset.atlasTextures;
            if (atlases == null)
            {
                return;
            }

            for (int i = 0; i < atlases.Length; i++)
            {
                if (atlases[i] != null)
                {
                    atlases[i].hideFlags = HideFlags.HideAndDontSave;
                }
            }
        }

        static Font LoadSourceHan()
        {
            return Resources.Load<Font>(SourceHanResource);
        }
#endif
    }
}
