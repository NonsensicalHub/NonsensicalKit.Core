using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;

namespace NonsensicalKit.Core.Editor.Tools
{
    public partial class TmpChineseResourceBuilder
    {
        private struct FontSetup
        {
            public int AtlasWidth;
            public int AtlasHeight;
            public int PointSize;
            public int Padding;
            public bool ClearDynamicDataOnBuild;
            public bool MultiAtlas;
        }

        private static bool _finishScheduled;

        [InitializeOnLoadMethod]
        private static void ResumePendingImport()
        {
            if (!HasPendingImport())
                return;

            AssetDatabase.importPackageCompleted -= OnEssentialResourcesImported;
            AssetDatabase.importPackageCompleted += OnEssentialResourcesImported;
            EditorApplication.delayCall += TryCompletePendingImport;
        }

        private static bool HasPendingImport()
        {
            return !string.IsNullOrEmpty(SessionState.GetString(PendingKey, string.Empty));
        }

        private static void ClearPendingImport()
        {
            SessionState.EraseString(PendingKey);
            AssetDatabase.importPackageCompleted -= OnEssentialResourcesImported;
            _finishScheduled = false;
        }

        private static bool EssentialsReady()
        {
            return File.Exists(SettingsPath)
                && File.Exists(LeadingPath)
                && File.Exists(FollowingPath)
                && File.Exists(MobileSdfShaderPath);
        }

        private static bool ValidateRequest(PendingRequest request, out string error)
        {
            if (request == null || string.IsNullOrEmpty(request.sourceFontPath) || AssetDatabase.LoadAssetAtPath<Font>(request.sourceFontPath) == null)
            {
                error = "请指定源字体。";
                return false;
            }

            error = null;
            return true;
        }

        private static FontSetup PrimarySetup()
        {
            return new FontSetup
            {
                AtlasWidth = PrimaryAtlasSize,
                AtlasHeight = PrimaryAtlasSize,
                PointSize = PrimaryPointSize,
                Padding = PrimaryPadding,
                ClearDynamicDataOnBuild = false,
                MultiAtlas = false
            };
        }

        private static FontSetup FallbackSetup()
        {
            return new FontSetup
            {
                AtlasWidth = FallbackAtlasSize,
                AtlasHeight = FallbackAtlasSize,
                PointSize = FallbackPointSize,
                Padding = FallbackPadding,
                ClearDynamicDataOnBuild = true,
                MultiAtlas = true
            };
        }

        private static void BeginEssentialImport(PendingRequest request)
        {
            var packagePath = FindEssentialPackagePath();
            if (string.IsNullOrEmpty(packagePath))
            {
                EditorUtility.DisplayDialog("TMP 中文配置", "找不到当前 TextMesh Pro 包里的 TMP Essential Resources.unitypackage。", "确定");
                return;
            }

            SessionState.SetString(PendingKey, JsonUtility.ToJson(request));
            AssetDatabase.importPackageCompleted -= OnEssentialResourcesImported;
            AssetDatabase.importPackageCompleted += OnEssentialResourcesImported;
            AssetDatabase.ImportPackage(packagePath, false);
            EditorApplication.delayCall += TryCompletePendingImport;
        }

        private static void OnEssentialResourcesImported(string packageName)
        {
            if (!HasPendingImport())
                return;

            var matches = string.Equals(packageName, EssentialPackageName, StringComparison.OrdinalIgnoreCase)
                || packageName.IndexOf("Essential", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!matches && !EssentialsReady())
                return;

            TryCompletePendingImport();
        }

        private static void TryCompletePendingImport()
        {
            var json = SessionState.GetString(PendingKey, string.Empty);
            if (string.IsNullOrEmpty(json) || !EssentialsReady() || _finishScheduled)
                return;

            _finishScheduled = true;
            ClearPendingImport();
            var request = JsonUtility.FromJson<PendingRequest>(json);
            EditorApplication.delayCall += () =>
            {
                _finishScheduled = false;
                Generate(request);
            };
        }

        private static void Generate(PendingRequest request)
        {
            if (!ValidateRequest(request, out var error))
            {
                EditorUtility.DisplayDialog("TMP 中文配置", error, "确定");
                return;
            }

            try
            {
                EditorUtility.DisplayProgressBar("TMP 中文配置", "准备字体和着色器", 0.1f);
                var source = PrepareSourceFont(request.sourceFontPath);
                PatchSdfShaders();
                var shader = AssetDatabase.LoadAssetAtPath<Shader>(MobileSdfShaderPath);
                if (shader == null)
                    throw new InvalidOperationException("无法加载 " + MobileSdfShaderPath);

                EditorUtility.DisplayProgressBar("TMP 中文配置", "设置默认字体", 0.4f);
                var baseName = FontBaseName(source);
                var primaryName = baseName + " SDF";
                var fallbackName = baseName + " SDF - Fallback";
                var settings = AssetDatabase.LoadAssetAtPath<TMP_Settings>(SettingsPath);
                if (settings == null)
                    throw new InvalidOperationException("无法读取 " + SettingsPath);

                var primary = ResolveFontAsset(
                    primaryName,
                    LegacyFontAssetPath,
                    ReadDefaultFont(settings),
                    false,
                    source,
                    PrimarySetup());
                RebuildFont(primary, source, PrimarySetup(), shader);

                EditorUtility.DisplayProgressBar("TMP 中文配置", "准备 Fallback", 0.75f);
                var fallbackSetup = FallbackSetup();
                var fallback = ResolveFontAsset(
                    fallbackName,
                    LegacyFallbackAssetPath,
                    ReadFallbackCandidate(settings, primary),
                    true,
                    source,
                    fallbackSetup);
                RebuildFont(fallback, source, fallbackSetup, shader);

                EditorUtility.DisplayProgressBar("TMP 中文配置", "写入配置", 0.9f);
                AssignFontFallbacks(primary, fallback);
                AssignSettings(settings, primary, fallback);
                UpdatePresetMaterials(baseName, primary, fallback);
                WriteLineBreakingFiles();
                ReloadSettingsCache();
                MoveExtraSettings();
                AssetDatabase.SaveAssets();

                var message = BuildReport(primary, fallback);
                Debug.Log("[TMP] " + message);
                EditorUtility.DisplayDialog("TMP 中文配置", message, "确定");
            }
            catch (InvalidOperationException exception)
            {
                EditorUtility.DisplayDialog("TMP 中文配置", exception.Message, "确定");
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                EditorUtility.DisplayDialog("TMP 中文配置", exception.Message, "确定");
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        private static Font PrepareSourceFont(string path)
        {
            if (!(AssetImporter.GetAtPath(path) is TrueTypeFontImporter importer))
                throw new InvalidOperationException("源字体不是可导入的字体文件：" + path);

            var changed = false;
            if (!importer.includeFontData)
            {
                importer.includeFontData = true;
                changed = true;
            }

            if (importer.fontTextureCase != FontTextureCase.Dynamic)
            {
                importer.fontTextureCase = FontTextureCase.Dynamic;
                changed = true;
            }

            if (changed)
                importer.SaveAndReimport();

            var font = AssetDatabase.LoadAssetAtPath<Font>(path);
            if (font == null || !font.dynamic)
                throw new InvalidOperationException("源字体没有处于 Dynamic。请确认可以打开 Include Font Data。");

            return font;
        }

        private static string FontBaseName(Font font)
        {
            var name = Path.GetFileNameWithoutExtension(AssetDatabase.GetAssetPath(font));
            foreach (var invalid in Path.GetInvalidFileNameChars())
                name = name.Replace(invalid, '_');

            return string.IsNullOrEmpty(name) ? "ChineseFont" : name;
        }

        private static TMP_FontAsset ResolveFontAsset(string assetName, string legacyPath, TMP_FontAsset candidate, bool requireFallbackName, Font source, FontSetup setup)
        {
            if (!AssetDatabase.IsValidFolder(FontMaterialsFolder))
                throw new InvalidOperationException("缺少 " + FontMaterialsFolder + "。请先导入 TMP Essential Resources。");

            var targetPath = FontMaterialsFolder + "/" + assetName + ".asset";
            var existing = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(targetPath);
            if (existing != null)
                return existing;

            if (File.Exists(legacyPath))
            {
                RenameAssetFile(legacyPath, assetName);
                existing = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(targetPath);
                if (existing != null)
                    return existing;
            }

            if (candidate != null && IsOwnedFont(candidate, requireFallbackName))
            {
                var candidatePath = AssetDatabase.GetAssetPath(candidate).Replace('\\', '/');
                if (!string.Equals(candidatePath, targetPath, StringComparison.OrdinalIgnoreCase))
                    RenameAssetFile(candidatePath, assetName);

                existing = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(targetPath);
                if (existing != null)
                    return existing;
            }

            return CreateSavedFontAsset(source, setup, targetPath, assetName);
        }

        private static bool IsOwnedFont(TMP_FontAsset fontAsset, bool requireFallbackName)
        {
            var path = AssetDatabase.GetAssetPath(fontAsset).Replace('\\', '/');
            if (!path.StartsWith(FontMaterialsFolder + "/", StringComparison.OrdinalIgnoreCase))
                return false;

            var isFallback = path.IndexOf("Fallback", StringComparison.OrdinalIgnoreCase) >= 0;
            return requireFallbackName ? isFallback : !isFallback;
        }

        private static void RenameAssetFile(string path, string assetName)
        {
            var error = AssetDatabase.RenameAsset(path, assetName);
            if (!string.IsNullOrEmpty(error))
                throw new InvalidOperationException("无法重命名 " + path + "：" + error);
        }

        private static TMP_FontAsset CreateSavedFontAsset(Font source, FontSetup setup, string assetPath, string assetName)
        {
            var fontAsset = TMP_FontAsset.CreateFontAsset(
                source,
                setup.PointSize,
                setup.Padding,
                GlyphRenderMode.SDFAA,
                setup.AtlasWidth,
                setup.AtlasHeight,
                AtlasPopulationMode.Dynamic,
                true);
            if (fontAsset == null)
                throw new InvalidOperationException("无法用 CreateFontAsset 创建 " + assetName + "。请确认源字体可以按采样字号 " + setup.PointSize + " 加载。");

            fontAsset.name = assetName;
            AssetDatabase.CreateAsset(fontAsset, assetPath);
            PersistSubAssets(fontAsset);
            return fontAsset;
        }

        private static void RebuildFont(TMP_FontAsset fontAsset, Font source, FontSetup setup, Shader shader)
        {
            if (FontEngine.LoadFontFace(source, setup.PointSize) != FontEngineError.Success)
                throw new InvalidOperationException("无法按采样字号 " + setup.PointSize + " 加载源字体。");

            var assetName = Path.GetFileNameWithoutExtension(AssetDatabase.GetAssetPath(fontAsset));
            fontAsset.name = assetName;

            var sourceGuid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(source));
            var serialized = new SerializedObject(fontAsset);
            SetString(serialized, "m_Version", "1.1.0");
            SetObject(serialized, "m_SourceFontFile_EditorRef", source);
            SetObject(serialized, "m_SourceFontFile", source);
            SetString(serialized, "m_SourceFontFileGUID", sourceGuid);
            SetInt(serialized, "m_AtlasWidth", setup.AtlasWidth);
            SetInt(serialized, "m_AtlasHeight", setup.AtlasHeight);
            SetInt(serialized, "m_AtlasPadding", setup.Padding);
            SetInt(serialized, "m_AtlasRenderMode", (int)GlyphRenderMode.SDFAA);
            SetBool(serialized, "m_IsMultiAtlasTexturesEnabled", setup.MultiAtlas);
            SetBool(serialized, "m_ClearDynamicDataOnBuild", setup.ClearDynamicDataOnBuild);
            serialized.ApplyModifiedPropertiesWithoutUndo();

            if (FontEngine.LoadFontFace(source, setup.PointSize) != FontEngineError.Success)
                throw new InvalidOperationException("无法按采样字号 " + setup.PointSize + " 加载源字体。");

            fontAsset.faceInfo = FontEngine.GetFaceInfo();
            fontAsset.isMultiAtlasTexturesEnabled = setup.MultiAtlas;
            EnsureAtlasTexture(fontAsset, assetName + " Atlas");
            EnsureMaterial(fontAsset, assetName + " Material", shader, setup);
            fontAsset.ClearFontAssetData(false);
            fontAsset.atlasPopulationMode = AtlasPopulationMode.Dynamic;

            NameAtlasTextures(fontAsset, assetName);
            EnsureMaterial(fontAsset, assetName + " Material", shader, setup);
            SyncLegacyFace(fontAsset, setup);
            WriteCreationSettings(fontAsset, source, sourceGuid, setup);
            PersistSubAssets(fontAsset);
            fontAsset.ReadFontAssetDefinition();
            EditorUtility.SetDirty(fontAsset);
            if (fontAsset.material != null)
                EditorUtility.SetDirty(fontAsset.material);
        }

        private static void NameAtlasTextures(TMP_FontAsset fontAsset, string assetName)
        {
            var textures = fontAsset.atlasTextures;
            if (textures == null)
                return;

            for (var i = 0; i < textures.Length; i++)
            {
                if (textures[i] == null)
                    continue;

                textures[i].name = i == 0 ? assetName + " Atlas" : assetName + " Atlas " + (i + 1);
                EditorUtility.SetDirty(textures[i]);
            }
        }

        private static void EnsureAtlasTexture(TMP_FontAsset fontAsset, string atlasName)
        {
            var textures = fontAsset.atlasTextures;
            if (textures != null && textures.Length > 0 && textures[0] != null)
            {
                textures[0].name = atlasName;
                return;
            }

            var texture = new Texture2D(0, 0, TextureFormat.Alpha8, false);
            texture.name = atlasName;
            fontAsset.atlasTextures = new[] { texture };
            if (AssetDatabase.Contains(fontAsset))
                AssetDatabase.AddObjectToAsset(texture, fontAsset);
        }

        private static void EnsureMaterial(TMP_FontAsset fontAsset, string materialName, Shader shader, FontSetup setup)
        {
            var material = fontAsset.material;
            if (material == null)
            {
                material = new Material(shader);
                fontAsset.material = material;
                if (AssetDatabase.Contains(fontAsset))
                    AssetDatabase.AddObjectToAsset(material, fontAsset);
            }
            else if (material.shader == null || material.shader.name == "Hidden/InternalErrorShader")
            {
                material.shader = shader;
            }

            material.name = materialName;
            var atlas = fontAsset.atlasTextures != null && fontAsset.atlasTextures.Length > 0 ? fontAsset.atlasTextures[0] : null;
            if (atlas != null)
                material.SetTexture("_MainTex", atlas);
            material.SetFloat("_TextureWidth", setup.AtlasWidth);
            material.SetFloat("_TextureHeight", setup.AtlasHeight);
            material.SetFloat("_GradientScale", setup.Padding + 1);
            EditorUtility.SetDirty(material);
        }

        private static void SyncLegacyFace(TMP_FontAsset fontAsset, FontSetup setup)
        {
            var serialized = new SerializedObject(fontAsset);
            var info = serialized.FindProperty("m_fontInfo");
            var name = info == null ? null : info.FindPropertyRelative("Name");
            if (name == null)
                return;

            var face = fontAsset.faceInfo;
            name.stringValue = face.familyName;
            SetFloat(info, "PointSize", face.pointSize);
            SetFloat(info, "Scale", face.scale);
            SetIntRelative(info, "CharacterCount", fontAsset.characterTable == null ? 0 : fontAsset.characterTable.Count);
            SetFloat(info, "LineHeight", face.lineHeight);
            SetFloat(info, "Baseline", face.baseline);
            SetFloat(info, "Ascender", face.ascentLine);
            SetFloat(info, "CapHeight", face.capLine);
            SetFloat(info, "Descender", face.descentLine);
            SetFloat(info, "CenterLine", face.meanLine);
            SetFloat(info, "SuperscriptOffset", face.superscriptOffset);
            SetFloat(info, "SubscriptOffset", face.subscriptOffset);
            SetFloat(info, "SubSize", face.subscriptSize);
            SetFloat(info, "Underline", face.underlineOffset);
            SetFloat(info, "UnderlineThickness", face.underlineThickness);
            SetFloat(info, "strikethrough", face.strikethroughOffset);
            SetFloat(info, "strikethroughThickness", face.strikethroughThickness);
            SetFloat(info, "TabWidth", face.tabWidth);
            SetFloat(info, "Padding", setup.Padding);
            SetFloat(info, "AtlasWidth", setup.AtlasWidth);
            SetFloat(info, "AtlasHeight", setup.AtlasHeight);
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void WriteCreationSettings(TMP_FontAsset fontAsset, Font source, string sourceGuid, FontSetup setup)
        {
            fontAsset.creationSettings = new FontAssetCreationSettings
            {
                sourceFontFileName = source.name,
                sourceFontFileGUID = sourceGuid,
                pointSize = setup.PointSize,
                padding = setup.Padding,
                atlasWidth = setup.AtlasWidth,
                atlasHeight = setup.AtlasHeight,
                renderMode = (int)GlyphRenderMode.SDFAA,
                characterSetSelectionMode = 1,
                characterSequence = "Dynamic",
                referencedFontAssetGUID = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(fontAsset)),
                includeFontFeatures = false
            };
        }

        private static void PersistSubAssets(TMP_FontAsset fontAsset)
        {
            if (!AssetDatabase.Contains(fontAsset))
                return;

            if (fontAsset.material != null && !AssetDatabase.Contains(fontAsset.material))
                AssetDatabase.AddObjectToAsset(fontAsset.material, fontAsset);

            var textures = fontAsset.atlasTextures;
            if (textures == null)
                return;

            foreach (var texture in textures)
            {
                if (texture != null && !AssetDatabase.Contains(texture))
                    AssetDatabase.AddObjectToAsset(texture, fontAsset);
            }
        }

        private static void AssignFontFallbacks(TMP_FontAsset primary, TMP_FontAsset fallback)
        {
            primary.fallbackFontAssetTable = fallback == null || fallback == primary
                ? new List<TMP_FontAsset>()
                : new List<TMP_FontAsset> { fallback };
            EditorUtility.SetDirty(primary);
        }

        private static void AssignSettings(TMP_Settings settings, TMP_FontAsset primary, TMP_FontAsset fallback)
        {
            var serialized = new SerializedObject(settings);
            serialized.FindProperty("m_defaultFontAsset").objectReferenceValue = primary;
            var fallbacks = serialized.FindProperty("m_fallbackFontAssets");
            fallbacks.ClearArray();
            AddFallback(fallbacks, fallback, primary);
            serialized.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(settings);
        }

        private static void AddFallback(SerializedProperty fallbacks, TMP_FontAsset candidate, TMP_FontAsset excluded)
        {
            if (candidate == null || candidate == excluded)
                return;

            for (var i = 0; i < fallbacks.arraySize; i++)
            {
                if (fallbacks.GetArrayElementAtIndex(i).objectReferenceValue == candidate)
                    return;
            }

            var index = fallbacks.arraySize;
            fallbacks.InsertArrayElementAtIndex(index);
            fallbacks.GetArrayElementAtIndex(index).objectReferenceValue = candidate;
        }

        private static TMP_FontAsset ReadDefaultFont(TMP_Settings settings)
        {
            var serialized = new SerializedObject(settings);
            return serialized.FindProperty("m_defaultFontAsset").objectReferenceValue as TMP_FontAsset;
        }

        private static TMP_FontAsset ReadFallbackCandidate(TMP_Settings settings, TMP_FontAsset primary)
        {
            var serialized = new SerializedObject(settings);
            var fallbacks = serialized.FindProperty("m_fallbackFontAssets");
            for (var i = 0; i < fallbacks.arraySize; i++)
            {
                if (!(fallbacks.GetArrayElementAtIndex(i).objectReferenceValue is TMP_FontAsset candidate) || candidate == primary)
                    continue;

                if (IsOwnedFont(candidate, true))
                    return candidate;
            }

            return null;
        }

        private static void UpdatePresetMaterials(string baseName, TMP_FontAsset primary, TMP_FontAsset fallback)
        {
            var atlas = primary.atlasTextures != null && primary.atlasTextures.Length > 0 ? primary.atlasTextures[0] : null;
            foreach (var guid in AssetDatabase.FindAssets("t:Material", new[] { FontMaterialsFolder }))
            {
                var material = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(guid));
                if (material == null || material == primary.material || material == fallback.material)
                    continue;
                if (!material.name.StartsWith(baseName, StringComparison.Ordinal) || material.name.IndexOf("Fallback", StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;

                if (atlas != null && material.HasProperty("_MainTex"))
                    material.SetTexture("_MainTex", atlas);
                if (material.HasProperty("_TextureWidth"))
                    material.SetFloat("_TextureWidth", primary.atlasWidth);
                if (material.HasProperty("_TextureHeight"))
                    material.SetFloat("_TextureHeight", primary.atlasHeight);
                if (material.HasProperty("_GradientScale"))
                    material.SetFloat("_GradientScale", primary.atlasPadding + 1);
                EditorUtility.SetDirty(material);
            }
        }

        private static List<string> MoveExtraSettings()
        {
            var moved = new List<string>();
            foreach (var guid in AssetDatabase.FindAssets("t:TMP_Settings"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid).Replace('\\', '/');
                if (path == SettingsPath || path.IndexOf("/Resources/", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                var parent = Path.GetDirectoryName(Path.GetDirectoryName(path));
                var destination = AssetDatabase.GenerateUniqueAssetPath((parent + "/TMP Settings (disabled).asset").Replace('\\', '/'));
                var moveError = AssetDatabase.MoveAsset(path, destination);
                if (string.IsNullOrEmpty(moveError))
                    moved.Add(path + " -> " + destination);
                else
                    Debug.LogWarning("[TMP] 无法移走 " + path + "：" + moveError);
            }

            return moved;
        }

        private static void ReloadSettingsCache()
        {
            var settingsType = typeof(TMP_Settings);
            settingsType.GetField("s_Instance", BindingFlags.Static | BindingFlags.NonPublic)?.SetValue(null, null);
            var settings = TMP_Settings.LoadDefaultSettings();
            if (settings == null)
                return;

            settingsType.GetField("m_linebreakingRules", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(settings, null);
            TMP_Settings.LoadLinebreakingRules();
        }

        private static string FindEssentialPackagePath()
        {
            var info = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(TMP_Settings).Assembly);
            if (info != null)
            {
                var candidate = Path.Combine(info.resolvedPath, "Package Resources", "TMP Essential Resources.unitypackage");
                if (File.Exists(candidate))
                    return candidate;
            }

            var fallback = Path.GetFullPath("Packages/com.unity.textmeshpro/Package Resources/TMP Essential Resources.unitypackage");
            return File.Exists(fallback) ? fallback : null;
        }

        private static void SetInt(SerializedObject serialized, string propertyName, int value)
        {
            var property = Require(serialized, propertyName);
            property.intValue = value;
        }

        private static void SetBool(SerializedObject serialized, string propertyName, bool value)
        {
            var property = Require(serialized, propertyName);
            property.boolValue = value;
        }

        private static void SetString(SerializedObject serialized, string propertyName, string value)
        {
            var property = Require(serialized, propertyName);
            property.stringValue = value;
        }

        private static void SetObject(SerializedObject serialized, string propertyName, UnityEngine.Object value)
        {
            var property = Require(serialized, propertyName);
            property.objectReferenceValue = value;
        }

        private static SerializedProperty Require(SerializedObject serialized, string propertyName)
        {
            var property = serialized.FindProperty(propertyName);
            if (property == null)
                throw new InvalidOperationException("字体资源缺少字段 " + propertyName + "。");

            return property;
        }

        private static void SetFloat(SerializedProperty parent, string propertyName, float value)
        {
            var property = parent.FindPropertyRelative(propertyName);
            if (property != null)
                property.floatValue = value;
        }

        private static void SetIntRelative(SerializedProperty parent, string propertyName, int value)
        {
            var property = parent.FindPropertyRelative(propertyName);
            if (property != null)
                property.intValue = value;
        }

        private static string BuildReport(TMP_FontAsset primary, TMP_FontAsset fallback)
        {
            return "已生成。\n默认字体：" + AssetDatabase.GetAssetPath(primary)
                + "\nFallback：" + AssetDatabase.GetAssetPath(fallback);
        }
    }
}
