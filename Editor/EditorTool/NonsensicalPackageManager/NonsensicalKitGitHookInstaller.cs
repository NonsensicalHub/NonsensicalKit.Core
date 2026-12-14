using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace NonsensicalKit.Core.Editor
{
    public sealed class NonsensicalKitGitHookStatus
    {
        public bool IsGitRepository;
        public bool IsInstalled;
        public string ActiveHooksDirectory;
        public string HooksPath;
        public bool CanUninstall;
        public bool CanResetHooksPath;
        public string LocalHooksPath;
        public string Summary;
    }

    public static class NonsensicalGitCli
    {
        public static bool TryRun(string workingDirectory, string arguments, out string output, out string error, int timeoutMs = 20000)
        {
            output = string.Empty;
            error = string.Empty;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "git",
                    Arguments = arguments,
                    WorkingDirectory = string.IsNullOrEmpty(workingDirectory)
                        ? Environment.CurrentDirectory
                        : workingDirectory,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
                psi.EnvironmentVariables["GIT_OPTIONAL_LOCKS"] = "1";

                using (var process = Process.Start(psi))
                {
                    if (process == null)
                    {
                        error = "无法启动 git";
                        return false;
                    }

                    string stdout = process.StandardOutput.ReadToEnd();
                    string stderr = process.StandardError.ReadToEnd();
                    if (!process.WaitForExit(timeoutMs))
                    {
                        try
                        {
                            process.Kill();
                        }
                        catch
                        {
                            // ignored
                        }

                        error = "git 超时: " + arguments;
                        return false;
                    }

                    output = stdout != null ? stdout.Trim() : string.Empty;
                    error = stderr != null ? stderr.Trim() : string.Empty;
                    return process.ExitCode == 0;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static bool TryGetRemoteHash(string url, string revision, out string hash, out string error)
        {
            hash = null;
            string spec = string.IsNullOrWhiteSpace(revision) ? "HEAD" : revision.Trim();
            string arguments = "ls-remote \"" + url + "\" \"" + spec + "\"";
            if (!TryRun(null, arguments, out string output, out error, 25000))
            {
                return false;
            }

            foreach (string line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string token = line.Trim();
                int tab = token.IndexOf('\t');
                if (tab > 0)
                {
                    token = token.Substring(0, tab).Trim();
                }
                else
                {
                    int space = token.IndexOf(' ');
                    if (space > 0)
                    {
                        token = token.Substring(0, space).Trim();
                    }
                }

                if (token.Length >= 40)
                {
                    hash = token;
                    return true;
                }
            }

            error = "git ls-remote 没有返回 hash";
            return false;
        }
    }

    public static class NonsensicalKitGitHookInstaller
    {
        public const string CheckHookFileName = "nonsensicalkit-block-local-packages";
        public const string HookFileName = "pre-commit";
        public const string BeginMarker = "# BEGIN NonsensicalKit Package Manager";
        public const string EndMarker = "# END NonsensicalKit Package Manager";
        private const string HookMarker = "NonsensicalKit Package Manager";
        private const string LegacyPreviousHookFileName = "pre-commit.previous";

        public static string LocateTemplateDirectory()
        {
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string fromPackage = Path.Combine(
                projectRoot,
                "Packages",
                "com.nonsensicallab.nonsensicalkit.core",
                "Editor",
                "EditorTool",
                "NonsensicalPackageManager",
                "HookTemplate");
            if (IsTemplateDirectory(fromPackage))
            {
                return fromPackage;
            }

            string cacheRoot = Path.Combine(projectRoot, "Library", "PackageCache");
            if (Directory.Exists(cacheRoot))
            {
                foreach (string dir in Directory.GetDirectories(cacheRoot, "com.nonsensicallab.nonsensicalkit.core@*"))
                {
                    string candidate = Path.Combine(dir, "Editor", "EditorTool", "NonsensicalPackageManager", "HookTemplate");
                    if (IsTemplateDirectory(candidate))
                    {
                        return candidate;
                    }
                }
            }

            return fromPackage;
        }

        public static string LocateTemplate()
        {
            return Path.Combine(LocateTemplateDirectory(), CheckHookFileName);
        }

        public static NonsensicalKitGitHookStatus Query(string projectRoot)
        {
            var status = new NonsensicalKitGitHookStatus();
            if (!LooksLikeGitWorkTree(projectRoot))
            {
                status.Summary = "当前工程不是 Git 仓库。";
                return status;
            }

            if (!TryGetActiveHooksDirectory(projectRoot, out string hooksDir, out string hooksPath, out string gitError))
            {
                if (IsNotGitRepositoryError(gitError))
                {
                    status.Summary = "当前工程不是 Git 仓库。";
                    return status;
                }

                status.IsGitRepository = true;
                status.Summary = "无法解析 Git 钩子目录: " + gitError;
                return status;
            }

            status.IsGitRepository = true;
            status.ActiveHooksDirectory = hooksDir;
            status.HooksPath = hooksPath ?? string.Empty;
            NonsensicalGitCli.TryRun(projectRoot, "config --local --get core.hooksPath", out string localHooksPath, out _);
            status.LocalHooksPath = localHooksPath ?? string.Empty;
            status.CanResetHooksPath = !string.IsNullOrEmpty(status.LocalHooksPath);

            string preCommit = Path.Combine(hooksDir, HookFileName);
            string checkPath = Path.Combine(hooksDir, CheckHookFileName);
            string preCommitText = TryReadNormalized(preCommit);
            bool hasSnippet = HasSnippet(preCommitText);
            bool legacy = IsLegacyDispatcherContent(preCommitText);
            bool hasCheck = File.Exists(checkPath);
            status.IsInstalled = (hasSnippet || legacy) && hasCheck;
            status.CanUninstall = hasSnippet || legacy || hasCheck;

            string dirLabel = DescribeHooksDir(projectRoot, hooksDir);
            string framework = RecognizeHookFramework(hooksPath);
            if (!string.IsNullOrEmpty(framework))
            {
                dirLabel += "，" + framework;
            }

            if (status.IsInstalled)
            {
                status.Summary = "已配置（" + dirLabel + "）：项目包文件含有本地包时，提交会被拦截。同事克隆后需各自配置一次。";
            }
            else if ((hasSnippet || legacy) && !hasCheck)
            {
                status.Summary = "pre-commit 已插入检测，但缺少 " + CheckHookFileName + "，请重新一键配置。";
            }
            else
            {
                status.Summary = "未配置。一键配置会把检测写入 Git 当前使用的钩子目录（" + dirLabel +
                                 "），不修改 core.hooksPath。同事克隆后不会自动启用。";
            }

            return status;
        }

        public static bool TryInstall(string projectRoot, out string message)
        {
            var status = Query(projectRoot);
            if (!status.IsGitRepository)
            {
                message = "当前工程不是 Git 仓库，无法配置钩子。";
                return false;
            }

            string template = LocateTemplate();
            if (!File.Exists(template))
            {
                message = "找不到钩子模板: " + template;
                return false;
            }

            if (!TryGetActiveHooksDirectory(projectRoot, out string hooksDir, out string hooksPath, out string gitError))
            {
                message = "无法解析 Git 钩子目录: " + gitError;
                return false;
            }

            try
            {
                Directory.CreateDirectory(hooksDir);
                WriteHookFromTemplate(Path.Combine(hooksDir, CheckHookFileName), template);
                UpsertPreCommitSnippet(hooksDir);
            }
            catch (Exception ex)
            {
                message = "写入钩子文件失败: " + ex.Message;
                return false;
            }

            string dirLabel = DescribeHooksDir(projectRoot, hooksDir);
            message = "已把本地包检测写入 " + dirLabel + "。";
            if (!string.IsNullOrEmpty(hooksPath))
            {
                message += " 未改动 core.hooksPath（当前为 " + hooksPath + "）。";
            }
            else
            {
                message += " 未改动 core.hooksPath。";
            }

            Debug.Log(message);
            return true;
        }

        public static bool TryUninstall(string projectRoot, out string message)
        {
            var status = Query(projectRoot);
            if (!status.IsGitRepository)
            {
                message = "当前工程不是 Git 仓库，无法移除钩子。";
                return false;
            }

            if (!status.CanUninstall)
            {
                message = "未检测到本工具的本地包检测钩子。";
                return false;
            }

            if (!TryGetActiveHooksDirectory(projectRoot, out string hooksDir, out _, out string gitError))
            {
                message = "无法解析 Git 钩子目录: " + gitError;
                return false;
            }

            try
            {
                RemovePreCommitSnippet(hooksDir);
                TryDeleteFile(Path.Combine(hooksDir, CheckHookFileName));
            }
            catch (Exception ex)
            {
                message = "删除检测钩子失败: " + ex.Message;
                return false;
            }

            message = "已从 " + DescribeHooksDir(projectRoot, hooksDir) + " 移除本地包检测。未改动 core.hooksPath。";
            Debug.Log(message);
            return true;
        }

        public static bool TryResetHooksPath(string projectRoot, out string message)
        {
            var status = Query(projectRoot);
            if (!status.IsGitRepository)
            {
                message = "当前工程不是 Git 仓库，无法还原 hooksPath。";
                return false;
            }

            if (!status.CanResetHooksPath)
            {
                message = "本仓库没有设置 core.hooksPath，已经使用默认 .git/hooks。";
                return false;
            }

            string previous = status.LocalHooksPath;
            if (!NonsensicalGitCli.TryRun(projectRoot, "config --local --unset core.hooksPath", out _, out string error)
                && !IsConfigKeyMissing(error))
            {
                NonsensicalGitCli.TryRun(projectRoot, "config --local --get core.hooksPath", out string still, out _);
                if (!string.IsNullOrEmpty(still))
                {
                    message = "取消 core.hooksPath 失败: " + error;
                    return false;
                }
            }

            NonsensicalGitCli.TryRun(projectRoot, "config --get core.hooksPath", out string remaining, out _);
            message = "已取消本仓库的 core.hooksPath（原为 " + previous + "）。Git 将使用 .git/hooks。";
            if (!string.IsNullOrEmpty(remaining))
            {
                message += " 但仍有更高层配置生效：" + remaining + "。本工具只取消仓库 local 配置。";
            }

            Debug.Log(message);
            return true;
        }

        private static void UpsertPreCommitSnippet(string hooksDir)
        {
            string path = Path.Combine(hooksDir, HookFileName);
            string snippet = BuildSnippet();
            if (!File.Exists(path))
            {
                WriteHookText(path, "#!/bin/sh\n" + snippet + "\n");
                return;
            }

            string existing = NormalizeNewlines(File.ReadAllText(path));
            if (IsLegacyDispatcherContent(existing))
            {
                string text = "#!/bin/sh\n" + snippet + "\n";
                if (File.Exists(Path.Combine(hooksDir, LegacyPreviousHookFileName)))
                {
                    text += BuildPreviousRunner() + "\n";
                }

                WriteHookText(path, text);
                return;
            }

            WriteHookText(path, UpsertSnippet(existing, snippet));
        }

        private static void RemovePreCommitSnippet(string hooksDir)
        {
            string path = Path.Combine(hooksDir, HookFileName);
            if (!File.Exists(path))
            {
                return;
            }

            string existing = NormalizeNewlines(File.ReadAllText(path));
            if (IsLegacyDispatcherContent(existing))
            {
                if (File.Exists(Path.Combine(hooksDir, LegacyPreviousHookFileName)))
                {
                    WriteHookText(path, "#!/bin/sh\n" + BuildPreviousRunner() + "\n");
                }
                else
                {
                    TryDeleteFile(path);
                }

                return;
            }

            if (!HasSnippet(existing))
            {
                return;
            }

            string remaining = RemoveSnippet(existing);
            if (IsEffectivelyEmptyHook(remaining))
            {
                TryDeleteFile(path);
                return;
            }

            WriteHookText(path, remaining);
        }

        private static string UpsertSnippet(string existing, string snippet)
        {
            int begin = IndexOfMarkerLine(existing, BeginMarker);
            int end = IndexOfMarkerLine(existing, EndMarker);
            if (begin >= 0 && end >= begin)
            {
                int afterEnd = AfterLine(existing, end);
                string replaced = existing.Substring(0, begin) + snippet;
                if (!replaced.EndsWith("\n", StringComparison.Ordinal))
                {
                    replaced += "\n";
                }

                if (afterEnd < existing.Length)
                {
                    replaced += existing.Substring(afterEnd);
                }

                return replaced;
            }

            if (existing.StartsWith("#!", StringComparison.Ordinal))
            {
                int afterShebang = AfterLine(existing, 0);
                string inserted = existing.Substring(0, afterShebang) + snippet + "\n";
                if (afterShebang < existing.Length)
                {
                    inserted += existing.Substring(afterShebang);
                }

                return inserted;
            }

            return snippet + "\n" + existing;
        }

        private static string RemoveSnippet(string existing)
        {
            int begin = IndexOfMarkerLine(existing, BeginMarker);
            int end = IndexOfMarkerLine(existing, EndMarker);
            if (begin < 0 || end < begin)
            {
                return existing;
            }

            int afterEnd = AfterLine(existing, end);
            string remaining = existing.Substring(0, begin);
            if (afterEnd < existing.Length)
            {
                remaining += existing.Substring(afterEnd);
            }

            return remaining.Replace("\n\n\n", "\n\n");
        }

        private static string BuildSnippet()
        {
            return
                BeginMarker + "\n" +
                "# " + HookMarker + "\n" +
                "# Emergency bypass: git commit --no-verify\n" +
                "dir=$(dirname \"$0\")\n" +
                "check=\"$dir/" + CheckHookFileName + "\"\n" +
                "if [ -f \"$check\" ]\n" +
                "then\n" +
                "  if [ -x \"$check\" ]\n" +
                "  then\n" +
                "    \"$check\" || exit $?\n" +
                "  else\n" +
                "    sh \"$check\" || exit $?\n" +
                "  fi\n" +
                "fi\n" +
                EndMarker;
        }

        private static string BuildPreviousRunner()
        {
            return
                "dir=$(dirname \"$0\")\n" +
                "previous=\"$dir/" + LegacyPreviousHookFileName + "\"\n" +
                "if [ -f \"$previous\" ]\n" +
                "then\n" +
                "  if [ -x \"$previous\" ]\n" +
                "  then\n" +
                "    \"$previous\" \"$@\" || exit $?\n" +
                "  else\n" +
                "    sh \"$previous\" \"$@\" || exit $?\n" +
                "  fi\n" +
                "fi";
        }

        private static bool TryGetActiveHooksDirectory(
            string projectRoot,
            out string hooksDir,
            out string hooksPath,
            out string error)
        {
            hooksDir = null;
            hooksPath = string.Empty;
            NonsensicalGitCli.TryRun(projectRoot, "config --get core.hooksPath", out hooksPath, out _);
            if (string.IsNullOrEmpty(hooksPath))
            {
                hooksPath = string.Empty;
            }

            if (!NonsensicalGitCli.TryRun(projectRoot, "rev-parse --git-path hooks", out string path, out error)
                || string.IsNullOrEmpty(path))
            {
                return false;
            }

            string full = Path.IsPathRooted(path) ? path : Path.Combine(projectRoot, path);
            try
            {
                hooksDir = Path.GetFullPath(full);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }

            return true;
        }

        private static string TryReadNormalized(string path)
        {
            if (!File.Exists(path))
            {
                return string.Empty;
            }

            try
            {
                return NormalizeNewlines(File.ReadAllText(path));
            }
            catch
            {
                return string.Empty;
            }
        }

        private static bool HasSnippet(string text)
        {
            return !string.IsNullOrEmpty(text)
                   && IndexOfMarkerLine(text, BeginMarker) >= 0
                   && IndexOfMarkerLine(text, EndMarker) >= 0;
        }

        private static bool IsLegacyDispatcherContent(string text)
        {
            return !string.IsNullOrEmpty(text)
                   && text.IndexOf(HookMarker, StringComparison.Ordinal) >= 0
                   && text.IndexOf(CheckHookFileName, StringComparison.Ordinal) >= 0
                   && text.IndexOf("run_hook", StringComparison.Ordinal) >= 0
                   && text.IndexOf(BeginMarker, StringComparison.Ordinal) < 0;
        }

        private static bool IsEffectivelyEmptyHook(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return true;
            }

            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#!", StringComparison.Ordinal))
                {
                    continue;
                }

                return false;
            }

            return true;
        }

        private static int IndexOfMarkerLine(string text, string marker)
        {
            int i = 0;
            while (i < text.Length)
            {
                int newline = text.IndexOf('\n', i);
                int lineEnd = newline < 0 ? text.Length : newline;
                string line = text.Substring(i, lineEnd - i).TrimEnd('\r');
                if (string.Equals(line, marker, StringComparison.Ordinal))
                {
                    return i;
                }

                if (newline < 0)
                {
                    break;
                }

                i = newline + 1;
            }

            return -1;
        }

        private static int AfterLine(string text, int lineStart)
        {
            int newline = text.IndexOf('\n', lineStart);
            return newline < 0 ? text.Length : newline + 1;
        }

        private static string DescribeHooksDir(string projectRoot, string hooksDir)
        {
            try
            {
                string full = Path.GetFullPath(hooksDir);
                string root = Path.GetFullPath(projectRoot)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                {
                    string rel = full.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    return string.IsNullOrEmpty(rel) ? "." : rel.Replace('\\', '/');
                }

                return full.Replace('\\', '/');
            }
            catch
            {
                return hooksDir;
            }
        }

        private static bool LooksLikeGitWorkTree(string projectRoot)
        {
            if (string.IsNullOrEmpty(projectRoot))
            {
                return false;
            }

            string git = Path.Combine(projectRoot, ".git");
            return Directory.Exists(git) || File.Exists(git);
        }

        private static bool IsNotGitRepositoryError(string error)
        {
            return !string.IsNullOrEmpty(error)
                   && error.IndexOf("not a git repository", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsConfigKeyMissing(string error)
        {
            return !string.IsNullOrEmpty(error)
                   && (error.IndexOf("no such", StringComparison.OrdinalIgnoreCase) >= 0
                       || error.IndexOf("which is not", StringComparison.OrdinalIgnoreCase) >= 0
                       || error.IndexOf("could not unset", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static bool IsTemplateDirectory(string directory)
        {
            return Directory.Exists(directory)
                   && File.Exists(Path.Combine(directory, CheckHookFileName));
        }

        private static string RecognizeHookFramework(string hooksPath)
        {
            if (string.IsNullOrEmpty(hooksPath))
            {
                return null;
            }

            string normalized = hooksPath.Trim().Replace('\\', '/').ToLowerInvariant();
            if (normalized.IndexOf("husky", StringComparison.Ordinal) >= 0)
            {
                return "Husky";
            }

            if (normalized.IndexOf("lefthook", StringComparison.Ordinal) >= 0)
            {
                return "lefthook";
            }

            if (normalized.IndexOf("simple-git-hooks", StringComparison.Ordinal) >= 0)
            {
                return "simple-git-hooks";
            }

            return null;
        }

        private static void WriteHookFromTemplate(string dest, string templatePath)
        {
            string text = NormalizeNewlines(File.ReadAllText(templatePath));
            if (!text.StartsWith("#!/bin/sh", StringComparison.Ordinal))
            {
                text = "#!/bin/sh\n" + text;
            }

            WriteHookText(dest, text);
        }

        private static void WriteHookText(string dest, string text)
        {
            File.WriteAllText(dest, NormalizeNewlines(text), new UTF8Encoding(false));
            TryMakeExecutable(dest);
        }

        private static void TryDeleteFile(string path)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        private static string NormalizeNewlines(string text)
        {
            return text == null ? string.Empty : text.Replace("\r\n", "\n").Replace('\r', '\n');
        }

        private static void TryMakeExecutable(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return;
            }

            if (Application.platform == RuntimePlatform.WindowsEditor)
            {
                return;
            }

            string quoted = "'" + path.Replace("'", "'\\''") + "'";
            if (!TryRunChmod("/bin/chmod", "+x -- " + quoted))
            {
                TryRunChmod("chmod", "+x -- " + quoted);
            }
        }

        private static bool TryRunChmod(string fileName, string arguments)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using (var process = Process.Start(psi))
                {
                    if (process == null)
                    {
                        return false;
                    }

                    process.StandardOutput.ReadToEnd();
                    process.StandardError.ReadToEnd();
                    return process.WaitForExit(5000) && process.ExitCode == 0;
                }
            }
            catch
            {
                return false;
            }
        }
    }
}
