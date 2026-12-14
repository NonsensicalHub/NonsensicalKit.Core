using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEngine;

namespace NonsensicalKit.Core.Editor
{
    /// <summary>
    /// Nonsensical Package Manager：导入 Git 包，并检测/改回本地包。
    /// </summary>
    public class NonsensicalImporter : EditorWindow
    {
        #region Constants and Fields

        private const string EditorPrefKeyDoNotAutoShow = "NonsensicalImporter_DoNotAutoShow";
        private const string EditorPrefKeyLastSource = "NonsensicalImporter_LastSource";
        internal const string WindowTitle = "Nonsensical Package Manager";

        private static readonly string[] TabNames = { "导入包", "包检测" };
        private static readonly string[] SourceHostNames = Enum.GetNames(typeof(NonsensicalKitPackageHost));

        private const string DetectTabTooltip =
            "可一键安装 Git 钩子；列出 Core / UGUI / WebGL / DigitalTwin / Simulation 五个包，把本地包改回 GitCode 或 GitHub（版本留空即为最新）。\n" +
            "改文件时备份到 Library/NonsensicalPackageManager/backup/（不进 Git）。「恢复本地包记录」仅在有备份时可用。\n" +
            "钩子检查工程里的 Packages/manifest.json 与 packages-lock.json（以及它们的暂存副本）。项目包文件仍是本地包时，任意提交都会被拦截。\n" +
            "一键配置把检测脚本写入 Git 当前使用的钩子目录（默认 .git/hooks；若已设 core.hooksPath 则写入该目录），并在已有 pre-commit 开头插入带标记的调用，不修改 core.hooksPath。\n" +
            "「移除本地包检测」只删掉这段插入和检测脚本，其它钩子原样保留。\n" +
            "「还原 hooksPath」取消本仓库的 core.hooksPath，Git 改回默认 .git/hooks；原先自定义目录里的钩子不再执行。\n" +
            "钩子不会随仓库自动生效，同事克隆后需各自配置一次。紧急绕过：git commit --no-verify。\n" +
            "本窗口在 Core 包里：把 Core 改回 Git 并勾选刷新会卸载当前 Core，窗口可能关掉。只改文件、不刷新则仍用已加载的本地 Core。";

        private static GUIContent _helpContent;
        private static bool _helpContentProSkin;

        private NonsensicalKitPackageHost _currentSource = NonsensicalKitPackageHost.GitCode;
        private bool[] _selected;
        private Vector2 _scrollPosition;
        private bool _dontShowAgain;
        private int _tab;

        private bool[] _detectSelected;
        private string[] _revisions;
        private Vector2 _detectScroll;
        private bool _refreshAfterConvert;
        private List<NonsensicalKitPackageStatus> _detectStatuses;
        private NonsensicalKitGitHookStatus _hookStatus;
        private bool _detectInitialized;
        private bool _hasBackup;
        private bool _pendingDetectRefresh;
        private string _projectRoot;

        #endregion

        #region Menu Item and Initialization

        [MenuItem("Tools/NonsensicalKit/Package Manager", false, 30)]
        public static void ShowWindowManual()
        {
            var window = GetWindow<NonsensicalImporter>(false, WindowTitle, true);
            window.minSize = new Vector2(680, 560);
            window.Show();
        }

        [InitializeOnLoadMethod]
        private static void InitializeOnLoad()
        {
            EditorApplication.delayCall += () =>
            {
                string[] packagePaths =
                {
                    Path.Combine("Packages", "com.nonsensicallab.nonsensicalkit.core"),
                    Path.Combine("Packages", "com.nonsensicallab.nonsensicalkit.ugui"),
                    Path.Combine("Packages", "com.nonsensicallab.nonsensicalkit.webgl"),
                    Path.Combine("Packages", "com.nonsensicallab.nonsensicalkit.digitaltwin"),
                    Path.Combine("Packages", "com.nonsensicallab.nonsensicalkit.simulation")
                };

                bool anyPackageExists = false;
                foreach (var relativePath in packagePaths)
                {
                    string fullPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", relativePath));
                    if (Directory.Exists(fullPath))
                    {
                        anyPackageExists = true;
                        break;
                    }
                }

                if (!anyPackageExists && !EditorPrefs.GetBool(EditorPrefKeyDoNotAutoShow, false))
                {
                    var window = GetWindow<NonsensicalImporter>(true, WindowTitle, true);
                    window.minSize = new Vector2(680, 560);
                    window.position = new Rect(
                        (Screen.currentResolution.width - 800) * 0.5f,
                        (Screen.currentResolution.height - 600) * 0.5f,
                        800, 600
                    );
                    window.Show();
                }
            };
        }

        #endregion

        #region Lifecycle

        private string ProjectRoot
        {
            get
            {
                if (string.IsNullOrEmpty(_projectRoot))
                {
                    _projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                }

                return _projectRoot;
            }
        }

        private void OnEnable()
        {
            _projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            int count = NonsensicalKitTrackedPackages.All.Length;
            _selected = new bool[count];
            _detectSelected = new bool[count];
            _revisions = new string[count];
            for (int i = 0; i < count; i++)
            {
                _selected[i] = true;
                _revisions[i] = string.Empty;
            }

            _dontShowAgain = EditorPrefs.GetBool(EditorPrefKeyDoNotAutoShow, false);

            string lastSourceStr = EditorPrefs.GetString(EditorPrefKeyLastSource, NonsensicalKitPackageHost.GitCode.ToString());
            if (Enum.TryParse(lastSourceStr, out NonsensicalKitPackageHost lastSource))
            {
                _currentSource = lastSource;
            }
            else
            {
                _currentSource = NonsensicalKitPackageHost.GitCode;
            }

            minSize = new Vector2(680, 560);
            _detectInitialized = false;
            NonsensicalPackageImportSession.Changed -= OnImportSessionChanged;
            NonsensicalPackageImportSession.Changed += OnImportSessionChanged;
            RequestDetectRefresh(false);
        }

        private void OnDisable()
        {
            _pendingDetectRefresh = false;
            NonsensicalPackageImportSession.Changed -= OnImportSessionChanged;
            EditorUtility.ClearProgressBar();
        }

        private void OnImportSessionChanged()
        {
            if (this != null)
            {
                Repaint();
            }
        }

        #endregion

        #region GUI

        private void OnGUI()
        {
            GUILayout.Space(6);
            EditorGUILayout.BeginHorizontal();
            _tab = GUILayout.Toolbar(_tab, TabNames, GUILayout.Height(24));
            DrawHelpMark();
            EditorGUILayout.EndHorizontal();

            GUILayout.Space(6);

            if (_tab == 0)
            {
                DrawImportTab();
            }
            else
            {
                DrawDetectTab();
            }
        }

        private void DrawImportTab()
        {
            GUILayout.Label("导入 Git 包", EditorStyles.boldLabel);

            GUILayout.Space(4);
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label("目标包源", GUILayout.Width(70));
            EditorGUI.BeginChangeCheck();
            EditorGUI.BeginDisabledGroup(NonsensicalPackageImportSession.IsRunning);
            _currentSource = (NonsensicalKitPackageHost)GUILayout.Toolbar(
                (int)_currentSource,
                SourceHostNames,
                GUILayout.Height(22));
            EditorGUI.EndDisabledGroup();
            if (EditorGUI.EndChangeCheck())
            {
                EditorPrefs.SetString(EditorPrefKeyLastSource, _currentSource.ToString());
            }

            GUILayout.FlexibleSpace();
            EditorGUI.BeginDisabledGroup(NonsensicalPackageImportSession.IsRunning);
            if (GUILayout.Button("全选/反选", GUILayout.Width(88), GUILayout.Height(22)))
            {
                ToggleAllSelections();
            }

            EditorGUI.EndDisabledGroup();
            EditorGUILayout.EndHorizontal();

            int selectedCount = 0;
            if (_selected != null)
            {
                for (int i = 0; i < _selected.Length; i++)
                {
                    if (_selected[i])
                    {
                        selectedCount++;
                    }
                }
            }

            GUILayout.Label(
                selectedCount > 0 ? $"已勾选 {selectedCount} 个包" : "未勾选包",
                EditorStyles.miniLabel);

            GUILayout.Space(4);
            if (NonsensicalPackageImportSession.IsRunning || NonsensicalPackageImportSession.HasFinishedResult)
            {
                Rect progressRect = EditorGUILayout.GetControlRect(false, 22);
                EditorGUI.ProgressBar(
                    progressRect,
                    NonsensicalPackageImportSession.ProgressValue,
                    NonsensicalPackageImportSession.ProgressLabel);
                GUILayout.Space(4);
            }

            int embeddedSelected = 0;
            if (_selected != null)
            {
                for (int i = 0; i < _selected.Length && i < NonsensicalKitTrackedPackages.All.Length; i++)
                {
                    if (_selected[i] && NonsensicalPackageImportSession.IsEmbeddedInProject(i))
                    {
                        embeddedSelected++;
                    }
                }
            }

            if (embeddedSelected > 0 && !NonsensicalPackageImportSession.IsRunning)
            {
                EditorGUILayout.HelpBox(
                    $"已勾选 {embeddedSelected} 个嵌入包（工程 Packages/包名 目录，带 package.json）。" +
                    "Unity 不允许用 Git URL 覆盖嵌入包，导入时会跳过。" +
                    "Git 下载缓存在 Library/PackageCache，不算嵌入，可以正常导入或更新。" +
                    "要把嵌入包改成 Git，请用「包检测」或先移走该目录。",
                    MessageType.Warning);
            }

            GUILayout.Space(4);
            DrawImportHeaderRow();
            _scrollPosition = EditorGUILayout.BeginScrollView(_scrollPosition, GUILayout.ExpandHeight(true));
            if (NonsensicalKitTrackedPackages.All.Length == 0)
            {
                EditorGUILayout.HelpBox("当前没有配置任何固定包。", MessageType.Warning);
            }
            else
            {
                for (int i = 0; i < NonsensicalKitTrackedPackages.All.Length; i++)
                {
                    DrawPackageItem(i);
                }
            }

            EditorGUILayout.EndScrollView();

            if (NonsensicalPackageImportSession.IsRunning)
            {
                EditorGUILayout.HelpBox(NonsensicalPackageImportSession.StatusText, MessageType.Info);
            }
            else if (NonsensicalPackageImportSession.HasFinishedResult)
            {
                EditorGUILayout.HelpBox(
                    NonsensicalPackageImportSession.StatusText,
                    NonsensicalPackageImportSession.FinishedAsWarning ? MessageType.Warning : MessageType.Info);
            }

            _dontShowAgain = EditorGUILayout.ToggleLeft("不再自动弹出此窗口", _dontShowAgain);

            EditorGUILayout.BeginHorizontal();
            EditorGUI.BeginDisabledGroup(NonsensicalPackageImportSession.IsRunning || selectedCount == 0);
            if (GUILayout.Button("导入勾选的包", GUILayout.Height(30)))
            {
                StartImportSequential();
            }

            EditorGUI.EndDisabledGroup();

            string cancelLabel = NonsensicalPackageImportSession.IsRunning ? "停止导入" : "取消";
            if (GUILayout.Button(cancelLabel, GUILayout.Height(30)))
            {
                CancelImport();
            }

            EditorGUILayout.EndHorizontal();

            if (NonsensicalPackageImportSession.IsRunning)
            {
                Repaint();
            }
        }

        private void DrawDetectTab()
        {
            if (_detectStatuses == null)
            {
                RequestDetectRefresh(false);
                EditorGUILayout.HelpBox("正在检测本地包与 Git 钩子…", MessageType.Info);
                return;
            }

            DrawHookSection();
            GUILayout.Space(8);
            DrawDetectPackageSection();
        }

        private void DrawHookSection()
        {
            EditorGUILayout.BeginVertical("box");
            GUILayout.Label("Git 提交钩子", EditorStyles.boldLabel);

            string summary = _hookStatus != null ? _hookStatus.Summary : "尚未检测。";
            MessageType hookType = MessageType.Info;
            if (_hookStatus != null)
            {
                if (!_hookStatus.IsGitRepository)
                {
                    hookType = MessageType.Warning;
                }
                else if (_hookStatus.IsInstalled)
                {
                    hookType = MessageType.Info;
                }
                else
                {
                    hookType = MessageType.Warning;
                }
            }

            EditorGUILayout.HelpBox(summary, hookType);

            EditorGUILayout.BeginHorizontal();
            EditorGUI.BeginDisabledGroup(NonsensicalPackageImportSession.IsRunning);
            if (GUILayout.Button("一键配置 Git Hook", GUILayout.Height(26)))
            {
                InstallHook();
            }

            EditorGUI.EndDisabledGroup();

            bool canUninstall = _hookStatus != null && _hookStatus.CanUninstall;
            EditorGUI.BeginDisabledGroup(NonsensicalPackageImportSession.IsRunning || !canUninstall);
            if (GUILayout.Button("移除本地包检测", GUILayout.Height(26)))
            {
                UninstallHook();
            }

            EditorGUI.EndDisabledGroup();
            EditorGUILayout.EndHorizontal();

            bool canResetHooksPath = _hookStatus != null && _hookStatus.CanResetHooksPath;
            EditorGUI.BeginDisabledGroup(NonsensicalPackageImportSession.IsRunning || !canResetHooksPath);
            if (GUILayout.Button("还原 hooksPath", GUILayout.Height(26)))
            {
                ResetHooksPath();
            }

            EditorGUI.EndDisabledGroup();
            EditorGUILayout.EndVertical();
        }

        private void DrawDetectPackageSection()
        {
            GUILayout.Label("检测与改回 Git", EditorStyles.boldLabel);

            GUILayout.Space(4);
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label("目标包源", GUILayout.Width(70));
            EditorGUI.BeginChangeCheck();
            _currentSource = (NonsensicalKitPackageHost)GUILayout.Toolbar(
                (int)_currentSource,
                SourceHostNames,
                GUILayout.Height(22));
            if (EditorGUI.EndChangeCheck())
            {
                EditorPrefs.SetString(EditorPrefKeyLastSource, _currentSource.ToString());
            }

            GUILayout.FlexibleSpace();
            if (GUILayout.Button("刷新检测", GUILayout.Width(88), GUILayout.Height(22)))
            {
                RefreshDetectState(true);
            }

            EditorGUILayout.EndHorizontal();

            int localCount = 0;
            if (_detectStatuses != null)
            {
                foreach (var status in _detectStatuses)
                {
                    if (status.Kind == NonsensicalKitPackageSourceKind.Local)
                    {
                        localCount++;
                    }
                }
            }

            GUILayout.Label(localCount > 0 ? $"检测到 {localCount} 个本地包" : "未检测到本地包", EditorStyles.miniLabel);

            GUILayout.Space(4);
            DrawDetectHeaderRow();
            _detectScroll = EditorGUILayout.BeginScrollView(_detectScroll, GUILayout.ExpandHeight(true));
            if (_detectStatuses != null)
            {
                for (int i = 0; i < _detectStatuses.Count; i++)
                {
                    DrawDetectPackageRow(i);
                }
            }

            EditorGUILayout.EndScrollView();

            bool hasBackup = _hasBackup;
            if (hasBackup)
            {
                EditorGUILayout.HelpBox(
                    "已备份到 Library/NonsensicalPackageManager/backup/（不进 Git）。提交后请点「恢复本地包记录」。",
                    MessageType.Warning);
            }

            _refreshAfterConvert = EditorGUILayout.ToggleLeft("修改后刷新 Unity 包", _refreshAfterConvert);

            EditorGUILayout.BeginHorizontal();
            EditorGUI.BeginDisabledGroup(NonsensicalPackageImportSession.IsRunning || localCount == 0);
            if (GUILayout.Button("将勾选的本地包改回 Git", GUILayout.Height(30)))
            {
                ConvertSelectedLocalPackages();
            }

            EditorGUI.EndDisabledGroup();

            EditorGUI.BeginDisabledGroup(NonsensicalPackageImportSession.IsRunning || !hasBackup);
            if (GUILayout.Button("恢复本地包记录", GUILayout.Height(30)))
            {
                RestoreBackup();
            }

            EditorGUI.EndDisabledGroup();
            EditorGUILayout.EndHorizontal();
        }

        private static void DrawDetectHeaderRow()
        {
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label(" ", GUILayout.Width(18));
            GUILayout.Label("包", EditorStyles.miniBoldLabel, GUILayout.Width(96));
            GUILayout.Label("状态", EditorStyles.miniBoldLabel, GUILayout.Width(56));
            GUILayout.Label("当前来源", EditorStyles.miniBoldLabel);
            GUILayout.Label("版本(空=最新)", EditorStyles.miniBoldLabel, GUILayout.Width(140));
            EditorGUILayout.EndHorizontal();
        }

        private void DrawDetectPackageRow(int index)
        {
            var status = _detectStatuses[index];
            bool isLocal = status.Kind == NonsensicalKitPackageSourceKind.Local;

            EditorGUILayout.BeginVertical("box");
            EditorGUILayout.BeginHorizontal();

            EditorGUI.BeginDisabledGroup(!isLocal);
            _detectSelected[index] = EditorGUILayout.Toggle(_detectSelected[index] && isLocal, GUILayout.Width(18));
            EditorGUI.EndDisabledGroup();

            GUILayout.Label(status.Package.DisplayName, EditorStyles.boldLabel, GUILayout.Width(96));
            GUILayout.Label(StatusLabel(status.Kind), GUILayout.Width(56));

            string current = string.IsNullOrEmpty(status.CurrentValue) ? "（未安装）" : status.CurrentValue;
            EditorGUILayout.SelectableLabel(current, EditorStyles.miniLabel, GUILayout.Height(18));

            EditorGUI.BeginDisabledGroup(!isLocal);
            _revisions[index] = EditorGUILayout.TextField(_revisions[index] ?? string.Empty, GUILayout.Width(140));
            EditorGUI.EndDisabledGroup();

            EditorGUILayout.EndHorizontal();
            EditorGUILayout.EndVertical();
            GUILayout.Space(2);
        }

        private static void DrawHelpMark()
        {
            GUILayout.Label(HelpContent, GUILayout.Width(16), GUILayout.Height(16));
        }

        private static GUIContent HelpContent
        {
            get
            {
                bool pro = EditorGUIUtility.isProSkin;
                if (_helpContent == null || _helpContentProSkin != pro)
                {
                    _helpContentProSkin = pro;
                    GUIContent source = EditorGUIUtility.IconContent("_Help");
                    _helpContent = source != null && source.image != null
                        ? new GUIContent(source.image, DetectTabTooltip)
                        : new GUIContent("?", DetectTabTooltip);
                }

                return _helpContent;
            }
        }

        private static string StatusLabel(NonsensicalKitPackageSourceKind kind)
        {
            switch (kind)
            {
                case NonsensicalKitPackageSourceKind.Local:
                    return "本地";
                case NonsensicalKitPackageSourceKind.Git:
                    return "Git";
                case NonsensicalKitPackageSourceKind.Missing:
                    return "未安装";
                default:
                    return "其他";
            }
        }

        private static void DrawImportHeaderRow()
        {
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label(" ", GUILayout.Width(18));
            GUILayout.Label("包", EditorStyles.miniBoldLabel, GUILayout.Width(96));
            GUILayout.Label("状态", EditorStyles.miniBoldLabel, GUILayout.Width(56));
            GUILayout.Label("Git 地址", EditorStyles.miniBoldLabel);
            GUILayout.Label(" ", GUILayout.Width(80));
            EditorGUILayout.EndHorizontal();
        }

        private string GetImportStatusLabel(int index)
        {
            if (NonsensicalPackageImportSession.IsEmbeddedInProject(index))
            {
                return "嵌入";
            }

            if (_detectStatuses != null && index >= 0 && index < _detectStatuses.Count)
            {
                switch (_detectStatuses[index].Kind)
                {
                    case NonsensicalKitPackageSourceKind.Git:
                        return "Git";
                    case NonsensicalKitPackageSourceKind.Local:
                        return "file:";
                    case NonsensicalKitPackageSourceKind.Missing:
                        return "未安装";
                    default:
                        return "其他";
                }
            }

            return "未安装";
        }

        private void DrawPackageItem(int index)
        {
            var package = NonsensicalKitTrackedPackages.All[index];
            string currentUrl = package.GetUrl(_currentSource);

            EditorGUILayout.BeginVertical("box");
            EditorGUILayout.BeginHorizontal();

            EditorGUI.BeginDisabledGroup(NonsensicalPackageImportSession.IsRunning);
            _selected[index] = EditorGUILayout.Toggle(_selected[index], GUILayout.Width(18));
            EditorGUI.EndDisabledGroup();

            GUILayout.Label(package.DisplayName, EditorStyles.boldLabel, GUILayout.Width(96));
            GUILayout.Label(GetImportStatusLabel(index), GUILayout.Width(56));
            EditorGUILayout.SelectableLabel(currentUrl, EditorStyles.miniLabel, GUILayout.Height(18));
            if (GUILayout.Button("复制 URL", GUILayout.Width(80)))
            {
                EditorGUIUtility.systemCopyBuffer = currentUrl;
                ShowNotification(new GUIContent("已复制 URL 到剪贴板"), 1.5f);
            }

            EditorGUILayout.EndHorizontal();
            EditorGUILayout.EndVertical();
            GUILayout.Space(2);
        }

        private void ToggleAllSelections()
        {
            bool allSelected = true;
            foreach (var isSelected in _selected)
            {
                if (!isSelected)
                {
                    allSelected = false;
                    break;
                }
            }

            bool newState = !allSelected;
            for (int i = 0; i < _selected.Length; i++)
            {
                _selected[i] = newState;
            }
        }

        #endregion

        #region Detect Actions

        private void RequestDetectRefresh(bool selectLocals)
        {
            if (_pendingDetectRefresh)
            {
                return;
            }

            _pendingDetectRefresh = true;
            EditorApplication.delayCall += () =>
            {
                if (this == null || !_pendingDetectRefresh)
                {
                    return;
                }

                _pendingDetectRefresh = false;
                RefreshDetectState(selectLocals);
                Repaint();
            };
        }

        private void RefreshDetectState(bool selectLocals)
        {
            _detectStatuses = NonsensicalKitPackageManifestUtil.InspectProject(ProjectRoot);
            _hookStatus = NonsensicalKitGitHookInstaller.Query(ProjectRoot);
            _hasBackup = NonsensicalKitPackageBackup.Exists(ProjectRoot);

            if (_detectSelected == null || _detectSelected.Length != NonsensicalKitTrackedPackages.All.Length)
            {
                _detectSelected = new bool[NonsensicalKitTrackedPackages.All.Length];
            }

            if (_revisions == null || _revisions.Length != NonsensicalKitTrackedPackages.All.Length)
            {
                _revisions = new string[NonsensicalKitTrackedPackages.All.Length];
            }

            if (selectLocals || !_detectInitialized)
            {
                for (int i = 0; i < _detectStatuses.Count; i++)
                {
                    _detectSelected[i] = _detectStatuses[i].Kind == NonsensicalKitPackageSourceKind.Local;
                }
            }

            _detectInitialized = true;
        }

        private void InstallHook()
        {
            if (NonsensicalKitGitHookInstaller.TryInstall(ProjectRoot, out string message))
            {
                EditorUtility.DisplayDialog("Git Hook", message, "OK");
            }
            else
            {
                EditorUtility.DisplayDialog("Git Hook 失败", message, "OK");
            }

            RefreshDetectState(false);
        }

        private void UninstallHook()
        {
            if (!EditorUtility.DisplayDialog(
                    "移除本地包检测",
                    "将从 Git 当前使用的钩子目录去掉本工具插入的检测，其它钩子和 core.hooksPath 都不会改。",
                    "移除",
                    "取消"))
            {
                return;
            }

            if (NonsensicalKitGitHookInstaller.TryUninstall(ProjectRoot, out string message))
            {
                EditorUtility.DisplayDialog("已移除", message, "OK");
            }
            else
            {
                EditorUtility.DisplayDialog("移除失败", message, "OK");
            }

            RefreshDetectState(false);
        }

        private void ResetHooksPath()
        {
            string current = _hookStatus != null ? _hookStatus.LocalHooksPath : string.Empty;
            if (string.IsNullOrEmpty(current) && _hookStatus != null)
            {
                current = _hookStatus.HooksPath;
            }

            if (!EditorUtility.DisplayDialog(
                    "还原 hooksPath",
                    "将取消本仓库的 core.hooksPath" +
                    (string.IsNullOrEmpty(current) ? "。" : "（当前为 " + current + "）。") +
                    "\n\nGit 会改回默认 .git/hooks，原先目录里的钩子不再执行。若还要拦本地包，还原后再点「一键配置 Git Hook」。",
                    "还原",
                    "取消"))
            {
                return;
            }

            if (NonsensicalKitGitHookInstaller.TryResetHooksPath(ProjectRoot, out string message))
            {
                EditorUtility.DisplayDialog("已还原", message, "OK");
            }
            else
            {
                EditorUtility.DisplayDialog("还原失败", message, "OK");
            }

            RefreshDetectState(false);
        }

        private void ConvertSelectedLocalPackages()
        {
            var ids = new List<string>();
            var revisions = new Dictionary<string, string>();
            bool includesCore = false;
            var names = new List<string>();

            for (int i = 0; i < _detectStatuses.Count; i++)
            {
                var status = _detectStatuses[i];
                if (!_detectSelected[i] || status.Kind != NonsensicalKitPackageSourceKind.Local)
                {
                    continue;
                }

                ids.Add(status.Package.PackageId);
                revisions[status.Package.PackageId] = _revisions[i];
                names.Add(status.Package.DisplayName);
                if (status.Package.IsCore)
                {
                    includesCore = true;
                }
            }

            if (ids.Count == 0)
            {
                EditorUtility.DisplayDialog("未选择", "请勾选至少一个本地包。", "OK");
                return;
            }

            if (_refreshAfterConvert && includesCore)
            {
                if (!EditorUtility.DisplayDialog(
                        "刷新 Core",
                        "Core 是本窗口所在包。刷新 Unity 包会重新加载，窗口可能关闭，并改用 git 上的 Core。确定继续？",
                        "继续",
                        "取消"))
                {
                    return;
                }
            }

            string sourceName = _currentSource.ToString();
            if (!EditorUtility.DisplayDialog(
                    "改回 Git",
                    "将把以下本地包改写为 " + sourceName + " 记录:\n" + string.Join("、", names) +
                    (_refreshAfterConvert ? "\n\n随后会刷新 Unity 包。" : "\n\n不会主动刷新 Unity 包。提交后请恢复本地记录。"),
                    "改写",
                    "取消"))
            {
                return;
            }

            try
            {
                EditorUtility.DisplayProgressBar("改写包记录", "正在备份并改写 Packages 文件…", 0.2f);
                var result = NonsensicalKitPackageManifestUtil.ConvertToGit(
                    ProjectRoot,
                    ids,
                    _currentSource,
                    revisions,
                    (url, revision) =>
                    {
                        EditorUtility.DisplayProgressBar("改写包记录", "查询远程 " + url, 0.55f);
                        return NonsensicalGitCli.TryGetRemoteHash(url, revision, out string hash, out _) ? hash : null;
                    });

                EditorUtility.ClearProgressBar();

                if (!result.Success)
                {
                    EditorUtility.DisplayDialog("改写失败", result.Message, "OK");
                    RefreshDetectState(false);
                    return;
                }

                if (_refreshAfterConvert)
                {
                    Client.Resolve();
                }

                ShowNotification(new GUIContent(result.Message), 2f);
                EditorUtility.DisplayDialog(
                    "改写完成",
                    result.Message + GetBackupHint() +
                    (_refreshAfterConvert ? "\n已请求 Unity 解析包。" : "\n未刷新 Unity。请尽快提交，然后恢复本地记录。"),
                    "OK");
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                RefreshDetectState(false);
            }
        }

        private static string GetBackupHint()
        {
            return NonsensicalKitPackageBackup.Exists(Path.GetFullPath(Path.Combine(Application.dataPath, "..")))
                ? "\n备份位于 Library/NonsensicalPackageManager/backup/。"
                : string.Empty;
        }

        private void RestoreBackup()
        {
            if (!NonsensicalKitPackageBackup.Exists(ProjectRoot))
            {
                EditorUtility.DisplayDialog("无备份", "没有可恢复的备份。", "OK");
                return;
            }

            if (!EditorUtility.DisplayDialog("恢复本地包记录", "将用备份覆盖当前 Packages/manifest.json 与 packages-lock.json，且不会刷新 Unity 包。继续？", "恢复", "取消"))
            {
                return;
            }

            if (NonsensicalKitPackageBackup.TryRestore(ProjectRoot, out string error))
            {
                ShowNotification(new GUIContent("已恢复本地包记录"), 2f);
                EditorUtility.DisplayDialog("已恢复", "已写回改之前的本地包记录。", "OK");
            }
            else
            {
                EditorUtility.DisplayDialog("恢复失败", error, "OK");
            }

            RefreshDetectState(true);
        }

        #endregion

        #region Import Logic

        private void StartImportSequential()
        {
            EditorPrefs.SetBool(EditorPrefKeyDoNotAutoShow, _dontShowAgain);
            EditorPrefs.SetString(EditorPrefKeyLastSource, _currentSource.ToString());

            var indices = new List<int>();
            if (_selected != null)
            {
                for (int i = 0; i < _selected.Length; i++)
                {
                    if (_selected[i])
                    {
                        indices.Add(i);
                    }
                }
            }

            if (!NonsensicalPackageImportSession.TryBegin(_currentSource, indices.ToArray(), out string error))
            {
                EditorUtility.DisplayDialog("无法开始导入", error, "OK");
            }
        }

        private void CancelImport()
        {
            EditorPrefs.SetBool(EditorPrefKeyDoNotAutoShow, _dontShowAgain);
            EditorPrefs.SetString(EditorPrefKeyLastSource, _currentSource.ToString());
            if (NonsensicalPackageImportSession.IsRunning)
            {
                NonsensicalPackageImportSession.RequestCancel();
                return;
            }

            Close();
        }

        #endregion
    }
}
