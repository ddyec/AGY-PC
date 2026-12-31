using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AGY.PC.Core;

public enum ToolCategory {
    Command,
    DeviceBuild,
    DeviceInspect,
    Read,
    Edit,
    Search,
    Web,
    Checklist,
    Subagent,
    Task,
    Generic
}

public enum ToolOutcomeTone {
    Running,
    Success,
    Warning,
    Error,
    Neutral
}

public sealed record ToolMetaItem(string Label, string Value, bool Monospace = false, string? OpenPath = null);

public sealed record ToolStepItem(string Title, string Status);

public sealed record ToolDeviceSummary(
    string Platform,
    string Architecture,
    string[] Tools,
    bool Elevated,
    bool ScpAvailable,
    double? LastSeenAgo);

public sealed record ToolExecutionModel(
    ToolBrief Brief,
    ToolCategory Category,
    string Headline,
    string Subline,
    string OutcomeBadge,
    ToolOutcomeTone OutcomeTone,
    int? ExitCode,
    string? PrimaryCommand,
    string[] CommandSegments,
    string? WorkingDirectory,
    string? TargetPath,
    string? LineRangeLabel,
    string OutputBody,
    int OutputLineCount,
    string EmptyOutputHint,
    ToolMetaItem[] Metadata,
    ToolStepItem[] ChecklistSteps,
    ToolDeviceSummary[] Devices,
    string[] Artifacts,
    int DiffAdded,
    int DiffRemoved,
    DiffLine[] DiffLines,
    string RawParametersJson,
    string RawOutput);

public static class ToolExecutionAnalyzer {
    private static readonly Regex CommandExitRegex = new(
        @"^Command exited with code\s+(-?\d+)\.?\s*",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ShowingLinesRegex = new(
        @"^(?:Partial read \(lines (\d+)-(\d+) of (\d+)\)\.|Showing lines (\d+)-(\d+) of (\d+))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex BinaryFileRegex = new(
        @"^Showing binary file of type ([^\s(]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex LeadingBinaryPathRegex = new(
        @"^(?:(?:/usr/local/bin/|/usr/bin/|/bin/|/home/[^/\s]+/\.local/bin/|/opt/homebrew/bin/))([A-Za-z0-9._-]+)(?=\s|$)",
        RegexOptions.Compiled);

    private static readonly Regex LeadingCdRegex = new(
        @"^cd\s+(?:""([^""]+)""|'([^']+)'|(\S+))\s*&&\s*(.+)$",
        RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex MultiWhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

    private static readonly HashSet<string> HiddenGenericKeys = new(StringComparer.OrdinalIgnoreCase) {
        "WaitMsBeforeAsync", "NotificationTimeoutSeconds", "toolSummary"
    };

    private static readonly Dictionary<string, string> KnownParamLabels = new(StringComparer.OrdinalIgnoreCase) {
        ["CommandLine"] = "执行命令",
        ["command"] = "执行命令",
        ["cmd"] = "执行命令",
        ["Path"] = "文件路径",
        ["TargetFile"] = "目标文件",
        ["AbsolutePath"] = "路径",
        ["path"] = "路径",
        ["file_path"] = "文件路径",
        ["DirectoryPath"] = "目录路径",
        ["SearchPath"] = "搜索路径",
        ["Cwd"] = "工作目录",
        ["subdirectory"] = "子目录",
        ["StartLine"] = "起始行",
        ["EndLine"] = "结束行",
        ["query"] = "搜索关键词",
        ["Query"] = "搜索关键词",
        ["Pattern"] = "匹配模式",
        ["pattern"] = "匹配模式",
        ["domain"] = "限定域名",
        ["Url"] = "网址",
        ["url"] = "网址",
        ["Role"] = "子代理角色",
        ["TypeName"] = "代理类型",
        ["Prompt"] = "任务指令",
        ["Model"] = "模型",
        ["Workspace"] = "工作区模式",
        ["Action"] = "操作",
        ["TaskId"] = "任务 ID",
        ["Input"] = "输入内容",
        ["Recipient"] = "接收方",
        ["Message"] = "消息内容",
        ["DurationSeconds"] = "延时（秒）",
        ["CronExpression"] = "定时规则",
        ["IsDaemon"] = "后台常驻",
        ["platform"] = "目标平台",
        ["syncWorkspace"] = "同步工作区",
        ["artifactDestination"] = "产物位置",
        ["reason"] = "提权说明",
        ["Description"] = "说明",
        ["Name"] = "名称",
        ["Overwrite"] = "覆盖写入",
        ["Append"] = "追加写入"
    };

    public static ToolExecutionModel Analyze(ToolCall tool) {
        var brief = TimelinePresentation.DescribeTool(tool);
        var name = (tool.Name ?? "").Trim();
        var category = Classify(name);
        var rawOutput = FileRules.CleanText(tool.Output);
        var rawParams = FormatRawJson(tool.Parameters);
        var (diffAdded, diffRemoved, diffLines) = TimelinePresentation.ComputeToolDiff(tool);

        return category switch {
            ToolCategory.Command => AnalyzeCommand(tool, brief, rawParams, rawOutput),
            ToolCategory.DeviceBuild => AnalyzeDeviceBuild(tool, brief, rawParams, rawOutput),
            ToolCategory.DeviceInspect => AnalyzeDeviceInspect(tool, brief, rawParams, rawOutput),
            ToolCategory.Read => AnalyzeRead(tool, brief, rawParams, rawOutput),
            ToolCategory.Edit => AnalyzeEdit(tool, brief, diffAdded, diffRemoved, diffLines, rawParams, rawOutput),
            ToolCategory.Search => AnalyzeSearch(tool, brief, rawParams, rawOutput),
            ToolCategory.Web => AnalyzeWeb(tool, brief, rawParams, rawOutput),
            ToolCategory.Checklist => AnalyzeChecklist(tool, brief, rawParams, rawOutput),
            _ => AnalyzeGeneric(tool, brief, category, rawParams, rawOutput)
        };
    }

    public static ToolCategory Classify(string name) => name switch {
        "bash" or "run_command" => ToolCategory.Command,
        "mcp_agy-connected-devices_connected_device_build" => ToolCategory.DeviceBuild,
        "mcp_agy-connected-devices_connected_device_inspect" => ToolCategory.DeviceInspect,
        "read" or "read_file" or "view_file" => ToolCategory.Read,
        "write" or "write_file" or "write_to_file" or "edit" or "edit_file" or "replace_file_content" or "multi_replace_file_content" => ToolCategory.Edit,
        "grep" or "grep_search" or "find" or "find_by_name" or "list_dir" => ToolCategory.Search,
        "search_web" or "read_url_content" => ToolCategory.Web,
        "update_steps" => ToolCategory.Checklist,
        "invoke_subagent" or "define_subagent" or "manage_subagents" or "send_message" or "swarm" or "run_workflow" => ToolCategory.Subagent,
        "manage_task" or "schedule" => ToolCategory.Task,
        _ => ToolCategory.Generic
    };

    private static ToolExecutionModel AnalyzeCommand(ToolCall tool, ToolBrief brief, string rawParams, string rawOutput) {
        var rawCmd = GetString(tool.Parameters, "CommandLine", "command", "cmd") ?? "";
        var summary = GetString(tool.Parameters, "toolSummary", "Description") ?? "";
        var cwd = GetString(tool.Parameters, "Cwd", "cwd");
        var isDaemon = GetBool(tool.Parameters, "IsDaemon") == true;

        var effectiveCmd = rawCmd.Trim();
        var cdMatch = LeadingCdRegex.Match(effectiveCmd);
        if (cdMatch.Success) {
            cwd ??= cdMatch.Groups[1].Success ? cdMatch.Groups[1].Value
                : cdMatch.Groups[2].Success ? cdMatch.Groups[2].Value
                : cdMatch.Groups[3].Value;
            effectiveCmd = cdMatch.Groups[4].Value.Trim();
        }

        var segments = SplitCommandChain(effectiveCmd);
        var (exitCode, body, isBackground) = ParseCommandOutput(rawOutput);
        var lineCount = CountNonEmptyLines(body);

        var (headline, subline) = BuildCommandHeadline(summary, segments, effectiveCmd);
        var (outcomeBadge, tone) = ComputeCommandOutcome(brief, exitCode, lineCount, isBackground, isDaemon);

        var meta = new List<ToolMetaItem>();
        if (!string.IsNullOrWhiteSpace(cwd)) {
            meta.Add(new ToolMetaItem("目录", CompactPath(cwd), Monospace: true));
        }
        if (segments.Length > 1) {
            meta.Add(new ToolMetaItem("步骤", $"{segments.Length} 条串联命令"));
        }
        if (isDaemon || isBackground) {
            meta.Add(new ToolMetaItem("模式", isDaemon ? "后台守护进程" : "后台任务"));
        }
        if (lineCount > 0) {
            meta.Add(new ToolMetaItem("输出", $"{lineCount} 行"));
        }

        var emptyHint = brief.Active
            ? "命令正在执行中，等待终端输出…"
            : isBackground
                ? "命令已转入后台运行，完成后将自动回报结果。"
                : exitCode is int code
                    ? (code == 0 ? "命令已正常结束（退出码 0），无标准输出。" : $"命令执行失败（退出码 {code}），无额外错误输出。")
                    : "命令已执行完成，无额外输出。";

        return new ToolExecutionModel(
            brief,
            ToolCategory.Command,
            headline,
            subline,
            outcomeBadge,
            tone,
            exitCode,
            rawCmd.Trim(),
            segments,
            cwd,
            null,
            null,
            body,
            lineCount,
            emptyHint,
            [.. meta],
            [],
            [],
            [],
            0,
            0,
            [],
            rawParams,
            rawOutput);
    }

    private static ToolExecutionModel AnalyzeDeviceBuild(ToolCall tool, ToolBrief brief, string rawParams, string rawOutput) {
        var cmd = GetString(tool.Parameters, "command", "CommandLine") ?? "";
        var summary = GetString(tool.Parameters, "toolSummary") ?? "";
        var platform = GetString(tool.Parameters, "platform");
        var subdir = GetString(tool.Parameters, "subdirectory");
        var reason = GetString(tool.Parameters, "reason");
        var syncWorkspace = GetBool(tool.Parameters, "syncWorkspace");

        int? exitCode = null;
        string? logText = null;
        string? statusText = null;
        double? durationMs = null;
        var artifacts = new List<string>();

        if (!string.IsNullOrWhiteSpace(rawOutput) && rawOutput.StartsWith('{')) {
            try {
                using var doc = JsonDocument.Parse(rawOutput);
                var root = doc.RootElement;
                var resultObj = root.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.Object ? r : root;
                exitCode = GetInt(resultObj, "exitCode", "exit_code", "returncode") ?? GetInt(root, "exitCode", "exit_code");
                logText = GetString(resultObj, "log", "output", "stdout") ?? GetString(root, "log", "error", "message");
                var stderr = GetString(resultObj, "stderr");
                if (!string.IsNullOrWhiteSpace(stderr)) {
                    logText = string.IsNullOrWhiteSpace(logText) ? stderr : $"{logText}\n\n[stderr]\n{stderr}";
                }
                statusText = GetString(root, "status") ?? GetString(resultObj, "status");
                platform ??= GetString(root, "platform") ?? GetString(resultObj, "platform");
                if (TryGetDouble(resultObj, "durationMs", "duration_ms") is { } d) durationMs = d;
                if (TryGetProperty(resultObj, out var artEl, "artifacts", "savedArtifacts") && artEl.ValueKind == JsonValueKind.Array) {
                    foreach (var item in artEl.EnumerateArray()) {
                        if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } s) artifacts.Add(s);
                        else if (item.ValueKind == JsonValueKind.Object && GetString(item, "path", "name", "localPath") is { Length: > 0 } p) artifacts.Add(p);
                    }
                }
            } catch { }
        }

        var body = string.IsNullOrWhiteSpace(logText) ? rawOutput : logText.Trim();
        var lineCount = CountNonEmptyLines(body);
        var segments = SplitCommandChain(cmd.Trim());
        var (headline, subline) = BuildCommandHeadline(summary, segments, cmd.Trim());

        var meta = new List<ToolMetaItem>();
        if (!string.IsNullOrWhiteSpace(platform)) meta.Add(new ToolMetaItem("目标平台", platform.Equals("windows", StringComparison.OrdinalIgnoreCase) ? "Windows" : platform.Equals("macos", StringComparison.OrdinalIgnoreCase) ? "macOS" : platform));
        if (!string.IsNullOrWhiteSpace(subdir) && subdir != ".") meta.Add(new ToolMetaItem("项目目录", subdir, Monospace: true));
        if (syncWorkspace == false) meta.Add(new ToolMetaItem("同步", "纯系统查询（跳过同步）"));
        if (durationMs is > 0) meta.Add(new ToolMetaItem("耗时", durationMs >= 1000 ? $"{durationMs.Value / 1000.0:0.1}s" : $"{(int)durationMs.Value}ms"));
        if (!string.IsNullOrWhiteSpace(reason)) meta.Add(new ToolMetaItem("提权理由", reason));

        string outcomeBadge;
        ToolOutcomeTone tone;
        if (brief.Active) {
            outcomeBadge = "构建中";
            tone = ToolOutcomeTone.Running;
        } else if (brief.Failed || (exitCode is int ec && ec != 0) || string.Equals(statusText, "failed", StringComparison.OrdinalIgnoreCase)) {
            outcomeBadge = exitCode is int errCode ? $"退出码 {errCode}" : "执行失败";
            tone = ToolOutcomeTone.Error;
        } else if (exitCode == 0 || string.Equals(statusText, "succeeded", StringComparison.OrdinalIgnoreCase) || string.Equals(statusText, "completed", StringComparison.OrdinalIgnoreCase)) {
            outcomeBadge = durationMs is > 0
                ? $"成功 · {(durationMs >= 1000 ? $"{durationMs.Value / 1000.0:0.1}s" : $"{(int)durationMs.Value}ms")}"
                : "执行成功";
            tone = ToolOutcomeTone.Success;
        } else {
            outcomeBadge = "已完成";
            tone = ToolOutcomeTone.Success;
        }

        return new ToolExecutionModel(
            brief,
            ToolCategory.DeviceBuild,
            headline.Length > 0 ? headline : "连接设备执行",
            subline,
            outcomeBadge,
            tone,
            exitCode,
            cmd.Trim(),
            segments,
            subdir,
            null,
            null,
            body,
            lineCount,
            brief.Active ? "正在连接本机设备执行任务…" : "设备任务已完成，无额外日志输出。",
            [.. meta],
            [],
            [],
            [.. artifacts],
            0,
            0,
            [],
            rawParams,
            rawOutput);
    }

    private static ToolExecutionModel AnalyzeDeviceInspect(ToolCall tool, ToolBrief brief, string rawParams, string rawOutput) {
        var summary = GetString(tool.Parameters, "toolSummary") ?? "探测在线构建设备";
        var devices = new List<ToolDeviceSummary>();
        if (!string.IsNullOrWhiteSpace(rawOutput) && rawOutput.StartsWith('{')) {
            try {
                using var doc = JsonDocument.Parse(rawOutput);
                if (doc.RootElement.TryGetProperty("devices", out var devs) && devs.ValueKind == JsonValueKind.Array) {
                    foreach (var d in devs.EnumerateArray()) {
                        if (d.ValueKind != JsonValueKind.Object) continue;
                        var plat = GetString(d, "platform") ?? "unknown";
                        var arch = GetString(d, "architecture") ?? "";
                        var tools = new List<string>();
                        if (d.TryGetProperty("tools", out var tl) && tl.ValueKind == JsonValueKind.Array) {
                            foreach (var t in tl.EnumerateArray()) {
                                if (t.ValueKind == JsonValueKind.String && t.GetString() is { Length: > 0 } ts) tools.Add(ts);
                            }
                        }
                        var elev = GetBool(d, "elevated") == true;
                        var scp = GetBool(d, "scpAvailable") == true;
                        var lastSeen = TryGetDouble(d, "lastSeenAgo");
                        devices.Add(new ToolDeviceSummary(plat, arch, [.. tools], elev, scp, lastSeen));
                    }
                }
            } catch { }
        }

        string outcomeBadge;
        ToolOutcomeTone tone;
        if (brief.Active) {
            outcomeBadge = "探测中";
            tone = ToolOutcomeTone.Running;
        } else if (brief.Failed) {
            outcomeBadge = "探测失败";
            tone = ToolOutcomeTone.Error;
        } else if (devices.Count > 0) {
            var plats = string.Join("/", devices.Select(d => d.Platform.Equals("windows", StringComparison.OrdinalIgnoreCase) ? "Windows" : d.Platform.Equals("macos", StringComparison.OrdinalIgnoreCase) ? "macOS" : d.Platform).Distinct());
            outcomeBadge = $"{devices.Count} 台在线 · {plats}";
            tone = ToolOutcomeTone.Success;
        } else {
            outcomeBadge = "无在线设备";
            tone = ToolOutcomeTone.Warning;
        }

        return new ToolExecutionModel(
            brief,
            ToolCategory.DeviceInspect,
            summary,
            "",
            outcomeBadge,
            tone,
            null,
            null,
            [],
            null,
            null,
            null,
            devices.Count > 0 ? "" : rawOutput,
            CountNonEmptyLines(rawOutput),
            "当前没有检测到在线的 Windows / macOS 构建设备。",
            [],
            [],
            [.. devices],
            [],
            0,
            0,
            [],
            rawParams,
            rawOutput);
    }

    private static ToolExecutionModel AnalyzeRead(ToolCall tool, ToolBrief brief, string rawParams, string rawOutput) {
        var path = GetString(tool.Parameters, "Path", "TargetFile", "AbsolutePath", "path", "file_path") ?? "";
        var start = GetInt(tool.Parameters, "StartLine");
        var end = GetInt(tool.Parameters, "EndLine");

        string? lineRange = null;
        string? binaryType = null;
        var body = rawOutput;
        int? totalLines = null;
        int? shownCount = null;

        if (!string.IsNullOrEmpty(rawOutput)) {
            var firstNewline = rawOutput.IndexOf('\n');
            var firstLine = firstNewline >= 0 ? rawOutput[..firstNewline].Trim() : rawOutput.Trim();
            var m = ShowingLinesRegex.Match(firstLine);
            if (m.Success) {
                var sStr = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[4].Value;
                var eStr = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[5].Value;
                var tStr = m.Groups[3].Success ? m.Groups[3].Value : m.Groups[6].Value;
                if (int.TryParse(sStr, out var s) && int.TryParse(eStr, out var e) && int.TryParse(tStr, out var t)) {
                    totalLines = t;
                    shownCount = Math.Max(0, e - s + 1);
                    lineRange = s == 1 && e == t ? $"全文共 {t} 行" : $"第 {s}–{e} 行 / 共 {t} 行";
                }
                body = firstNewline >= 0 ? rawOutput[(firstNewline + 1)..] : "";
            } else {
                var bm = BinaryFileRegex.Match(firstLine);
                if (bm.Success) {
                    binaryType = bm.Groups[1].Value;
                    body = "";
                }
            }
        }

        if (lineRange is null && start is > 0) {
            lineRange = end is > 0 ? $"第 {start}–{end} 行" : $"从第 {start} 行起";
        }

        var lineCount = shownCount ?? CountNonEmptyLines(body);
        var meta = new List<ToolMetaItem>();
        if (!string.IsNullOrWhiteSpace(path)) meta.Add(new ToolMetaItem("文件", path, Monospace: true, OpenPath: path));
        if (!string.IsNullOrWhiteSpace(lineRange)) meta.Add(new ToolMetaItem("范围", lineRange));
        if (!string.IsNullOrWhiteSpace(binaryType)) meta.Add(new ToolMetaItem("类型", binaryType));

        string outcomeBadge;
        ToolOutcomeTone tone;
        if (brief.Active) {
            outcomeBadge = "读取中";
            tone = ToolOutcomeTone.Running;
        } else if (brief.Failed) {
            outcomeBadge = "读取失败";
            tone = ToolOutcomeTone.Error;
        } else if (!string.IsNullOrWhiteSpace(binaryType)) {
            outcomeBadge = binaryType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ? "图片已读取" : binaryType;
            tone = ToolOutcomeTone.Neutral;
        } else if (shownCount is > 0) {
            outcomeBadge = totalLines is > 0 && shownCount != totalLines ? $"{shownCount}/{totalLines} 行" : $"{shownCount} 行";
            tone = ToolOutcomeTone.Neutral;
        } else if (lineCount > 0) {
            outcomeBadge = $"{lineCount} 行";
            tone = ToolOutcomeTone.Neutral;
        } else {
            outcomeBadge = "已读取";
            tone = ToolOutcomeTone.Neutral;
        }

        var shortPath = CompactPath(path);
        var subline = start is > 0 ? (end is > 0 ? $"#L{start}-{end}" : $"#L{start}+") : "";
        var emptyHint = !string.IsNullOrWhiteSpace(binaryType)
            ? $"已加载媒体/二进制文件（{binaryType}）。"
            : "文件内容为空或无文本预览。";

        return new ToolExecutionModel(
            brief,
            ToolCategory.Read,
            shortPath.Length > 0 ? shortPath : brief.Detail,
            subline,
            outcomeBadge,
            tone,
            null,
            null,
            [],
            null,
            string.IsNullOrWhiteSpace(path) ? null : path,
            lineRange,
            body,
            lineCount,
            emptyHint,
            [.. meta],
            [],
            [],
            [],
            0,
            0,
            [],
            rawParams,
            rawOutput);
    }

    private static ToolExecutionModel AnalyzeEdit(ToolCall tool, ToolBrief brief, int added, int removed, DiffLine[] diffLines, string rawParams, string rawOutput) {
        var path = GetString(tool.Parameters, "Path", "TargetFile", "AbsolutePath", "path", "file_path") ?? "";
        var shortPath = CompactPath(path);

        string outcomeBadge;
        ToolOutcomeTone tone;
        if (brief.Active) {
            outcomeBadge = "写入中";
            tone = ToolOutcomeTone.Running;
        } else if (brief.Failed) {
            outcomeBadge = "修改失败";
            tone = ToolOutcomeTone.Error;
        } else if (added > 0 || removed > 0) {
            outcomeBadge = ""; // Diff badge (+N -M) is already rendered natively on the row
            tone = ToolOutcomeTone.Success;
        } else {
            outcomeBadge = "已保存";
            tone = ToolOutcomeTone.Success;
        }

        var meta = new List<ToolMetaItem>();
        if (!string.IsNullOrWhiteSpace(path)) meta.Add(new ToolMetaItem("文件", path, Monospace: true, OpenPath: path));

        return new ToolExecutionModel(
            brief,
            ToolCategory.Edit,
            shortPath.Length > 0 ? shortPath : brief.Detail,
            "",
            outcomeBadge,
            tone,
            null,
            null,
            [],
            null,
            string.IsNullOrWhiteSpace(path) ? null : path,
            null,
            rawOutput,
            CountNonEmptyLines(rawOutput),
            "文件变更已应用。",
            [.. meta],
            [],
            [],
            [],
            added,
            removed,
            diffLines,
            rawParams,
            rawOutput);
    }

    private static ToolExecutionModel AnalyzeSearch(ToolCall tool, ToolBrief brief, string rawParams, string rawOutput) {
        var query = GetString(tool.Parameters, "Query", "query", "Pattern", "pattern") ?? "";
        var path = GetString(tool.Parameters, "SearchPath", "DirectoryPath", "Path", "path") ?? "";
        var lineCount = CountNonEmptyLines(rawOutput);

        var meta = new List<ToolMetaItem>();
        if (!string.IsNullOrWhiteSpace(query)) meta.Add(new ToolMetaItem("关键词", query, Monospace: true));
        if (!string.IsNullOrWhiteSpace(path)) meta.Add(new ToolMetaItem("范围", path, Monospace: true));

        var headline = !string.IsNullOrWhiteSpace(query) ? query : CompactPath(path);
        var subline = !string.IsNullOrWhiteSpace(query) && !string.IsNullOrWhiteSpace(path) ? CompactPath(path) : "";

        string outcomeBadge;
        ToolOutcomeTone tone;
        if (brief.Active) {
            outcomeBadge = "检索中";
            tone = ToolOutcomeTone.Running;
        } else if (brief.Failed) {
            outcomeBadge = "检索失败";
            tone = ToolOutcomeTone.Error;
        } else if (lineCount > 0) {
            outcomeBadge = $"{lineCount} 条结果";
            tone = ToolOutcomeTone.Neutral;
        } else {
            outcomeBadge = "无匹配";
            tone = ToolOutcomeTone.Neutral;
        }

        return new ToolExecutionModel(
            brief,
            ToolCategory.Search,
            headline.Length > 0 ? headline : brief.Detail,
            subline,
            outcomeBadge,
            tone,
            null,
            null,
            [],
            null,
            null,
            null,
            rawOutput,
            lineCount,
            "未找到匹配内容。",
            [.. meta],
            [],
            [],
            [],
            0,
            0,
            [],
            rawParams,
            rawOutput);
    }

    private static ToolExecutionModel AnalyzeWeb(ToolCall tool, ToolBrief brief, string rawParams, string rawOutput) {
        var query = GetString(tool.Parameters, "query", "Query") ?? "";
        var url = GetString(tool.Parameters, "url", "Url") ?? "";
        var domain = GetString(tool.Parameters, "domain") ?? "";
        var meta = new List<ToolMetaItem>();
        if (!string.IsNullOrWhiteSpace(query)) meta.Add(new ToolMetaItem("检索词", query));
        if (!string.IsNullOrWhiteSpace(domain)) meta.Add(new ToolMetaItem("优先域名", domain, Monospace: true));
        if (!string.IsNullOrWhiteSpace(url)) meta.Add(new ToolMetaItem("链接", url, Monospace: true, OpenPath: url));

        var headline = !string.IsNullOrWhiteSpace(query) ? query : url;
        var subline = !string.IsNullOrWhiteSpace(domain) ? domain : "";
        var lineCount = CountNonEmptyLines(rawOutput);

        var (badge, tone) = brief.Active
            ? ("获取中", ToolOutcomeTone.Running)
            : brief.Failed
                ? ("获取失败", ToolOutcomeTone.Error)
                : ("已获取", ToolOutcomeTone.Success);

        return new ToolExecutionModel(
            brief,
            ToolCategory.Web,
            headline.Length > 0 ? headline : brief.Detail,
            subline,
            badge,
            tone,
            null,
            null,
            [],
            null,
            string.IsNullOrWhiteSpace(url) ? null : url,
            null,
            rawOutput,
            lineCount,
            "已完成联网检索。",
            [.. meta],
            [],
            [],
            [],
            0,
            0,
            [],
            rawParams,
            rawOutput);
    }

    private static ToolExecutionModel AnalyzeChecklist(ToolCall tool, ToolBrief brief, string rawParams, string rawOutput) {
        var steps = new List<ToolStepItem>();
        if (tool.Parameters.ValueKind == JsonValueKind.Object &&
            tool.Parameters.TryGetProperty("steps", out var stepsEl) &&
            stepsEl.ValueKind == JsonValueKind.Array) {
            foreach (var item in stepsEl.EnumerateArray()) {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var title = GetString(item, "title", "Title") ?? "";
                var status = GetString(item, "status", "Status") ?? "pending";
                if (!string.IsNullOrWhiteSpace(title)) steps.Add(new ToolStepItem(title, status));
            }
        }

        var doneCount = steps.Count(s => s.Status.Equals("done", StringComparison.OrdinalIgnoreCase));
        var activeStep = steps.FirstOrDefault(s => s.Status.Equals("in_progress", StringComparison.OrdinalIgnoreCase));
        var hasFailed = steps.Any(s => s.Status.Equals("failed", StringComparison.OrdinalIgnoreCase));

        var headline = activeStep is not null
            ? activeStep.Title
            : (steps.Count > 0 && doneCount == steps.Count ? "全部步骤已完成" : $"共 {steps.Count} 个计划步骤");

        var badge = steps.Count > 0 ? $"{doneCount}/{steps.Count} 完成" : "已更新";
        var tone = hasFailed
            ? ToolOutcomeTone.Error
            : (steps.Count > 0 && doneCount == steps.Count ? ToolOutcomeTone.Success : ToolOutcomeTone.Running);

        return new ToolExecutionModel(
            brief,
            ToolCategory.Checklist,
            headline,
            "",
            badge,
            tone,
            null,
            null,
            [],
            null,
            null,
            null,
            "",
            steps.Count,
            "任务清单已更新。",
            [],
            [.. steps],
            [],
            [],
            0,
            0,
            [],
            rawParams,
            rawOutput);
    }

    private static ToolExecutionModel AnalyzeGeneric(ToolCall tool, ToolBrief brief, ToolCategory category, string rawParams, string rawOutput) {
        var meta = new List<ToolMetaItem>();
        if (tool.Parameters.ValueKind == JsonValueKind.Object) {
            foreach (var prop in tool.Parameters.EnumerateObject()) {
                if (HiddenGenericKeys.Contains(prop.Name)) continue;
                var valStr = FormatJsonValueInline(prop.Value);
                if (string.IsNullOrWhiteSpace(valStr)) continue;
                var label = KnownParamLabels.TryGetValue(prop.Name, out var localized) ? localized : prop.Name;
                var isMono = prop.Name.Contains("path", StringComparison.OrdinalIgnoreCase)
                    || prop.Name.Contains("id", StringComparison.OrdinalIgnoreCase)
                    || prop.Name.Contains("cmd", StringComparison.OrdinalIgnoreCase)
                    || prop.Name.Contains("url", StringComparison.OrdinalIgnoreCase);
                meta.Add(new ToolMetaItem(label, valStr, Monospace: isMono));
            }
        }

        var prettyOutput = TryFormatJsonOutput(rawOutput);
        var lineCount = CountNonEmptyLines(prettyOutput);
        var (badge, tone) = brief.Active
            ? ("执行中", ToolOutcomeTone.Running)
            : brief.Failed
                ? ("失败", ToolOutcomeTone.Error)
                : (lineCount > 1 ? $"完成 · {lineCount} 行" : "已完成", ToolOutcomeTone.Success);

        return new ToolExecutionModel(
            brief,
            category,
            brief.Detail.Length > 0 ? brief.Detail : brief.Action,
            "",
            badge,
            tone,
            null,
            null,
            [],
            null,
            null,
            null,
            prettyOutput,
            lineCount,
            "已完成调用，无额外输出。",
            [.. meta],
            [],
            [],
            [],
            0,
            0,
            [],
            rawParams,
            rawOutput);
    }

    public static (int? ExitCode, string OutputBody, bool IsBackground) ParseCommandOutput(string rawOutput) {
        if (string.IsNullOrWhiteSpace(rawOutput)) return (null, "", false);
        var normalized = rawOutput.Replace("\r\n", "\n").Replace('\r', '\n').Trim();

        int? exitCode = null;
        var rest = normalized;
        var m = CommandExitRegex.Match(normalized);
        if (m.Success) {
            if (int.TryParse(m.Groups[1].Value, out var code)) exitCode = code;
            rest = normalized[m.Length..].TrimStart();
        }

        if (rest.StartsWith("Command output:", StringComparison.OrdinalIgnoreCase)) {
            rest = rest["Command output:".Length..].TrimStart('\r', '\n');
        }

        var isBg = exitCode is null && (
            normalized.Contains("running in the background", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("background task", StringComparison.OrdinalIgnoreCase));

        return (exitCode, rest.TrimEnd(), isBg);
    }

    public static string[] SplitCommandChain(string command) {
        if (string.IsNullOrWhiteSpace(command)) return [];
        // Preserve multi-line scripts (heredocs, python -c, etc.) as a single block.
        if (command.Contains('\n') || command.Contains("<<")) return [command.Trim()];

        var result = new List<string>();
        var current = new StringBuilder();
        bool inSingle = false, inDouble = false, escaped = false;
        int parenDepth = 0;

        for (int i = 0; i < command.Length; i++) {
            var ch = command[i];
            if (escaped) {
                current.Append(ch);
                escaped = false;
                continue;
            }
            if (ch == '\\' && !inSingle) {
                current.Append(ch);
                escaped = true;
                continue;
            }
            if (ch == '\'' && !inDouble) {
                inSingle = !inSingle;
                current.Append(ch);
                continue;
            }
            if (ch == '"' && !inSingle) {
                inDouble = !inDouble;
                current.Append(ch);
                continue;
            }
            if (!inSingle && !inDouble) {
                if (ch is '(' or '{') parenDepth++;
                else if (ch is ')' or '}' && parenDepth > 0) parenDepth--;

                if (parenDepth == 0) {
                    if (ch == ';') {
                        var seg = current.ToString().Trim();
                        if (seg.Length > 0) result.Add(seg);
                        current.Clear();
                        continue;
                    }
                    if (ch == '&' && i + 1 < command.Length && command[i + 1] == '&') {
                        var seg = current.ToString().Trim();
                        if (seg.Length > 0) result.Add(seg);
                        current.Clear();
                        i++;
                        continue;
                    }
                }
            }
            current.Append(ch);
        }

        var last = current.ToString().Trim();
        if (last.Length > 0) result.Add(last);
        return result.Count > 0 ? [.. result] : [command.Trim()];
    }

    public static string CleanCommandPreview(string segment, int maxLen = 64) {
        if (string.IsNullOrWhiteSpace(segment)) return "";
        var firstLine = segment.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith('#')) ?? "";
        var compact = MultiWhitespaceRegex.Replace(firstLine, " ");
        compact = LeadingBinaryPathRegex.Replace(compact, "$1");
        return compact.Length > maxLen ? compact[..maxLen] + "…" : compact;
    }

    private static (string Headline, string Subline) BuildCommandHeadline(string summary, string[] segments, string effectiveCmd) {
        var firstPreview = segments.Length > 0
            ? CleanCommandPreview(segments[0], summary.Length > 0 ? 44 : 62)
            : CleanCommandPreview(effectiveCmd, summary.Length > 0 ? 44 : 62);
        var extraSuffix = segments.Length > 1 ? $" (+{segments.Length - 1})" : "";

        if (!string.IsNullOrWhiteSpace(summary)) {
            var cleanSummary = summary.Length > 48 ? summary[..48] + "…" : summary;
            return (cleanSummary, firstPreview.Length > 0 ? firstPreview + extraSuffix : "");
        }
        return (firstPreview.Length > 0 ? firstPreview + extraSuffix : "执行终端命令", "");
    }

    private static (string Badge, ToolOutcomeTone Tone) ComputeCommandOutcome(ToolBrief brief, int? exitCode, int lineCount, bool isBackground, bool isDaemon) {
        if (brief.Active) return ("运行中", ToolOutcomeTone.Running);
        if (isBackground || isDaemon) return ("后台运行", ToolOutcomeTone.Running);
        if (exitCode is int code) {
            if (code == 0 && !brief.Failed) {
                return (lineCount > 0 ? $"退出码 0 · {lineCount} 行" : "退出码 0", ToolOutcomeTone.Success);
            }
            return ($"退出码 {code}", ToolOutcomeTone.Error);
        }
        if (brief.Failed) return ("执行失败", ToolOutcomeTone.Error);
        return (lineCount > 0 ? $"完成 · {lineCount} 行" : "已完成", ToolOutcomeTone.Success);
    }

    private static string CompactPath(string raw) {
        var normalized = raw.Replace('\\', '/').Trim();
        if (normalized.Length == 0 || normalized == "/") return normalized;
        var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return normalized;
        if (parts.Length == 1) return parts[0];
        var parent = parts[^2];
        if (parent is "ubuntu" or "home" or "Users" or "workspace" or ".agy-uploads") return parts[^1];
        return $"{parent}/{parts[^1]}";
    }

    private static int CountNonEmptyLines(string text) {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        int count = 0;
        foreach (var line in text.Split('\n')) {
            if (line.Trim().Length > 0) count++;
        }
        return count;
    }

    private static string FormatRawJson(JsonElement el) {
        if (el.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return "";
        try {
            return JsonSerializer.Serialize(el, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        } catch {
            return el.ToString();
        }
    }

    private static string TryFormatJsonOutput(string raw) {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var trimmed = raw.Trim();
        if (!(trimmed.StartsWith('{') && trimmed.EndsWith('}')) && !(trimmed.StartsWith('[') && trimmed.EndsWith(']'))) {
            return raw;
        }
        try {
            using var doc = JsonDocument.Parse(trimmed);
            return JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        } catch {
            return raw;
        }
    }

    private static string FormatJsonValueInline(JsonElement val) => val.ValueKind switch {
        JsonValueKind.String => val.GetString()?.Trim() ?? "",
        JsonValueKind.True => "是",
        JsonValueKind.False => "否",
        JsonValueKind.Number => val.GetRawText(),
        JsonValueKind.Array => $"[{val.GetArrayLength()} 项] " + string.Join("、", val.EnumerateArray().Take(4).Select(FormatJsonValueInline).Where(s => s.Length > 0)),
        JsonValueKind.Object => FormatRawJson(val),
        _ => ""
    };

    private static bool TryGetProperty(JsonElement obj, out JsonElement found, params string[] keys) {
        if (obj.ValueKind == JsonValueKind.Object) {
            foreach (var k in keys) {
                if (obj.TryGetProperty(k, out found)) return true;
            }
            foreach (var p in obj.EnumerateObject()) {
                foreach (var k in keys) {
                    if (p.Name.Equals(k, StringComparison.OrdinalIgnoreCase)) {
                        found = p.Value;
                        return true;
                    }
                }
            }
        }
        found = default;
        return false;
    }

    private static string? GetString(JsonElement obj, params string[] keys) =>
        TryGetProperty(obj, out var prop, keys) && prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;

    private static int? GetInt(JsonElement obj, params string[] keys) =>
        TryGetProperty(obj, out var prop, keys) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var v) ? v : null;

    private static double? TryGetDouble(JsonElement obj, params string[] keys) =>
        TryGetProperty(obj, out var prop, keys) && prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out var v) ? v : null;

    private static bool? GetBool(JsonElement obj, params string[] keys) =>
        TryGetProperty(obj, out var prop, keys) && prop.ValueKind is JsonValueKind.True or JsonValueKind.False ? prop.GetBoolean() : null;
}
