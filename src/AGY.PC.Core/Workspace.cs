namespace AGY.PC.Core;

public sealed class Workspace(IStateStore store) : IDisposable {
    private AppState state = store.Load();
    private readonly ExecutionEngine engine = new();
    private GatewayClient? client;
    private GatewayClient? hybridClient;
    private CancellationTokenSource? watch;
    private CancellationTokenSource? hybridWatch;
    private string deviceId = "";
    private readonly HashSet<string> hybridSessions = [];
    private string[] detectedTools = [];
    private int generation;
    private bool draining;
    private string scope = "";
    private ProfileState profile = new();
    private readonly object stateGate = new();
    private CancellationTokenSource? draftSaveCts;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Session> sessionCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task<string?>> imageDownloads = [];
    private DateTimeOffset lastProfileCheck;
    private readonly Func<Credentials,GatewayClient>? factory;
    public Workspace(IStateStore store, Func<Credentials,GatewayClient> factory) : this(store) { this.factory = factory; }
    public event Action? Changed;
    public Func<BuildJob, string[], Task<bool>>? LocalUacConfirmHandler { get; set; }
    public ExecutionEngine Engine => engine;
    public bool IsElevated => WindowsSecurity.IsElevated();
    public bool ScpAvailable => ScpTransfer.IsAvailable();
    public Credentials? SavedConnection => state.Connection;
    public NetworkSettings Network => state.Network;
    public ScpSettings Scp => state.Scp;
    public void SetNetwork(NetworkSettings settings) { settings.Validate(); state.Network=settings; SaveBackground(); }
    public void SetScp(ScpSettings settings) { state.Scp = settings; SaveBackground(); Publish(); }
    public ScpSettings EffectiveScp() {
        var cfg = state.Scp;
        if (cfg.IsConfigured) return cfg;
        if (cfg.Enabled && Status?.Scp is { Host.Length: > 0 } serverScp) {
            return cfg with {
                Host = string.IsNullOrWhiteSpace(cfg.Host) ? serverScp.Host : cfg.Host,
                Port = cfg.Port > 0 ? cfg.Port : serverScp.Port,
                Username = string.IsNullOrWhiteSpace(cfg.Username) ? serverScp.User : cfg.Username
            };
        }
        return cfg;
    }
    private string EnsureDeviceId() {
        if (!string.IsNullOrWhiteSpace(deviceId)) return deviceId;
        lock (stateGate) {
            if (Guid.TryParse(state.DeviceId, out var existing)) {
                deviceId = existing.ToString("D");
            } else {
                deviceId = Guid.NewGuid().ToString("D");
                state.DeviceId = deviceId;
                SaveBackground();
            }
            return deviceId;
        }
    }
    public bool Connected => client is not null && Status is not null;
    public GatewayStatus? Status { get; private set; }
    public ModelFamily[] Families { get; private set; } = [];
    public Session[] Sessions { get; private set; } = [];
    public Session? Selected { get; private set; }
    public TaskSettings Settings { get; private set; } = new("","","review","plan","");
    public PendingSend? Pending => profile.Pending;
    public Draft Draft => profile.Drafts.GetValueOrDefault(Selected?.Id ?? "new") ?? new("",[]);
    public IReadOnlyList<QueuedMessage> Queue => profile.Queues.GetValueOrDefault(Selected?.Id ?? "new") is { } list ? list : [];
    public IReadOnlyList<AgySkillItem> CustomSkills => profile.CustomSkills;
    public string ConnectionLabel { get; private set; } = "尚未连接";
    public string? Notice { get; private set; }
    public string Presentation => profile.Presentation;
    public string Theme => profile.Theme;
    public string SendShortcut => ComposerShortcuts.Normalize(profile.SendShortcut);
    public bool AiBuildsEnabled => profile.AiBuildsEnabled;
    public string HybridStatus { get; private set; } = "连接后自动就绪（Windows PC）";
    public string[] HybridTools => detectedTools;
    public bool HybridExecuting { get; private set; }
    public string[] HybridOutputs { get; private set; } = [];
    public string? HybridLastLog { get; private set; }
    public event Action<string>? HybridLogLine;
    public BuildPlan? Build => profile.Build;
    public void RememberBuild(BuildPlan plan) { profile.Build=plan;Save(); }
    public void SetAiBuildsEnabled(bool enabled) {
        profile.AiBuildsEnabled = enabled;
        Save();
        if (!enabled) StopHybridWorker();
        else EnsureHybridWorker(Selected?.Id);
        Publish();
    }
    public void SetTheme(string theme) { if(theme is not ("Default" or "Light" or "Dark"))return;profile.Theme=theme;SaveBackground(); }
    public void SetPresentation(string value) {
        if (value == "思考与执行") value = "步骤摘要";
        if (value is not ("原版" or "步骤摘要" or "结论优先")) return;
        profile.Presentation = value;
        SaveBackground();
    }
    public void SetSendShortcut(string value) { profile.SendShortcut = ComposerShortcuts.Normalize(value); SaveBackground(); Publish(); }
    public void SaveCustomSkill(string name, string description, string triggerText, string? filePath = null) {
        var cleanName = name.Trim();
        var cleanDesc = string.IsNullOrWhiteSpace(description) ? "用户自定义技能 / 指令" : description.Trim();
        var cleanTrigger = triggerText.Trim();
        var cleanPath = string.IsNullOrWhiteSpace(filePath) ? null : filePath.Trim().Replace('\\', '/');
        SaveCustomSkill(new("custom-" + Guid.NewGuid().ToString("N")[..10], cleanName, "自定义技能", cleanDesc, cleanTrigger, cleanPath, false));
    }
    public void SaveCustomSkill(AgySkillItem item) {
        if (string.IsNullOrWhiteSpace(item.Name) || string.IsNullOrWhiteSpace(item.TriggerText))
            throw new InvalidOperationException("请填写技能或指令的名称与触发内容。");
        profile.CustomSkills.RemoveAll(s => s.Id == item.Id || s.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase));
        profile.CustomSkills.Insert(0, item with { IsBuiltIn = false });
        Save();
        Publish();
    }
    public void RemoveCustomSkill(string id) {
        profile.CustomSkills.RemoveAll(s => s.Id == id);
        Save();
        Publish();
    }
    public void ApplySkill(AgySkillItem skill) {
        if (!string.IsNullOrWhiteSpace(skill.FilePath) && Pending is null) {
            var fullPath = skill.FilePath.StartsWith('/')
                ? skill.FilePath
                : Settings.Workspace.TrimEnd('/') + "/" + skill.FilePath.TrimStart('/');
            try { AddReference(new(fullPath, FileRules.Label("workspace", "", skill.Name, false), false)); } catch { }
        }
        var current = Draft.Text;
        var nextText = string.IsNullOrWhiteSpace(current)
            ? skill.TriggerText
            : skill.TriggerText.StartsWith('/') && !current.StartsWith('/')
                ? skill.TriggerText.TrimEnd() + " " + current
                : current.TrimEnd() + "\n" + skill.TriggerText;
        UpdateDraft(nextText);
        Publish();
    }
    public async Task<AgySkillItem[]> DiscoverWorkspaceSkillsAsync() {
        var discovered = new List<AgySkillItem>();
        if (!Connected || Status?.Capabilities.FileBrowser != true) return [..discovered];
        try {
            var rootListing = await BrowseAsync("workspace", "");
            foreach (var entry in rootListing.Entries) {
                if (!entry.Directory && entry.Name.Equals("AGENTS.md", StringComparison.OrdinalIgnoreCase))
                    discovered.Add(new("ws-agents-md", "AGENTS.md · 项目智能体规则", "当前工作区规则", "当前工作区根目录的 AGENTS.md 上下文规则文件。", "请严格遵循项目根目录的 AGENTS.md 规则执行后续任务：\n", entry.Path, false));
                else if (!entry.Directory && entry.Name.Equals("GEMINI.md", StringComparison.OrdinalIgnoreCase))
                    discovered.Add(new("ws-gemini-md", "GEMINI.md · 项目上下文规则", "当前工作区规则", "当前工作区根目录的 GEMINI.md 规则文件。", "请读取并遵循项目根目录的 GEMINI.md 规则：\n", entry.Path, false));
                else if (!entry.Directory && entry.Name.Equals("skills.json", StringComparison.OrdinalIgnoreCase))
                    discovered.Add(new("ws-skills-json", "skills.json · 声明式技能清单", "当前工作区技能", "当前工作区的 skills.json 技能注册配置。", "请检查并加载项目的 skills.json 配置：\n", entry.Path, false));
            }
            foreach (var skillDir in new[] { ".agents/skills", ".agent/skills", "skills" }) {
                try {
                    var sub = await BrowseAsync("workspace", skillDir);
                    foreach (var folder in sub.Entries.Where(e => e.Directory)) {
                        var skillPath = folder.Path.TrimEnd('/') + "/SKILL.md";
                        discovered.Add(new("ws-skill-" + folder.Name, $"{folder.Name} (SKILL.md)", "当前工作区技能", $"位于 {skillDir}/{folder.Name}/SKILL.md 的项目专属技能。", $"请阅读并激活项目技能 `{skillDir}/{folder.Name}/SKILL.md` 来处理以下任务：\n", skillPath, false));
                    }
                } catch { }
            }
        } catch { }
        return [..discovered];
    }
    private GatewayClient Api => client ?? throw new InvalidOperationException("请先连接服务器。");
    private void Publish() => Changed?.Invoke();
    private void Save() {
        lock (stateGate) {
            if (scope.Length > 0) state.Profiles[scope] = profile;
            store.Save(state);
        }
    }
    private void SaveBackground() {
        if (factory is not null) { Save(); return; }
        engine.EnqueuePersistence(Save);
    }
    public void UpdateDraftDebounced(string text, Reference[]? references = null) {
        lock (stateGate) {
            profile.Drafts[Selected?.Id ?? "new"] = new(text, references ?? Draft.References);
        }
        CancellationTokenSource next;
        lock (stateGate) {
            draftSaveCts?.Cancel();
            draftSaveCts?.Dispose();
            draftSaveCts = new CancellationTokenSource();
            next = draftSaveCts;
        }
        var ct = next.Token;
        _ = Task.Run(async () => {
            try {
                await Task.Delay(500, ct).ConfigureAwait(false);
                if (!ct.IsCancellationRequested) Save();
            } catch (OperationCanceledException) { }
            catch { }
        }, ct);
    }
    public void FlushPendingDraftSave() {
        var hadPending = false;
        lock (stateGate) {
            if (draftSaveCts is not null) {
                draftSaveCts.Cancel();
                draftSaveCts.Dispose();
                draftSaveCts = null;
                hadPending = true;
            }
        }
        if (hadPending) Save();
    }
    public async Task ConnectAsync(Credentials credentials) {
        var epoch = ++generation;
        watch?.Cancel(); client?.Dispose(); client = null; Status = null; Selected = null; Sessions = []; sessionCache.Clear();
        var candidate = factory is null ? new GatewayClient(credentials, network: state.Network) : factory(credentials);
        try {
            var status = await candidate.JsonAsync<GatewayStatus>("status");
            var models = await candidate.JsonAsync<ModelReply>("models");
            if (generation != epoch) { candidate.Dispose(); return; }
            if (status.Version != 1 || status.Roots.Length == 0 || models.Families.Length == 0 || !status.Capabilities.SeparateEffort || !status.Capabilities.NativeApprovals)
                throw new InvalidOperationException("请先部署与 AGY iPhone 1.3 配套的新版账号和审批网关。");
            client = candidate; Status = status; Families = models.Families;
            lastProfileCheck = DateTimeOffset.UtcNow;
            scope = credentials.Address.TrimEnd('/') + "#" + status.AccountProfile;
            profile = state.Profiles.GetValueOrDefault(scope) ?? new();
            var saved = profile.Settings;
            Settings = (saved ?? ServerDefaults()).Validate(Families,status.Roots,status.DefaultModel);
            Notice = null;
            if (Settings.Workspace != status.Roots[0]) {
                try { await Api.JsonAsync<FileListing>("workspace",query:new() { ["cwd"] = Settings.Workspace }); }
                catch (GatewayException error) when (error.Status is 400 or 403 or 404) { Settings = Settings with { Workspace = status.Roots[0] }; Notice = "上次的项目暂不可用，已返回工作区。"; }
            }
            state.Connection = credentials; Save();
            await ReloadAsync().ConfigureAwait(false);
            if (profile.Pending is { } pending) {
                await SelectAsync(pending.SessionID).ConfigureAwait(false);
            } else if (factory is null && Sessions.Length > 0) {
                var latest = Sessions.OrderByDescending(s => s.Running).ThenByDescending(s => s.Modified).First();
                try { await SelectAsync(latest.Id).ConfigureAwait(false); } catch { }
            }
            ConnectionLabel = "已连接";
            EnsureHybridWorker(Selected?.Id);
            Publish();
        } catch { if (client == candidate) { client = null; Status = null; } candidate.Dispose(); throw; }
    }
    private async Task VerifyProfileAsync() {
        if (factory is null && (DateTimeOffset.UtcNow - lastProfileCheck) < TimeSpan.FromSeconds(20))
            return;
        var status = await Api.JsonAsync<GatewayStatus>("status");
        if (status.AccountProfile != Status?.AccountProfile) {
            watch?.Cancel(); client?.Dispose(); client = null; Status = null; Selected = null; ++generation;
            throw new InvalidOperationException("服务器已切换账号，请重新连接；没有向新账号发送操作。");
        }
        lastProfileCheck = DateTimeOffset.UtcNow;
    }
    private void UpsertSession(Session snapshot) {
        sessionCache[snapshot.Id] = snapshot;
        var existing = Sessions.ToList();
        var idx = existing.FindIndex(s => s.Id == snapshot.Id);
        if (idx >= 0) existing[idx] = snapshot;
        else existing.Insert(0, snapshot);
        Sessions = [..existing];
    }
    public async Task ReloadAsync() { Sessions = (await Api.JsonAsync<SessionsReply>("sessions")).Sessions; Publish(); }
    public void UpdateDraft(string text, Reference[]? references = null) {
        lock (stateGate) {
            draftSaveCts?.Cancel();
            draftSaveCts?.Dispose();
            draftSaveCts = null;
            profile.Drafts[Selected?.Id ?? "new"] = new(text,references ?? Draft.References);
        }
        SaveBackground();
    }
    public void AddReference(Reference reference) {
        if (Pending is not null) throw new InvalidOperationException("请先核对待确认发送。");
        var draft = Draft;
        if (draft.References.Any(r => r.Path == reference.Path)) { if(draft.Text.EndsWith('@'))UpdateDraft(draft.Text[..^1]);Publish();return; }
        if (draft.References.Length >= 8) throw new InvalidOperationException("最多引用 8 个文件或文件夹。");
        var text = draft.Text.EndsWith('@') ? draft.Text[..^1] : draft.Text;
        UpdateDraft(text,[..draft.References,reference]); Publish();
    }
    public void RemoveReference(string path) { UpdateDraft(Draft.Text,Draft.References.Where(r => r.Path != path).ToArray()); Publish(); }
    public void NewConversation() {
        if (Pending is not null) throw new InvalidOperationException("请先核对或重试待确认发送。");
        ++generation; watch?.Cancel(); Selected = null;
        Settings = (profile.Settings ?? ServerDefaults()).Validate(Families,Status!.Roots,Status.DefaultModel);
        Notice = null; Publish();
    }
    public async Task SelectAsync(string id, bool forceRefresh = false) {
        var epoch = ++generation; watch?.Cancel();
        if (!forceRefresh && sessionCache.TryGetValue(id, out var cached)) {
            Selected = cached;
            Settings = SettingsFrom(cached);
            Publish();
        }
        var selected = await Api.JsonAsync<Session>($"sessions/{GatewayClient.Id(id)}");
        if (epoch != generation) return;
        UpsertSession(selected);
        Selected = selected;
        Settings = SettingsFrom(selected);
        ConnectionLabel = selected.Approvals?.Length > 0 ? "等待审批" : selected.Running ? "AGY 正在工作" : "已就绪";
        Reconcile(selected);
        EnsureHybridWorker(selected.Id);
        Publish();
        if (selected.Running || (profile.Queues.TryGetValue(selected.Id, out var q) && q.Count > 0))
            StartWatch();
    }
    private TaskSettings ServerDefaults() {
        var status=Status??throw new InvalidOperationException("请先连接。");
        var family=Families.FirstOrDefault(f=>f.Variants.Any(v=>v.Id==status.DefaultModel))??Families[0];
        var thinking=family.Variants.FirstOrDefault(v=>v.Id==status.DefaultModel)?.Effort??family.DefaultEffort;
        return new(family.Id,thinking,"review","plan",status.Roots[0]);
    }
    private TaskSettings SettingsFrom(Session session) {
        var family = Families.FirstOrDefault(f => f.Variants.Any(v => v.Id == session.Model));
        var remembered = profile.Settings;
        // If this is an unused empty session ("新会话") and user has remembered preferences, retain remembered approval/mode if session was legacy.
        var approval = session.ApprovalMode is "review" or "turbo" ? session.ApprovalMode : remembered?.ApprovalMode ?? "review";
        return new(family?.Id ?? session.BaseModel ?? session.Model,
            family?.Variants.First(v => v.Id == session.Model).Effort ?? session.Effort ?? "",
            approval,session.Mode,session.Cwd);
    }
    public string NormalizeWorkspacePath(string rawPath) {
        if (Status is null) throw new InvalidOperationException("请先连接。");
        var trimmed = rawPath.Trim().Replace('\\', '/');
        if (string.IsNullOrEmpty(trimmed)) return Status.Roots[0];
        if (!trimmed.StartsWith('/')) {
            trimmed = Status.Roots[0].TrimEnd('/') + "/" + trimmed.TrimStart('/');
        }
        if (trimmed.Length > 1) trimmed = trimmed.TrimEnd('/');
        if (!Status.Roots.Any(root => FileRules.Within(trimmed, root)))
            throw new InvalidOperationException($"指定路径须位于服务器允许的根目录下（{string.Join(" 或 ", Status.Roots)}）。");
        return trimmed;
    }
    public async Task ConfigureAsync(TaskSettings next) {
        if (Pending is not null) throw new InvalidOperationException("请先核对待确认发送。");
        if (Status is null) throw new InvalidOperationException("请先连接。");
        var normalizedWorkspace = NormalizeWorkspacePath(next.Workspace);
        next = (next with { Workspace = normalizedWorkspace }).Validate(Families, Status.Roots, Status.DefaultModel);
        if (next.Mode == "auto" && Status.Capabilities.AutoMode != true) {
            throw new InvalidOperationException("当前连接的网关版本尚未切换到 1.6.0，暂不支持 Auto 执行模式；请先选「先做计划」或「直接实施」，或在空闲时切换服务器网关。");
        }

        // Always persist user preference immediately so model & strategy choices are remembered across sessions and restarts.
        profile.Settings = next;
        Save();

        if (Selected?.Running == true) {
            Settings = next;
            Publish();
            return;
        }

        await VerifyProfileAsync();
        if (Selected is { } selected) {
            if (next.Workspace != selected.Cwd) {
                if ((selected.Messages?.Length ?? 0) == 0) {
                    Selected = await Api.JsonAsync<Session>($"sessions/{GatewayClient.Id(selected.Id)}", HttpMethod.Patch, ConfigBody(next));
                    sessionCache[Selected.Id] = Selected;
                    next = SettingsFrom(Selected);
                } else {
                    // Automatically switch to a new conversation in the newly specified workspace rather than throwing an error.
                    ++generation; watch?.Cancel(); Selected = null;
                }
            } else {
                Selected = await Api.JsonAsync<Session>($"sessions/{GatewayClient.Id(selected.Id)}",HttpMethod.Patch,ConfigBody(next));
                sessionCache[Selected.Id] = Selected;
                next = SettingsFrom(Selected);
            }
        }
        Settings = next; profile.Settings = next; Save(); Publish();
    }
    private static object ConfigBody(TaskSettings settings) => new { cwd = settings.Workspace, baseModel = settings.Model, effort = settings.Effort, approvalMode = settings.ApprovalMode, mode = settings.Mode };
    public async Task<string> EnsureSessionAsync() {
        if (Selected is { } selected) return selected.Id;
        if (Pending is not null) throw new InvalidOperationException("请先核对待确认发送。");
        await VerifyProfileAsync();
        if (Settings.ApprovalMode == "legacy") throw new InvalidOperationException("请先选择审批策略。");
        if (Settings.Mode == "auto" && Status?.Capabilities.AutoMode != true) {
            throw new InvalidOperationException("当前连接的网关版本尚未切换到 1.6.0，暂不支持 Auto 执行模式；请先选「先做计划」或「直接实施」，或在空闲时切换服务器网关。");
        }
        var draft = Draft;
        var queued = profile.Queues.GetValueOrDefault("new");
        Selected = await Api.JsonAsync<Session>("sessions",HttpMethod.Post,ConfigBody(Settings));
        UpsertSession(Selected);
        profile.Drafts[Selected.Id] = draft; profile.Drafts.Remove("new");
        if (queued is { Count: > 0 }) { profile.Queues[Selected.Id] = queued; profile.Queues.Remove("new"); }
        Save(); Publish();
        if (factory is not null) await ReloadAsync();
        else _ = ReloadAsync();
        return Selected.Id;
    }
    public async Task SendAsync() {
        if (Pending is not null || Selected?.Running == true) throw new InvalidOperationException("请先结束当前任务或核对待确认发送。");
        var draft = Draft;
        if (string.IsNullOrWhiteSpace(draft.Text) && draft.References.Length == 0) {
            if (Queue.Count > 0) await DrainQueueAsync();
            return;
        }
        await VerifyProfileAsync();
        var sid = await EnsureSessionAsync();
        profile.Pending = new(sid,Guid.NewGuid().ToString(),draft.Text,[],draft.References);
        Save(); // A failed durable write MUST prevent the network send.
        await SubmitPendingAsync();
    }
    public async Task EnqueueAsync() {
        if (Pending is not null) throw new InvalidOperationException("请先核对待确认发送。");
        var draft = Draft;
        if (string.IsNullOrWhiteSpace(draft.Text) && draft.References.Length == 0) return;
        var key = Selected?.Id ?? "new";
        if (!profile.Queues.TryGetValue(key, out var list)) {
            list = [];
            profile.Queues[key] = list;
        }
        list.Add(new(Guid.NewGuid().ToString(), draft.Text, draft.References, DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        profile.Drafts[key] = new("", []);
        Save();
        Publish();
        if (Selected?.Running != true && Pending is null) {
            await DrainQueueAsync();
        }
    }
    public void RemoveQueued(string id) {
        var key = Selected?.Id ?? "new";
        if (!profile.Queues.TryGetValue(key, out var list)) return;
        list.RemoveAll(q => q.Id == id);
        if (list.Count == 0) profile.Queues.Remove(key);
        Save();
        Publish();
    }
    public void EditQueued(string id) {
        var key = Selected?.Id ?? "new";
        if (!profile.Queues.TryGetValue(key, out var list)) return;
        var item = list.FirstOrDefault(q => q.Id == id);
        if (item is null) return;
        list.RemoveAll(q => q.Id == id);
        if (list.Count == 0) profile.Queues.Remove(key);
        var current = Draft;
        var mergedText = string.IsNullOrWhiteSpace(current.Text) ? item.Text : item.Text + "\n" + current.Text;
        var mergedRefs = item.References.Concat(current.References.Where(r => !item.References.Any(ir => ir.Path == r.Path))).Take(8).ToArray();
        profile.Drafts[key] = new(mergedText, mergedRefs);
        Save();
        Publish();
    }
    public async Task DrainQueueAsync() {
        if (draining || Pending is not null || Selected?.Running == true) return;
        var key = Selected?.Id ?? "new";
        if (!profile.Queues.TryGetValue(key, out var initial) || initial.Count == 0) return;
        draining = true;
        try {
            await VerifyProfileAsync();
            var sid = await EnsureSessionAsync();
            if (!profile.Queues.TryGetValue(sid, out var list) || list.Count == 0) return;
            var next = list[0];
            list.RemoveAt(0);
            if (list.Count == 0) profile.Queues.Remove(sid);
            profile.Pending = new(sid, next.Id, next.Text, [], next.References);
            Save();
            Publish();
            await SubmitPendingAsync();
        } finally {
            draining = false;
        }
    }
    public async Task SteerNowAsync(string? queuedId = null) {
        if (Pending is not null) throw new InvalidOperationException("请先核对待确认发送。");
        string text;
        Reference[] references;
        string requestId;
        var key = Selected?.Id ?? "new";
        var clearedDraft = false;
        var originalDraft = Draft;
        if (queuedId is not null) {
            if (!profile.Queues.TryGetValue(key, out var list) || list.FirstOrDefault(q => q.Id == queuedId) is not { } item)
                return;
            list.RemoveAll(q => q.Id == queuedId);
            if (list.Count == 0) profile.Queues.Remove(key);
            text = item.Text;
            references = item.References;
            requestId = item.Id;
            Save();
            Publish();
        } else if (!string.IsNullOrWhiteSpace(originalDraft.Text) || originalDraft.References.Length > 0) {
            text = originalDraft.Text;
            references = originalDraft.References;
            requestId = Guid.NewGuid().ToString();
            profile.Drafts[key] = new("", []);
            clearedDraft = true;
            Save();
            Publish();
        } else if (profile.Queues.TryGetValue(key, out var list) && list.Count > 0) {
            var item = list[0];
            list.RemoveAt(0);
            if (list.Count == 0) profile.Queues.Remove(key);
            text = item.Text;
            references = item.References;
            requestId = item.Id;
            Save();
            Publish();
        } else {
            return;
        }

        try {
            await VerifyProfileAsync();
            var sid = await EnsureSessionAsync();
            var effectiveApproval = Selected?.ApprovalMode ?? Settings.ApprovalMode;
            var canHookSteer = Selected?.Running == true && Status?.Capabilities.Steering == true && effectiveApproval is "review" or "turbo";
            if (canHookSteer) {
                ConnectionLabel = "已递交运行中引导（下一步模型调用生效）…";
                Publish();
                var snapshot = await Api.JsonAsync<Session>(
                    $"sessions/{GatewayClient.Id(sid)}/messages",
                    HttpMethod.Post,
                    new {
                        text,
                        requestID = requestId,
                        attachments = Array.Empty<string>(),
                        references = references.Select(r => r.Path).ToArray(),
                        delivery = "steer"
                    });
                UpsertSession(snapshot);
                Reconcile(snapshot);
                EnsureHybridWorker(snapshot.Id);
                if (Selected?.Id == snapshot.Id) { Selected = snapshot; StartWatch(); }
                Publish();
                if (factory is not null) await ReloadAsync();
                else _ = ReloadAsync();
                return;
            }
            watch?.Cancel();
            if (Selected?.Running == true) {
                ConnectionLabel = "正在打断并立即引导…";
                Publish();
                var stopped = await Api.JsonAsync<Session>($"sessions/{GatewayClient.Id(sid)}/stop", HttpMethod.Post, new { });
                for (var i = 0; i < 25 && stopped.Running; i++) {
                    await Task.Delay(120);
                    stopped = await Api.JsonAsync<Session>($"sessions/{GatewayClient.Id(sid)}");
                }
                Selected = stopped;
            }
            profile.Pending = new(sid, requestId, text, [], references);
            Save();
            for (var attempt = 0; ; attempt++) {
                try {
                    await SubmitPendingAsync();
                    break;
                } catch (GatewayException ex) when (ex.Status == 409 && attempt < 20) {
                    await Task.Delay(150);
                }
            }
        } catch {
            if (clearedDraft && Pending is null) {
                profile.Drafts[Selected?.Id ?? key] = originalDraft;
                Save();
                Publish();
            }
            throw;
        }
    }
    public async Task BtwAsync(string? customQuestion = null) {
        if (Pending is not null) throw new InvalidOperationException("请先核对待确认发送。");
        if (Selected is not { Running: true } runningSession) {
            throw new InvalidOperationException("当前没有正在运行的任务。");
        }
        var effectiveApproval = runningSession.ApprovalMode ?? Settings.ApprovalMode;
        if (Status?.Capabilities.Steering != true || effectiveApproval is not ("review" or "turbo")) {
            throw new InvalidOperationException("当前网关或审批策略暂不支持无损 BTW 顺便询问（请确认网关支持 steering 且非旧版策略）。");
        }
        var key = runningSession.Id;
        var originalDraft = Draft;
        var raw = !string.IsNullOrWhiteSpace(customQuestion) ? customQuestion.Trim() : originalDraft.Text.Trim();
        var clearedDraft = false;
        Reference[] refs = [];
        if (string.IsNullOrWhiteSpace(customQuestion) && (!string.IsNullOrWhiteSpace(originalDraft.Text) || originalDraft.References.Length > 0)) {
            refs = originalDraft.References;
            profile.Drafts[key] = new("", []);
            clearedDraft = true;
            Save();
            Publish();
        }
        if (raw.StartsWith("/btw", StringComparison.OrdinalIgnoreCase)) {
            raw = raw[4..].Trim();
        }
        var prompt = raw.Length > 0
            ? $"[BTW · 顺便询问（不要中断当前任务）] {raw}\n\n请先用 1-2 句话简短回答上述顺便提问，然后继续完成当前正在进行的任务。"
            : "[BTW · 顺便询问进度（不要中断当前任务）] 请用 1-2 句话简短汇报当前做到哪一步了、接下来准备做什么，然后继续执行原任务。";

        try {
            await VerifyProfileAsync();
            ConnectionLabel = "已发送 BTW 顺便询问（不中断当前任务）…";
            Publish();
            var snapshot = await Api.JsonAsync<Session>(
                $"sessions/{GatewayClient.Id(runningSession.Id)}/messages",
                HttpMethod.Post,
                new {
                    text = prompt,
                    requestID = Guid.NewGuid().ToString(),
                    attachments = Array.Empty<string>(),
                    references = refs.Select(r => r.Path).ToArray(),
                    delivery = "steer"
                });
            UpsertSession(snapshot);
            Reconcile(snapshot);
            EnsureHybridWorker(snapshot.Id);
            if (Selected?.Id == snapshot.Id) { Selected = snapshot; StartWatch(); }
            Publish();
        } catch {
            if (clearedDraft && Pending is null) {
                profile.Drafts[key] = originalDraft;
                Save();
                Publish();
            }
            throw;
        }
    }
    public async Task RecallInboxItemAsync(InboxItem item) {
        if (Selected?.Id != item.SessionID) return;
        await VerifyProfileAsync();
        var updated = await Api.JsonAsync<Session>($"sessions/{GatewayClient.Id(item.SessionID)}/inbox/{GatewayClient.Id(item.Id)}", HttpMethod.Delete);
        sessionCache[updated.Id] = updated;
        if (Selected?.Id == updated.Id && updated.Revision >= Selected.Revision) Selected = updated;
        var current = Draft;
        var restored = FileRules.CleanText(item.Text);
        if (restored.Length > 0) {
            var merged = string.IsNullOrWhiteSpace(current.Text) ? restored : restored + "\n" + current.Text;
            UpdateDraft(merged, current.References);
        }
        Publish();
    }
    public async Task SubmitPendingAsync() {
        var pending = Pending ?? throw new InvalidOperationException("没有待确认发送。");
        Save();
        await VerifyProfileAsync().ConfigureAwait(false);
        Session snapshot;
        try {
            snapshot = await Api.JsonAsync<Session>($"sessions/{GatewayClient.Id(pending.SessionID)}/messages",HttpMethod.Post,
                new { text = pending.Text, requestID = pending.RequestID, attachments = pending.Attachments, references = pending.References.Select(r => r.Path).ToArray() }).ConfigureAwait(false);
        } catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or IOException) {
            // Read-only reconciliation: if the server already admitted the message before the connection dropped,
            // reconcile Pending and resume watching immediately without ever resending.
            try {
                var check = await Api.JsonAsync<Session>($"sessions/{GatewayClient.Id(pending.SessionID)}").ConfigureAwait(false);
                if (check.Messages?.Any(m => m.Id == pending.RequestID) == true) {
                    snapshot = check;
                } else {
                    throw;
                }
            } catch {
                throw ex;
            }
        }
        UpsertSession(snapshot);
        Reconcile(snapshot);
        EnsureHybridWorker(snapshot.Id);
        if (Selected?.Id == snapshot.Id) { Selected = snapshot; StartWatch(); }
        Publish();
        if (factory is not null) await ReloadAsync().ConfigureAwait(false);
        else _ = ReloadAsync();
    }
    public void ClearPending() {
        if (profile.Pending is null) return;
        profile.Pending = null;
        Save();
        Publish();
    }
    private void Reconcile(Session snapshot) {
        if (Pending is not { } pending || pending.SessionID != snapshot.Id) return;
        if (snapshot.Messages?.Any(m => m.Id == pending.RequestID) != true) return;
        var draft = profile.Drafts.GetValueOrDefault(snapshot.Id);
        if (draft is not null) profile.Drafts[snapshot.Id] = new(draft.Text == pending.Text ? "" : draft.Text,
            draft.References.Where(r => !pending.References.Any(sent => sent.Path == r.Path)).ToArray());
        profile.Pending = null; Save();
    }
    private void StartWatch() {
        watch?.Cancel(); watch = new();
        var ct = watch.Token; var epoch = generation; var selected = Selected;
        if (selected is null) return;
        _ = WatchAsync(selected.Id,epoch,ct);
    }
    private async Task WatchAsync(string sid, int epoch, CancellationToken ct) {
        if (factory is null) {
            await WatchPollAsync(sid, epoch, ct).ConfigureAwait(false);
            return;
        }
        int failures = 0;
        while (!ct.IsCancellationRequested && epoch == generation) {
            try {
                await foreach (var snapshot in Api.EventsAsync(sid,ct).ConfigureAwait(false)) {
                    if (ct.IsCancellationRequested || epoch != generation || Selected?.Id != sid) return;
                    if (snapshot.Revision < Selected.Revision) continue;
                    sessionCache[snapshot.Id] = snapshot;
                    Selected = snapshot; Reconcile(snapshot);
                    ConnectionLabel = snapshot.Approvals?.Length > 0 ? "等待审批" : snapshot.Running ? "AGY 正在工作" : "已就绪";
                    Notice = null; Publish();
                    if (!snapshot.Running && (snapshot.Approvals?.Length ?? 0) == 0 && string.IsNullOrEmpty(snapshot.Error) && Pending is null && profile.Queues.TryGetValue(sid, out var ready) && ready.Count > 0)
                        break;
                }
                failures = 0;
                if (Selected?.Running != true) {
                    if (!ct.IsCancellationRequested && epoch == generation && Selected?.Id == sid && (Selected.Approvals?.Length ?? 0) == 0 && string.IsNullOrEmpty(Selected.Error) && Pending is null && profile.Queues.TryGetValue(sid, out var queued) && queued.Count > 0) {
                        await DrainQueueAsync().ConfigureAwait(false);
                        return;
                    }
                    await ReloadAsync().ConfigureAwait(false);
                    if (Selected?.Id == sid && Sessions.FirstOrDefault(s => s.Id == sid) is { } updatedMeta && updatedMeta.Name != Selected.Name) {
                        Selected = Selected with { Name = updatedMeta.Name };
                        sessionCache[sid] = Selected;
                        Publish();
                    }
                    return;
                }
            } catch (Exception error) {
                if (ct.IsCancellationRequested || epoch != generation) return;
                failures++; ConnectionLabel = "连接中断，正在重连";
                if (failures >= 3) Notice = error is GatewayException ? error.Message : "网络中断，正在重新读取会话；不会自动重发任务。";
                Publish();
            }
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Min(10,1+failures*2)),ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
        }
    }

    // Lightweight 304-aware pseudo-streaming poll loop: avoids multi-MB/sec SSE JSON storms and eliminates UI/GC freezes.
    private async Task WatchPollAsync(string sid, int epoch, CancellationToken ct) {
        int failures = 0;
        while (!ct.IsCancellationRequested && epoch == generation) {
            try {
                var currentRev = Selected?.Id == sid ? Selected.Revision : -1;
                var snapshot = await Api.GetSessionIfModifiedAsync(sid, currentRev, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested || epoch != generation || Selected?.Id != sid) return;
                failures = 0;
                if (snapshot is not null && snapshot.Revision >= (Selected?.Revision ?? 0)) {
                    sessionCache[snapshot.Id] = snapshot;
                    Selected = snapshot;
                    Reconcile(snapshot);
                    ConnectionLabel = snapshot.Approvals?.Length > 0 ? "等待审批" : snapshot.Running ? "AGY 正在工作" : "已就绪";
                    Notice = null;
                    Publish();
                }
                if (Selected?.Running != true) {
                    if (!ct.IsCancellationRequested && epoch == generation && Selected?.Id == sid && (Selected.Approvals?.Length ?? 0) == 0 && string.IsNullOrEmpty(Selected.Error) && Pending is null && profile.Queues.TryGetValue(sid, out var queued) && queued.Count > 0) {
                        await DrainQueueAsync().ConfigureAwait(false);
                        return;
                    }
                    await ReloadAsync().ConfigureAwait(false);
                    if (Selected?.Id == sid && Sessions.FirstOrDefault(s => s.Id == sid) is { } updatedMeta && updatedMeta.Name != Selected.Name) {
                        Selected = Selected with { Name = updatedMeta.Name };
                        sessionCache[sid] = Selected;
                        Publish();
                    }
                    return;
                }
                await Task.Delay(1100, ct).ConfigureAwait(false);
            } catch (OperationCanceledException) when (ct.IsCancellationRequested) {
                return;
            } catch (Exception error) {
                if (ct.IsCancellationRequested || epoch != generation) return;
                failures++;
                ConnectionLabel = "网络波动，正在重新同步状态";
                if (failures >= 3) Notice = error is GatewayException ? error.Message : "网络中断，正在重新读取会话；不会自动重发任务。";
                Publish();
                try { await Task.Delay(TimeSpan.FromSeconds(Math.Min(8, 1 + failures * 2)), ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
            }
        }
    }
    public async Task StopAsync() {
        if (Selected is not { } s) return;
        watch?.Cancel();
        await VerifyProfileAsync(); await Api.JsonAsync<Session>($"sessions/{GatewayClient.Id(s.Id)}/stop",HttpMethod.Post,new { }); await SelectAsync(s.Id);
    }
    public async Task AnswerAsync(Approval approval, bool allow, object? answerData = null) {
        if (Selected?.Id != approval.SessionID) throw new InvalidOperationException("审批不属于当前会话。");
        await VerifyProfileAsync().ConfigureAwait(false);
        object body = answerData is null
            ? new { decision = allow ? "allow" : "deny" }
            : new { decision = allow ? "allow" : "deny", answer = answerData };
        var snapshot = await Api.JsonAsync<Session>($"sessions/{GatewayClient.Id(approval.SessionID)}/approvals/{GatewayClient.Id(approval.Id)}", HttpMethod.Post, body).ConfigureAwait(false);
        sessionCache[snapshot.Id] = snapshot;
        if (Selected?.Id == snapshot.Id && snapshot.Revision >= Selected.Revision) Selected = snapshot;
        Publish();
    }
    public async Task<FileListing> BrowseAsync(string scope = "workspace", string path = "", string? root = null) {
        if (Status?.Capabilities.FileBrowser != true) throw new InvalidOperationException("请先更新配套网关以使用文件管理。");
        return Selected is { } s && root is null
            ? await Api.JsonAsync<FileListing>($"sessions/{GatewayClient.Id(s.Id)}/entries",query:new() { ["scope"] = scope,["path"] = path })
            : scope == "workspace" ? await Api.JsonAsync<FileListing>("workspace",query:new() { ["cwd"] = root ?? Settings.Workspace,["path"] = path }) : new("","",[]);
    }
    public async Task<Attachment> UploadAsync(string local, bool reference) {
        await VerifyProfileAsync(); var sid = await EnsureSessionAsync();
        var attachment = await Api.UploadAsync(sid,local);
        if (attachment.Path is { Length: > 0 } remotePath) TrySeedImageCache(sid, remotePath, local);
        if (reference && attachment.Path is { } path && Selected?.Id == sid) AddReference(new(path,"上传/"+attachment.Name,false));
        return attachment;
    }
    private void TrySeedImageCache(string sid, string remotePath, string localSource) {
        try {
            if (!File.Exists(localSource)) return;
            var ext = Path.GetExtension(remotePath).ToLowerInvariant();
            if (ext is not (".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" or ".bmp")) return;
            var cacheDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AGY-PC", "ImageCache");
            Directory.CreateDirectory(cacheDir);
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sid + "|" + remotePath)))[..24].ToLowerInvariant();
            var localPath = Path.Combine(cacheDir, hash + ext);
            File.Copy(localSource, localPath, true);
            lock (imageDownloads) {
                imageDownloads[sid + "|" + remotePath] = Task.FromResult<string?>(localPath);
            }
        } catch { }
    }
    public async Task DownloadAsync(string remote, string destination, long? knownSize = null) {
        await VerifyProfileAsync().ConfigureAwait(false);
        var sid = Selected?.Id ?? Sessions.FirstOrDefault()?.Id ?? await EnsureSessionAsync().ConfigureAwait(false);
        var scpCfg = EffectiveScp();
        if (scpCfg.IsConfigured && ScpTransfer.IsAvailable() && knownSize is long sz && sz >= scpCfg.ThresholdBytes && remote.StartsWith('/')) {
            await engine.RunTransferAsync(ct => ScpTransfer.CopyFromServerAsync(scpCfg, remote, destination, ct)).ConfigureAwait(false);
            return;
        }
        await engine.RunTransferAsync(ct => Api.DownloadAsync(sid, remote, destination, ct)).ConfigureAwait(false);
    }
    public async Task<string> ReadRemoteTextAsync(string remote, int maxBytes = 512 * 1024) {
        await VerifyProfileAsync().ConfigureAwait(false);
        var sid = Selected?.Id ?? Sessions.FirstOrDefault()?.Id ?? await EnsureSessionAsync().ConfigureAwait(false);
        var tempFile = Path.Combine(Path.GetTempPath(), "agy-preview-" + Guid.NewGuid().ToString("N") + ".tmp");
        try {
            await engine.RunTransferAsync(ct => Api.DownloadAsync(sid, remote, tempFile, ct)).ConfigureAwait(false);
            var info = new FileInfo(tempFile);
            if (!info.Exists) return "";
            if (info.Length <= maxBytes) {
                return await File.ReadAllTextAsync(tempFile, System.Text.Encoding.UTF8).ConfigureAwait(false);
            }
            using var fs = new FileStream(tempFile, FileMode.Open, FileAccess.Read, FileShare.Read);
            var buf = new byte[maxBytes];
            int read = await fs.ReadAsync(buf.AsMemory(0, maxBytes)).ConfigureAwait(false);
            return System.Text.Encoding.UTF8.GetString(buf, 0, read) + "\n\n---\n*(文件较大，仅预览前 512 KB，可点击「下载」查看完整内容)*";
        } finally {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }
    public Task<string?> GetCachedImageFileAsync(string remotePath) {
        if (string.IsNullOrWhiteSpace(remotePath) || !Connected) return Task.FromResult<string?>(null);
        var sid = Selected?.Id ?? Sessions.FirstOrDefault()?.Id;
        if (string.IsNullOrWhiteSpace(sid)) return Task.FromResult<string?>(null);
        var key = sid + "|" + remotePath;
        lock (imageDownloads) {
            if (imageDownloads.TryGetValue(key, out var existing) && (!existing.IsCompleted || (existing.IsCompletedSuccessfully && existing.Result is { } cached && File.Exists(cached)))) {
                return existing;
            }
            var task = FetchCachedImageCoreAsync(sid, remotePath);
            imageDownloads[key] = task;
            return task;
        }
    }
    private async Task<string?> FetchCachedImageCoreAsync(string sid, string remotePath) {
        try {
            var cacheDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AGY-PC", "ImageCache");
            Directory.CreateDirectory(cacheDir);
            var ext = Path.GetExtension(remotePath);
            if (string.IsNullOrWhiteSpace(ext) || ext.Length > 8) ext = ".jpg";
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sid + "|" + remotePath)))[..24].ToLowerInvariant();
            var localPath = Path.Combine(cacheDir, hash + ext);
            if (File.Exists(localPath) && new FileInfo(localPath).Length > 0) return localPath;
            await Api.DownloadAsync(sid, remotePath, localPath);
            return File.Exists(localPath) && new FileInfo(localPath).Length > 0 ? localPath : null;
        } catch {
            return null;
        }
    }
    public async Task SynchronizeProjectAsync(string destination) {
        if(Selected?.Running==true)throw new InvalidOperationException("请等待当前服务器任务结束后同步项目。");
        if(Status?.Capabilities.ProjectSnapshots!=true)throw new InvalidOperationException("服务器尚未启用项目同步，请更新配套网关。");
        await VerifyProfileAsync().ConfigureAwait(false);var sid=await EnsureSessionAsync().ConfigureAwait(false);
        var remotePath=Selected?.Cwd is { Length: > 0 } cwd ? cwd : "";
        var scpCfg = EffectiveScp();
        long scpThreshold = scpCfg.IsConfigured && ScpTransfer.IsAvailable() ? scpCfg.ThresholdBytes : 0;
        var temporary=Path.Combine(Path.GetTempPath(),"agy-project-"+Guid.NewGuid()+".zip");
        await engine.RunTransferAsync(async ct => {
            try{
                await Api.DownloadAsync(sid, remotePath, temporary, ct, snapshot: true, scpThreshold: scpThreshold, targetPlatform: OperatingSystem.IsWindows() ? "windows" : null).ConfigureAwait(false);
                HybridBuild.ExtractSnapshot(temporary, destination);
                if (scpThreshold > 0) {
                    await ScpTransfer.SyncManifestFilesAsync(scpCfg, destination, line => HybridLogLine?.Invoke(line), ct).ConfigureAwait(false);
                }
            } finally {
                if(File.Exists(temporary)) File.Delete(temporary);
            }
        }).ConfigureAwait(false);
    }
    public Task<LimitReply> LimitsAsync(bool forceRefresh = true) => Api.JsonAsync<LimitReply>("limits",query:forceRefresh ? new() { ["refresh"] = "1" } : null);
    public async Task RefreshModelsAsync() {
        Families = (await Api.JsonAsync<ModelReply>("models",query:new() { ["refresh"] = "1" })).Families;
        if (Selected is null) Settings = Settings.Validate(Families,Status!.Roots,Status.DefaultModel);
        Publish();
    }
    public async Task RenameAsync(Session session, string name) {
        await VerifyProfileAsync(); await Api.JsonAsync<Session>($"sessions/{GatewayClient.Id(session.Id)}",HttpMethod.Patch,new { name });
        sessionCache.TryRemove(session.Id, out _);
        if (Selected?.Id == session.Id) await SelectAsync(session.Id); await ReloadAsync();
    }
    public async Task DeleteAsync(Session session) {
        if (Pending?.SessionID == session.Id) throw new InvalidOperationException("这条会话还有待确认发送，不能删除。");
        await VerifyProfileAsync(); await Api.JsonAsync<System.Text.Json.JsonElement>($"sessions/{GatewayClient.Id(session.Id)}",HttpMethod.Delete);
        sessionCache.TryRemove(session.Id, out _);
        profile.Drafts.Remove(session.Id); profile.Queues.Remove(session.Id); Save(); if (Selected?.Id == session.Id) NewConversation(); await ReloadAsync();
    }
    private void StopHybridWorker() {
        hybridWatch?.Cancel();
        hybridWatch?.Dispose();
        hybridWatch = null;
        hybridClient?.Dispose();
        hybridClient = null;
        hybridSessions.Clear();
        HybridExecuting = false;
        HybridStatus = profile.AiBuildsEnabled ? "未连接服务器" : "AI 自动本机构建已关闭";
    }
    public void EnsureHybridWorker(string? sid = null) {
        if (factory is not null || !OperatingSystem.IsWindows()) return;
        if (!Connected || !profile.AiBuildsEnabled || Status is null || client is null) {
            StopHybridWorker();
            return;
        }
        lock (hybridSessions) {
            if (!string.IsNullOrWhiteSpace(sid)) hybridSessions.Add(sid);
            foreach (var s in Sessions.Take(5)) hybridSessions.Add(s.Id);
        }
        if (hybridWatch is not null && !hybridWatch.IsCancellationRequested) return;
        hybridWatch = new CancellationTokenSource();
        var ct = hybridWatch.Token;
        // Dedicated GatewayClient for hybrid device polling & execution so it never contends with UI REST/SSE traffic.
        hybridClient?.Dispose();
        hybridClient = state.Connection is { } conn ? new GatewayClient(conn, network: state.Network) : client;
        var api = hybridClient;
        var expectedProfile = Status.AccountProfile;
        _ = engine.RunOffUiAsync(() => { CleanupStaleLocalStorage(excludeWorkDir: null); return Task.CompletedTask; });
        _ = engine.RunOffUiAsync(() => RunHybridLoopAsync(api, expectedProfile, ct), ct);
    }

    private static void CleanupStaleLocalStorage(string? excludeWorkDir) {
        try {
            var baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AGY-PC");
            var workspacesDir = Path.Combine(baseDir, "Workspaces");
            if (Directory.Exists(workspacesDir)) {
                foreach (var dir in Directory.GetDirectories(workspacesDir, "AI-*")) {
                    if (excludeWorkDir is not null && string.Equals(dir, excludeWorkDir, StringComparison.OrdinalIgnoreCase)) continue;
                    try { Directory.Delete(dir, true); } catch { }
                }
            }
            var cacheDir = Path.Combine(baseDir, "ImageCache");
            if (Directory.Exists(cacheDir)) {
                var files = new DirectoryInfo(cacheDir).GetFiles().OrderByDescending(f => f.LastWriteTimeUtc).ToArray();
                long total = 0;
                foreach (var f in files) {
                    total += f.Length;
                    if (total > 100L * 1024 * 1024) {
                        try { f.Delete(); } catch { }
                    }
                }
            }
            var diagDir = Path.Combine(baseDir, "Diagnostics");
            if (Directory.Exists(diagDir)) {
                foreach (var old in new DirectoryInfo(diagDir).GetDirectories().OrderByDescending(d => d.LastWriteTimeUtc).Skip(5)) {
                    try { old.Delete(true); } catch { }
                }
            }
            var pasteDir = Path.Combine(Path.GetTempPath(), "AGY-PC-Paste");
            if (Directory.Exists(pasteDir)) {
                var cutoff = DateTime.UtcNow.AddHours(-24);
                foreach (var f in new DirectoryInfo(pasteDir).GetFiles()) {
                    if (f.LastWriteTimeUtc < cutoff) {
                        try { f.Delete(); } catch { }
                    }
                }
            }
        } catch { }
    }
    private static string OutboxDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AGY-PC", "ResultOutbox");

    private sealed record PendingJobResult(string JobId, string Lease, string ExpectedProfile, string PayloadJson, long CreatedUnix);

    private static void SaveResultToOutbox(string jobId, string lease, string expectedProfile, object resultPayload) {
        try {
            Directory.CreateDirectory(OutboxDirectory);
            var item = new PendingJobResult(
                jobId, lease, expectedProfile,
                System.Text.Json.JsonSerializer.Serialize(new { lease, complete = true, result = resultPayload }, Wire.Json),
                DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            var path = Path.Combine(OutboxDirectory, $"{jobId}.json");
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(item, Wire.Json));
        } catch { }
    }

    private static void DeleteResultFromOutbox(string jobId) {
        try {
            var path = Path.Combine(OutboxDirectory, $"{jobId}.json");
            if (File.Exists(path)) File.Delete(path);
        } catch { }
    }

    private async Task FlushResultOutboxAsync(GatewayClient api, string expectedProfile, CancellationToken ct) {
        try {
            if (!Directory.Exists(OutboxDirectory)) return;
            var cutoff = DateTimeOffset.UtcNow.AddHours(-2).ToUnixTimeSeconds();
            foreach (var file in Directory.GetFiles(OutboxDirectory, "*.json")) {
                ct.ThrowIfCancellationRequested();
                try {
                    var raw = await File.ReadAllTextAsync(file, ct).ConfigureAwait(false);
                    var item = System.Text.Json.JsonSerializer.Deserialize<PendingJobResult>(raw, Wire.Json);
                    if (item is null || item.CreatedUnix < cutoff || item.ExpectedProfile != expectedProfile) {
                        File.Delete(file);
                        continue;
                    }
                    var body = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(item.PayloadJson, Wire.Json);
                    await api.JsonAsync<DeviceAck>($"builds/{GatewayClient.Id(item.JobId)}", HttpMethod.Post, body, ct: ct).ConfigureAwait(false);
                    File.Delete(file);
                    HybridLogLine?.Invoke($"[断线恢复] 已补传任务 {item.JobId[..8]} 的执行结果。");
                } catch (GatewayException gex) when (gex.Status is 404 or 409) {
                    try { File.Delete(file); } catch { }
                } catch {
                    // Network still recovering; retry on next poll cycle.
                }
            }
        } catch { }
    }

    private async Task RunHybridLoopAsync(GatewayClient api, string expectedProfile, CancellationToken ct) {
        try {
            if (detectedTools.Length == 0) {
                HybridStatus = "正在探测 Windows 编译环境…";
                Publish();
                detectedTools = HybridBuild.DetectTools();
            }
            var id = EnsureDeviceId();
            var arch = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x86_64";
            var elevated = IsElevated;
            var scpAvail = ScpAvailable;
            int errorBackoffMs = 1000;
            const int longPollWaitSeconds = 20;
            while (!ct.IsCancellationRequested) {
                int delayMs = 250;
                try {
                    await FlushResultOutboxAsync(api, expectedProfile, ct).ConfigureAwait(false);
                    var pollBody = new { deviceID = id, platform = "windows", architecture = arch, tools = detectedTools, elevated, scpAvailable = scpAvail, waitSeconds = longPollWaitSeconds };
                    var startedAt = Environment.TickCount64;
                    var dispatch = await api.JsonAsync<BuildDispatch>(
                        $"devices/{id}/poll",
                        HttpMethod.Post,
                        pollBody,
                        query: new Dictionary<string, string> { ["wait"] = longPollWaitSeconds.ToString() },
                        ct: ct,
                        timeout: TimeSpan.FromSeconds(longPollWaitSeconds + 8)).ConfigureAwait(false);
                    var elapsedMs = Environment.TickCount64 - startedAt;
                    if (dispatch.AccountProfile != expectedProfile) { StopHybridWorker(); Publish(); return; }
                    errorBackoffMs = 1000;
                    if (dispatch.Job is { } job && !string.IsNullOrEmpty(dispatch.Lease)) {
                        await ExecuteHybridJobAsync(api, job, dispatch.Lease, expectedProfile, ct).ConfigureAwait(false);
                        delayMs = 250;
                    } else {
                        var badge = elevated ? "管理员权限" : "标准权限";
                        var readyStatus = $"AI 自动构建已就绪 · Windows ({arch}) · {badge}";
                        if (HybridStatus != readyStatus) {
                            HybridStatus = readyStatus;
                            Publish();
                        }
                        // Long-polling servers hold the request; reconnect quickly. Legacy short-poll servers return immediately; keep 1.5s cadence.
                        delayMs = elapsedMs >= 1500 ? 250 : 1500;
                    }
                } catch (OperationCanceledException) when (ct.IsCancellationRequested) {
                    return;
                } catch (Exception ex) {
                    var errStatus = "AI 构建轮询等待重连：" + ex.Message;
                    if (HybridStatus != errStatus) {
                        HybridStatus = errStatus;
                        Publish();
                    }
                    delayMs = errorBackoffMs;
                    errorBackoffMs = Math.Min(3000, errorBackoffMs + 500);
                }
                await Task.Delay(delayMs, ct).ConfigureAwait(false);
            }
        } catch (OperationCanceledException) { }
    }

    private async Task ExecuteHybridJobAsync(GatewayClient api, BuildJob job, string lease, string expectedProfile, CancellationToken ct) {
        HybridExecuting = true;
        HybridStatus = job.SyncWorkspace ? "AI 正在同步项目到 Windows 本机副本…" : "AI 正在准备 Windows 本机执行环境…";
        Publish();
        using var pulseCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var serverCancelled = false;
        var pulseTask = Task.Run(async () => {
            while (!pulseCts.Token.IsCancellationRequested) {
                try {
                    var ack = await api.JsonAsync<DeviceAck>($"builds/{GatewayClient.Id(job.Id)}", HttpMethod.Post, new { lease }, ct: pulseCts.Token).ConfigureAwait(false);
                    if (ack.AccountProfile != expectedProfile) { serverCancelled = true; pulseCts.Cancel(); return; }
                } catch (GatewayException gex) when (gex.Status == 409) {
                    // Only abort execution if the server explicitly cancelled/expired the job.
                    serverCancelled = true;
                    pulseCts.Cancel();
                    return;
                } catch {
                    // Transient network blip: do NOT kill the running command; keep executing and deliver result when back online.
                }
                try { await Task.Delay(3000, pulseCts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
            }
        }, pulseCts.Token);

        var workDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AGY-PC", "Workspaces", "AI-" + job.Id + "-" + Guid.NewGuid().ToString("N")[..6]);
        try {
            // Defense-in-depth: if a dangerous Windows command arrives without server UAC approval, require local UAC confirmation.
            var clientRisks = WindowsSecurity.ClassifyDangerousCommand(job.Command);
            if (clientRisks.Length > 0 && !job.UacApproved) {
                if (LocalUacConfirmHandler is null || !await LocalUacConfirmHandler(job, clientRisks).ConfigureAwait(false)) {
                    throw new InvalidOperationException("本地 UAC 安全护栏已拦截未审批的 Windows 危险操作：" + string.Join("、", clientRisks));
                }
            }

            Directory.CreateDirectory(workDir);
            if (job.SyncWorkspace) {
                var scpCfg = EffectiveScp();
                long scpThreshold = scpCfg.IsConfigured && ScpTransfer.IsAvailable() ? scpCfg.ThresholdBytes : 0;
                var tempZip = Path.Combine(Path.GetTempPath(), $"agy-ai-snap-{job.Id}.zip");
                try {
                    await api.DownloadAsync(job.SessionID, job.Subdirectory, tempZip, pulseCts.Token, snapshot: true, buildId: job.Id, lease: lease, scpThreshold: scpThreshold, targetPlatform: "windows").ConfigureAwait(false);
                    HybridBuild.ExtractSnapshot(tempZip, workDir);
                    if (scpThreshold > 0) {
                        await ScpTransfer.SyncManifestFilesAsync(scpCfg, workDir, line => HybridLogLine?.Invoke(line), pulseCts.Token).ConfigureAwait(false);
                    }
                } finally {
                    if (File.Exists(tempZip)) File.Delete(tempZip);
                }
            }

            HybridStatus = "AI 正在 Windows 本机执行命令…";
            HybridLogLine?.Invoke($"[AI 自动触发执行] 目录：{workDir}\n命令：{job.Command}\n");
            Publish();

            var buildResult = await HybridBuild.RunAsync(new BuildPlan(BuildTarget.Windows, workDir, job.Command, Elevated: job.UacApproved), line => {
                HybridLogLine?.Invoke(line);
            }, pulseCts.Token).ConfigureAwait(false);

            HybridLastLog = buildResult.Log;
            HybridStatus = "正在整理产物并回传执行结果…";
            Publish();

            var downloadsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "AGY-Builds");
            var attachments = new List<string>();
            var savedLocal = new List<string>();
            var deviceOnlyArtifacts = new List<object>();
            var artifactErrors = new List<string>();
            var destPolicy = (job.ArtifactDestination ?? "auto").ToLowerInvariant();

            foreach (var rel in job.Artifacts ?? []) {
                try {
                    var fullPath = HybridBuild.ConfinedPath(rel, workDir);
                    string? producedFile = null;
                    var isTempZip = false;
                    if (Directory.Exists(fullPath)) {
                        var zipName = Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar)) + ".zip";
                        producedFile = Path.Combine(Path.GetTempPath(), $"agy-art-{Guid.NewGuid():N}-{zipName}");
                        System.IO.Compression.ZipFile.CreateFromDirectory(fullPath, producedFile);
                        isTempZip = true;
                    } else if (File.Exists(fullPath)) {
                        var ext = Path.GetExtension(fullPath).ToLowerInvariant();
                        if (ext is ".log" or ".txt") continue;
                        producedFile = fullPath;
                    } else {
                        artifactErrors.Add($"{rel}: 未找到产物文件");
                        continue;
                    }

                    try {
                        var fileName = isTempZip
                            ? Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar)) + ".zip"
                            : Path.GetFileName(producedFile);
                        var isWinOnly = FileRules.IsWindowsOnlyDeliverable(fileName);
                        var keepOnDevice = destPolicy switch {
                            "device" => true,
                            "both" => true,
                            "server" => false,
                            _ => isWinOnly // "auto": keep Windows deliverables only on Windows!
                        };
                        var uploadToServer = destPolicy switch {
                            "server" => true,
                            "both" => true,
                            "device" => false,
                            _ => !isWinOnly // "auto": upload cross-platform deliverables to server only!
                        };

                        if (keepOnDevice) {
                            Directory.CreateDirectory(downloadsDir);
                            var destFile = Path.Combine(downloadsDir, fileName);
                            File.Copy(producedFile, destFile, true);
                            savedLocal.Add(destFile);
                            if (!uploadToServer) {
                                var fi = new FileInfo(destFile);
                                deviceOnlyArtifacts.Add(new { name = fileName, localPath = destFile, size = fi.Length, storedOn = "windows-only" });
                            }
                        }
                        if (uploadToServer) {
                            var att = await api.UploadAsync(job.SessionID, producedFile, ct).ConfigureAwait(false);
                            attachments.Add(att.Id);
                        }
                    } finally {
                        if (isTempZip && File.Exists(producedFile)) {
                            try { File.Delete(producedFile); } catch { }
                        }
                    }
                } catch (Exception ex) {
                    artifactErrors.Add($"{rel}: {ex.Message}");
                }
            }

            if (savedLocal.Count > 0) HybridOutputs = [..savedLocal];
            var tailLog = buildResult.Log.Length > 36000 ? buildResult.Log[^36000..] : buildResult.Log;
            var resultPayload = new {
                exitCode = buildResult.ExitCode,
                log = tailLog,
                attachments = attachments.ToArray(),
                artifactPaths = savedLocal.ToArray(),
                deviceOnlyArtifacts = deviceOnlyArtifacts.ToArray(),
                artifactErrors = artifactErrors.ToArray()
            };
            pulseCts.Cancel();
            try { await pulseTask.ConfigureAwait(false); } catch { }

            // Persist result locally first so even if network dropped during execution, we never lose it!
            SaveResultToOutbox(job.Id, lease, expectedProfile, resultPayload);
            var delivered = false;
            for (int attempt = 0; attempt < 5 && !ct.IsCancellationRequested; attempt++) {
                try {
                    await api.JsonAsync<DeviceAck>($"builds/{GatewayClient.Id(job.Id)}", HttpMethod.Post, new { lease, complete = true, result = resultPayload }, ct: ct).ConfigureAwait(false);
                    DeleteResultFromOutbox(job.Id);
                    delivered = true;
                    break;
                } catch (GatewayException gex) when (gex.Status is 404 or 409) {
                    DeleteResultFromOutbox(job.Id);
                    break;
                } catch {
                    await Task.Delay(TimeSpan.FromSeconds(2 * (attempt + 1)), ct).ConfigureAwait(false);
                }
            }
            HybridStatus = delivered
                ? (savedLocal.Count > 0
                    ? $"AI 本机执行完成（退出码 {buildResult.ExitCode}）· 产物已存至 Downloads\\AGY-Builds"
                    : $"AI 本机执行完成（退出码 {buildResult.ExitCode}）")
                : $"AI 本机执行完成（退出码 {buildResult.ExitCode}）· 网络恢复后将自动补传结果";
            Publish();
        } catch (Exception ex) {
            if (!serverCancelled && !ct.IsCancellationRequested) {
                var errPayload = new { error = ex.Message, exitCode = -1, attachments = Array.Empty<string>() };
                SaveResultToOutbox(job.Id, lease, expectedProfile, errPayload);
                try {
                    await api.JsonAsync<DeviceAck>($"builds/{GatewayClient.Id(job.Id)}", HttpMethod.Post,
                        new { lease, complete = true, result = errPayload }, ct: ct).ConfigureAwait(false);
                    DeleteResultFromOutbox(job.Id);
                } catch { }
            }
            HybridStatus = "AI 本机执行中断：" + ex.Message;
            Publish();
        } finally {
            pulseCts.Cancel();
            try { await pulseTask.ConfigureAwait(false); } catch { }
            try { if (Directory.Exists(workDir)) Directory.Delete(workDir, true); } catch { }
            HybridExecuting = false;
            Publish();
        }
    }
    public void Disconnect() { FlushPendingDraftSave(); StopHybridWorker(); watch?.Cancel(); client?.Dispose(); client = null; Status = null; Selected = null; sessionCache.Clear(); ++generation; state.Connection = null; SaveBackground(); scope = ""; profile = new(); Publish(); }
    public void Dispose() { try { FlushPendingDraftSave(); } catch { } StopHybridWorker(); watch?.Cancel(); watch?.Dispose(); client?.Dispose(); engine.Dispose(); }
}
