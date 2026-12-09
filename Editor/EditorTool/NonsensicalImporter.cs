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
    /// Unity Editor 窗口，用于批量导入预定义的 Git 包，支持从 GitCode 或 GitHub 获取。
    /// </summary>
    public class NonsensicalImporter : EditorWindow
    {
        #region Constants and Fields

        /// <summary>
        /// EditorPrefs 键，用于存储是否不再自动弹出窗口的设置。
        /// </summary>
        private const string EditorPrefKeyDoNotAutoShow = "NonsensicalImporter_DoNotAutoShow";

        /// <summary>
        /// EditorPrefs 键，用于存储上次选择的数据源（GitCode 或 GitHub）。
        /// </summary>
        private const string EditorPrefKeyLastSource = "NonsensicalImporter_LastSource";

        /// <summary>
        /// 单个包请求的最长等待时间（秒）。UPM 在网络不通时会长时间挂起，需要主动超时推进。
        /// </summary>
        private const float RequestTimeoutSeconds = 120f;

        // --- SessionState 键：用于域重载后恢复导入状态 ---

        private const string SessionKeyIsImporting = "NonsensicalImporter_IsImporting";
        private const string SessionKeyQueue = "NonsensicalImporter_Queue";
        private const string SessionKeyImportedCount = "NonsensicalImporter_ImportedCount";
        private const string SessionKeyTotalToImport = "NonsensicalImporter_TotalToImport";
        private const string SessionKeyCurrentIndex = "NonsensicalImporter_CurrentIndex";
        private const string SessionKeyRequestStartTime = "NonsensicalImporter_RequestStartTime";
        private const string SessionKeySource = "NonsensicalImporter_Source";

        /// <summary>
        /// 数据源枚举。
        /// </summary>
        private enum DataSource
        {
            GitCode,
            GitHub
        }

        /// <summary>
        /// 预定义的固定包列表 (名称, GitCode URL, GitHub URL)。
        /// </summary>
        private static readonly (string name, string gitCodeUrl, string gitHubUrl)[] FixedPackages =
            new (string, string, string)[]
            {
                ("Core", "https://gitcode.com/NonsensicalLab/NonsensicalKit.Core.git",
                    "https://github.com/NonsensicalHub/NonsensicalKit.Core.git"),
                ("UGUI", "https://gitcode.com/NonsensicalLab/NonsensicalKit.UGUI.git",
                    "https://github.com/NonsensicalHub/NonsensicalKit.UGUI.git"),
                ("WebGL", "https://gitcode.com/NonsensicalLab/NonsensicalKit.WebGL.git",
                    "https://github.com/NonsensicalHub/NonsensicalKit.WebGL.git"),
                ("DigitalTwin", "https://gitcode.com/NonsensicalLab/NonsensicalKit.DigitalTwin.git",
                    "https://github.com/NonsensicalHub/NonsensicalKit.DigitalTwin.git"),
                ("Simulation", "https://gitcode.com/NonsensicalLab/NonsensicalKit.Simulation.git",
                    "https://github.com/NonsensicalHub/NonsensicalKit.Simulation.git"),
            };

        /// <summary>
        /// 当前选中的数据源。
        /// </summary>
        private DataSource _currentSource = DataSource.GitCode;

        /// <summary>
        /// 跟踪每个包是否被选中导入的布尔数组。
        /// </summary>
        private bool[] _selected;

        /// <summary>
        /// 滚动视图的位置。
        /// </summary>
        private Vector2 _scrollPosition;

        /// <summary>
        /// 用户是否选择了“不再自动弹出”选项。
        /// </summary>
        private bool _dontShowAgain = false;

        // --- 导入队列和状态管理 ---

        /// <summary>
        /// 待导入包的索引队列。
        /// </summary>
        private readonly Queue<int> _importQueue = new Queue<int>();

        /// <summary>
        /// 当前正在进行的 Add 请求。
        /// </summary>
        private AddRequest _currentAddRequest = null;

        /// <summary>
        /// 当前正在导入的包在 FixedPackages 中的索引。
        /// </summary>
        private int _currentPackageIndex = -1;

        /// <summary>
        /// 标记是否正在进行导入流程。
        /// </summary>
        private bool _isImporting = false;

        /// <summary>
        /// 已成功导入的包数量。
        /// </summary>
        private int _importedCount = 0;

        /// <summary>
        /// 总共需要导入的包数量。
        /// </summary>
        private int _totalToImport = 0;

        /// <summary>
        /// 当前请求开始时间（EditorApplication.timeSinceStartup），用于超时判断。
        /// </summary>
        private float _currentRequestStartTime;

        #endregion

        #region Menu Item and Initialization

        /// <summary>
        /// 在 Unity Editor 菜单中添加 "NonsensicalKit/Importer" 项，用于手动打开窗口。
        /// </summary>
        [MenuItem("Tools/NonsensicalKit/Importer", false, 30)]
        public static void ShowWindowManual()
        {
            GetWindow<NonsensicalImporter>(true, "Nonsensical Importer", true).Show();
        }

        /// <summary>
        /// 在 Unity Editor 启动时运行一次。检查是否已安装核心包，如果没有且用户未禁用，则自动弹出窗口。
        /// </summary>
        [InitializeOnLoadMethod]
        private static void InitializeOnLoad()
        {
            // 使用 delayCall 确保在 Editor 初始化完成后执行
            EditorApplication.delayCall += () =>
            {
                // 检查是否已存在任何 NonsensicalKit 包
                string[] packagePaths = new string[]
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
                    // Application.dataPath 是 Assets 文件夹的路径
                    string fullPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", relativePath));
                    if (Directory.Exists(fullPath))
                    {
                        anyPackageExists = true;
                        break;
                    }
                }

                // 如果没有已安装的包，并且用户没有选择“不再显示”
                if (!anyPackageExists && !EditorPrefs.GetBool(EditorPrefKeyDoNotAutoShow, false))
                {
                    var window = GetWindow<NonsensicalImporter>(true, "Nonsensical Importer", true);
                    // 居中显示窗口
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

        /// <summary>
        /// 当窗口启用时调用。初始化选中状态和设置。
        /// </summary>
        private void OnEnable()
        {
            // 初始化选中数组，默认全部选中
            _selected = new bool[FixedPackages.Length];
            for (int i = 0; i < _selected.Length; i++)
            {
                _selected[i] = true;
            }

            // 从 EditorPrefs 加载“不再显示”设置
            _dontShowAgain = EditorPrefs.GetBool(EditorPrefKeyDoNotAutoShow, false);

            // 从 EditorPrefs 加载上次选择的数据源
            string lastSourceStr = EditorPrefs.GetString(EditorPrefKeyLastSource, DataSource.GitCode.ToString());
            if (Enum.TryParse(lastSourceStr, out DataSource lastSource))
            {
                _currentSource = lastSource;
            }
            else
            {
                _currentSource = DataSource.GitCode; // 默认
            }

            // 域重载后恢复未完成的导入任务（重载会清掉 update 订阅和请求对象）
            RestoreImportState();
        }

        /// <summary>
        /// 当窗口禁用或关闭时调用。清理正在进行的导入任务和进度条。
        /// </summary>
        private void OnDisable()
        {
            if (_isImporting)
            {
                EditorApplication.update -= PollRequests;
            }

            EditorUtility.ClearProgressBar();
        }

        #endregion

        #region GUI

        /// <summary>
        /// 绘制窗口的 GUI。
        /// </summary>
        private void OnGUI()
        {
            GUILayout.Space(6);
            EditorGUILayout.LabelField("导入以下 Git 包", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox("勾选要导入的包，然后点击 'Import Selected'。", MessageType.Info);

            GUILayout.Space(6);

            // 数据源选项卡
            EditorGUI.BeginChangeCheck();
            string[] sourceNames = Enum.GetNames(typeof(DataSource));
            _currentSource = (DataSource)GUILayout.Toolbar((int)_currentSource, sourceNames);
            if (EditorGUI.EndChangeCheck())
            {
                // 保存用户选择的数据源
                EditorPrefs.SetString(EditorPrefKeyLastSource, _currentSource.ToString());
            }

            GUILayout.Space(6);

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("全选/反选", GUILayout.Width(100)))
            {
                ToggleAllSelections();
            }

            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();

            GUILayout.Space(6);
            _scrollPosition = EditorGUILayout.BeginScrollView(_scrollPosition);

            if (FixedPackages.Length == 0)
            {
                EditorGUILayout.HelpBox("当前没有配置任何固定包。", MessageType.Warning);
            }
            else
            {
                for (int i = 0; i < FixedPackages.Length; i++)
                {
                    DrawPackageItem(i);
                }
            }

            EditorGUILayout.EndScrollView();

            GUILayout.Space(6);
            EditorGUILayout.BeginHorizontal();
            _dontShowAgain = EditorGUILayout.ToggleLeft("不再自动弹出此窗口", _dontShowAgain, GUILayout.Width(200));

            EditorGUI.BeginDisabledGroup(_isImporting); // 导入时禁用按钮
            if (GUILayout.Button("Import Selected", GUILayout.Height(30)))
            {
                StartImportSequential();
            }

            EditorGUI.EndDisabledGroup();

            if (GUILayout.Button("Cancel", GUILayout.Height(30)))
            {
                CancelImport();
            }

            EditorGUILayout.EndHorizontal();

            if (_isImporting)
            {
                GUILayout.Space(8);
                EditorGUILayout.HelpBox($"正在从 {_currentSource} 导入 ({_importedCount}/{_totalToImport})... 请等待当前包完成。",
                    MessageType.Info);
            }

            GUILayout.FlexibleSpace();
        }

        /// <summary>
        /// 绘制单个包的 GUI 项。
        /// </summary>
        private void DrawPackageItem(int index)
        {
            EditorGUILayout.BeginVertical("box");
            EditorGUILayout.BeginHorizontal();

            EditorGUI.BeginChangeCheck();
            _selected[index] = EditorGUILayout.Toggle(_selected[index], GUILayout.Width(18));

            EditorGUILayout.LabelField(FixedPackages[index].name, EditorStyles.boldLabel);
            GUILayout.FlexibleSpace();

            string currentUrl = _currentSource == DataSource.GitCode
                ? FixedPackages[index].gitCodeUrl
                : FixedPackages[index].gitHubUrl;
            if (GUILayout.Button("复制 URL", GUILayout.Width(80)))
            {
                EditorGUIUtility.systemCopyBuffer = currentUrl;
                ShowNotification(new GUIContent("已复制 URL 到剪贴板"), 1.5f); // 1.5秒后自动消失
            }

            EditorGUILayout.EndHorizontal();
            EditorGUILayout.SelectableLabel(currentUrl, EditorStyles.miniLabel, GUILayout.Height(18));
            EditorGUILayout.EndVertical();
            GUILayout.Space(4);
        }

        /// <summary>
        /// 切换所有包的选中状态。
        /// </summary>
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

            bool newState = !allSelected; // 如果全选则反选，否则全选
            for (int i = 0; i < _selected.Length; i++)
            {
                _selected[i] = newState;
            }
        }

        #endregion

        #region Import Logic

        /// <summary>
        /// 启动顺序导入流程。
        /// </summary>
        private void StartImportSequential()
        {
            if (_isImporting)
            {
                EditorUtility.DisplayDialog("正在导入", "已有导入任务在进行中。", "OK");
                return;
            }

            // 保存设置
            EditorPrefs.SetBool(EditorPrefKeyDoNotAutoShow, _dontShowAgain);
            EditorPrefs.SetString(EditorPrefKeyLastSource, _currentSource.ToString());

            // 准备导入队列
            _importQueue.Clear();
            for (int i = 0; i < _selected.Length; i++)
            {
                if (_selected[i]) // 只要选中就加入队列，URL在实际导入时再取
                {
                    _importQueue.Enqueue(i);
                }
            }

            if (_importQueue.Count == 0)
            {
                EditorUtility.DisplayDialog("未选择", "请先勾选至少一个要导入的包。", "OK");
                return;
            }

            // 初始化导入状态
            _isImporting = true;
            _importedCount = 0;
            _totalToImport = _importQueue.Count;
            _currentAddRequest = null;
            _currentPackageIndex = -1;

            // 注册 Update 回调以轮询请求状态
            EditorApplication.update -= PollRequests; // 确保只注册一次
            EditorApplication.update += PollRequests;

            Debug.Log($"开始顺序导入 {_totalToImport} 个包 (来源: {_currentSource})...");
            SaveImportState();
            StartNextAdd();
        }

        /// <summary>
        /// 开始导入队列中的下一个包。
        /// </summary>
        private void StartNextAdd()
        {
            if (_importQueue.Count == 0)
            {
                _currentPackageIndex = -1;
                CompleteImport();
                return;
            }

            _currentPackageIndex = _importQueue.Dequeue();
            string url = GetCurrentUrl(_currentPackageIndex);

            if (string.IsNullOrEmpty(url))
            {
                Debug.LogError($"包 {FixedPackages[_currentPackageIndex].name} 的 {_currentSource} URL 为空。跳过此包。");
                _importedCount++;
                _currentPackageIndex = -1;
                StartNextAdd();
                return;
            }

            // 已安装的包直接跳过，避免重复 Add 触发 UPM 整轮依赖解析（网络上表现为长时间卡住）
            string packageIdentifier = GetPackageIdentifier(url);
            if (!string.IsNullOrEmpty(packageIdentifier) && IsPackageInstalled(packageIdentifier))
            {
                Debug.Log($"<color=green>跳过已安装的包:</color> {FixedPackages[_currentPackageIndex].name} ({packageIdentifier})");
                _importedCount++;
                _currentPackageIndex = -1;
                SaveImportState();
                StartNextAdd();
                return;
            }

            try
            {
                _currentAddRequest = Client.Add(url);
                _currentRequestStartTime = (float)EditorApplication.timeSinceStartup;
                Debug.Log($"开始导入: {FixedPackages[_currentPackageIndex].name} ({url})");
                SaveImportState();
            }
            catch (Exception ex)
            {
                Debug.LogError($"请求添加包失败 ({FixedPackages[_currentPackageIndex].name}): {ex.Message}");
                _currentAddRequest = null;
                _currentPackageIndex = -1;
                _importedCount++;
                SaveImportState();
                StartNextAdd();
            }
        }

        /// <summary>
        /// 在 EditorApplication.update 中调用，用于轮询当前请求的状态。
        /// </summary>
        private void PollRequests()
        {
            if (!_isImporting) return;

            if (_currentAddRequest == null)
            {
                // 如果没有当前请求，可能是在 StartNextAdd 中刚设置完或出错，等待下一帧
                return;
            }

            string packageName = FixedPackages[_currentPackageIndex].name;
            float elapsed = (float)EditorApplication.timeSinceStartup - _currentRequestStartTime;

            if (!_currentAddRequest.IsCompleted)
            {
                // 超时保护：UPM 的 AddRequest 无法取消，但不再等待，直接处理下一个包
                if (elapsed > RequestTimeoutSeconds)
                {
                    Debug.LogError($"<color=red>导入超时:</color> {packageName} 等待超过 {RequestTimeoutSeconds:F0} 秒，跳过并继续下一个包。请检查网络或 UPM 代理设置。");
                    _currentAddRequest = null;
                    _currentPackageIndex = -1;
                    _importedCount++;
                    SaveImportState();
                    StartNextAdd();
                    return;
                }

                // 阶段进度：当前包按 0.5 计权，首包完成前也能看到推进；同时显示等待秒数
                float progress = Mathf.Clamp01((_importedCount + 0.5f) / Mathf.Max(1, _totalToImport));
                EditorUtility.DisplayProgressBar(
                    "Importing Git Packages",
                    $"正在导入 {packageName}（第 {_importedCount + 1}/{_totalToImport} 个，来源 {_currentSource}）... 已等待 {elapsed:F0} 秒",
                    progress
                );
                return;
            }

            // 请求已完成
            string url = GetCurrentUrl(_currentPackageIndex);

            if (_currentAddRequest.Status == StatusCode.Success)
            {
                Debug.Log($"<color=green>导入成功:</color> {packageName} ({url})");
            }
            else
            {
                Debug.LogError($"<color=red>导入失败:</color> {packageName} ({url}) - {_currentAddRequest.Error?.message}");
            }

            // 即使失败也计入已处理，继续下一个
            _importedCount++;
            _currentAddRequest = null;
            _currentPackageIndex = -1;
            SaveImportState();
            StartNextAdd();
        }

        /// <summary>
        /// 完成所有导入任务。
        /// </summary>
        private void CompleteImport()
        {
            FinishImportProcess();
            AssetDatabase.Refresh(); // 刷新资源数据库
            Debug.Log($"导入流程完成 (来源: {_currentSource})。成功导入 {_importedCount} / {_totalToImport} 个包。");
            EditorUtility.DisplayDialog("导入完成", $"导入任务已完成 ({_importedCount}/{_totalToImport} 成功)。请查看控制台以获得详细信息。", "OK");
            Close(); // 完成后关闭窗口
        }

        /// <summary>
        /// 取消当前导入任务。
        /// </summary>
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

        /// <summary>
        /// 清理导入过程中的状态和回调。
        /// </summary>
        private void FinishImportProcess()
        {
            EditorApplication.update -= PollRequests;
            _isImporting = false;
            _currentAddRequest = null;
            _currentPackageIndex = -1;
            _importQueue.Clear();
            ClearImportState();
            EditorUtility.ClearProgressBar();
        }

        /// <summary>
        /// 获取当前数据源下指定包的 URL。
        /// </summary>
        private string GetCurrentUrl(int index)
        {
            string url = _currentSource == DataSource.GitCode
                ? FixedPackages[index].gitCodeUrl
                : FixedPackages[index].gitHubUrl;
            return url == null ? string.Empty : url.Trim();
        }

        /// <summary>
        /// 从 Git URL 推导 Unity 包名，例如 NonsensicalKit.Core.git -> com.nonsensicallab.nonsensicalkit.core。
        /// </summary>
        private static string GetPackageIdentifier(string url)
        {
            int lastSlash = url.LastIndexOf('/');
            string repo = lastSlash >= 0 ? url.Substring(lastSlash + 1) : url;
            if (repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
                repo = repo.Substring(0, repo.Length - 4);

            int dot = repo.IndexOf('.');
            string shortName = dot > 0 ? repo.Substring(dot + 1) : repo;
            return string.IsNullOrEmpty(shortName)
                ? string.Empty
                : "com.nonsensicallab.nonsensicalkit." + shortName.ToLowerInvariant();
        }

        /// <summary>
        /// 检查包是否已安装（包括 embedded、file: 和 git 来源）。
        /// </summary>
        private static bool IsPackageInstalled(string packageIdentifier)
        {
            foreach (var info in UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages())
            {
                if (string.Equals(info.name, packageIdentifier, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// 将当前导入状态写入 SessionState，供域重载后恢复。
        /// </summary>
        private void SaveImportState()
        {
            SessionState.SetBool(SessionKeyIsImporting, _isImporting);
            SessionState.SetInt(SessionKeyImportedCount, _importedCount);
            SessionState.SetInt(SessionKeyTotalToImport, _totalToImport);
            SessionState.SetInt(SessionKeyCurrentIndex, _currentPackageIndex);
            SessionState.SetFloat(SessionKeyRequestStartTime, _currentRequestStartTime);
            SessionState.SetString(SessionKeySource, _currentSource.ToString());
            SessionState.SetString(SessionKeyQueue, string.Join(",", _importQueue.ToArray()));
        }

        /// <summary>
        /// 域重载后恢复导入状态：重建队列并重新发起当前包的请求。
        /// UPM 对同一包的 Add 是幂等的，重新发起不会造成重复安装。
        /// </summary>
        private void RestoreImportState()
        {
            if (!SessionState.GetBool(SessionKeyIsImporting, false))
                return;

            _isImporting = true;
            _importedCount = SessionState.GetInt(SessionKeyImportedCount, 0);
            _totalToImport = SessionState.GetInt(SessionKeyTotalToImport, 0);
            string source = SessionState.GetString(SessionKeySource, DataSource.GitCode.ToString());
            if (Enum.TryParse(source, out DataSource restoredSource))
                _currentSource = restoredSource;

            _importQueue.Clear();
            string queue = SessionState.GetString(SessionKeyQueue, string.Empty);
            if (!string.IsNullOrEmpty(queue))
            {
                foreach (string part in queue.Split(','))
                {
                    if (int.TryParse(part, out int index))
                        _importQueue.Enqueue(index);
                }
            }

            int currentIndex = SessionState.GetInt(SessionKeyCurrentIndex, -1);
            _currentPackageIndex = currentIndex;
            if (currentIndex >= 0 && currentIndex < FixedPackages.Length)
            {
                // 旧请求对象已随域重载失效，重新发起 Add；已安装的包会被 UPM 直接判定成功
                string url = GetCurrentUrl(currentIndex);
                try
                {
                    _currentAddRequest = Client.Add(url);
                    _currentRequestStartTime = (float)EditorApplication.timeSinceStartup;
                    Debug.Log($"域重载后恢复导入: {FixedPackages[currentIndex].name} ({url})");
                }
                catch (Exception ex)
                {
                    Debug.LogError($"恢复导入请求失败 ({FixedPackages[currentIndex].name}): {ex.Message}");
                    _currentAddRequest = null;
                    _currentPackageIndex = -1;
                    _importedCount++;
                }
            }
            else
            {
                // 重载恰好发生在两个包之间：没有待轮询的请求，直接推进队列
                _currentPackageIndex = -1;
            }

            EditorApplication.update -= PollRequests;
            EditorApplication.update += PollRequests;
            Debug.Log($"已恢复导入任务（{_importedCount}/{_totalToImport}），继续处理剩余包。");

            if (_currentAddRequest == null && _importQueue.Count > 0)
                StartNextAdd();
            else if (_currentAddRequest == null && _importQueue.Count == 0)
                CompleteImport();
        }

        /// <summary>
        /// 清除 SessionState 中的导入状态。
        /// </summary>
        private static void ClearImportState()
        {
            SessionState.EraseBool(SessionKeyIsImporting);
            SessionState.EraseString(SessionKeyQueue);
            SessionState.EraseInt(SessionKeyImportedCount);
            SessionState.EraseInt(SessionKeyTotalToImport);
            SessionState.EraseInt(SessionKeyCurrentIndex);
            SessionState.EraseFloat(SessionKeyRequestStartTime);
            SessionState.EraseString(SessionKeySource);
        }

        #endregion
    }
}
