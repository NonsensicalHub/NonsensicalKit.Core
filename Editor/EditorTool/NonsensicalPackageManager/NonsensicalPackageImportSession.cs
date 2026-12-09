using System;
using System.IO;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;
using UnityEngine;

namespace NonsensicalKit.Core.Editor
{
    /// <summary>
    /// 独立于窗口的导入会话：不使用模态进度条，跨域重载续跑，失败后等编辑器空闲再继续。
    /// </summary>
    [InitializeOnLoad]
    public static class NonsensicalPackageImportSession
    {
        private const string SessionStateKey = "NonsensicalPackageImportSession.Snapshot";

        private static NonsensicalPackageImportMachine _machine;
        private static AddRequest _request;
        private static double _addStartTime;
        private static int _framesInPhase;
        private static double _phaseStartTime;
        private static int _watchedPhase = int.MinValue;
        private static int _watchedCurrent = int.MinValue;
        private static bool _polling;
        private static bool _cancelRequested;
        private static bool _terminalHandled;
        private static int _progressId = -1;

        static NonsensicalPackageImportSession()
        {
            EditorApplication.delayCall += ResumeIfNeeded;
        }

        public static event Action Changed;

        public static bool IsRunning => _machine != null && _machine.IsRunning;

        public static bool HasFinishedResult => _machine != null && !_machine.IsRunning;

        public static bool FinishedAsWarning =>
            HasFinishedResult &&
            (_machine.Phase == NonsensicalPackageImportPhase.Aborted || _machine.Failed.Count > 0);

        public static string StatusText => BuildStatusText();

        public static float ProgressValue
        {
            get
            {
                if (_machine == null || _machine.Total <= 0)
                {
                    return 0f;
                }

                float settled = _machine.SettledCount;
                if (IsRunning && _machine.Phase == NonsensicalPackageImportPhase.Adding)
                {
                    settled += 0.45f;
                }

                return Mathf.Clamp01(settled / _machine.Total);
            }
        }

        public static string ProgressLabel
        {
            get
            {
                if (_machine == null)
                {
                    return string.Empty;
                }

                if (!IsRunning)
                {
                    return BuildSummary();
                }

                string name = GetDisplayName(_machine.CurrentIndex);
                int done = _machine.SettledCount;
                string phase = _machine.Phase == NonsensicalPackageImportPhase.Adding
                    ? "正在导入"
                    : "等待继续";
                return $"{phase} {name}（{done}/{_machine.Total}） 成功 {_machine.Succeeded.Count}  跳过 {_machine.Skipped.Count}  失败 {_machine.Failed.Count}";
            }
        }

        public static bool TryBegin(NonsensicalKitPackageHost host, int[] indices, out string error)
        {
            error = null;
            if (IsRunning)
            {
                error = "已有导入任务在进行中。";
                return false;
            }

            if (HasLiveRequest())
            {
                error = "Package Manager 仍有未完成的请求。请等待其结束，或重启 Unity 后再导入。";
                return false;
            }

            _machine = NonsensicalPackageImportMachine.Start(host, indices);
            if (_machine.Total == 0)
            {
                _machine = null;
                error = "请先勾选至少一个要导入的包。";
                return false;
            }

            _request = null;
            _cancelRequested = false;
            _terminalHandled = false;
            ResetFrameWatch();
            EditorUtility.ClearProgressBar();
            StartEditorProgress();
            Persist();
            EnsurePolling();
            RaiseChanged();
            Debug.Log($"开始顺序导入 {_machine.Total} 个包 (来源: {host})...");
            return true;
        }

        public static void RequestCancel()
        {
            if (!IsRunning)
            {
                return;
            }

            _cancelRequested = true;
            EnsurePolling();
        }

        private static void ResumeIfNeeded()
        {
            EditorUtility.ClearProgressBar();
            string json = SessionState.GetString(SessionStateKey, string.Empty);
            if (string.IsNullOrEmpty(json))
            {
                return;
            }

            NonsensicalPackageImportSnapshot snapshot;
            try
            {
                snapshot = JsonUtility.FromJson<NonsensicalPackageImportSnapshot>(json);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("无法恢复包导入会话: " + ex.Message);
                SessionState.EraseString(SessionStateKey);
                return;
            }

            var machine = NonsensicalPackageImportMachine.Restore(snapshot);
            if (!machine.IsRunning)
            {
                SessionState.EraseString(SessionStateKey);
                return;
            }

            _machine = machine;
            _request = null;
            _cancelRequested = false;
            _terminalHandled = false;
            ResetFrameWatch();
            StartEditorProgress();
            EnsurePolling();
            Debug.Log($"检测到未完成的包导入，已在域重载后继续（来源: {_machine.Host}）。");
            RaiseChanged();
            ShowImporterWindow();
        }

        private static void EnsurePolling()
        {
            if (_polling)
            {
                return;
            }

            _polling = true;
            EditorApplication.update -= Poll;
            EditorApplication.update += Poll;
        }

        private static void StopPollingIfIdle()
        {
            if (IsRunning || HasLiveRequest())
            {
                return;
            }

            if (!_polling)
            {
                return;
            }

            EditorApplication.update -= Poll;
            _polling = false;
        }

        private static void Poll()
        {
            try
            {
                if (!IsRunning)
                {
                    DrainCompletedRequestIfAbandoned();
                    StopPollingIfIdle();
                    return;
                }

                if ((int)_machine.Phase != _watchedPhase || _machine.CurrentIndex != _watchedCurrent)
                {
                    _framesInPhase = 0;
                    _phaseStartTime = EditorApplication.timeSinceStartup;
                    _watchedPhase = (int)_machine.Phase;
                    _watchedCurrent = _machine.CurrentIndex;
                }

                bool inFlight = false;
                bool completed = false;
                bool success = false;
                bool skip = false;
                if (_request != null)
                {
                    try
                    {
                        inFlight = true;
                        completed = _request.IsCompleted;
                        if (completed)
                        {
                            success = _request.Status == StatusCode.Success;
                            skip = !success && IsAlreadyEmbeddedError(GetRequestErrorMessage());
                            LogRequestOutcome(success, skip);
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning("导入请求状态丢失，将在编辑器空闲后重试当前包: " + ex.Message);
                        _request = null;
                        inFlight = false;
                        completed = false;
                    }
                }

                double elapsed = 0d;
                if (_machine.Phase == NonsensicalPackageImportPhase.Adding && _addStartTime > 0d)
                {
                    elapsed = EditorApplication.timeSinceStartup - _addStartTime;
                }

                var phaseBefore = _machine.Phase;
                int currentBefore = _machine.CurrentIndex;
                int skippedBefore = _machine.Skipped.Count;
                var context = new NonsensicalPackageImportTickContext
                {
                    EditorIdle = IsEditorIdle(),
                    RequestInFlight = inFlight,
                    RequestCompleted = completed,
                    RequestSucceeded = success,
                    ElapsedSeconds = elapsed,
                    FramesInPhase = _framesInPhase,
                    SecondsInPhase = _phaseStartTime > 0d
                        ? EditorApplication.timeSinceStartup - _phaseStartTime
                        : 0d,
                    CancelRequested = _cancelRequested,
                    CurrentUrlMissing = IsCurrentUrlMissing(),
                    CurrentAlreadyEmbedded = IsCurrentAlreadyEmbedded(),
                    RequestSkip = skip
                };

                NonsensicalPackageImportCommand command = _machine.Tick(context);
                _cancelRequested = false;
                if (_machine.Skipped.Count > skippedBefore && !skip)
                {
                    LogSkipEmbedded(currentBefore);
                }

                if (completed)
                {
                    _request = null;
                    _addStartTime = 0d;
                }

                if (command == NonsensicalPackageImportCommand.StartAdd)
                {
                    ExecuteStartAdd();
                }

                HandleTerminalState();
                Persist();
                ReportEditorProgress();
                _framesInPhase++;
                if (command != NonsensicalPackageImportCommand.Wait
                    || phaseBefore != _machine.Phase
                    || currentBefore != _machine.CurrentIndex
                    || completed
                    || !IsRunning)
                {
                    RaiseChanged();
                }

                StopPollingIfIdle();
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                EditorUtility.ClearProgressBar();
                FinishEditorProgress();
                if (_machine != null && _machine.IsRunning)
                {
                    _machine.ForceAbort("导入轮询异常: " + ex.Message);
                    HandleTerminalState();
                    Persist();
                    RaiseChanged();
                }

                StopPollingIfIdle();
            }
        }

        private static void ExecuteStartAdd()
        {
            string url = GetCurrentUrl();
            string name = GetDisplayName(_machine.CurrentIndex);
            if (string.IsNullOrEmpty(url))
            {
                _machine.NotifyAddRejected("URL 为空");
                return;
            }

            try
            {
                _request = Client.Add(url);
                _addStartTime = EditorApplication.timeSinceStartup;
                Debug.Log($"开始导入: {name} ({url})");
            }
            catch (Exception ex)
            {
                _request = null;
                _addStartTime = 0d;
                Debug.LogError($"请求添加包失败 ({name}): {ex.Message}");
                _machine.NotifyAddRejected(ex.Message);
            }
        }

        private static void HandleTerminalState()
        {
            if (_machine == null || _machine.IsRunning || _terminalHandled)
            {
                return;
            }

            _terminalHandled = true;
            EditorUtility.ClearProgressBar();
            FinishEditorProgress();
            string summary = BuildSummary();
            Debug.Log(summary);
            string captured = summary;
            EditorApplication.delayCall += () =>
            {
                EditorUtility.DisplayDialog("Nonsensical Package Manager", captured, "OK");
            };
        }

        private static void DrainCompletedRequestIfAbandoned()
        {
            if (_machine != null && _machine.IsRunning)
            {
                return;
            }

            if (_request == null)
            {
                return;
            }

            try
            {
                if (_request.IsCompleted)
                {
                    _request = null;
                }
            }
            catch
            {
                _request = null;
            }
        }

        private static bool HasLiveRequest()
        {
            if (_request == null)
            {
                return false;
            }

            try
            {
                return !_request.IsCompleted;
            }
            catch
            {
                _request = null;
                return false;
            }
        }

        private static bool IsEditorIdle()
        {
            return !EditorApplication.isCompiling
                   && !EditorApplication.isUpdating
                   && !EditorApplication.isPlayingOrWillChangePlaymode;
        }

        private static bool IsCurrentUrlMissing()
        {
            if (_machine == null || _machine.CurrentIndex < 0)
            {
                return false;
            }

            return string.IsNullOrEmpty(GetCurrentUrl());
        }

        private static bool IsCurrentAlreadyEmbedded()
        {
            if (_machine == null)
            {
                return false;
            }

            return IsEmbeddedInProject(_machine.CurrentIndex);
        }

        public static bool IsEmbeddedInProject(int index)
        {
            var packages = NonsensicalKitTrackedPackages.All;
            if (index < 0 || index >= packages.Length)
            {
                return false;
            }

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            return NonsensicalKitPackageManifestUtil.HasEmbeddedFolder(projectRoot, packages[index].PackageId);
        }

        private static bool IsAlreadyEmbeddedError(string message)
        {
            if (string.IsNullOrEmpty(message))
            {
                return false;
            }

            return message.IndexOf("already embedded", StringComparison.OrdinalIgnoreCase) >= 0
                   || message.IndexOf("must first be manually removed", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string GetRequestErrorMessage()
        {
            if (_request == null || _request.Error == null)
            {
                return string.Empty;
            }

            return _request.Error.message ?? string.Empty;
        }

        private static void LogSkipEmbedded(int index)
        {
            string name = GetDisplayName(index);
            string packageId = "#";
            var packages = NonsensicalKitTrackedPackages.All;
            if (index >= 0 && index < packages.Length)
            {
                packageId = packages[index].PackageId;
            }

            Debug.LogWarning(
                $"跳过 {name}：工程 Packages/{packageId} 是嵌入包（目录内有 package.json），Unity 不能用 Git URL 覆盖。" +
                "Git 导入缓存在 Library/PackageCache，不会当成嵌入包。若要改成 Git，请用「包检测」或先移走该目录。");
        }

        private static string GetCurrentUrl()
        {
            if (_machine == null)
            {
                return string.Empty;
            }

            int index = _machine.CurrentIndex;
            var packages = NonsensicalKitTrackedPackages.All;
            if (index < 0 || index >= packages.Length)
            {
                return string.Empty;
            }

            string url = packages[index].GetUrl(_machine.Host);
            return url == null ? string.Empty : url.Trim();
        }

        private static string GetDisplayName(int index)
        {
            var packages = NonsensicalKitTrackedPackages.All;
            if (index < 0 || index >= packages.Length)
            {
                return "#" + index;
            }

            return packages[index].DisplayName;
        }

        private static void LogRequestOutcome(bool success, bool skip)
        {
            string name = GetDisplayName(_machine.CurrentIndex);
            string url = GetCurrentUrl();
            if (success)
            {
                Debug.Log($"<color=green>导入成功:</color> {name} ({url})");
            }
            else if (skip)
            {
                LogSkipEmbedded(_machine.CurrentIndex);
            }
            else
            {
                string message = GetRequestErrorMessage();
                if (string.IsNullOrEmpty(message))
                {
                    message = "未知错误";
                }

                Debug.LogError($"<color=red>导入失败:</color> {name} ({url}) - {message}");
            }
        }

        private static string BuildStatusText()
        {
            if (_machine == null)
            {
                return string.Empty;
            }

            if (_machine.IsRunning)
            {
                string name = GetDisplayName(_machine.CurrentIndex);
                string waitHint = _machine.Phase == NonsensicalPackageImportPhase.WaitingToStart
                    ? "等待编辑器空闲后继续"
                    : "正在向 Package Manager 请求";
                return $"{waitHint}：{name}（来源 {_machine.Host}）。已成功 {_machine.Succeeded.Count}，跳过 {_machine.Skipped.Count}，失败 {_machine.Failed.Count}，共 {_machine.Total}。可点「停止导入」取消后续包。";
            }

            return BuildSummary();
        }

        private static string BuildSummary()
        {
            if (_machine == null)
            {
                return string.Empty;
            }

            var sb = new System.Text.StringBuilder();
            if (_machine.Phase == NonsensicalPackageImportPhase.Aborted)
            {
                sb.Append("导入已停止。");
                if (!string.IsNullOrEmpty(_machine.AbortReason))
                {
                    sb.Append('\n').Append(_machine.AbortReason);
                }
            }
            else
            {
                sb.Append($"导入完成：成功 {_machine.Succeeded.Count}/{_machine.Total}，跳过 {_machine.Skipped.Count}，失败 {_machine.Failed.Count}。");
            }

            AppendNamedList(sb, "成功", _machine.Succeeded);
            AppendNamedList(sb, "跳过（本地已存在）", _machine.Skipped);
            AppendNamedList(sb, "失败", _machine.Failed);
            AppendNamedList(sb, "未导入", _machine.Unattempted);
            sb.Append("详情见 Console。");
            return sb.ToString();
        }

        private static void AppendNamedList(System.Text.StringBuilder sb, string label, System.Collections.Generic.IReadOnlyList<int> indices)
        {
            if (indices == null || indices.Count == 0)
            {
                return;
            }

            sb.Append(label).Append('：');
            for (int i = 0; i < indices.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append('、');
                }

                sb.Append(GetDisplayName(indices[i]));
            }

            sb.Append('。');
        }

        private static void Persist()
        {
            if (_machine != null && _machine.IsRunning)
            {
                SessionState.SetString(SessionStateKey, JsonUtility.ToJson(_machine.ToSnapshot()));
            }
            else
            {
                SessionState.EraseString(SessionStateKey);
            }
        }

        private static void ResetFrameWatch()
        {
            _framesInPhase = 0;
            _phaseStartTime = EditorApplication.timeSinceStartup;
            _watchedPhase = int.MinValue;
            _watchedCurrent = int.MinValue;
        }

        private static void StartEditorProgress()
        {
            FinishEditorProgress();
            _progressId = Progress.Start(
                "导入 NonsensicalKit Git 包",
                ProgressLabel,
                Progress.Options.Sticky);
            Progress.RegisterCancelCallback(_progressId, () =>
            {
                RequestCancel();
                return true;
            });
            ReportEditorProgress();
        }

        private static void ReportEditorProgress()
        {
            if (_progressId < 0 || !Progress.Exists(_progressId) || _machine == null)
            {
                return;
            }

            Progress.Report(_progressId, _machine.SettledCount, _machine.Total, ProgressLabel);
        }

        private static void FinishEditorProgress()
        {
            if (_progressId < 0)
            {
                return;
            }

            if (Progress.Exists(_progressId))
            {
                Progress.Status status = Progress.Status.Succeeded;
                if (_machine != null)
                {
                    if (_machine.Phase == NonsensicalPackageImportPhase.Aborted)
                    {
                        status = Progress.Status.Canceled;
                    }
                    else if (_machine.Failed.Count > 0)
                    {
                        status = Progress.Status.Failed;
                    }
                }

                Progress.Finish(_progressId, status);
            }

            _progressId = -1;
        }

        private static void RaiseChanged()
        {
            try
            {
                Changed?.Invoke();
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }

            NonsensicalImporter[] windows = Resources.FindObjectsOfTypeAll<NonsensicalImporter>();
            for (int i = 0; i < windows.Length; i++)
            {
                if (windows[i] != null)
                {
                    windows[i].Repaint();
                }
            }
        }

        private static void ShowImporterWindow()
        {
            EditorApplication.delayCall += () =>
            {
                EditorWindow.GetWindow<NonsensicalImporter>(false, NonsensicalImporter.WindowTitle, false);
            };
        }
    }
}
