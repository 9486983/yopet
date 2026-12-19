using System.Text.RegularExpressions;

namespace Automation.Scripts;

/// <summary>
/// 脚本头部信息解析（描述、显式声明参数、参数入口探测）——
/// 纯静态、无宿主依赖，跨平台复用（不假设 Windows 批处理之外的脚本类型）。
/// </summary>
internal static class ScriptFileInspector
{
    internal static readonly string[] SupportedExtensions =
        { ".py", ".bat", ".cmd", ".ps1", ".sh", ".js", ".vbs" };

    public static bool IsSupportedScript(string path) =>
        SupportedExtensions.Contains(
            Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static Dictionary<string, string> ParseScriptInfo(string filePath)
    {
        var fi = new FileInfo(filePath);
        var name = fi.Name;
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        var desc = ExtractDescription(filePath, ext);

        if (string.IsNullOrEmpty(desc))
            desc = Path.GetFileNameWithoutExtension(name);

        var mtime = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm");

        return new Dictionary<string, string>
        {
            ["name"] = name,        // 显示用（会被 TruncateMiddle 截断）
            ["file"] = name,        // 操作用（原始文件名）
            ["desc"] = desc,
            ["mtime"] = mtime,
        };
    }

    /// <summary>
    /// 从脚本头部提取描述：
    /// 1) 任意注释风格中的 desc:/description: 声明；
    /// 2) Python 模块文档字符串（docstring）。
    /// </summary>
    public static string ExtractDescription(string filePath, string ext)
    {
        try
        {
            var lines = File.ReadLines(filePath).Take(40).ToArray();
            foreach (var line in lines)
            {
                var comment = GetCommentText(line, ext);
                if (comment != null)
                {
                    if (TryGetHeaderValue(comment, "description", out var text) ||
                        TryGetHeaderValue(comment, "desc", out text))
                        return text;
                    continue;
                }

                if (string.IsNullOrWhiteSpace(line) || IsPrologueLine(line.Trim()))
                    continue;

                break;
            }

            if (ext == ".py")
            {
                var doc = ExtractPythonDocstring(lines);
                if (!string.IsNullOrWhiteSpace(doc))
                    return doc;
            }
        }
        catch
        {
            // 忽略解析错误
        }

        return "";
    }

    private static string ExtractPythonDocstring(string[] lines)
    {
        var inDocstring = false;
        var docQuote = "";
        var desc = "";

        foreach (var line in lines)
        {
            var trim = line.Trim();

            if (!inDocstring && (trim.StartsWith("\"\"\"") || trim.StartsWith("'''")))
            {
                docQuote = trim[..3];
                var rest = trim[3..].Trim();
                var endIdx = rest.IndexOf(docQuote, StringComparison.Ordinal);
                if (endIdx >= 0)
                    return rest[..endIdx].Trim();
                inDocstring = true;
                desc = rest;
                continue;
            }

            if (inDocstring)
            {
                var endIdx = trim.IndexOf(docQuote, StringComparison.Ordinal);
                if (endIdx >= 0)
                    return (desc + " " + trim[..endIdx].Trim()).Trim();
                desc = (desc + " " + trim).Trim();
                continue;
            }

            // 注释、空行之外的代码行出现即停止
            if (!trim.StartsWith("#") && !string.IsNullOrEmpty(trim))
                break;
        }

        return "";
    }

    /// <summary>
    /// 扫描脚本头部显式声明的参数（# args: / rem args: / :: args= / // args:）。
    /// 返回 null 表示未声明。
    /// </summary>
    public static string? FindDeclaredArgs(string[] scanLines, string ext)
    {
        foreach (var line in scanLines)
        {
            var comment = GetCommentText(line, ext);
            if (comment != null)
            {
                if (TryGetHeaderValue(comment, "args", out var value))
                    return value;
                continue;
            }

            if (string.IsNullOrWhiteSpace(line) || IsPrologueLine(line.Trim()))
                continue;

            break;
        }

        return null;
    }

    /// <summary>按脚本类型识别常见参数入口。</summary>
    public static bool DetectNeedsArgs(string ext, string text) => ext switch
    {
        ".py" => text.Contains("import argparse", StringComparison.Ordinal) ||
                 text.Contains("from argparse", StringComparison.Ordinal) ||
                 text.Contains("sys.argv", StringComparison.Ordinal) ||
                 text.Contains("input(", StringComparison.Ordinal),
        ".ps1" => text.Contains("param(", StringComparison.OrdinalIgnoreCase) ||
                  text.Contains("$args", StringComparison.OrdinalIgnoreCase),
        ".bat" or ".cmd" => text.Contains("%1", StringComparison.Ordinal) ||
                            text.Contains("%*", StringComparison.Ordinal),
        ".sh" => Regex.IsMatch(text, @"\$\{?[1-9@*]"),
        ".js" => text.Contains("process.argv", StringComparison.Ordinal),
        ".vbs" => text.Contains("WScript.Arguments", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    /// <summary>
    /// 将一行内容解析为注释文本（不含注释符号）。
    /// 支持 #、//、::、REM、VBScript 的 '。
    /// </summary>
    private static string? GetCommentText(string line, string ext)
    {
        var trim = line.Trim();
        if (trim.Length == 0) return null;

        // 批处理常用 @rem / @echo 前缀
        if (trim.StartsWith("@", StringComparison.Ordinal))
            trim = trim[1..].TrimStart();

        if (trim.StartsWith("::", StringComparison.Ordinal))
            return trim[2..];
        if (trim.StartsWith("#", StringComparison.Ordinal))
            return trim[1..];
        if (trim.StartsWith("//", StringComparison.Ordinal))
            return trim[2..];
        if (trim.StartsWith("REM", StringComparison.OrdinalIgnoreCase) &&
            (trim.Length == 3 || char.IsWhiteSpace(trim[3])))
            return trim[3..];
        if (ext == ".vbs" && trim.StartsWith("'", StringComparison.Ordinal))
            return trim[1..];

        return null;
    }

    /// <summary>脚本头部常见的前置语句（不计入"代码开始"判断）。</summary>
    private static bool IsPrologueLine(string trim) =>
        trim.Equals("@echo off", StringComparison.OrdinalIgnoreCase) ||
        trim.Equals("echo off", StringComparison.OrdinalIgnoreCase) ||
        trim.Equals("setlocal", StringComparison.OrdinalIgnoreCase) ||
        trim.StartsWith("setlocal ", StringComparison.OrdinalIgnoreCase) ||
        trim.StartsWith("chcp ", StringComparison.OrdinalIgnoreCase) ||
        trim.Equals("option explicit", StringComparison.OrdinalIgnoreCase) ||
        trim.StartsWith("#requires", StringComparison.OrdinalIgnoreCase) ||
        trim.Equals("[cmdletbinding()]", StringComparison.OrdinalIgnoreCase);

    /// <summary>解析 "key: value" / "key=value" 形式的头部声明。</summary>
    private static bool TryGetHeaderValue(string comment, string key, out string value)
    {
        value = "";
        var trim = comment.Trim();
        if (!trim.StartsWith(key, StringComparison.OrdinalIgnoreCase))
            return false;

        var rest = trim[key.Length..];
        if (rest.StartsWith(":", StringComparison.Ordinal) ||
            rest.StartsWith("=", StringComparison.Ordinal))
        {
            value = rest[1..].Trim();
            return true;
        }

        return false;
    }
}
