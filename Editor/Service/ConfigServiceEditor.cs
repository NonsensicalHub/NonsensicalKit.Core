using System.IO;
using NonsensicalKit.Core.Service.Config;
using NonsensicalKit.Tools;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace NonsensicalKit.Core.Editor.Service.Config
{
    public class ConfigServiceEditor : IPreprocessBuildWithReport
    {
        public int callbackOrder => 0;

        [InitializeOnLoadMethod]
        private static void Init()
        {
            EditorApplication.playModeStateChanged += LogPlayModeState;
        }

        private static void LogPlayModeState(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingEditMode)
            {
                var configService = Resources.Load<ConfigService>("Services/ConfigService");

                if (configService != null)
                {
                    EnsureConfigOutputDir(configService);
                    configService.OnBeforePlay();
                }
            }
        }

        public void OnPreprocessBuild(BuildReport report)
        {
            var configService = Resources.Load<ConfigService>("Services/ConfigService");

            if (configService != null)
            {
                EnsureConfigOutputDir(configService);
                configService.OnBeforeBuild();
            }
        }

        private static void EnsureConfigOutputDir(ConfigService configService)
        {
            var so = new SerializedObject(configService);
            bool jsonMode = so.FindProperty("m_jsonMode").boolValue;
            bool singleJsonMode = so.FindProperty("m_singleJsonMode").boolValue;

            if (!jsonMode)
            {
                return;
            }

            if (singleJsonMode)
            {
                FileTool.EnsureDir(Application.streamingAssetsPath);
                return;
            }

            FileTool.EnsureDir(Path.Combine(Application.streamingAssetsPath, "Configs"));
        }
    }
}
