using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace NonsensicalKit.Core.Editor.Tools
{
    public partial class TmpChineseResourceBuilder
    {
        private static void WriteLineBreakingFiles()
        {
            var encoding = new UTF8Encoding(false);
            File.WriteAllText(LeadingPath, LeadingCharacters, encoding);
            File.WriteAllText(FollowingPath, FollowingCharacters, encoding);
            AssetDatabase.ImportAsset(LeadingPath);
            AssetDatabase.ImportAsset(FollowingPath);
        }

        private static int PatchSdfShaders()
        {
            var patched = 0;
            foreach (var fileName in SdfShaderFileNames)
            {
                var path = (ShaderFolder + "/" + fileName).Replace('\\', '/');
                if (!File.Exists(path))
                    continue;

                var original = File.ReadAllText(path);
                var newline = DominantNewline(original);
                var text = NormalizeNewlines(original, newline);
                var inserted = false;
                if (text.IndexOf(UrpMarker, StringComparison.Ordinal) < 0
                    && TryExtractSubShader(text, out var block, out var start))
                {
                    var variant = MakeUrpSubShader(block, newline);
                    if (!string.IsNullOrEmpty(variant))
                    {
                        text = text.Insert(start, variant + newline + newline);
                        inserted = true;
                    }
                }

                if (text == original)
                    continue;

                File.WriteAllText(path, text, new UTF8Encoding(false));
                AssetDatabase.ImportAsset(path);
                if (inserted)
                    patched++;
            }

            return patched;
        }

        private static bool TryExtractSubShader(string text, out string block, out int start)
        {
            block = null;
            start = text.IndexOf("SubShader", StringComparison.Ordinal);
            if (start < 0)
                return false;

            var brace = text.IndexOf('{', start);
            if (brace < 0)
                return false;

            var depth = 0;
            for (var i = brace; i < text.Length; i++)
            {
                if (text[i] == '{')
                    depth++;
                else if (text[i] == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        block = text.Substring(start, i + 1 - start);
                        return true;
                    }
                }
            }

            return false;
        }

        private static string DominantNewline(string text)
        {
            var crlf = 0;
            var lf = 0;
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] != '\n')
                    continue;

                if (i > 0 && text[i - 1] == '\r')
                    crlf++;
                else
                    lf++;
            }

            return crlf > lf ? "\r\n" : "\n";
        }

        private static string NormalizeNewlines(string text, string newline)
        {
            var normalized = text.Replace("\r\n", "\n").Replace("\r", "\n");
            return newline == "\n" ? normalized : normalized.Replace("\n", newline);
        }

        private static string MakeUrpSubShader(string block, string newline)
        {
            var tags = Regex.Match(block, "Tags\\s*\\{");
            if (!tags.Success)
                return null;

            block = block.Insert(tags.Index + tags.Length, newline + "\t\t\"RenderPipeline\"=\"UniversalPipeline\"");
            block = Regex.Replace(
                block,
                "Pass\\s*\\{",
                match => match.Value + newline + "\t\tTags{ \"LightMode\"=\"SRPDefaultUnlit\" }");
            return UrpMarker + newline + block;
        }
    }
}
