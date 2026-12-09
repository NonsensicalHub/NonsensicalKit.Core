using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace NonsensicalKit.Core.Editor
{
    public static class NonsensicalKitPackageBackup
    {
        public static string GetDirectory(string projectRoot)
        {
            return Path.Combine(projectRoot, "Library", "NonsensicalPackageManager", "backup");
        }

        public static bool Exists(string projectRoot)
        {
            return File.Exists(Path.Combine(GetDirectory(projectRoot), "manifest.json"));
        }

        public static bool SaveIfEmpty(string projectRoot, out string error)
        {
            if (Exists(projectRoot))
            {
                error = null;
                return true;
            }

            return Save(projectRoot, out error);
        }

        public static bool Save(string projectRoot, out string error)
        {
            error = null;
            try
            {
                string dir = GetDirectory(projectRoot);
                Directory.CreateDirectory(dir);

                string manifestPath = Path.Combine(projectRoot, "Packages", "manifest.json");
                if (!File.Exists(manifestPath))
                {
                    error = "找不到 Packages/manifest.json";
                    return false;
                }

                File.Copy(manifestPath, Path.Combine(dir, "manifest.json"), true);

                string lockPath = Path.Combine(projectRoot, "Packages", "packages-lock.json");
                if (File.Exists(lockPath))
                {
                    File.Copy(lockPath, Path.Combine(dir, "packages-lock.json"), true);
                }

                File.WriteAllText(Path.Combine(dir, "info.txt"), DateTime.Now.ToString("o") + Environment.NewLine);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static bool TryRestore(string projectRoot, out string error)
        {
            error = null;
            if (!Exists(projectRoot))
            {
                error = "没有可恢复的备份。备份在 Library/NonsensicalPackageManager/backup/，清 Library 后会丢失。";
                return false;
            }

            try
            {
                string dir = GetDirectory(projectRoot);
                string packagesDir = Path.Combine(projectRoot, "Packages");
                Directory.CreateDirectory(packagesDir);

                File.Copy(Path.Combine(dir, "manifest.json"), Path.Combine(packagesDir, "manifest.json"), true);

                string backupLock = Path.Combine(dir, "packages-lock.json");
                if (File.Exists(backupLock))
                {
                    File.Copy(backupLock, Path.Combine(packagesDir, "packages-lock.json"), true);
                }

                Directory.Delete(dir, true);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }

    public static class NonsensicalKitPackageManifestUtil
    {
        public static NonsensicalKitPackageSourceKind Classify(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return NonsensicalKitPackageSourceKind.Missing;
            }

            string trimmed = value.Trim();
            if (trimmed.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                return NonsensicalKitPackageSourceKind.Local;
            }

            if (trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("git@", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("git://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase))
            {
                return NonsensicalKitPackageSourceKind.Git;
            }

            return NonsensicalKitPackageSourceKind.Other;
        }

        /// <summary>
        /// Unity 所说的 embedded：工程 <c>Packages/包名</c> 下有 package.json。
        /// Git 导入缓存在 Library/PackageCache，不会命中这里。
        /// </summary>
        public static bool HasEmbeddedFolder(string projectRoot, string packageId)
        {
            if (string.IsNullOrEmpty(projectRoot) || string.IsNullOrEmpty(packageId))
            {
                return false;
            }

            if (packageId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                return false;
            }

            string packagesRoot = Path.GetFullPath(Path.Combine(projectRoot, "Packages"));
            string folder = Path.GetFullPath(Path.Combine(packagesRoot, packageId));
            string prefix = packagesRoot.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                ? packagesRoot
                : packagesRoot + Path.DirectorySeparatorChar;
            if (!folder.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(folder, packagesRoot, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return Directory.Exists(folder) && File.Exists(Path.Combine(folder, "package.json"));
        }

        public static bool TryGetDependency(string manifestJson, string packageId, out string value)
        {
            value = null;
            if (string.IsNullOrEmpty(manifestJson) || string.IsNullOrEmpty(packageId))
            {
                return false;
            }

            Match match = Regex.Match(
                manifestJson,
                "\"" + Regex.Escape(packageId) + "\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"");
            if (!match.Success)
            {
                return false;
            }

            value = UnescapeJsonString(match.Groups[1].Value);
            return true;
        }

        public static bool TrySetDependency(string manifestJson, string packageId, string newValue, out string result)
        {
            result = manifestJson;
            if (string.IsNullOrEmpty(manifestJson) || string.IsNullOrEmpty(packageId))
            {
                return false;
            }

            var regex = new Regex("(\"" + Regex.Escape(packageId) + "\"\\s*:\\s*\")((?:\\\\.|[^\"\\\\])*)(\")");
            if (!regex.IsMatch(manifestJson))
            {
                return false;
            }

            result = regex.Replace(
                manifestJson,
                m => m.Groups[1].Value + EscapeJsonString(newValue) + m.Groups[3].Value,
                1);
            return !string.Equals(result, manifestJson, StringComparison.Ordinal);
        }

        public static List<NonsensicalKitPackageStatus> Inspect(string manifestJson)
        {
            var list = new List<NonsensicalKitPackageStatus>(NonsensicalKitTrackedPackages.All.Length);
            foreach (var package in NonsensicalKitTrackedPackages.All)
            {
                bool found = TryGetDependency(manifestJson, package.PackageId, out string value);
                list.Add(new NonsensicalKitPackageStatus
                {
                    Package = package,
                    CurrentValue = found ? value : null,
                    Kind = found ? Classify(value) : NonsensicalKitPackageSourceKind.Missing
                });
            }

            return list;
        }

        public static List<NonsensicalKitPackageStatus> InspectProject(string projectRoot)
        {
            string manifestPath = Path.Combine(projectRoot, "Packages", "manifest.json");
            if (!File.Exists(manifestPath))
            {
                return Inspect(string.Empty);
            }

            return Inspect(File.ReadAllText(manifestPath));
        }

        public static string RewriteLockPackage(string lockJson, string packageId, string gitUrl, string hash)
        {
            if (string.IsNullOrEmpty(lockJson) || string.IsNullOrEmpty(packageId))
            {
                return lockJson;
            }

            int keyIndex = IndexOfObjectPackageKey(lockJson, packageId);
            if (keyIndex < 0)
            {
                return lockJson;
            }

            int brace = lockJson.IndexOf('{', keyIndex);
            if (brace < 0)
            {
                return lockJson;
            }

            int end = FindMatchingBrace(lockJson, brace);
            if (end < 0)
            {
                return lockJson;
            }

            string block = lockJson.Substring(brace, end - brace + 1);
            string updated = RewriteLockBlock(block, gitUrl, hash);
            return lockJson.Substring(0, brace) + updated + lockJson.Substring(end + 1);
        }

        public static NonsensicalKitConvertResult ConvertToGit(
            string projectRoot,
            IEnumerable<string> packageIds,
            NonsensicalKitPackageHost host,
            IReadOnlyDictionary<string, string> revisions,
            Func<string, string, string> hashProvider)
        {
            var result = new NonsensicalKitConvertResult();
            string manifestPath = Path.Combine(projectRoot, "Packages", "manifest.json");
            if (!File.Exists(manifestPath))
            {
                result.Message = "找不到 Packages/manifest.json";
                return result;
            }

            if (!NonsensicalKitPackageBackup.SaveIfEmpty(projectRoot, out string backupError))
            {
                result.Message = "备份失败: " + backupError;
                return result;
            }

            string manifest = File.ReadAllText(manifestPath);
            string lockPath = Path.Combine(projectRoot, "Packages", "packages-lock.json");
            string lockJson = File.Exists(lockPath) ? File.ReadAllText(lockPath) : null;

            var selected = new HashSet<string>(packageIds ?? Array.Empty<string>());
            foreach (var package in NonsensicalKitTrackedPackages.All)
            {
                if (!selected.Contains(package.PackageId))
                {
                    continue;
                }

                if (!TryGetDependency(manifest, package.PackageId, out string current) ||
                    Classify(current) != NonsensicalKitPackageSourceKind.Local)
                {
                    continue;
                }

                string revision = null;
                if (revisions != null)
                {
                    revisions.TryGetValue(package.PackageId, out revision);
                }

                string baseUrl = package.GetUrl(host);
                string gitUrl = NonsensicalKitTrackedPackage.BuildGitUrl(baseUrl, revision);
                if (!TrySetDependency(manifest, package.PackageId, gitUrl, out manifest))
                {
                    continue;
                }

                string hash = hashProvider != null
                    ? hashProvider(baseUrl, string.IsNullOrWhiteSpace(revision) ? null : revision.Trim())
                    : null;

                if (!string.IsNullOrEmpty(lockJson))
                {
                    lockJson = RewriteLockPackage(lockJson, package.PackageId, gitUrl, hash);
                }

                result.ChangedPackageIds.Add(package.PackageId);
            }

            if (result.ChangedPackageIds.Count == 0)
            {
                result.Message = "没有可改写的本地包。";
                return result;
            }

            File.WriteAllText(manifestPath, manifest);
            if (!string.IsNullOrEmpty(lockJson) && File.Exists(lockPath))
            {
                File.WriteAllText(lockPath, lockJson);
            }

            result.Success = true;
            result.Message = "已改写 " + result.ChangedPackageIds.Count + " 个包。";
            return result;
        }

        private static string RewriteLockBlock(string block, string gitUrl, string hash)
        {
            block = ReplaceOnce(
                block,
                "\"version\"\\s*:\\s*\"(?:\\\\.|[^\"\\\\])*\"",
                "\"version\": \"" + EscapeJsonString(gitUrl) + "\"");

            block = ReplaceOnce(block, "\"source\"\\s*:\\s*\"[^\"]*\"", "\"source\": \"git\"");

            if (string.IsNullOrEmpty(hash))
            {
                return block;
            }

            if (Regex.IsMatch(block, "\"hash\"\\s*:"))
            {
                return ReplaceOnce(
                    block,
                    "\"hash\"\\s*:\\s*\"[^\"]*\"",
                    "\"hash\": \"" + EscapeJsonString(hash) + "\"");
            }

            return new Regex("(\"source\"\\s*:\\s*\"git\")(\\s*,)?").Replace(
                block,
                m => m.Groups[1].Value + ",\n      \"hash\": \"" + EscapeJsonString(hash) + "\"" + m.Groups[2].Value,
                1);
        }

        private static string ReplaceOnce(string input, string pattern, string replacement)
        {
            return new Regex(pattern).Replace(input, replacement, 1);
        }

        private static int IndexOfObjectPackageKey(string json, string packageId)
        {
            string needle = "\"" + packageId + "\"";
            int start = 0;
            while (start < json.Length)
            {
                int index = json.IndexOf(needle, start, StringComparison.Ordinal);
                if (index < 0)
                {
                    return -1;
                }

                int cursor = index + needle.Length;
                while (cursor < json.Length && char.IsWhiteSpace(json[cursor]))
                {
                    cursor++;
                }

                if (cursor < json.Length && json[cursor] == ':')
                {
                    cursor++;
                    while (cursor < json.Length && char.IsWhiteSpace(json[cursor]))
                    {
                        cursor++;
                    }

                    if (cursor < json.Length && json[cursor] == '{')
                    {
                        return index;
                    }
                }

                start = index + needle.Length;
            }

            return -1;
        }

        private static int FindMatchingBrace(string json, int openBrace)
        {
            int depth = 0;
            bool inString = false;
            bool escape = false;
            for (int i = openBrace; i < json.Length; i++)
            {
                char c = json[i];
                if (inString)
                {
                    if (escape)
                    {
                        escape = false;
                    }
                    else if (c == '\\')
                    {
                        escape = true;
                    }
                    else if (c == '"')
                    {
                        inString = false;
                    }

                    continue;
                }

                if (c == '"')
                {
                    inString = true;
                }
                else if (c == '{')
                {
                    depth++;
                }
                else if (c == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        return i;
                    }
                }
            }

            return -1;
        }

        private static string EscapeJsonString(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            var builder = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                switch (c)
                {
                    case '\\':
                        builder.Append("\\\\");
                        break;
                    case '"':
                        builder.Append("\\\"");
                        break;
                    case '\n':
                        builder.Append("\\n");
                        break;
                    case '\r':
                        builder.Append("\\r");
                        break;
                    case '\t':
                        builder.Append("\\t");
                        break;
                    default:
                        builder.Append(c);
                        break;
                }
            }

            return builder.ToString();
        }

        private static string UnescapeJsonString(string value)
        {
            if (string.IsNullOrEmpty(value) || value.IndexOf('\\') < 0)
            {
                return value;
            }

            var builder = new StringBuilder(value.Length);
            bool escape = false;
            foreach (char c in value)
            {
                if (escape)
                {
                    builder.Append(c == 'n' ? '\n' : c == 'r' ? '\r' : c == 't' ? '\t' : c);
                    escape = false;
                }
                else if (c == '\\')
                {
                    escape = true;
                }
                else
                {
                    builder.Append(c);
                }
            }

            return builder.ToString();
        }
    }
}
