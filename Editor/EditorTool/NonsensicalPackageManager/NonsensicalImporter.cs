using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;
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
        private const string WindowTitle = "Nonsensical Package Manager";

        private static readonly string[] TabNames = { "导入包", "包检测" };
        private static readonly string[] SourceHostNames = Enum.GetNames(typeof(NonsensicalKitPackageHost));

        private const string DetectTabTooltip =
            "可一键安装 Git 钩子；列出 Core / UGUI / WebGL / DigitalTwin / Simulation 五个包，把本地包改回 GitCode 或 GitHub（版本留空即为最新）。\n" +
            "改文件时备份到 Library/NonsensicalPackageManager/backup/（不进 Git）。「恢复本地包记录」仅在有备份时可用。\n" +
            "钩子只拦截暂存区里的 manifest.json 与 packages-lock.json。工作区保持本地、不加入提交时不会拦截。\n" +
            "一键配置会把 .git/hooks 里正在用的钩子（不含 *.sample）复制到 .githooks；包检测脚本是 nonsensicalkit-block-local-packages，由 Git 规定的 pre-commit 入口调用。\n" +
            "「移除本地包检测」会取消 core.hooksPath，把拷来的钩子补回 .git/hooks（已有文件不覆盖），并删除本工具写入的检测脚本。\n" +
            "若 core.hooksPath 已是 .husky 等，会提示不要覆盖，以免 Husky / lefthook 失效（本工具不会从那些目录复制钩子）。\n" +
            "本窗口在 Core 包里：把 Core 改回 Git 并勾选刷新会卸载当前 Core，窗口可能关掉。只改文件、不刷新则仍用已加载的本地 Core。";

        private static GUIContent _helpContent;
        private static bool _helpContentProSkin;

        private NonsensicalKitPackageHost _currentSource = NonsensicalKitPackageHost.GitCode;
        private bool[] _selected;
        private Vector2 _scrollPosition;
        private bool _dontShowAgain;
        private int _tab;

        private readonly Queue<int> _importQueue = new Queue<int>();
        private AddRequest _currentAddRequest;
        private int _currentPackageIndex = -1;
        private bool _isImporting;
        private int _importedCount;
        private int _totalToImport;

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
            RequestDetectRefresh(false);
        }

        private void OnDisable()
        {
            _pendingDetectRefresh = false;
            if (_isImporting)
            {
                EditorApplication.update -= PollRequests;
            }

            EditorUtility.ClearProgressBar();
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
            EditorGUI.BeginDisabledGroup(_isImporting);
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
            EditorGUI.BeginDisabledGroup(_isImporting);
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

            if (_isImporting)
            {
                EditorGUILayout.HelpBox(
                    $"正在从 {_currentSource} 导入（{_importedCount}/{_totalToImport}）… 请等待当前包完成。",
                    MessageType.Info);
            }

            _dontShowAgain = EditorGUILayout.ToggleLeft("不再自动弹出此窗口", _dontShowAgain);

            EditorGUILayout.BeginHorizontal();
            EditorGUI.BeginDisabledGroup(_isImporting || selectedCount == 0);
            if (GUILayout.Button("导入勾选的包", GUILayout.Height(30)))
            {
                StartImportSequential();
            }

            EditorGUI.EndDisabledGroup();

            if (GUILayout.Button("取消", GUILayout.Height(30)))
            {
                CancelImport();
            }

            EditorGUILayout.EndHorizontal();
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
                else if (_hookStatus.HooksPathConfigured && _hookStatus.HookFilePresent)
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
            EditorGUI.BeginDisabledGroup(_isImporting);
            if (GUILayout.Button("一键配置 Git Hook", GUILayout.Height(26)))
            {
                InstallHook();
            }

            EditorGUI.EndDisabledGroup();

            bool canUninstall = _hookStatus != null && _hookStatus.CanUninstall;
            EditorGUI.BeginDisabledGroup(_isImporting || !canUninstall);
            if (GUILayout.Button("移除本地包检测", GUILayout.Height(26)))
            {
                UninstallHook();
            }

            EditorGUI.EndDisabledGroup();
            EditorGUILayout.EndHorizontal();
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
            EditorGUI.BeginDisabledGroup(_isImporting || localCount == 0);
            if (GUILayout.Button("将勾选的本地包改回 Git", GUILayout.Height(30)))
            {
                ConvertSelectedLocalPackages();
            }

            EditorGUI.EndDisabledGroup();

            EditorGUI.BeginDisabledGroup(_isImporting || !hasBackup);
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
            GUILayout.Label("Git 地址", EditorStyles.miniBoldLabel);
            GUILayout.Label(" ", GUILayout.Width(80));
            EditorGUILayout.EndHorizontal();
        }

        private void DrawPackageItem(int index)
        {
            var package = NonsensicalKitTrackedPackages.All[index];
            string currentUrl = package.GetUrl(_currentSource);

            EditorGUILayout.BeginVertical("box");
            EditorGUILayout.BeginHorizontal();

            EditorGUI.BeginDisabledGroup(_isImporting);
            _selected[index] = EditorGUILayout.Toggle(_selected[index], GUILayout.Width(18));
            EditorGUI.EndDisabledGroup();

            GUILayout.Label(package.DisplayName, EditorStyles.boldLabel, GUILayout.Width(96));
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
            var status = NonsensicalKitGitHookInstaller.Query(ProjectRoot);
            bool overwrite = false;
            if (status.HasConflictingHooksPath)
            {
                overwrite = EditorUtility.DisplayDialog(
                    "覆盖 hooksPath",
                    NonsensicalKitGitHookInstaller.DescribeConflictingHooksPath(status.HooksPath),
                    "覆盖并配置",
                    "取消");
                if (!overwrite)
                {
                    return;
                }
            }

            if (NonsensicalKitGitHookInstaller.TryInstall(ProjectRoot, overwrite, out string message))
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
                    "将取消 core.hooksPath=.githooks，Git 重新使用 .git/hooks。\n\n" +
                    "会把 .githooks 里拷来的钩子补回 .git/hooks（已有文件不覆盖），并删除本工具写入的检测脚本。",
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
            if (_isImporting)
            {
                EditorUtility.DisplayDialog("正在导入", "已有导入任务在进行中。", "OK");
                return;
            }

            EditorPrefs.SetBool(EditorPrefKeyDoNotAutoShow, _dontShowAgain);
            EditorPrefs.SetString(EditorPrefKeyLastSource, _currentSource.ToString());

            _importQueue.Clear();
            for (int i = 0; i < _selected.Length; i++)
            {
                if (_selected[i])
                {
                    _importQueue.Enqueue(i);
                }
            }

            if (_importQueue.Count == 0)
            {
                EditorUtility.DisplayDialog("未选择", "请先勾选至少一个要导入的包。", "OK");
                return;
            }

            _isImporting = true;
            _importedCount = 0;
            _totalToImport = _importQueue.Count;
            _currentAddRequest = null;
            _currentPackageIndex = -1;

            EditorApplication.update -= PollRequests;
            EditorApplication.update += PollRequests;

            Debug.Log($"开始顺序导入 {_totalToImport} 个包 (来源: {_currentSource})...");
            StartNextAdd();
        }

        private void StartNextAdd()
        {
            if (_importQueue.Count == 0)
            {
                CompleteImport();
                return;
            }

            _currentPackageIndex = _importQueue.Dequeue();
            string url = NonsensicalKitTrackedPackages.All[_currentPackageIndex].GetUrl(_currentSource);
            url = url.Trim();

            if (string.IsNullOrEmpty(url))
            {
                Debug.LogError($"包 {NonsensicalKitTrackedPackages.All[_currentPackageIndex].DisplayName} 的 {_currentSource} URL 为空。跳过此包。");
                _importedCount++;
                StartNextAdd();
                return;
            }

            try
            {
                _currentAddRequest = Client.Add(url);
                Debug.Log($"开始导入: {NonsensicalKitTrackedPackages.All[_currentPackageIndex].DisplayName} ({url})");
            }
            catch (Exception ex)
            {
                Debug.LogError($"请求添加包失败 ({NonsensicalKitTrackedPackages.All[_currentPackageIndex].DisplayName}): {ex.Message}");
                _currentAddRequest = null;
                _importedCount++;
                StartNextAdd();
            }
        }

        private void PollRequests()
        {
            if (!_isImporting)
            {
                return;
            }

            if (_currentAddRequest == null)
            {
                return;
            }

            if (!_currentAddRequest.IsCompleted)
            {
                float progress = Mathf.Clamp01((float)_importedCount / _totalToImport);
                EditorUtility.DisplayProgressBar(
                    "导入 Git 包",
                    $"正在导入 {NonsensicalKitTrackedPackages.All[_currentPackageIndex].DisplayName}（{_currentSource}）…",
                    progress
                );
                return;
            }

            string packageName = NonsensicalKitTrackedPackages.All[_currentPackageIndex].DisplayName;
            string url = NonsensicalKitTrackedPackages.All[_currentPackageIndex].GetUrl(_currentSource);

            if (_currentAddRequest.Status == StatusCode.Success)
            {
                Debug.Log($"<color=green>导入成功:</color> {packageName} ({url})");
                _importedCount++;
            }
            else
            {
                Debug.LogError($"<color=red>导入失败:</color> {packageName} ({url}) - {_currentAddRequest.Error?.message}");
                _importedCount++;
            }

            _currentAddRequest = null;
            StartNextAdd();
        }

        private void CompleteImport()
        {
            FinishImportProcess();
            AssetDatabase.Refresh();
            Debug.Log($"导入流程完成 (来源: {_currentSource})。成功导入 {_importedCount} / {_totalToImport} 个包。");
            EditorUtility.DisplayDialog("导入完成", $"导入任务已完成 ({_importedCount}/{_totalToImport} 成功)。请查看控制台以获得详细信息。", "OK");
            Close();
        }

        private void CancelImport()
        {
            EditorPrefs.SetBool(EditorPrefKeyDoNotAutoShow, _dontShowAgain);
            EditorPrefs.SetString(EditorPrefKeyLastSource, _currentSource.ToString());
            if (_isImporting)
            {
                FinishImportProcess();
                Debug.Log("导入任务已被用户取消。");
                EditorUtility.DisplayDialog("导入已取消", "导入任务已被取消。", "OK");
            }

            Close();
        }

        private void FinishImportProcess()
        {
            EditorApplication.update -= PollRequests;
            _isImporting = false;
            _currentAddRequest = null;
            _importQueue.Clear();
            EditorUtility.ClearProgressBar();
        }

        #endregion
    }
}
