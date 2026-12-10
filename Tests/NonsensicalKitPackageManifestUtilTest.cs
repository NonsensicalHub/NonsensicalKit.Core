using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using NUnit.Framework;

namespace NonsensicalKit.Core.Editor.Tests
{
    public class NonsensicalKitPackageManifestUtilTest
    {
        private static readonly string SampleManifest = @"{
  ""dependencies"": {
    ""com.nonsensicallab.nonsensicalkit.core"": ""file:G:/UnityWorkspace/NonsensicalLab/NonsensicalLab/Packages/com.nonsensicallab.nonsensicalkit.core"",
    ""com.nonsensicallab.nonsensicalkit.digitaltwin"": ""https://gitcode.com/NonsensicalLab/NonsensicalKit.DigitalTwin.git"",
    ""com.nonsensicallab.nonsensicalkit.simulation"": ""file:G:/UnityWorkspace/NonsensicalLab/NonsensicalLab/Packages/com.nonsensicallab.nonsensicalkit.simulation"",
    ""com.nonsensicallab.nonsensicalkit.ugui"": ""https://gitcode.com/NonsensicalLab/NonsensicalKit.UGUI.git"",
    ""com.unity.ugui"": ""2.0.0""
  }
}
";

        private static readonly string SampleGitManifest = @"{
  ""dependencies"": {
    ""com.nonsensicallab.nonsensicalkit.core"": ""https://gitcode.com/NonsensicalLab/NonsensicalKit.Core.git"",
    ""com.nonsensicallab.nonsensicalkit.ugui"": ""https://gitcode.com/NonsensicalLab/NonsensicalKit.UGUI.git"",
    ""com.unity.ugui"": ""2.0.0""
  }
}
";

        private static readonly string SampleGitLock = @"{
  ""dependencies"": {
    ""com.nonsensicallab.nonsensicalkit.core"": {
      ""version"": ""https://gitcode.com/NonsensicalLab/NonsensicalKit.Core.git"",
      ""depth"": 0,
      ""source"": ""git"",
      ""dependencies"": {},
      ""hash"": ""0123456789abcdef0123456789abcdef01234567""
    }
  }
}
";

        private static readonly string SampleLock = @"{
  ""dependencies"": {
    ""com.nonsensicallab.nonsensicalkit.core"": {
      ""version"": ""file:G:/UnityWorkspace/NonsensicalLab/NonsensicalLab/Packages/com.nonsensicallab.nonsensicalkit.core"",
      ""depth"": 0,
      ""source"": ""local"",
      ""dependencies"": {
        ""com.unity.cinemachine"": ""2.10.3""
      }
    },
    ""com.nonsensicallab.nonsensicalkit.digitaltwin"": {
      ""version"": ""https://gitcode.com/NonsensicalLab/NonsensicalKit.DigitalTwin.git"",
      ""depth"": 0,
      ""source"": ""git"",
      ""dependencies"": {
        ""com.nonsensicallab.nonsensicalkit.core"": ""1.0.7""
      },
      ""hash"": ""aab24caf7f80d470db6b7493d24e61791da5e3fd""
    },
    ""com.nonsensicallab.nonsensicalkit.simulation"": {
      ""version"": ""file:G:/UnityWorkspace/NonsensicalLab/NonsensicalLab/Packages/com.nonsensicallab.nonsensicalkit.simulation"",
      ""depth"": 0,
      ""source"": ""local"",
      ""dependencies"": {
        ""com.nonsensicallab.nonsensicalkit.core"": ""1.0.7"",
        ""com.nonsensicallab.nonsensicalkit.digitaltwin"": ""1.2.0""
      }
    }
  }
}
";

        [Test]
        public void Catalog_ContainsFiveTrackedPackages()
        {
            Assert.AreEqual(5, NonsensicalKitTrackedPackages.All.Length);
            Assert.AreEqual("com.nonsensicallab.nonsensicalkit.core", NonsensicalKitTrackedPackages.All[0].PackageId);
            Assert.AreEqual("com.nonsensicallab.nonsensicalkit.simulation", NonsensicalKitTrackedPackages.All[4].PackageId);
        }

        [Test]
        public void Classify_DetectsLocalGitAndMissing()
        {
            Assert.AreEqual(NonsensicalKitPackageSourceKind.Local,
                NonsensicalKitPackageManifestUtil.Classify(@"file:G:/pkg"));
            Assert.AreEqual(NonsensicalKitPackageSourceKind.Git,
                NonsensicalKitPackageManifestUtil.Classify("https://gitcode.com/NonsensicalLab/NonsensicalKit.Core.git"));
            Assert.AreEqual(NonsensicalKitPackageSourceKind.Git,
                NonsensicalKitPackageManifestUtil.Classify("https://github.com/org/repo.git#v1.0.8"));
            Assert.AreEqual(NonsensicalKitPackageSourceKind.Missing,
                NonsensicalKitPackageManifestUtil.Classify(null));
            Assert.AreEqual(NonsensicalKitPackageSourceKind.Other,
                NonsensicalKitPackageManifestUtil.Classify("1.0.8"));
        }

        [Test]
        public void HasEmbeddedFolder_IgnoresEmptyDirAndPackageCacheLayout()
        {
            string root = Path.Combine(Path.GetTempPath(), "nk-embed-" + Guid.NewGuid().ToString("N"));
            string packageId = "com.nonsensicallab.nonsensicalkit.webgl";
            try
            {
                string packages = Path.Combine(root, "Packages");
                string cache = Path.Combine(root, "Library", "PackageCache", packageId + "@abc");
                string emptyEmbed = Path.Combine(packages, packageId);
                Directory.CreateDirectory(cache);
                File.WriteAllText(Path.Combine(cache, "package.json"), "{}");
                Directory.CreateDirectory(emptyEmbed);

                Assert.IsFalse(NonsensicalKitPackageManifestUtil.HasEmbeddedFolder(root, packageId));

                File.WriteAllText(Path.Combine(emptyEmbed, "package.json"), "{}");
                Assert.IsTrue(NonsensicalKitPackageManifestUtil.HasEmbeddedFolder(root, packageId));
            }
            finally
            {
                TryDeleteDirectory(root);
            }
        }

        [Test]
        public void Inspect_MarksLocalAndGitPackages()
        {
            var statuses = NonsensicalKitPackageManifestUtil.Inspect(SampleManifest);
            Assert.AreEqual(5, statuses.Count);

            Assert.AreEqual(NonsensicalKitPackageSourceKind.Local, Find(statuses, "core").Kind);
            Assert.AreEqual(NonsensicalKitPackageSourceKind.Git, Find(statuses, "ugui").Kind);
            Assert.AreEqual(NonsensicalKitPackageSourceKind.Missing, Find(statuses, "webgl").Kind);
            Assert.AreEqual(NonsensicalKitPackageSourceKind.Local, Find(statuses, "simulation").Kind);
        }

        [Test]
        public void SetDependency_ReplacesOnlyTargetAndPreservesOthers()
        {
            string gitUrl = "https://gitcode.com/NonsensicalLab/NonsensicalKit.Core.git";
            bool changed = NonsensicalKitPackageManifestUtil.TrySetDependency(SampleManifest, "com.nonsensicallab.nonsensicalkit.core", gitUrl, out string result);
            Assert.IsTrue(changed);
            Assert.IsTrue(result.Contains("\"com.nonsensicallab.nonsensicalkit.core\": \"" + gitUrl + "\""));
            Assert.IsTrue(result.Contains("file:G:/UnityWorkspace/NonsensicalLab/NonsensicalLab/Packages/com.nonsensicallab.nonsensicalkit.simulation"));
            Assert.IsFalse(result.Contains("file:G:/UnityWorkspace/NonsensicalLab/NonsensicalLab/Packages/com.nonsensicallab.nonsensicalkit.core\""));
        }

        [Test]
        public void SetDependency_MissingPackage_ReturnsFalse()
        {
            bool changed = NonsensicalKitPackageManifestUtil.TrySetDependency(SampleManifest, "com.nonsensicallab.nonsensicalkit.webgl", "https://example.com/a.git", out string result);
            Assert.IsFalse(changed);
            Assert.AreEqual(SampleManifest, result);
        }

        [Test]
        public void BuildGitUrl_EmptyRevisionIsLatest()
        {
            const string baseUrl = "https://gitcode.com/NonsensicalLab/NonsensicalKit.Core.git";
            Assert.AreEqual(baseUrl, NonsensicalKitTrackedPackage.BuildGitUrl(baseUrl, ""));
            Assert.AreEqual(baseUrl, NonsensicalKitTrackedPackage.BuildGitUrl(baseUrl, "  "));
            Assert.AreEqual(baseUrl + "#v1.0.8", NonsensicalKitTrackedPackage.BuildGitUrl(baseUrl, "v1.0.8"));
        }

        [Test]
        public void RewriteLock_ConvertsLocalBlockToGitAndInsertsHash()
        {
            string gitUrl = "https://gitcode.com/NonsensicalLab/NonsensicalKit.Simulation.git";
            string hash = "0123456789abcdef0123456789abcdef01234567";
            string result = NonsensicalKitPackageManifestUtil.RewriteLockPackage(SampleLock, "com.nonsensicallab.nonsensicalkit.simulation", gitUrl, hash);

            Assert.IsTrue(result.Contains("\"version\": \"" + gitUrl + "\""));
            Assert.IsTrue(result.Contains("\"source\": \"git\""));
            Assert.IsTrue(result.Contains("\"hash\": \"" + hash + "\""));
            Assert.IsFalse(result.Contains("file:G:/UnityWorkspace/NonsensicalLab/NonsensicalLab/Packages/com.nonsensicallab.nonsensicalkit.simulation"));
            Assert.IsTrue(result.Contains("\"source\": \"local\""));
            Assert.IsTrue(result.Contains("com.nonsensicallab.nonsensicalkit.core\": \"1.0.7\""));
            Assert.IsTrue(result.Contains("aab24caf7f80d470db6b7493d24e61791da5e3fd"));
        }

        [Test]
        public void Backup_SaveIfEmpty_DoesNotOverwrite_AndRestoreRoundtrip()
        {
            string root = CreateTempProject(SampleManifest, SampleLock);
            try
            {
                Assert.IsFalse(NonsensicalKitPackageBackup.Exists(root));
                Assert.IsTrue(NonsensicalKitPackageBackup.SaveIfEmpty(root, out string saveError), saveError);
                Assert.IsTrue(NonsensicalKitPackageBackup.Exists(root));

                File.WriteAllText(Path.Combine(root, "Packages", "manifest.json"), "{ \"dependencies\": {} }");
                File.WriteAllText(Path.Combine(root, "Packages", "packages-lock.json"), "{ \"dependencies\": {} }");

                Assert.IsTrue(NonsensicalKitPackageBackup.SaveIfEmpty(root, out saveError), saveError);

                Assert.IsTrue(NonsensicalKitPackageBackup.TryRestore(root, out string restoreError), restoreError);
                Assert.AreEqual(SampleManifest, File.ReadAllText(Path.Combine(root, "Packages", "manifest.json")));
                Assert.AreEqual(SampleLock, File.ReadAllText(Path.Combine(root, "Packages", "packages-lock.json")));
                Assert.IsFalse(NonsensicalKitPackageBackup.Exists(root));
            }
            finally
            {
                TryDeleteDirectory(root);
            }
        }

        [Test]
        public void ConvertToGit_RewritesOnlySelectedLocalPackages()
        {
            string root = CreateTempProject(SampleManifest, SampleLock);
            try
            {
                var ids = new[] { "com.nonsensicallab.nonsensicalkit.core", "com.nonsensicallab.nonsensicalkit.simulation" };
                var revisions = new Dictionary<string, string>
                {
                    { "com.nonsensicallab.nonsensicalkit.core", "" },
                    { "com.nonsensicallab.nonsensicalkit.simulation", "v1.2.0" }
                };

                var result = NonsensicalKitPackageManifestUtil.ConvertToGit(
                    root,
                    ids,
                    NonsensicalKitPackageHost.GitCode,
                    revisions,
                    (url, revision) => revision == "v1.2.0" ? "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa" : "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");

                Assert.IsTrue(result.Success, result.Message);
                Assert.AreEqual(2, result.ChangedPackageIds.Count);
                Assert.IsTrue(NonsensicalKitPackageBackup.Exists(root));

                string manifest = File.ReadAllText(Path.Combine(root, "Packages", "manifest.json"));
                Assert.IsTrue(manifest.Contains("https://gitcode.com/NonsensicalLab/NonsensicalKit.Core.git\""));
                Assert.IsTrue(manifest.Contains("https://gitcode.com/NonsensicalLab/NonsensicalKit.Simulation.git#v1.2.0\""));
                Assert.IsTrue(manifest.Contains("https://gitcode.com/NonsensicalLab/NonsensicalKit.UGUI.git"));

                string lockJson = File.ReadAllText(Path.Combine(root, "Packages", "packages-lock.json"));
                Assert.IsTrue(lockJson.Contains("\"hash\": \"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\""));
                Assert.IsTrue(lockJson.Contains("\"hash\": \"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\""));
            }
            finally
            {
                TryDeleteDirectory(root);
            }
        }

        [Test]
        public void BackupDirectory_IsUnderLibrary()
        {
            string dir = NonsensicalKitPackageBackup.GetDirectory("X:/proj");
            StringAssert.Contains("Library", dir);
            StringAssert.Contains("NonsensicalPackageManager", dir);
            StringAssert.DoesNotContain("Assets", dir);
            StringAssert.DoesNotContain("Packages" + Path.DirectorySeparatorChar, dir.Replace('/', Path.DirectorySeparatorChar));
        }

        [Test]
        public void PreCommitHook_BlocksWhenProjectPackageFilesContainLocal()
        {
            if (!TryRunGit(null, "version", out _, out _))
            {
                Assert.Ignore("本机没有 git，跳过钩子集成测试。");
            }

            string templateDir = NonsensicalKitGitHookInstaller.LocateTemplateDirectory();
            Assert.IsTrue(
                File.Exists(Path.Combine(templateDir, NonsensicalKitGitHookInstaller.CheckHookFileName)),
                "找不到 HookTemplate/" + NonsensicalKitGitHookInstaller.CheckHookFileName);
            Assert.IsTrue(
                File.Exists(Path.Combine(templateDir, NonsensicalKitGitHookInstaller.HookFileName)),
                "找不到 HookTemplate/pre-commit");

            string root = CreateTempProject(SampleManifest, SampleLock);
            try
            {
                Assert.IsTrue(TryRunGit(root, "init", out _, out string error), error);
                Assert.IsTrue(TryRunGit(root, "config user.email test@example.com", out _, out error), error);
                Assert.IsTrue(TryRunGit(root, "config user.name tester", out _, out error), error);
                Assert.IsTrue(NonsensicalKitGitHookInstaller.TryInstall(root, true, out string message), message);

                File.WriteAllText(Path.Combine(root, "readme.txt"), "ok");
                Assert.IsTrue(TryRunGit(root, "add readme.txt", out _, out error), error);
                bool committed = TryRunGit(root, "commit -m other-files-only", out _, out error);
                Assert.IsFalse(committed, "工作区包文件仍是本地包时，即使没暂存 manifest 也应拦截。");
                StringAssert.Contains("NonsensicalKit", error);

                Assert.IsTrue(TryRunGit(root, "add Packages/manifest.json", out _, out error), error);
                committed = TryRunGit(root, "commit -m local-pkg", out _, out error);
                Assert.IsFalse(committed, "暂存了本地包的 manifest 时钩子应拦截。");

                File.WriteAllText(Path.Combine(root, "Packages", "manifest.json"), SampleGitManifest, new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(root, "Packages", "packages-lock.json"), SampleGitLock, new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(root, "note.txt"), "git sources on disk");
                Assert.IsTrue(TryRunGit(root, "add note.txt", out _, out error), error);
                Assert.IsTrue(
                    TryRunGit(root, "commit -m after-convert", out _, out error),
                    "项目包文件已改回 Git 后应能提交其它文件。 " + error);
            }
            finally
            {
                TryDeleteDirectory(root);
            }
        }

        [Test]
        public void Install_CopiesExistingGitHooks_SkipsSamples_AndChainsPreviousPreCommit()
        {
            if (!TryRunGit(null, "version", out _, out _))
            {
                Assert.Ignore("本机没有 git，跳过钩子集成测试。");
            }

            string root = CreateTempProject(SampleGitManifest, SampleGitLock);
            try
            {
                Assert.IsTrue(TryRunGit(root, "init", out _, out string error), error);
                Assert.IsTrue(TryRunGit(root, "config user.email test@example.com", out _, out error), error);
                Assert.IsTrue(TryRunGit(root, "config user.name tester", out _, out error), error);

                string gitHooks = Path.Combine(root, ".git", "hooks");
                Directory.CreateDirectory(gitHooks);
                File.WriteAllText(Path.Combine(gitHooks, "pre-push"), "#!/bin/sh\n# existing-hook\nexit 0\n");
                File.WriteAllText(Path.Combine(gitHooks, "post-commit"), "#!/bin/sh\nexit 0\n");
                File.WriteAllText(Path.Combine(gitHooks, "pre-commit.sample"), "#!/bin/sh\necho sample\n");
                File.WriteAllText(
                    Path.Combine(gitHooks, "pre-commit"),
                    "#!/bin/sh\necho previous-hook-ran > previous-hook.flag\nexit 0\n");

                Assert.IsTrue(NonsensicalKitGitHookInstaller.TryInstall(root, true, out string message), message);
                StringAssert.Contains("复制", message);

                string destDir = Path.Combine(root, NonsensicalKitGitHookInstaller.HooksDirectoryName);
                Assert.IsTrue(File.Exists(Path.Combine(destDir, "pre-push")));
                Assert.IsTrue(File.Exists(Path.Combine(destDir, "post-commit")));
                Assert.IsFalse(File.Exists(Path.Combine(destDir, "pre-commit.sample")));
                Assert.IsTrue(File.Exists(Path.Combine(destDir, NonsensicalKitGitHookInstaller.PreviousHookFileName)));
                Assert.IsTrue(File.Exists(Path.Combine(destDir, NonsensicalKitGitHookInstaller.CheckHookFileName)));
                StringAssert.Contains(
                    NonsensicalKitGitHookInstaller.CheckHookFileName,
                    File.ReadAllText(Path.Combine(destDir, NonsensicalKitGitHookInstaller.HookFileName)));
                StringAssert.Contains(
                    "NonsensicalKit Package Manager",
                    File.ReadAllText(Path.Combine(destDir, NonsensicalKitGitHookInstaller.CheckHookFileName)));

                File.WriteAllText(Path.Combine(destDir, "pre-push"), "already-customized");
                File.AppendAllText(Path.Combine(destDir, NonsensicalKitGitHookInstaller.HookFileName), "\n# keep-dispatcher\n");
                Assert.IsTrue(NonsensicalKitGitHookInstaller.TryInstall(root, true, out message), message);
                Assert.AreEqual("already-customized", File.ReadAllText(Path.Combine(destDir, "pre-push")));
                StringAssert.Contains("keep-dispatcher", File.ReadAllText(Path.Combine(destDir, NonsensicalKitGitHookInstaller.HookFileName)));
                StringAssert.Contains("跳过覆盖", message);

                File.WriteAllText(Path.Combine(root, "readme.txt"), "ok");
                Assert.IsTrue(TryRunGit(root, "add readme.txt", out _, out error), error);
                Assert.IsTrue(TryRunGit(root, "commit -m first", out _, out error), error);
                Assert.IsTrue(File.Exists(Path.Combine(root, "previous-hook.flag")), "原来的 pre-commit 应被串联执行。");

                File.WriteAllText(Path.Combine(root, "Packages", "manifest.json"), SampleManifest, new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(root, "Packages", "packages-lock.json"), SampleLock, new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(root, "note.txt"), "now local on disk");
                Assert.IsTrue(TryRunGit(root, "add note.txt", out _, out error), error);
                File.Delete(Path.Combine(root, "previous-hook.flag"));
                bool committed = TryRunGit(root, "commit -m local-pkg", out _, out error);
                Assert.IsFalse(committed, "项目包文件变成本地包后应先拦截，不能跑到原来的 pre-commit。");
                Assert.IsFalse(File.Exists(Path.Combine(root, "previous-hook.flag")));
            }
            finally
            {
                TryDeleteDirectory(root);
            }
        }

        [Test]
        public void Install_SkipsOverwrite_WhenPreviousAndForeignPreCommitAlreadyPresent()
        {
            if (!TryRunGit(null, "version", out _, out _))
            {
                Assert.Ignore("本机没有 git，跳过钩子集成测试。");
            }

            string root = CreateTempProject(SampleManifest, SampleLock);
            try
            {
                Assert.IsTrue(TryRunGit(root, "init", out _, out string error), error);
                Assert.IsTrue(TryRunGit(root, "config user.email test@example.com", out _, out error), error);
                Assert.IsTrue(TryRunGit(root, "config user.name tester", out _, out error), error);

                string gitHooks = Path.Combine(root, ".git", "hooks");
                Directory.CreateDirectory(gitHooks);
                File.WriteAllText(Path.Combine(gitHooks, "pre-commit"), "#!/bin/sh\necho from-git-hooks\nexit 0\n");
                File.WriteAllText(Path.Combine(gitHooks, "pre-push"), "#!/bin/sh\necho from-git-hooks-push\nexit 0\n");

                string destDir = Path.Combine(root, NonsensicalKitGitHookInstaller.HooksDirectoryName);
                Directory.CreateDirectory(destDir);
                const string foreignEntry = "#!/bin/sh\necho someone-elses-entry\nexit 0\n";
                const string pulledPrevious = "#!/bin/sh\necho pulled-previous\nexit 0\n";
                const string pulledPush = "pulled-pre-push";
                File.WriteAllText(Path.Combine(destDir, NonsensicalKitGitHookInstaller.HookFileName), foreignEntry);
                File.WriteAllText(Path.Combine(destDir, NonsensicalKitGitHookInstaller.PreviousHookFileName), pulledPrevious);
                File.WriteAllText(Path.Combine(destDir, "pre-push"), pulledPush);

                Assert.IsTrue(NonsensicalKitGitHookInstaller.TryInstall(root, true, out string message), message);
                StringAssert.Contains("跳过覆盖", message);
                Assert.AreEqual(foreignEntry, File.ReadAllText(Path.Combine(destDir, NonsensicalKitGitHookInstaller.HookFileName)));
                Assert.AreEqual(pulledPrevious, File.ReadAllText(Path.Combine(destDir, NonsensicalKitGitHookInstaller.PreviousHookFileName)));
                Assert.AreEqual(pulledPush, File.ReadAllText(Path.Combine(destDir, "pre-push")));
                Assert.IsTrue(File.Exists(Path.Combine(destDir, NonsensicalKitGitHookInstaller.CheckHookFileName)));

                var status = NonsensicalKitGitHookInstaller.Query(root);
                Assert.IsFalse(status.HookFilePresent);
                StringAssert.Contains("不会覆盖", status.Summary);
            }
            finally
            {
                TryDeleteDirectory(root);
            }
        }

        [Test]
        public void Uninstall_RestoresGitHooksDir_AndStopsBlockingLocalCommit()
        {
            if (!TryRunGit(null, "version", out _, out _))
            {
                Assert.Ignore("本机没有 git，跳过钩子集成测试。");
            }

            string root = CreateTempProject(SampleManifest, SampleLock);
            try
            {
                Assert.IsTrue(TryRunGit(root, "init", out _, out string error), error);
                Assert.IsTrue(TryRunGit(root, "config user.email test@example.com", out _, out error), error);
                Assert.IsTrue(TryRunGit(root, "config user.name tester", out _, out error), error);

                string gitHooks = Path.Combine(root, ".git", "hooks");
                Directory.CreateDirectory(gitHooks);
                File.WriteAllText(Path.Combine(gitHooks, "pre-push"), "#!/bin/sh\n# original-pre-push\nexit 0\n");
                Assert.IsTrue(NonsensicalKitGitHookInstaller.TryInstall(root, true, out string message), message);
                Assert.IsTrue(NonsensicalKitGitHookInstaller.Query(root).CanUninstall);

                File.Delete(Path.Combine(gitHooks, "pre-push"));
                Assert.IsTrue(NonsensicalKitGitHookInstaller.TryUninstall(root, out message), message);

                var status = NonsensicalKitGitHookInstaller.Query(root);
                Assert.IsFalse(status.HooksPathConfigured);
                Assert.IsFalse(status.CanUninstall);
                Assert.IsFalse(File.Exists(Path.Combine(root, ".githooks", NonsensicalKitGitHookInstaller.CheckHookFileName)));
                Assert.IsTrue(File.Exists(Path.Combine(gitHooks, "pre-push")));
                StringAssert.Contains("original-pre-push", File.ReadAllText(Path.Combine(gitHooks, "pre-push")));

                File.WriteAllText(Path.Combine(root, "readme.txt"), "ok");
                Assert.IsTrue(TryRunGit(root, "add readme.txt", out _, out error), error);
                Assert.IsTrue(TryRunGit(root, "commit -m first", out _, out error), error);
                Assert.IsTrue(TryRunGit(root, "add Packages/manifest.json", out _, out error), error);
                Assert.IsTrue(
                    TryRunGit(root, "commit -m local-pkg-after-uninstall", out _, out error),
                    "移除检测后应能提交本地包记录。 " + error);
            }
            finally
            {
                TryDeleteDirectory(root);
            }
        }

        [Test]
        public void DescribeConflictingHooksPath_MentionsHuskyAndLefthook()
        {
            string husky = NonsensicalKitGitHookInstaller.DescribeConflictingHooksPath(".husky");
            StringAssert.Contains("Husky", husky);
            StringAssert.Contains(".git/hooks", husky);
            Assert.IsFalse(husky.Contains("git lfs install"));

            string lefthook = NonsensicalKitGitHookInstaller.DescribeConflictingHooksPath(".lefthook");
            StringAssert.Contains("lefthook", lefthook);
        }

        [Test]
        public void Query_WithoutGitDir_ReportsNotARepository()
        {
            string root = CreateTempProject(SampleManifest, SampleLock);
            try
            {
                var status = NonsensicalKitGitHookInstaller.Query(root);
                Assert.IsFalse(status.IsGitRepository);
                StringAssert.Contains("不是 Git 仓库", status.Summary);
            }
            finally
            {
                TryDeleteDirectory(root);
            }
        }

        [Test]
        public void Query_ConflictingHooksPath_WarnsAboutHusky()
        {
            if (!TryRunGit(null, "version", out _, out _))
            {
                Assert.Ignore("本机没有 git，跳过钩子集成测试。");
            }

            string root = CreateTempProject(SampleManifest, SampleLock);
            try
            {
                Assert.IsTrue(TryRunGit(root, "init", out _, out string error), error);
                Assert.IsTrue(TryRunGit(root, "config core.hooksPath .husky", out _, out error), error);
                var status = NonsensicalKitGitHookInstaller.Query(root);
                Assert.IsTrue(status.HasConflictingHooksPath);
                StringAssert.Contains("Husky", status.Summary);
                StringAssert.Contains("不会从该目录复制", status.Summary);
            }
            finally
            {
                TryDeleteDirectory(root);
            }
        }

        private static NonsensicalKitPackageStatus Find(IReadOnlyList<NonsensicalKitPackageStatus> statuses, string idFragment)
        {
            foreach (var status in statuses)
            {
                if (status.Package.PackageId.Contains(idFragment))
                {
                    return status;
                }
            }

            Assert.Fail("未找到包: " + idFragment);
            return default;
        }

        private static string CreateTempProject(string manifest, string lockJson)
        {
            string root = Path.Combine(Path.GetTempPath(), "nk-pkg-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "Packages"));
            File.WriteAllText(Path.Combine(root, "Packages", "manifest.json"), manifest, new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(root, "Packages", "packages-lock.json"), lockJson, new UTF8Encoding(false));
            return root;
        }

        private static bool TryRunGit(string workingDirectory, string arguments, out string output, out string error)
        {
            output = "";
            error = "";
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "git",
                    Arguments = arguments,
                    WorkingDirectory = string.IsNullOrEmpty(workingDirectory) ? Environment.CurrentDirectory : workingDirectory,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using (var process = Process.Start(psi))
                {
                    if (process == null)
                    {
                        error = "无法启动 git";
                        return false;
                    }

                    output = process.StandardOutput.ReadToEnd();
                    error = process.StandardError.ReadToEnd();
                    process.WaitForExit(20000);
                    return process.ExitCode == 0;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static void TryDeleteDirectory(string path)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, true);
                }
            }
            catch
            {
                // 临时目录残留不影响包源码。
            }
        }
    }
}
