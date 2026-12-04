using System.Collections.Generic;

namespace NonsensicalKit.Core.Editor
{
    public enum NonsensicalKitPackageHost
    {
        GitCode,
        GitHub
    }

    public enum NonsensicalKitPackageSourceKind
    {
        Missing,
        Git,
        Local,
        Other
    }

    public readonly struct NonsensicalKitTrackedPackage
    {
        public readonly string DisplayName;
        public readonly string PackageId;
        public readonly string GitCodeUrl;
        public readonly string GitHubUrl;

        public NonsensicalKitTrackedPackage(string displayName, string packageId, string gitCodeUrl, string gitHubUrl)
        {
            DisplayName = displayName;
            PackageId = packageId;
            GitCodeUrl = gitCodeUrl;
            GitHubUrl = gitHubUrl;
        }

        public bool IsCore => PackageId == "com.nonsensicallab.nonsensicalkit.core";

        public string GetUrl(NonsensicalKitPackageHost host)
        {
            return host == NonsensicalKitPackageHost.GitHub ? GitHubUrl : GitCodeUrl;
        }

        public static string BuildGitUrl(string baseUrl, string revision)
        {
            if (string.IsNullOrWhiteSpace(baseUrl))
            {
                return baseUrl;
            }

            string trimmed = baseUrl.Trim();
            if (string.IsNullOrWhiteSpace(revision))
            {
                return trimmed;
            }

            int hashIndex = trimmed.IndexOf('#');
            if (hashIndex >= 0)
            {
                trimmed = trimmed.Substring(0, hashIndex);
            }

            return trimmed + "#" + revision.Trim();
        }
    }

    public sealed class NonsensicalKitPackageStatus
    {
        public NonsensicalKitTrackedPackage Package;
        public NonsensicalKitPackageSourceKind Kind;
        public string CurrentValue;
    }

    public sealed class NonsensicalKitConvertResult
    {
        public bool Success;
        public string Message;
        public readonly List<string> ChangedPackageIds = new List<string>();
    }

    public static class NonsensicalKitTrackedPackages
    {
        public static readonly NonsensicalKitTrackedPackage[] All =
        {
            new NonsensicalKitTrackedPackage(
                "Core",
                "com.nonsensicallab.nonsensicalkit.core",
                "https://gitcode.com/NonsensicalLab/NonsensicalKit.Core.git",
                "https://github.com/NonsensicalHub/NonsensicalKit.Core.git"),
            new NonsensicalKitTrackedPackage(
                "UGUI",
                "com.nonsensicallab.nonsensicalkit.ugui",
                "https://gitcode.com/NonsensicalLab/NonsensicalKit.UGUI.git",
                "https://github.com/NonsensicalHub/NonsensicalKit.UGUI.git"),
            new NonsensicalKitTrackedPackage(
                "WebGL",
                "com.nonsensicallab.nonsensicalkit.webgl",
                "https://gitcode.com/NonsensicalLab/NonsensicalKit.WebGL.git",
                "https://github.com/NonsensicalHub/NonsensicalKit.WebGL.git"),
            new NonsensicalKitTrackedPackage(
                "DigitalTwin",
                "com.nonsensicallab.nonsensicalkit.digitaltwin",
                "https://gitcode.com/NonsensicalLab/NonsensicalKit.DigitalTwin.git",
                "https://github.com/NonsensicalHub/NonsensicalKit.DigitalTwin.git"),
            new NonsensicalKitTrackedPackage(
                "Simulation",
                "com.nonsensicallab.nonsensicalkit.simulation",
                "https://gitcode.com/NonsensicalLab/NonsensicalKit.Simulation.git",
                "https://github.com/NonsensicalHub/NonsensicalKit.Simulation.git"),
        };
    }
}
