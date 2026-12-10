using System;
using System.Collections.Generic;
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
        public bool HookFilePresent;
        public string HooksPath;
        public bool HooksPathConfigured;
        public bool HasConflictingHooksPath;
        public bool CanUninstall;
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
        public const string HooksDirectoryName = ".githooks";
        public const string HookFileName = "pre-commit";
        public const string CheckHookFileName = "nonsensicalkit-block-local-packages";
        public const string PreviousHookFileName = "pre-commit.previous";
        private const string HookMarker = "NonsensicalKit Package Manager";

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
            string hookPath = Path.Combine(projectRoot, HooksDirectoryName, HookFileName);
            string checkPath = Path.Combine(projectRoot, HooksDirectoryName, CheckHookFileName);
            bool ourHook = IsOurHook(hookPath);
            status.HookFilePresent = ourHook && File.Exists(checkPath);

            if (!LooksLikeGitWorkTree(projectRoot))
            {
                status.IsGitRepository = false;
                status.Summary = "当前工程不是 Git 仓库。";
                return status;
            }

            bool gotHooksPath = NonsensicalGitCli.TryRun(
                projectRoot,
                "config --local --get core.hooksPath",
                out string hooksPath,
                out string gitError);
            if (!gotHooksPath && IsNotGitRepositoryError(gitError))
            {
                status.IsGitRepository = false;
                status.Summary = "当前工程不是 Git 仓库。";
                return status;
            }

            status.IsGitRepository = true;
            status.HooksPath = gotHooksPath ? hooksPath : string.Empty;
            status.HooksPathConfigured = IsProjectHooksPath(projectRoot, status.HooksPath);
            status.HasConflictingHooksPath = !string.IsNullOrEmpty(status.HooksPath) && !status.HooksPathConfigured;
            status.CanUninstall = status.HooksPathConfigured
                                  || ourHook
                                  || File.Exists(checkPath);

            if (status.HooksPathConfigured && status.HookFilePresent)
            {
                status.Summary = "已配置：项目包文件含有本地包时，提交会被拦截。";
            }
            else if (status.HasConflictingHooksPath)
            {
                status.Summary = DescribeConflictingHooksPath(status.HooksPath);
            }
            else if (File.Exists(hookPath) && !ourHook)
            {
                status.Summary = ".githooks/pre-commit 已存在且不是本工具入口，一键配置不会覆盖。" +
                                 "若需拦截本地包，请在该文件中调用 " + CheckHookFileName +
                                 "，或先移走冲突文件再配置。";
            }
            else if (status.HooksPathConfigured && File.Exists(hookPath) && !File.Exists(checkPath))
            {
                status.Summary = "core.hooksPath 已指向 .githooks，但缺少 " + CheckHookFileName + "，请重新一键配置。";
            }
            else if (status.HookFilePresent)
            {
                status.Summary = "已有 .githooks 钩子文件，但 core.hooksPath 尚未指向它。";
            }
            else
            {
                status.Summary = "未配置。";
            }

            return status;
        }

        public static bool TryInstall(string projectRoot, bool overwriteExistingHooksPath, out string message)
        {
            var status = Query(projectRoot);
            if (!status.IsGitRepository)
            {
                message = "当前工程不是 Git 仓库，无法配置钩子。";
                return false;
            }

            if (status.HasConflictingHooksPath && !overwriteExistingHooksPath)
            {
                message = DescribeConflictingHooksPath(status.HooksPath);
                return false;
            }

            string templateDir = LocateTemplateDirectory();
            string checkTemplate = Path.Combine(templateDir, CheckHookFileName);
            string dispatcherTemplate = Path.Combine(templateDir, HookFileName);
            if (!File.Exists(checkTemplate) || !File.Exists(dispatcherTemplate))
            {
                message = "找不到钩子模板: " + templateDir;
                return false;
            }

            string destDir = Path.Combine(projectRoot, HooksDirectoryName);
            int copiedCount;
            string previousNote;
            bool keptForeignPreCommit;
            var skipped = new List<string>();
            try
            {
                Directory.CreateDirectory(destDir);
                copiedCount = CopyExistingGitHooks(projectRoot, destDir, skipped, out previousNote);
                WriteOurHooks(destDir, templateDir, skipped, out keptForeignPreCommit);
            }
            catch (Exception ex)
            {
                message = "写入钩子文件失败: " + ex.Message;
                return false;
            }

            if (!NonsensicalGitCli.TryRun(projectRoot, "config core.hooksPath " + HooksDirectoryName, out _, out string error))
            {
                message = "git config 失败: " + error;
                return false;
            }

            message = "已配置 Git 钩子（core.hooksPath=.githooks）。";
            if (copiedCount > 0)
            {
                message += " 已从 .git/hooks 复制 " + copiedCount + " 个已有钩子。";
            }

            if (!string.IsNullOrEmpty(previousNote))
            {
                message += " " + previousNote;
            }

            if (skipped.Count > 0)
            {
                message += " 已跳过覆盖已有文件: " + string.Join("、", UniqueNames(skipped)) + "。";
            }

            if (keptForeignPreCommit)
            {
                message += " 现有 pre-commit 不是本工具入口，且 " + PreviousHookFileName +
                           " 已存在，未覆盖。请在现有入口中调用 " + CheckHookFileName + "。";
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

            if (status.HasConflictingHooksPath)
            {
                message = "core.hooksPath 当前为 " + status.HooksPath + "，不是本工具配置的 .githooks，未改动。";
                return false;
            }

            if (!status.CanUninstall)
            {
                message = "未检测到本工具的本地包检测钩子。";
                return false;
            }

            int restored;
            try
            {
                restored = RestoreHooksToGitDir(projectRoot);
            }
            catch (Exception ex)
            {
                message = "恢复 .git/hooks 失败: " + ex.Message;
                return false;
            }

            if (status.HooksPathConfigured)
            {
                if (!NonsensicalGitCli.TryRun(projectRoot, "config --local --unset core.hooksPath", out _, out string error)
                    && !IsConfigKeyMissing(error)
                    && Query(projectRoot).HooksPathConfigured)
                {
                    message = "取消 core.hooksPath 失败: " + error;
                    return false;
                }
            }

            try
            {
                RemoveOurHookFiles(projectRoot);
            }
            catch (Exception ex)
            {
                message = "已取消 hooksPath，但删除检测脚本失败: " + ex.Message;
                return false;
            }

            message = "已移除本地包检测，Git 重新使用 .git/hooks。";
            if (restored > 0)
            {
                message += " 已把 " + restored + " 个钩子补回 .git/hooks（已有文件未覆盖）。";
            }

            Debug.Log(message);
            return true;
        }

        public static string DescribeConflictingHooksPath(string hooksPath)
        {
            string tool = RecognizeHookFramework(hooksPath);
            string toolText = string.IsNullOrEmpty(tool) ? string.Empty : "（" + tool + "）";
            return
                "Git 同时只会使用一个 core.hooksPath。当前为 " + hooksPath + toolText + "。\n\n" +
                "一键配置会改成 .githooks，之后不再执行 " + hooksPath + " 里的钩子。\n" +
                "本工具只会从 .git/hooks 复制已有钩子，不会从该目录复制。\n\n" +
                "若正在用 Husky、lefthook 等框架，请取消，把包检测接到现有钩子里。";
        }

        private static bool IsProjectHooksPath(string projectRoot, string hooksPath)
        {
            if (string.IsNullOrEmpty(hooksPath))
            {
                return false;
            }

            string normalized = hooksPath.Trim().TrimEnd('/', '\\');
            if (string.Equals(normalized, HooksDirectoryName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            string expected = Path.GetFullPath(Path.Combine(projectRoot, HooksDirectoryName));
            try
            {
                return string.Equals(Path.GetFullPath(normalized), expected, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static int CopyExistingGitHooks(
            string projectRoot,
            string destDir,
            List<string> skipped,
            out string previousNote)
        {
            previousNote = null;
            if (!TryGetDefaultGitHooksDirectory(projectRoot, out string sourceDir))
            {
                return 0;
            }

            if (SameDirectory(sourceDir, destDir))
            {
                return 0;
            }

            int copied = 0;
            foreach (string source in Directory.GetFiles(sourceDir))
            {
                string name = Path.GetFileName(source);
                if (string.IsNullOrEmpty(name) || IsSampleHook(name))
                {
                    continue;
                }

                if (string.Equals(name, PreviousHookFileName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, CheckHookFileName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (string.Equals(name, HookFileName, StringComparison.OrdinalIgnoreCase))
                {
                    bool skippedExisting;
                    if (PreservePreviousPreCommit(source, destDir, out skippedExisting))
                    {
                        previousNote = "原 .git/hooks/pre-commit 已保存为 " + PreviousHookFileName + " 并串联执行。";
                    }
                    else if (skippedExisting)
                    {
                        skipped.Add(PreviousHookFileName);
                    }

                    continue;
                }

                string dest = Path.Combine(destDir, name);
                if (File.Exists(dest))
                {
                    skipped.Add(name);
                    continue;
                }

                File.Copy(source, dest);
                TryMakeExecutable(dest);
                copied++;
            }

            return copied;
        }

        private static void WriteOurHooks(
            string destDir,
            string templateDir,
            List<string> skipped,
            out bool keptForeignPreCommit)
        {
            keptForeignPreCommit = false;
            string dest = Path.Combine(destDir, HookFileName);
            string previous = Path.Combine(destDir, PreviousHookFileName);
            string checkDest = Path.Combine(destDir, CheckHookFileName);

            if (!File.Exists(dest))
            {
                WriteHookFromTemplate(dest, Path.Combine(templateDir, HookFileName));
            }
            else if (IsOurHook(dest))
            {
                skipped.Add(HookFileName);
            }
            else if (!File.Exists(previous))
            {
                File.Move(dest, previous);
                TryMakeExecutable(previous);
                WriteHookFromTemplate(dest, Path.Combine(templateDir, HookFileName));
            }
            else
            {
                keptForeignPreCommit = true;
                skipped.Add(HookFileName);
            }

            if (!File.Exists(checkDest) || IsOurHook(checkDest))
            {
                WriteHookFromTemplate(checkDest, Path.Combine(templateDir, CheckHookFileName));
            }
            else
            {
                skipped.Add(CheckHookFileName);
            }
        }

        private static void WriteHookFromTemplate(string dest, string templatePath)
        {
            string text = File.ReadAllText(templatePath).Replace("\r\n", "\n").Replace('\r', '\n');
            if (!text.StartsWith("#!/bin/sh", StringComparison.Ordinal))
            {
                text = "#!/bin/sh\n" + text;
            }

            File.WriteAllText(dest, text, new UTF8Encoding(false));
            TryMakeExecutable(dest);
        }

        private static bool PreservePreviousPreCommit(string source, string destDir, out bool skippedExisting)
        {
            skippedExisting = false;
            if (IsOurHook(source))
            {
                return false;
            }

            string previous = Path.Combine(destDir, PreviousHookFileName);
            if (File.Exists(previous))
            {
                skippedExisting = true;
                TryMakeExecutable(previous);
                return false;
            }

            File.Copy(source, previous);
            TryMakeExecutable(previous);
            return true;
        }

        private static bool TryGetDefaultGitHooksDirectory(string projectRoot, out string hooksDir)
        {
            hooksDir = null;
            if (!NonsensicalGitCli.TryRun(projectRoot, "rev-parse --git-common-dir", out string common, out _)
                || string.IsNullOrEmpty(common))
            {
                return false;
            }

            string full = Path.IsPathRooted(common) ? common : Path.Combine(projectRoot, common);
            try
            {
                full = Path.GetFullPath(full);
            }
            catch
            {
                return false;
            }

            hooksDir = Path.Combine(full, "hooks");
            return Directory.Exists(hooksDir);
        }

        private static bool IsOurHook(string path)
        {
            if (!File.Exists(path))
            {
                return false;
            }

            try
            {
                return File.ReadAllText(path).IndexOf(HookMarker, StringComparison.Ordinal) >= 0;
            }
            catch
            {
                return false;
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

        private static int RestoreHooksToGitDir(string projectRoot)
        {
            string sourceDir = Path.Combine(projectRoot, HooksDirectoryName);
            if (!Directory.Exists(sourceDir))
            {
                return 0;
            }

            string destDir;
            if (!TryGetDefaultGitHooksDirectory(projectRoot, out destDir))
            {
                string gitDir = Path.Combine(projectRoot, ".git");
                if (!Directory.Exists(gitDir))
                {
                    return 0;
                }

                destDir = Path.Combine(gitDir, "hooks");
            }

            if (SameDirectory(sourceDir, destDir))
            {
                return 0;
            }

            Directory.CreateDirectory(destDir);
            int restored = 0;
            foreach (string source in Directory.GetFiles(sourceDir))
            {
                string name = Path.GetFileName(source);
                if (string.IsNullOrEmpty(name) || IsSampleHook(name))
                {
                    continue;
                }

                if (string.Equals(name, CheckHookFileName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string destName = name;
                if (string.Equals(name, PreviousHookFileName, StringComparison.OrdinalIgnoreCase))
                {
                    destName = HookFileName;
                }
                else if (string.Equals(name, HookFileName, StringComparison.OrdinalIgnoreCase))
                {
                    if (IsOurHook(source))
                    {
                        continue;
                    }
                }

                string dest = Path.Combine(destDir, destName);
                if (File.Exists(dest))
                {
                    continue;
                }

                File.Copy(source, dest);
                TryMakeExecutable(dest);
                restored++;
            }

            return restored;
        }

        private static void RemoveOurHookFiles(string projectRoot)
        {
            string destDir = Path.Combine(projectRoot, HooksDirectoryName);
            TryDeleteFile(Path.Combine(destDir, CheckHookFileName));
            string dispatcher = Path.Combine(destDir, HookFileName);
            if (IsOurHook(dispatcher))
            {
                TryDeleteFile(dispatcher);
            }
        }

        private static void TryDeleteFile(string path)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        private static bool IsSampleHook(string fileName)
        {
            return !string.IsNullOrEmpty(fileName)
                   && fileName.EndsWith(".sample", StringComparison.OrdinalIgnoreCase);
        }

        private static bool SameDirectory(string left, string right)
        {
            try
            {
                return string.Equals(
                    Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static bool IsTemplateDirectory(string directory)
        {
            return Directory.Exists(directory)
                   && File.Exists(Path.Combine(directory, HookFileName))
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

            return "第三方钩子目录";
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

        private static List<string> UniqueNames(List<string> names)
        {
            var unique = new List<string>();
            foreach (string name in names)
            {
                if (!string.IsNullOrEmpty(name) && !unique.Contains(name))
                {
                    unique.Add(name);
                }
            }

            return unique;
        }
    }
}
