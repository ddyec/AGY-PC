using System.Text.Json;
using System.Text.Json.Serialization;

namespace AGY.PC.Core;

public static class Wire {
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };
}
public sealed record Credentials(string Address, string Token) {
    public static Credentials Validate(string address, string token) {
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var url) || url.Scheme != "https" || string.IsNullOrEmpty(url.Host)
            || !string.IsNullOrEmpty(url.UserInfo) || !string.IsNullOrEmpty(url.Query) || !string.IsNullOrEmpty(url.Fragment)
            || url.AbsolutePath != "/" || token.Trim().Length < 32 || token.Any(char.IsControl))
            throw new InvalidOperationException("请输入 HTTPS 服务器地址和完整连接密钥。");
        return new(url.GetLeftPart(UriPartial.Authority), token.Trim());
    }
}
public sealed record Capabilities(bool SeparateEffort, bool NativeApprovals, bool Artifacts, bool FileBrowser, bool DirectoryMentions, bool ProjectSnapshots = false, bool AiHybridBuilds = false, bool Queue = false, bool Steering = false, bool AutoMode = false, bool AdditionalDirs = false, bool Sandbox = false, bool CliHistory = false, bool IncrementalSync = false, bool LargeFileSync = false, bool ScpTransfer = false, bool UacApprovals = false, bool InteractiveQuestions = false);
public sealed record DeviceAck(string AccountProfile, bool Active = true, bool Recovered = false);
public sealed record BuildJob(string Id, string SessionID, string Command, string Subdirectory, string[] Artifacts, double Deadline, bool SyncWorkspace = true, string ArtifactDestination = "auto", bool UacApproved = false, string? UacReason = null, string[]? UacRisks = null);
public sealed record BuildDispatch(BuildJob? Job, string? Lease, string AccountProfile);
public sealed record ServerScpInfo(string Host, int Port, string User);
public sealed record GatewayStatus(string Name, int Version, string[] Roots, string DefaultModel, string AccountProfile, Capabilities Capabilities, long? MaxFileBytes = null, long? LargeFileThresholdBytes = null, ServerScpInfo? Scp = null);
public sealed record ModelVariant(string Id, string Effort);
public sealed record ModelFamily(string Id, string Name, ModelVariant[] Variants, string[] Efforts, string DefaultEffort) { public override string ToString() => Name; }
public sealed record ModelInfo(string Id, string Name);
public sealed record ModelReply(ModelInfo[] Models, ModelFamily[] Families);
public sealed record SessionsReply(Session[] Sessions);
public sealed record Attachment(string Id, string Name, string Mime, long Size, string? Path);
public sealed record ToolCall(string Id, string Name, string State, JsonElement Parameters, string Output, bool? IsError);
public sealed record ResponseStep(int Index, string Text, string? Thinking = null);
public sealed record GuidanceItem(string Id, int Index, string Text);
public sealed record InboxItem(string Id, string SessionID, string Delivery, string Status, string Text, double CreatedAt, string Error, int AttachmentCount);
public sealed record ChatMessage(string Id, string Role, string Text, Attachment[]? Attachments, ToolCall[]? Tools, ResponseStep[]? Steps, GuidanceItem[]? Guidance = null, string? FinalText = null);
public sealed record ApprovalOption(string Id, string Label);
public sealed record QuestionPrompt(string Question, string[] Options, [property: JsonPropertyName("is_multi_select")] bool IsMultiSelect = false);
public sealed record Approval(
    string Id,
    string SessionID,
    string Tool,
    JsonElement Parameters,
    double CreatedAt,
    double ExpiresAt,
    string? Kind = null,
    string? Title = null,
    string? Question = null,
    string? Reason = null,
    string[]? Risks = null,
    string? Platform = null,
    string? Command = null,
    ApprovalOption[]? Options = null,
    QuestionPrompt[]? Questions = null) {
    public bool IsUacQuestion => string.Equals(Kind, "uac_question", StringComparison.OrdinalIgnoreCase) || string.Equals(Tool, "windows_uac_approval", StringComparison.OrdinalIgnoreCase);
    public bool IsInteractiveQuestion => string.Equals(Kind, "question", StringComparison.OrdinalIgnoreCase) || string.Equals(Tool, "ask_question", StringComparison.OrdinalIgnoreCase);
}
public sealed record Session(string Id, string Name, string Cwd, string Model, string Mode, double Modified, bool Running,
    string ConversationID, string Error, int Revision, ChatMessage[]? Messages, string? BaseModel, string? Effort, string? ApprovalMode, Approval[]? Approvals, InboxItem[]? Inbox = null) {
    public string DisplayName => FileRules.CleanText(Name) is { Length: > 0 } cleaned ? cleaned : "新会话";
    public string WorkspaceTail => (Cwd ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "工作区";
    public string MetaLine {
        get {
            if (Running) return $"{WorkspaceTail} · 运行中";
            if (Modified <= 0) return WorkspaceTail;
            var age = DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds((long)Modified);
            var when = age.TotalMinutes < 1 ? "刚刚"
                : age.TotalHours < 1 ? $"{(int)age.TotalMinutes} 分钟前"
                : age.TotalDays < 1 ? $"{(int)age.TotalHours} 小时前"
                : age.TotalDays < 7 ? $"{(int)age.TotalDays} 天前"
                : DateTimeOffset.FromUnixTimeSeconds((long)Modified).ToLocalTime().ToString("MM-dd");
            return $"{WorkspaceTail} · {when}";
        }
    }
    public override string ToString() => DisplayName;
}
public sealed record FileEntry(string Name, string Path, bool Directory, long Size, double Modified) {
    public string Label => (Directory ? "📁  " : "📄  ") + Name;
}
public sealed record FileListing(string Root, string Path, FileEntry[] Entries);
public sealed record LimitReply(double FetchedAt, string Source, LimitGroup[] Groups, string? Description = null);
public sealed record LimitGroup(string Name, string? Description, LimitBucket[] Buckets) {
    public string DisplayName => Name switch {
        "Gemini Models" => "Gemini 系列模型",
        "Claude and GPT models" => "Claude 与 GPT 系列模型",
        "Tab Models" => "Tab 代码补全模型",
        _ => Name
    };
    public string? DisplayDescription => Description switch {
        "Quota usage is shared across all Gemini models" => "所有 Gemini 模型共享此额度池",
        "Quota usage is shared across all Claude and GPT models" => "所有 Claude 与 GPT 模型共享此额度池",
        "Quota usage is shared across all Tab models" => "所有 Tab 补全模型共享此额度池",
        _ => Description
    };
}
public sealed record LimitBucket(
    string Id,
    string Name,
    [property: JsonPropertyName("remaining_fraction")] double? Remaining,
    [property: JsonPropertyName("reset_time")] string? Reset,
    string? Window,
    string? Description = null) {
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }
    public double? EffectiveRemaining => Remaining ?? (Extra is not null && (Extra.TryGetValue("remaining", out var r) || Extra.TryGetValue("remainingFraction", out r)) && r.ValueKind == JsonValueKind.Number ? r.GetDouble() : null);
    public string? EffectiveReset => !string.IsNullOrWhiteSpace(Reset) ? Reset : (Extra is not null && (Extra.TryGetValue("reset", out var s) || Extra.TryGetValue("resetTime", out s)) && s.ValueKind == JsonValueKind.String ? s.GetString() : null);
    public string DisplayTitle => Window switch {
        "5h" => "5 小时可用额度",
        "weekly" => "每周可用额度",
        _ => Name switch {
            "Weekly Limit Remaining" => "每周可用额度",
            "Five Hour Limit Remaining" => "5 小时可用额度",
            _ => Name
        }
    };
}
public sealed record Reference(string Path, string Label, bool Directory);
public sealed record PendingSend(string SessionID, string RequestID, string Text, string[] Attachments, Reference[] References);
public sealed record Draft(string Text, Reference[] References);
public sealed record QueuedMessage(string Id, string Text, Reference[] References, double CreatedAt);
public sealed record AgySkillItem(string Id, string Name, string Category, string Description, string TriggerText, string? FilePath = null, bool IsBuiltIn = true);
public sealed record TaskSettings(string Model, string Effort, string ApprovalMode, string Mode, string Workspace) {
    public TaskSettings Validate(ModelFamily[] families, string[] roots, string defaultModel) {
        var family = families.FirstOrDefault(f => f.Id == Model)
            ?? families.FirstOrDefault(f => f.Variants.Any(v => v.Id == defaultModel)) ?? families.First();
        var validWorkspace = !string.IsNullOrWhiteSpace(Workspace) && roots.Any(r => FileRules.Within(Workspace, r)) ? Workspace : roots.First();
        return this with {
            Model = family.Id,
            Effort = family.Efforts.Contains(Effort) ? Effort : family.DefaultEffort,
            ApprovalMode = ApprovalMode is "review" or "turbo" ? ApprovalMode : "review",
            Mode = Mode is "plan" or "accept-edits" or "auto" ? Mode : "plan",
            Workspace = validWorkspace
        };
    }
}
public sealed class ProfileState {
    public TaskSettings? Settings { get; set; }
    public string Presentation { get; set; } = "步骤摘要";
    public string Theme { get; set; } = "Default";
    public string SendShortcut { get; set; } = "enter";
    public bool AiBuildsEnabled { get; set; } = true;
    public BuildPlan? Build { get; set; }
    public PendingSend? Pending { get; set; }
    public Dictionary<string, Draft> Drafts { get; set; } = [];
    public Dictionary<string, List<QueuedMessage>> Queues { get; set; } = [];
    public List<AgySkillItem> CustomSkills { get; set; } = [];
}
public static class AgyCatalog {
    public static readonly AgySkillItem[] OfficialSlashCommands = [
        new("slash-plan", "/plan · 先做计划", "官方斜杠工作流", "在动手修改前先进行代码库调研，输出分步实施方案。", "/plan "),
        new("slash-boost", "/boost · 深度思考与验证", "官方斜杠工作流", "开启深度推理、多视角方案对比与严格验证，适合复杂架构或疑难杂症。", "/boost "),
        new("slash-goal", "/goal · 目标自治推进", "官方斜杠工作流", "面向长时复杂目标，持续自主执行并验证，直到完整达成目标才停止。", "/goal "),
        new("slash-teamwork", "/teamwork · 多代理协同", "官方斜杠工作流", "启动多个自治子代理（Subagents）并行分工，协同处理大型项目。", "/teamwork "),
        new("slash-grill", "/grill-me · 交互式对齐", "官方斜杠工作流", "通过结构化提问与你对齐设计取舍与边界条件，消除需求歧义。", "/grill-me "),
        new("slash-learn", "/learn · 沉淀项目经验", "官方斜杠工作流", "将本次调试经验、排错规律或工程规范沉淀为可复用的技能与规则。", "/learn "),
        new("slash-browser", "/browser · 浏览器与网页交互", "官方斜杠工作流", "使用浏览器检索在线文档、抓取网页或交互测试 Web 应用。", "/browser "),
        new("slash-schedule", "/schedule · 定时与周期任务", "官方斜杠工作流", "设置一次性延时任务或 Cron 周期性自动检查任务。", "/schedule "),
        new("slash-btw", "/btw · 运行中顺便问进度", "官方斜杠工作流", "不中断当前正在执行的任务，顺便催报进度或提出简短插话问题。", "/btw "),
        new("slash-compact", "/compact · 压缩上下文", "官方斜杠工作流", "智能总结并压缩当前长对话历史，释放模型上下文窗口。", "/compact")
    ];

    public static readonly AgySkillItem[] BuiltinSkills = [
        new("skill-agy-customizations", "agy-customizations · 扩展与技能体系", "官方内置 Skill (SKILL.md)", "指导创建与配置 Antigravity 的 SKILL.md 技能、AGENTS.md / GEMINI.md 规则、Plugins、Hooks 与 MCP 服务。", "请激活并遵循内置技能 `agy-customizations`，协助我配置或编写项目的 Skills、Rules、Hooks 或 MCP 扩展：\n"),
        new("skill-antigravity-guide", "antigravity-guide · Antigravity 官方指南", "官方内置 Skill (SKILL.md)", "提供 Antigravity CLI (agy)、Antigravity 2.0、IDE、Python SDK、斜杠命令与权限沙箱的完整指南。", "请激活并遵循内置技能 `antigravity-guide`，解答或执行以下关于 Antigravity 的任务：\n"),
        new("skill-create-skill-md", "创建项目 SKILL.md 技能包", "技能工程模板", "在当前项目的 .agents/skills/<name>/SKILL.md 下创建可按需加载的专业工作流技能。", "请在当前项目工作区的 `.agents/skills/` 目录下创建一个符合 Antigravity 规范的 `SKILL.md` 技能文件（包含 YAML frontmatter 的 `name` 与 `description`，以及清晰的执行步骤说明）。技能主题为：\n"),
        new("skill-create-agents-md", "编写项目 AGENTS.md / GEMINI.md 规则", "规则工程模板", "在项目根目录创建或更新层级化上下文规则文件，约束代码风格与安全边界。", "请在当前项目工作区创建或完善 `AGENTS.md`（或 `GEMINI.md`）项目规则文件，明确本项目的架构约定、构建测试命令与代码规范：\n")
    ];
}
public sealed class AppState {
    public NetworkSettings Network { get; set; } = new();
    public ScpSettings Scp { get; set; } = new();
    public string DeviceId { get; set; } = "";
    public Credentials? Connection { get; set; }
    public Dictionary<string, ProfileState> Profiles { get; set; } = [];
}
public static class FileRules {
    public const long MaxFile = 2L * 1024 * 1024 * 1024;
    public const long LargeFileThreshold = 25L * 1024 * 1024;
    public const int MaxSnapshotEntries = 50000;
    public static bool IsWindowsOnlyDeliverable(string filePath) {
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext is ".exe" or ".msi" or ".msix" or ".appx" or ".dll" or ".pdb" or ".sys" or ".cab") return true;
        var name = Path.GetFileName(filePath).ToLowerInvariant();
        return ext == ".zip" && (name.Contains("win-x64") || name.Contains("win-arm64") || name.Contains("windows") || name.Contains("agy-pc"));
    }
    public static string CleanText(string? value) =>
        string.IsNullOrEmpty(value) ? "" : value.Replace("\uFFFC", "").Replace("\uFFFD", "").Trim();
    public static string PresentationLabel(string value) => value switch {
        "步骤摘要" or "思考与执行" => "思考与执行",
        "结论优先" => "结论优先",
        _ => "原版"
    };
    public static bool Within(string path, string root) => path.StartsWith('/') && !path.Split('/').Contains("..")
        && (path.TrimEnd('/') == root.TrimEnd('/') || path.StartsWith(root.TrimEnd('/') + "/", StringComparison.Ordinal));
    public static string Label(string scope, string folder, string name, bool directory) =>
        (scope == "uploads" ? "上传/" : scope == "artifacts" ? "产物/" : "") +
        string.Join('/', new[] { folder.Trim('/'), name }.Where(s => s.Length > 0)) + (directory ? "/" : "");
    public static string SafeName(string value) {
        var name = value.Replace('\\','/').Split('/').LastOrDefault() ?? "download";
        name = new string(name.Select(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c) ? '_' : c).ToArray()).TrimEnd(' ','.');
        if (string.IsNullOrWhiteSpace(name)) name = "download";
        var stem = name.Split('.')[0];
        if (new[] {"CON","PRN","AUX","NUL","COM1","COM2","COM3","COM4","COM5","COM6","COM7","COM8","COM9","LPT1","LPT2","LPT3","LPT4","LPT5","LPT6","LPT7","LPT8","LPT9"}.Contains(stem, StringComparer.OrdinalIgnoreCase)) name = "_" + name;
        return name.Length > 180 ? name[..180] : name;
    }
    public static string EffortLabel(string value) => value switch { "low" => "低", "medium" => "中", "high" => "高", "xhigh" => "更高", "max" => "最高", "" => "由模型决定", _ => value };
}

public enum ComposerKeyAction { None, Send, Enqueue, Steer }

public static class ComposerShortcuts {
    public static string Normalize(string? value) =>
        string.Equals(value, "ctrl-enter", StringComparison.OrdinalIgnoreCase) ? "ctrl-enter" : "enter";

    public static bool ShouldSuppressEditorNewline(
        string? sendShortcut,
        bool ctrl,
        bool shift,
        bool alt,
        bool imeComposing) {
        if (alt) return false;
        if (imeComposing && !ctrl) return false;
        if (ctrl) return true;
        if (shift) return false;
        return Normalize(sendShortcut) == "enter";
    }

    public static ComposerKeyAction ResolveEnterAction(
        string? sendShortcut,
        bool ctrl,
        bool shift,
        bool alt,
        bool imeComposing,
        bool isRepeat,
        bool isRunning,
        bool canSend,
        bool canEnqueue,
        bool canSteer) {
        if (alt) return ComposerKeyAction.None;
        if (imeComposing && !ctrl) return ComposerKeyAction.None;
        if (ctrl && shift) {
            return (isRunning && !isRepeat && canSteer) ? ComposerKeyAction.Steer : ComposerKeyAction.None;
        }
        if (shift) return ComposerKeyAction.None;
        var mode = Normalize(sendShortcut);
        if (!ctrl && mode != "enter") return ComposerKeyAction.None;
        if (isRepeat) return ComposerKeyAction.None;
        if (isRunning) return canEnqueue ? ComposerKeyAction.Enqueue : ComposerKeyAction.None;
        return canSend ? ComposerKeyAction.Send : ComposerKeyAction.None;
    }
}

public sealed record ToolBrief(string Action, string Detail, string Glyph, bool Active, bool Failed) {
    public string Combined => string.IsNullOrEmpty(Detail) ? Action : $"{Action} · {Detail}";
}

public enum TimelineSectionKind { Thinking, Step, Guidance, ToolGroup }

public sealed record TimelineSection(
    string Id,
    TimelineSectionKind Kind,
    string Text,
    ToolCall[] Tools);

public sealed record TimelineTurn(TimelineSection[] Sections, string FinalAnswer);

public sealed record FileDiffStat(string Path, string DisplayName, int Added, int Removed, ToolCall[] Tools);

public sealed record TimelineSettledSummary(
    string Title,
    string Detail,
    int TotalAdded,
    int TotalRemoved,
    FileDiffStat[] FileChanges,
    int ReadCount,
    int CommandCount,
    int SearchCount,
    int ThinkingCount,
    int FailedCount);

public sealed record DiffLine(char Kind, string Text); // '+', '-', ' '

public static class TimelinePresentation {
    private static readonly HashSet<string> CompactPathSkipParents = new(StringComparer.OrdinalIgnoreCase) {
        ".agy-uploads", "workspace", "ubuntu", "home", "Users"
    };

    private static readonly System.Text.RegularExpressions.Regex MultiWhitespace = new(@"\s+", System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex OutputDiffCountsRegex = new(@"\(\+(\d+)\s*/\s*-(\d+)", System.Text.RegularExpressions.RegexOptions.Compiled);

    public static TimelineTurn Build(ChatMessage message, bool isRunning) {
        if (message.Role == "user") {
            return new([], FileRules.CleanText(message.Text));
        }

        var orderedSteps = (message.Steps ?? [])
            .Select((step, idx) => (Step: step, OriginalIndex: idx))
            .OrderBy(x => x.Step.Index)
            .ThenBy(x => x.OriginalIndex)
            .Select(x => x.Step)
            .ToArray();

        var tools = message.Tools ?? [];
        var lastToolIndex = -1;
        foreach (var tool in tools) {
            if (int.TryParse(tool.Id, out var parsed) && parsed > lastToolIndex) {
                lastToolIndex = parsed;
            }
        }

        var rawText = FileRules.CleanText(message.Text);
        var explicitFinal = FileRules.CleanText(message.FinalText);
        var lastResponse = orderedSteps.Length > 0 ? orderedSteps[^1] : null;
        var lastResponseText = lastResponse is null ? "" : FileRules.CleanText(lastResponse.Text);

        string finalAnswer = "";
        if (!isRunning) {
            if (explicitFinal.Length > 0) {
                finalAnswer = explicitFinal;
            } else {
                var legacyFinal = orderedSteps.Length == 0
                    || rawText != lastResponseText
                    || (lastResponse is not null && lastResponse.Index > lastToolIndex);
                if (legacyFinal && rawText.Length > 0) {
                    finalAnswer = rawText;
                } else if (rawText.Length == 0 && lastResponseText.Length > 0 && lastResponse is not null && lastResponse.Index > lastToolIndex) {
                    finalAnswer = lastResponseText;
                }
            }

            // If legacy concatenated text ends with the final step text after tools, prefer the clean trailing answer.
            if (explicitFinal.Length == 0 && tools.Length > 0 && lastResponse is not null && lastResponse.Index > lastToolIndex && lastResponseText.Length > 0) {
                if (finalAnswer.Length > lastResponseText.Length && finalAnswer.EndsWith(lastResponseText, StringComparison.Ordinal)) {
                    finalAnswer = lastResponseText;
                }
            }
        }

        int? repeatedFinalStepIndex = null;
        if (!isRunning && finalAnswer.Length > 0 && lastResponse is not null && lastResponse.Index > lastToolIndex && lastResponseText == finalAnswer) {
            repeatedFinalStepIndex = lastResponse.Index;
        }

        var entries = new List<(int Order, int KindRank, int Sequence, TimelineSectionKind Kind, string Id, string Text, ToolCall? Tool)>();
        var seq = 0;

        foreach (var g in message.Guidance ?? []) {
            var clean = FileRules.CleanText(g.Text);
            if (clean.Length > 0) {
                entries.Add((g.Index, 1, seq++, TimelineSectionKind.Guidance, g.Id, clean, null));
            }
        }

        foreach (var tool in tools) {
            var order = int.TryParse(tool.Id, out var parsed) ? parsed : 9000;
            entries.Add((order, 3, seq++, TimelineSectionKind.ToolGroup, $"{message.Id}-tool-{tool.Id}", "", tool));
        }

        foreach (var step in orderedSteps) {
            var cleanThinking = FileRules.CleanText(step.Thinking);
            if (cleanThinking.Length > 0) {
                entries.Add((step.Index, 0, seq++, TimelineSectionKind.Thinking, $"{message.Id}-thinking-{step.Index}", cleanThinking, null));
            }
            var cleanStep = FileRules.CleanText(step.Text);
            if (cleanStep.Length > 0 && step.Index != repeatedFinalStepIndex) {
                entries.Add((step.Index, 2, seq++, TimelineSectionKind.Step, $"{message.Id}-step-{step.Index}", cleanStep, null));
            }
        }

        entries.Sort((a, b) => {
            var c = a.Order.CompareTo(b.Order);
            if (c != 0) return c;
            c = a.KindRank.CompareTo(b.KindRank);
            if (c != 0) return c;
            return a.Sequence.CompareTo(b.Sequence);
        });

        var sections = new List<TimelineSection>();
        var pendingTools = new List<ToolCall>();
        string? pendingToolSectionId = null;

        void FlushTools() {
            if (pendingTools.Count == 0) return;
            sections.Add(new TimelineSection(pendingToolSectionId ?? $"{message.Id}-tools-{sections.Count}", TimelineSectionKind.ToolGroup, "", [.. pendingTools]));
            pendingTools.Clear();
            pendingToolSectionId = null;
        }

        foreach (var entry in entries) {
            if (entry.Kind == TimelineSectionKind.ToolGroup && entry.Tool is { } tool) {
                pendingToolSectionId ??= entry.Id;
                pendingTools.Add(tool);
            } else {
                FlushTools();
                sections.Add(new TimelineSection(entry.Id, entry.Kind, entry.Text, []));
            }
        }
        FlushTools();

        // If running and no structured sections exist yet, still surface raw streaming text if any.
        if (isRunning && sections.Count == 0 && rawText.Length > 0) {
            finalAnswer = rawText;
        }

        return new TimelineTurn([.. sections], finalAnswer);
    }

    public static ToolBrief DescribeTool(ToolCall tool) {
        var name = (tool.Name ?? "").Trim();
        var (action, glyph) = name switch {
            "read" or "read_file" or "view_file" => ("读取", "\uE8A5"),
            "write" or "write_file" or "write_to_file" => ("写入", "\uE70F"),
            "edit" or "edit_file" or "replace_file_content" or "multi_replace_file_content" => ("修改", "\uE70F"),
            "bash" or "run_command" => ("命令", "\uE756"),
            "grep" or "grep_search" => ("搜索内容", "\uE721"),
            "find" or "find_by_name" => ("查找文件", "\uE8B7"),
            "list_dir" => ("浏览目录", "\uE8B7"),
            "search_web" => ("网页搜索", "\uE774"),
            "read_url_content" => ("读取网页", "\uE774"),
            "invoke_subagent" => ("子智能体", "\uE716"),
            "define_subagent" => ("定义子智能体", "\uE8FA"),
            "manage_subagents" => ("管理子智能体", "\uE716"),
            "send_message" => ("发送协作消息", "\uE724"),
            "manage_task" => ("后台任务", "\uE823"),
            "schedule" => ("定时任务", "\uE916"),
            "ask_question" => ("向你提问", "\uE897"),
            "run_workflow" => ("运行工作流", "\uE9D5"),
            "swarm" => ("协作编队", "\uE902"),
            "update_steps" => ("更新步骤", "\uE762"),
            "mcp_agy-connected-devices_connected_device_inspect" => ("本机设备探测", "\uE7F4"),
            "mcp_agy-connected-devices_connected_device_build" => ("本机构建执行", "\uE90F"),
            _ when name.StartsWith("mcp_", StringComparison.OrdinalIgnoreCase) => FormatMcpToolAction(name),
            _ => (name.Length > 0 ? name : "工具执行", "\uE90F")
        };

        var detail = ExtractToolDetail(name, tool.Parameters);
        var state = (tool.State ?? "").Trim();
        var active = state.Equals("ACTIVE", StringComparison.OrdinalIgnoreCase)
            || state.Equals("RUNNING", StringComparison.OrdinalIgnoreCase);
        var failed = tool.IsError == true;

        return new ToolBrief(action, detail, glyph, active, failed);
    }

    public static string ToolGroupPreview(ToolCall[] tools) {
        var seen = new List<string>(2);
        foreach (var tool in tools) {
            var brief = DescribeTool(tool);
            var item = string.IsNullOrEmpty(brief.Detail) ? brief.Action : $"{brief.Action} {brief.Detail}";
            if (item.Length > 0 && !seen.Contains(item)) {
                seen.Add(item);
            }
            if (seen.Count >= 2) break;
        }
        if (seen.Count == 0) return $"共 {tools.Length} 项操作";
        var suffix = tools.Length > seen.Count ? $" 等 {tools.Length} 项" : "";
        return string.Join(" · ", seen) + suffix;
    }

    private static bool TryGetPropertyCI(JsonElement obj, out JsonElement found, params string[] names) {
        if (obj.ValueKind == JsonValueKind.Object) {
            foreach (var name in names) {
                if (obj.TryGetProperty(name, out found)) return true;
            }
            foreach (var prop in obj.EnumerateObject()) {
                foreach (var name in names) {
                    if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) {
                        found = prop.Value;
                        return true;
                    }
                }
            }
        }
        found = default;
        return false;
    }

    private static string? GetStringCI(JsonElement obj, params string[] names) =>
        TryGetPropertyCI(obj, out var prop, names) && prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;

    public static (int Added, int Removed, DiffLine[] Lines) ComputeToolDiff(ToolCall tool) {
        var name = (tool.Name ?? "").Trim();
        var isEdit = name is "edit" or "edit_file" or "replace_file_content" or "multi_replace_file_content";
        var isWrite = name is "write" or "write_file" or "write_to_file";
        if (!isEdit && !isWrite) return (0, 0, []);

        var diffLines = new List<DiffLine>();
        int added = 0, removed = 0;

        void AddBlock(string? oldText, string? newText) {
            var oldLines = string.IsNullOrEmpty(oldText) ? [] : oldText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var newLines = string.IsNullOrEmpty(newText) ? [] : newText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

            // Trim common prefix and suffix so only actual changed lines are counted and shown.
            int prefix = 0;
            while (prefix < oldLines.Length && prefix < newLines.Length && oldLines[prefix] == newLines[prefix]) prefix++;
            int oldEnd = oldLines.Length - 1;
            int newEnd = newLines.Length - 1;
            while (oldEnd >= prefix && newEnd >= prefix && oldLines[oldEnd] == newLines[newEnd]) { oldEnd--; newEnd--; }

            if (prefix > 0) diffLines.Add(new DiffLine(' ', oldLines[prefix - 1]));
            for (var i = prefix; i <= oldEnd; i++) {
                removed++;
                if (diffLines.Count < 160) diffLines.Add(new DiffLine('-', oldLines[i]));
            }
            for (var i = prefix; i <= newEnd; i++) {
                added++;
                if (diffLines.Count < 160) diffLines.Add(new DiffLine('+', newLines[i]));
            }
            if (oldEnd + 1 < oldLines.Length && diffLines.Count < 160) diffLines.Add(new DiffLine(' ', oldLines[oldEnd + 1]));
        }

        if (tool.Parameters.ValueKind == JsonValueKind.Object) {
            if (isWrite) {
                var content = GetStringCI(tool.Parameters, "Content", "CodeContent", "content", "text");
                if (!string.IsNullOrEmpty(content)) {
                    var lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                    added += lines.Length;
                    foreach (var line in lines.Take(120)) diffLines.Add(new DiffLine('+', line));
                }
            } else {
                if (TryGetPropertyCI(tool.Parameters, out var editsProp, "Edits", "ReplacementChunks", "chunks") && editsProp.ValueKind == JsonValueKind.Array) {
                    foreach (var item in editsProp.EnumerateArray()) {
                        if (item.ValueKind != JsonValueKind.Object) continue;
                        var t = GetStringCI(item, "Target", "TargetContent", "old_string", "old_text", "oldText", "search");
                        var r = GetStringCI(item, "Replacement", "ReplacementContent", "new_string", "new_text", "newText", "replace");
                        if (t is not null || r is not null) AddBlock(t, r);
                    }
                } else {
                    var t = GetStringCI(tool.Parameters, "Target", "TargetContent", "old_string", "old_text", "oldText", "search");
                    var r = GetStringCI(tool.Parameters, "Replacement", "ReplacementContent", "new_string", "new_text", "newText", "replace");
                    if (t is not null || r is not null) AddBlock(t, r);
                }
            }
        }

        if (added == 0 && removed == 0 && !string.IsNullOrEmpty(tool.Output)) {
            foreach (System.Text.RegularExpressions.Match m in OutputDiffCountsRegex.Matches(tool.Output)) {
                if (int.TryParse(m.Groups[1].Value, out var a)) added += a;
                if (int.TryParse(m.Groups[2].Value, out var r)) removed += r;
            }
        }

        if (added == 0 && removed == 0 && !string.IsNullOrEmpty(tool.Output)) {
            foreach (var rawLine in tool.Output.Replace("\r\n", "\n").Split('\n')) {
                if (rawLine.StartsWith('+') && !rawLine.StartsWith("+++")) {
                    added++;
                    if (diffLines.Count < 160) diffLines.Add(new DiffLine('+', rawLine[1..]));
                } else if (rawLine.StartsWith('-') && !rawLine.StartsWith("---")) {
                    removed++;
                    if (diffLines.Count < 160) diffLines.Add(new DiffLine('-', rawLine[1..]));
                }
            }
        }

        return (added, removed, [.. diffLines]);
    }

    public static TimelineSettledSummary SummarizeSettled(TimelineSection[] sections) {
        var thinkingCount = 0;
        var fileMap = new Dictionary<string, (string Path, string DisplayName, int Added, int Removed, List<ToolCall> Tools)>(StringComparer.OrdinalIgnoreCase);
        var fileOrder = new List<string>();
        var readFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var commandCount = 0;
        var searchCount = 0;
        var otherToolCount = 0;
        var failedCount = 0;
        var editOps = 0;
        var readOps = 0;
        var allTools = new List<ToolCall>();

        foreach (var section in sections) {
            if (section.Kind == TimelineSectionKind.Thinking) {
                thinkingCount++;
                continue;
            }
            if (section.Kind != TimelineSectionKind.ToolGroup) continue;
            foreach (var tool in section.Tools) {
                allTools.Add(tool);
                if (tool.IsError == true) failedCount++;
                var name = (tool.Name ?? "").Trim();
                var rawPath = tool.Parameters.ValueKind == JsonValueKind.Object
                    ? FirstNonEmpty(tool.Parameters, "Path", "TargetFile", "AbsolutePath", "path", "file_path")
                    : null;
                var shortName = rawPath is not null ? CompactPath(rawPath) : null;

                switch (name) {
                    case "edit":
                    case "edit_file":
                    case "replace_file_content":
                    case "multi_replace_file_content":
                    case "write":
                    case "write_file":
                    case "write_to_file":
                        editOps++;
                        var (a, r, _) = ComputeToolDiff(tool);
                        var key = rawPath ?? shortName ?? $"file-{editOps}";
                        var display = shortName ?? "未命名文件";
                        if (fileMap.TryGetValue(key, out var existing)) {
                            existing.Tools.Add(tool);
                            fileMap[key] = (existing.Path, existing.DisplayName, existing.Added + a, existing.Removed + r, existing.Tools);
                        } else {
                            fileOrder.Add(key);
                            fileMap[key] = (rawPath ?? display, display, a, r, [tool]);
                        }
                        break;
                    case "read":
                    case "read_file":
                    case "view_file":
                        readOps++;
                        if (!string.IsNullOrEmpty(shortName)) readFiles.Add(shortName);
                        break;
                    case "bash":
                    case "run_command":
                        commandCount++;
                        break;
                    case "grep":
                    case "grep_search":
                    case "find":
                    case "find_by_name":
                    case "list_dir":
                    case "search_web":
                    case "read_url_content":
                        searchCount++;
                        break;
                    default:
                        otherToolCount++;
                        break;
                }
            }
        }

        var fileChanges = fileOrder
            .Select(k => fileMap[k])
            .Select(x => new FileDiffStat(x.Path, x.DisplayName, x.Added, x.Removed, [.. x.Tools]))
            .ToArray();
        var totalAdded = fileChanges.Sum(f => f.Added);
        var totalRemoved = fileChanges.Sum(f => f.Removed);

        var parts = new List<string>();
        if (fileChanges.Length > 0) parts.Add($"修改 {fileChanges.Length} 个文件");
        else if (editOps > 0) parts.Add($"修改文件 {editOps} 次");

        var effectiveReads = readFiles.Count > 0 ? readFiles.Count : readOps;
        if (effectiveReads > 0) parts.Add($"读取 {effectiveReads} 个文件");
        if (commandCount > 0) parts.Add($"执行 {commandCount} 条命令");
        if (searchCount > 0) parts.Add($"检索 {searchCount} 次");
        if (otherToolCount > 0) parts.Add($"调用 {otherToolCount} 项工具");
        if (failedCount > 0) parts.Add($"{failedCount} 项失败");
        if (thinkingCount > 0) parts.Add($"{thinkingCount} 段思考");

        var title = parts.Count > 0
            ? string.Join(" · ", parts)
            : $"共 {sections.Length} 组过程";

        string detail;
        if (fileChanges.Length > 0) {
            var shown = fileChanges.Take(3).Select(f => f.DisplayName).ToArray();
            var more = fileChanges.Length > shown.Length ? $" 等 {fileChanges.Length} 个文件" : "";
            detail = string.Join("、", shown) + more;
        } else if (allTools.Count > 0) {
            detail = ToolGroupPreview([.. allTools]);
        } else if (sections.FirstOrDefault(s => s.Kind == TimelineSectionKind.Thinking) is { } firstThink) {
            detail = Excerpt(firstThink.Text, 80).Replace('\n', ' ');
        } else {
            detail = "点击展开完整思考与执行步骤";
        }

        return new TimelineSettledSummary(title, detail, totalAdded, totalRemoved, fileChanges, effectiveReads, commandCount, searchCount, thinkingCount, failedCount);
    }

    public static string Excerpt(string text, int maxChars = 360) {
        var normalized = text.Trim();
        if (normalized.Length <= maxChars) return normalized;
        var paraEnd = normalized.IndexOf("\n\n", StringComparison.Ordinal);
        if (paraEnd > 0 && paraEnd <= maxChars) {
            return normalized[..paraEnd].TrimEnd() + "…";
        }
        return normalized[..maxChars].TrimEnd() + "…";
    }

    private static string ExtractToolDetail(string name, JsonElement parameters) {
        if (parameters.ValueKind != JsonValueKind.Object) return "";

        if ((name == "run_command" || name == "run_workflow" || name.StartsWith("mcp_", StringComparison.OrdinalIgnoreCase)) && FirstNonEmpty(parameters, "toolSummary", "Description") is { } summary) {
            if (name == "run_command" && FirstNonEmpty(parameters, "CommandLine", "command") is { } cmd) {
                var shortCmd = CompactCommand(cmd, 42);
                return shortCmd.Length > 0 ? $"{Truncate(summary, 32)} ({shortCmd})" : Truncate(summary, 56);
            }
            return Truncate(summary, 60);
        }

        if (FirstNonEmpty(parameters, "Path", "TargetFile", "AbsolutePath", "path", "file_path", "DirectoryPath", "SearchPath", "Cwd") is { } path) {
            var shortPath = CompactPath(path);
            var start = PositiveInt(parameters, "StartLine");
            var end = PositiveInt(parameters, "EndLine");
            if (start is > 0 && end is > 0) return $"{shortPath} #L{start}-{end}";
            if (start is > 0) return $"{shortPath} #L{start}+";
            return shortPath;
        }

        if (FirstNonEmpty(parameters, "CommandLine", "command", "cmd") is { } commandLine) {
            return CompactCommand(commandLine, 60);
        }

        if (FirstNonEmpty(parameters, "query", "Query", "Pattern", "pattern") is { } query) {
            return Truncate(query, 56);
        }

        if (FirstNonEmpty(parameters, "Url", "url") is { } url) {
            return Truncate(url, 56);
        }

        if (FirstNonEmpty(parameters, "Role", "TypeName", "Name") is { } role) {
            return Truncate(role, 48);
        }

        if (FirstNonEmpty(parameters, "Action", "action") is { } taskAction) {
            var tid = FirstNonEmpty(parameters, "TaskId", "name") ?? "";
            return tid.Length > 0 ? $"{taskAction} · {Truncate(tid, 28)}" : taskAction;
        }

        if (FirstNonEmpty(parameters, "toolSummary", "Description", "subdirectory") is { } fallbackSummary) {
            return Truncate(fallbackSummary, 56);
        }

        return "";
    }

    private static (string Action, string Glyph) FormatMcpToolAction(string rawName) {
        var rest = rawName[4..];
        var sep = rest.IndexOf('_');
        var toolPart = sep >= 0 && sep + 1 < rest.Length ? rest[(sep + 1)..] : rest;
        var readable = toolPart.Replace('_', ' ').Trim();
        return (readable.Length > 0 ? $"MCP · {Truncate(readable, 24)}" : "MCP 工具", "\uEA86");
    }

    private static string? FirstNonEmpty(JsonElement obj, params string[] keys) {
        foreach (var key in keys) {
            if (obj.TryGetProperty(key, out var prop) && prop.ValueKind == JsonValueKind.String) {
                var text = prop.GetString()?.Trim();
                if (!string.IsNullOrEmpty(text)) return text;
            }
        }
        return null;
    }

    private static int? PositiveInt(JsonElement obj, string key) {
        if (obj.TryGetProperty(key, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var val) && val > 0) {
            return val;
        }
        return null;
    }

    private static string CompactPath(string raw) {
        var normalized = raw.Replace('\\', '/').Trim();
        if (normalized.Length == 0) return "";
        if (normalized == "/") return "/";
        var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return Truncate(normalized, 52);
        var last = parts[^1];
        if (parts.Length >= 2 && !CompactPathSkipParents.Contains(parts[^2])) {
            return Truncate($"{parts[^2]}/{last}", 56);
        }
        return Truncate(last, 52);
    }

    private static string CompactCommand(string raw, int limit) {
        var line = raw.Split('\n')
            .Select(l => l.Trim())
            .FirstOrDefault(l => l.Length > 0 && !l.StartsWith('#')) ?? "";
        if (line.StartsWith("cd ", StringComparison.Ordinal)) {
            var idx = line.IndexOf("&&", StringComparison.Ordinal);
            if (idx >= 0) {
                var rest = line[(idx + 2)..].Trim();
                if (rest.Length > 0) line = rest;
            }
        }
        line = MultiWhitespace.Replace(line, " ");
        return Truncate(line, limit);
    }

    private static string Truncate(string text, int limit) =>
        text.Length > limit ? text[..limit] + "…" : text;
}
