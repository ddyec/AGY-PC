using System.Text.Json;
using System.Text.RegularExpressions;
using AGY.PC.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace AGY.PC.WinUI;

internal sealed class InspectorPane {
    private static readonly HashSet<string> MarkdownExts = new(StringComparer.OrdinalIgnoreCase) { ".md", ".markdown" };

    private static readonly Regex FileLinkRegex = new(@"\[([^\]]{1,200})\]\((file://[^\)\s]+)\)", RegexOptions.Compiled);
    private static readonly Regex AlertLineRegex = new(@"^>\s*\[!(NOTE|TIP|IMPORTANT|WARNING|CAUTION)\]\s*(.*)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TaskLineRegex = new(@"^\s*[-*+]\s+\[(x|X| )\]\s+(.+)$", RegexOptions.Compiled);

    private readonly MainWindow window;
    private readonly Workspace work;
    private readonly Dictionary<string, Button> tabButtons = new(StringComparer.Ordinal);
    private readonly Dictionary<string, UIElement> tabViews = new(StringComparer.Ordinal);
    private string activeTab = "md";

    // Tab 1: Markdown reader / diff inspector / editor
    private readonly TextBlock mdTitle = Ui.Title("Markdown 阅读器", 13);
    private readonly Button mdPreviewToggle, mdDiffToggle, mdEditToggle;
    private readonly Button expandBtn;
    private bool wideMode;
    private readonly ScrollViewer mdPreviewScroll;
    private readonly StackPanel mdPreviewHost = new() { Spacing = 10 };
    private readonly TextBox mdEditor = new() {
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        FontFamily = new FontFamily("Cascadia Code, Consolas, monospace"),
        FontSize = 13,
        PlaceholderText = "在此编写或粘贴 Markdown 内容，切换到「阅读」即可实时预览…",
        CornerRadius = new CornerRadius(10)
    };
    private string mdMode = "read"; // "read" | "diff" | "edit"
    private string? currentRemotePath;
    private string currentDocName = "notes.md";

    // Tab 2: Artifacts & uploads
    private readonly StackPanel artifactsHost = new() { Spacing = 10 };
    private FileEntry[] remoteArtifacts = [];
    private FileEntry[] remoteUploads = [];

    // Tab 3: Notices & workspace docs
    private readonly StackPanel noticesHost = new() { Spacing = 10 };

    // Tab 4: Current turn Todo & progress
    private readonly StackPanel todoHost = new() { Spacing = 10 };

    private string lastSyncKey = "";

    internal Border View { get; }

    public InspectorPane(MainWindow window, Workspace work, Action onClose) {
        this.window = window;
        this.work = work;

        var rootGrid = new Grid { RowSpacing = 8, Padding = new Thickness(12, 8, 12, 10) };
        rootGrid.RowDefinitions.Add(new() { Height = GridLength.Auto }); // Compact unified top bar (tabs + widen + close)
        rootGrid.RowDefinitions.Add(new() { Height = GridLength.Auto }); // Divider
        rootGrid.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) }); // Full-height body

        // Single compact top bar: 4 tabs on left, Widen & Close icons on right
        var topBar = new Grid { ColumnSpacing = 4 };
        topBar.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        topBar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        topBar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        var tabGrid = new Grid { ColumnSpacing = 2 };
        for (int i = 0; i < 4; i++) tabGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        var specs = new[] {
            ("md", "文档", "\uE70F", "Markdown 阅读 / 检视改动 / 编辑"),
            ("artifacts", "产物", "\uE8B7", "检视 AI 产物、上传文件与本机构建包"),
            ("notices", "说明", "\uE946", "AI 提醒 Notice、README 与项目规则"),
            ("todo", "Todo", "\uE73A", "当前轮次 Todo 清单与完成进度")
        };
        for (int i = 0; i < specs.Length; i++) {
            var (id, label, glyph, tip) = specs[i];
            var inner = Ui.Inline(Ui.FluentGlyph(glyph, 12), Ui.Text(label, 12));
            inner.Spacing = 4;
            inner.HorizontalAlignment = HorizontalAlignment.Center;
            var btn = new Button {
                Content = inner,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(4, 5, 4, 5),
                MinHeight = 30,
                Height = 30,
                CornerRadius = new CornerRadius(7),
                BorderThickness = new Thickness(0),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent)
            };
            ToolTipService.SetToolTip(btn, tip);
            var captured = id;
            btn.Click += (_, _) => SelectTab(captured);
            Grid.SetColumn(btn, i);
            tabGrid.Children.Add(btn);
            tabButtons[id] = btn;
        }
        topBar.Children.Add(tabGrid);

        expandBtn = Ui.Icon(Symbol.FullScreen, "切换宽屏阅读（460px / 680px）", () => {
            wideMode = !wideMode;
            if (View is not null) View.Width = wideMode ? 680 : 460;
            if (expandBtn is not null) expandBtn.Content = Ui.Glyph(wideMode ? Symbol.BackToWindow : Symbol.FullScreen, 13.5);
        });
        expandBtn.Width = 28;
        expandBtn.Height = 28;
        expandBtn.MinWidth = 28;
        expandBtn.MinHeight = 28;
        Grid.SetColumn(expandBtn, 1);
        topBar.Children.Add(expandBtn);

        var closeBtn = Ui.Icon(Symbol.Cancel, "收起右侧检视边栏", onClose);
        closeBtn.Width = 28;
        closeBtn.Height = 28;
        closeBtn.MinWidth = 28;
        closeBtn.MinHeight = 28;
        Grid.SetColumn(closeBtn, 2);
        topBar.Children.Add(closeBtn);
        rootGrid.Children.Add(topBar);

        var div = Ui.Divider();
        Grid.SetRow(div, 1);
        rootGrid.Children.Add(div);

        // Tab 1: MD Reader / Diff / Editor — ONE single compact action row!
        mdTitle.TextWrapping = TextWrapping.NoWrap;
        mdTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        mdTitle.VerticalAlignment = VerticalAlignment.Center;

        static Button CompactSeg(string text, string tip, Action click) {
            var b = Ui.Button(text, click);
            b.MinHeight = 26;
            b.Height = 26;
            b.Padding = new Thickness(8, 2, 8, 2);
            b.FontSize = 11.5;
            b.CornerRadius = new CornerRadius(6);
            b.BorderThickness = new Thickness(0);
            ToolTipService.SetToolTip(b, tip);
            return b;
        }

        mdPreviewToggle = CompactSeg("阅读", "纯阅读 GFM Markdown", () => SetMdMode("read"));
        mdDiffToggle = CompactSeg("改动", "红绿 Diff 检视本轮改动", () => SetMdMode("diff"));
        mdEditToggle = CompactSeg("编辑", "编辑 Markdown 源码", () => SetMdMode("edit"));

        var moreMenu = new MenuFlyout();
        void AddMenuItem(string text, Symbol sym, Action act) {
            var mi = new MenuFlyoutItem { Text = text, Icon = new SymbolIcon(sym) };
            mi.Click += (_, _) => act();
            moreMenu.Items.Add(mi);
        }
        AddMenuItem("复制全文", Symbol.Copy, () => window.Copy(mdEditor.Text));
        AddMenuItem("保存到本地", Symbol.Save, () => window.RunNonBlocking(SaveCurrentMdAsync));
        AddMenuItem("发送到输入框", Symbol.Send, () => {
            var text = mdEditor.Text.Trim();
            if (text.Length == 0) return;
            var existing = work.Draft.Text;
            work.UpdateDraft(string.IsNullOrWhiteSpace(existing) ? text : existing.TrimEnd() + "\n\n" + text);
            window.ChatPage();
        });
        moreMenu.Items.Add(new MenuFlyoutSeparator());
        AddMenuItem("打开 README.md", Symbol.Document, () => OpenWorkspaceDoc("README.md"));
        AddMenuItem("打开 AGENTS.md", Symbol.ProtectedDocument, () => OpenWorkspaceDoc("AGENTS.md"));
        AddMenuItem("打开 TODO.md", Symbol.Bullets, () => OpenWorkspaceDoc("TODO.md"));
        AddMenuItem("新建 Markdown 便签", Symbol.Add, () => {
            currentRemotePath = null;
            currentDocName = "notes.md";
            mdTitle.Text = "Markdown 便签";
            ToolTipService.SetToolTip(mdTitle, "本地临时便签");
            mdEditor.Text = "# 便签\n\n- [ ] 待办事项 1\n- [ ] 待办事项 2\n";
            SetMdMode("edit");
        });

        var moreBtn = new Button {
            Content = Ui.Glyph(Symbol.More, 13),
            Width = 26,
            Height = 26,
            MinWidth = 26,
            MinHeight = 26,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Flyout = moreMenu
        };
        ToolTipService.SetToolTip(moreBtn, "更多操作（复制、保存、打开 README/AGENTS/TODO、新建便签）");

        var mdBar = new Grid { ColumnSpacing = 6 };
        mdBar.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        mdBar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        mdBar.Children.Add(mdTitle);
        var modeControls = Ui.Inline(mdPreviewToggle, mdDiffToggle, mdEditToggle, moreBtn);
        modeControls.Spacing = 2;
        Grid.SetColumn(modeControls, 1);
        mdBar.Children.Add(modeControls);

        mdPreviewScroll = new ScrollViewer {
            Content = mdPreviewHost,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(4, 6, 12, 16)
        };
        mdEditor.Visibility = Visibility.Collapsed;
        mdEditor.TextChanged += (_, _) => {
            if (mdMode == "read") RenderMdPreview();
        };

        var mdGrid = new Grid { RowSpacing = 6 };
        mdGrid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        mdGrid.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        mdGrid.Children.Add(mdBar);
        var mdBodyHost = new Grid();
        mdBodyHost.Children.Add(mdPreviewScroll);
        mdBodyHost.Children.Add(mdEditor);
        Grid.SetRow(mdBodyHost, 1);
        mdGrid.Children.Add(mdBodyHost);
        tabViews["md"] = mdGrid;

        // Tab 2: Artifacts & Uploads
        var artScroll = new ScrollViewer {
            Content = artifactsHost,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 2, 6, 12)
        };
        tabViews["artifacts"] = artScroll;

        // Tab 3: Notices & Docs
        var noticeScroll = new ScrollViewer {
            Content = noticesHost,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 2, 6, 12)
        };
        tabViews["notices"] = noticeScroll;

        // Tab 4: Todo & Steps
        var todoScroll = new ScrollViewer {
            Content = todoHost,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 2, 6, 12)
        };
        tabViews["todo"] = todoScroll;

        var bodyHost = new Grid();
        foreach (var v in tabViews.Values) bodyHost.Children.Add(v);
        Grid.SetRow(bodyHost, 2);
        rootGrid.Children.Add(bodyHost);

        View = (Border)XamlReader.Load("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource LayerFillColorDefaultBrush}' BorderBrush='{ThemeResource DividerStrokeColorDefaultBrush}' BorderThickness='1,0,0,0'/>");
        View.Width = 460;
        View.Child = rootGrid;

        mdEditor.Text = "# Markdown 阅读器\n\n- **纯阅读**：点击对话中的 `.md` 超链接，直接在此按 GFM Markdown 渲染。\n- **检视改动**：切换到「检视改动」模式，以红绿 Diff 视图检视本轮所有文件修改。\n- **编辑**：随时当作 Markdown 便签编辑并发送到输入框。";
        SetMdMode("read");
        SelectTab("md");
    }

    public static bool IsMarkdownFile(string pathOrName) {
        var clean = pathOrName.Split('#')[0];
        var ext = Path.GetExtension(clean);
        return !string.IsNullOrEmpty(ext) && MarkdownExts.Contains(ext);
    }

    public void SelectTab(string tab) {
        if (!tabViews.ContainsKey(tab)) tab = "md";
        activeTab = tab;
        var activeBg = new SolidColorBrush(Windows.UI.Color.FromArgb(34, 59, 130, 246));
        var clearBg = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        foreach (var (id, btn) in tabButtons) {
            btn.Background = id == tab ? activeBg : clearBg;
            btn.Opacity = id == tab ? 1.0 : 0.72;
        }
        foreach (var (id, view) in tabViews) {
            view.Visibility = id == tab ? Visibility.Visible : Visibility.Collapsed;
        }
        if (tab == "artifacts" && work.Connected) {
            window.RunNonBlocking(RefreshRemoteListingsAsync);
        }
        RefreshFromWorkspace(force: true);
    }

    private void SetMdMode(string mode) {
        mdMode = mode;
        var isEdit = mode == "edit";
        mdEditor.Visibility = isEdit ? Visibility.Visible : Visibility.Collapsed;
        mdPreviewScroll.Visibility = isEdit ? Visibility.Collapsed : Visibility.Visible;
        var activeBg = new SolidColorBrush(Windows.UI.Color.FromArgb(34, 59, 130, 246));
        var clearBg = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        mdPreviewToggle.Background = mode == "read" ? activeBg : clearBg;
        mdDiffToggle.Background = mode == "diff" ? activeBg : clearBg;
        mdEditToggle.Background = mode == "edit" ? activeBg : clearBg;
        if (mode == "read") RenderMdPreview();
        else if (mode == "diff") RenderDiffInspector();
    }

    private void RenderMdPreview() {
        mdPreviewHost.Children.Clear();
        var raw = mdEditor.Text ?? "";
        if (string.IsNullOrWhiteSpace(raw)) {
            mdPreviewHost.Children.Add(Ui.Caption("（内容为空，点击「编辑」开始输入）"));
            return;
        }
        mdPreviewHost.Children.Add(window.RenderMarkdown(raw));
    }

    public void ShowDiffInspector(string? focusPath = null) {
        SelectTab("md");
        SetMdMode("diff");
        if (!string.IsNullOrWhiteSpace(focusPath)) {
            mdTitle.Text = "改动 · " + Path.GetFileName(focusPath);
            ToolTipService.SetToolTip(mdTitle, focusPath);
        }
    }

    private void RenderDiffInspector() {
        mdPreviewHost.Children.Clear();
        var latestAssistant = (work.Selected?.Messages ?? []).LastOrDefault(m => m.Role == "assistant");
        if (latestAssistant is null) {
            mdTitle.Text = "检视改动";
            ToolTipService.SetToolTip(mdTitle, "当前会话暂无文件改动记录");
            mdPreviewHost.Children.Add(Ui.Caption("当 AGY 修改代码或 Markdown 文件后，这里会以红绿 Diff 视图展示全部改动。"));
            return;
        }
        var turn = TimelinePresentation.Build(latestAssistant, work.Selected?.Running == true);
        var settled = TimelinePresentation.SummarizeSettled(turn.Sections);
        mdTitle.Text = $"检视改动 · {settled.FileChanges.Length} 文件 (+{settled.TotalAdded} -{settled.TotalRemoved})";
        ToolTipService.SetToolTip(mdTitle, $"共 {settled.FileChanges.Length} 个文件改动");
        if (settled.FileChanges.Length == 0) {
            mdPreviewHost.Children.Add(Ui.Caption("当前轮次未产生文件修改。"));
            return;
        }
        foreach (var fc in settled.FileChanges) {
            var headerRow = new Grid { ColumnSpacing = 8 };
            headerRow.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            headerRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            var nameTb = Ui.Text(fc.DisplayName, 12.5);
            nameTb.FontWeight = new Windows.UI.Text.FontWeight(600);
            nameTb.TextWrapping = TextWrapping.NoWrap;
            nameTb.TextTrimming = TextTrimming.CharacterEllipsis;
            headerRow.Children.Add(nameTb);
            var statTb = Ui.Caption($"+{fc.Added} -{fc.Removed}");
            statTb.TextWrapping = TextWrapping.NoWrap;
            Grid.SetColumn(statTb, 1);
            headerRow.Children.Add(statTb);

            var diffLines = fc.Tools.SelectMany(t => TimelinePresentation.ComputeToolDiff(t).Lines).ToArray();
            var diffView = diffLines.Length > 0
                ? window.RenderUnifiedDiffViewPublic(diffLines)
                : Ui.Caption("（暂无行级差异详情）");
            var exp = new Expander {
                Header = headerRow,
                IsExpanded = settled.FileChanges.Length <= 3,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                CornerRadius = new CornerRadius(10),
                Content = new ScrollViewer {
                    Content = diffView,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    MaxHeight = 320
                }
            };
            mdPreviewHost.Children.Add(exp);
        }
    }

    public async Task OpenRemoteFileAsync(string remotePath, string? displayName = null) {
        var cleanPath = remotePath.Split('#')[0];
        if (!IsMarkdownFile(cleanPath)) {
            await window.SaveRemoteAsync(cleanPath, displayName ?? Path.GetFileName(cleanPath));
            return;
        }
        SelectTab("md");
        var name = !string.IsNullOrWhiteSpace(displayName) ? displayName : Path.GetFileName(cleanPath);
        currentRemotePath = cleanPath;
        currentDocName = string.IsNullOrWhiteSpace(name) ? "document.md" : name;
        mdTitle.Text = currentDocName;
        ToolTipService.SetToolTip(mdTitle, cleanPath);
        mdPreviewHost.Children.Clear();
        mdPreviewHost.Children.Add(Ui.Caption("正在加载 " + currentDocName + " …"));
        SetMdMode("read");
        try {
            var text = await work.ReadRemoteTextAsync(cleanPath);
            mdEditor.Text = text;
            RenderMdPreview();
        } catch (Exception ex) {
            mdPreviewHost.Children.Clear();
            mdPreviewHost.Children.Add(Ui.Caption("无法加载文件：" + ex.Message));
        }
    }

    private void OpenWorkspaceDoc(string fileName) {
        if (!work.Connected) return;
        var ws = (work.Selected?.Cwd is { Length: > 0 } cwd ? cwd : work.Settings.Workspace).TrimEnd('/');
        window.RunNonBlocking(() => OpenRemoteFileAsync(ws + "/" + fileName, fileName));
    }

    private async Task SaveCurrentMdAsync() {
        if (!string.IsNullOrWhiteSpace(currentRemotePath) && mdMode != "edit") {
            await window.SaveRemoteAsync(currentRemotePath, currentDocName);
            return;
        }
        var dest = NativeFileDialogs.PickSaveFile(WinRT.Interop.WindowNative.GetWindowHandle(window), FileRules.SafeName(currentDocName));
        if (!string.IsNullOrEmpty(dest)) {
            await File.WriteAllTextAsync(dest, mdEditor.Text ?? "", new System.Text.UTF8Encoding(false));
        }
    }

    private async Task RefreshRemoteListingsAsync() {
        if (!work.Connected || work.Status?.Capabilities.FileBrowser != true) return;
        try {
            var artTask = work.BrowseAsync("artifacts", "");
            var upTask = work.BrowseAsync("uploads", "");
            var art = await artTask;
            var up = await upTask;
            remoteArtifacts = art.Entries.Where(e => !e.Directory).OrderByDescending(e => e.Modified).Take(30).ToArray();
            remoteUploads = up.Entries.Where(e => !e.Directory).OrderByDescending(e => e.Modified).Take(30).ToArray();
            window.DispatcherQueue.TryEnqueue(() => RenderArtifactsTab());
        } catch { }
    }

    public void RefreshFromWorkspace(bool force = false) {
        var sel = work.Selected;
        var key = $"{sel?.Id}:{sel?.Revision}:{sel?.Running}:{work.HybridOutputs.Length}:{work.HybridStatus}:{work.Notice}:{activeTab}";
        if (!force && key == lastSyncKey) return;
        lastSyncKey = key;

        if (activeTab == "artifacts") RenderArtifactsTab();
        else if (activeTab == "notices") RenderNoticesTab();
        else if (activeTab == "todo") RenderTodoTab();
        else if (activeTab == "md" && mdMode == "diff") RenderDiffInspector();
    }

    private void RenderArtifactsTab() {
        artifactsHost.Children.Clear();

        var topBar = Ui.Wrap(6, 6,
            Ui.ToolbarButton("刷新列表", Symbol.Refresh, "重新拉取服务端产物与上传文件", () => window.RunNonBlocking(RefreshRemoteListingsAsync)),
            Ui.ToolbarButton("上传文件", Symbol.Upload, "上传本地文件到当前会话", () => window.RunNonBlocking(window.UploadAsync)),
            Ui.ToolbarButton("本机产物目录", Symbol.Folder, "打开 Windows Downloads\\AGY-Builds", () => {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "AGY-Builds");
                Directory.CreateDirectory(dir);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
            }));
        artifactsHost.Children.Add(topBar);

        // 1. Session AI Artifacts & file:// links
        var aiItems = new List<(string Name, string Path, long Size)>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var msg in (work.Selected?.Messages ?? []).Reverse()) {
            if (msg.Role != "assistant") continue;
            foreach (var att in msg.Attachments ?? []) {
                if (!string.IsNullOrWhiteSpace(att.Path) && seenPaths.Add(att.Path))
                    aiItems.Add((att.Name, att.Path, att.Size));
            }
            var body = msg.FinalText ?? msg.Text ?? "";
            foreach (Match m in FileLinkRegex.Matches(body)) {
                var rawLink = m.Groups[2].Value;
                var resolved = window.ResolveRemotePathPublic(rawLink);
                if (!string.IsNullOrWhiteSpace(resolved) && seenPaths.Add(resolved)) {
                    aiItems.Add((m.Groups[1].Value, resolved, 0));
                }
            }
        }
        foreach (var e in remoteArtifacts) {
            if (seenPaths.Add(e.Path)) aiItems.Add((e.Name, e.Path, e.Size));
        }

        artifactsHost.Children.Add(Ui.SectionLabel($"AI 产物与引用文件 ({aiItems.Count})"));
        if (aiItems.Count == 0) {
            artifactsHost.Children.Add(Ui.Caption("当前会话暂无 AI 产物或文件链接。"));
        } else {
            foreach (var item in aiItems.Take(25)) {
                artifactsHost.Children.Add(BuildRemoteFileCard(item.Name, item.Path, item.Size));
            }
        }

        // 2. User Uploads
        var upItems = new List<(string Name, string Path, long Size)>();
        var seenUp = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var msg in (work.Selected?.Messages ?? []).Reverse()) {
            if (msg.Role != "user") continue;
            foreach (var att in msg.Attachments ?? []) {
                if (!string.IsNullOrWhiteSpace(att.Path) && seenUp.Add(att.Path))
                    upItems.Add((att.Name, att.Path, att.Size));
            }
        }
        foreach (var e in remoteUploads) {
            if (seenUp.Add(e.Path)) upItems.Add((e.Name, e.Path, e.Size));
        }

        artifactsHost.Children.Add(Ui.SectionLabel($"我上传的文件 ({upItems.Count})"));
        if (upItems.Count == 0) {
            artifactsHost.Children.Add(Ui.Caption("暂无已上传文件。"));
        } else {
            foreach (var item in upItems.Take(20)) {
                artifactsHost.Children.Add(BuildRemoteFileCard(item.Name, item.Path, item.Size));
            }
        }

        // 3. Local Windows Hybrid Outputs
        if (work.HybridOutputs.Length > 0) {
            artifactsHost.Children.Add(Ui.SectionLabel($"Windows 本机产物 ({work.HybridOutputs.Length})"));
            foreach (var localPath in work.HybridOutputs) {
                var captured = localPath;
                var nameTb = Ui.Text(Path.GetFileName(captured), 12.5);
                nameTb.FontWeight = new Windows.UI.Text.FontWeight(600);
                nameTb.TextWrapping = TextWrapping.NoWrap;
                nameTb.TextTrimming = TextTrimming.CharacterEllipsis;
                var pathTb = Ui.Caption(captured);
                pathTb.TextWrapping = TextWrapping.NoWrap;
                pathTb.TextTrimming = TextTrimming.CharacterEllipsis;
                var openBtn = Ui.ToolbarButton("定位", Symbol.Folder, "在资源管理器中选中此文件", () => {
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{captured}\"") { UseShellExecute = true }); } catch { }
                });
                var card = Ui.Surface(Ui.Stack(nameTb, pathTb, openBtn), "CardBackgroundFillColorDefaultBrush", new Thickness(10, 8, 10, 8), 10);
                artifactsHost.Children.Add(card);
            }
        }
    }

    private UIElement BuildRemoteFileCard(string name, string remotePath, long size) {
        var nameTb = Ui.Text(name, 12.5);
        nameTb.FontWeight = new Windows.UI.Text.FontWeight(600);
        nameTb.TextWrapping = TextWrapping.NoWrap;
        nameTb.TextTrimming = TextTrimming.CharacterEllipsis;

        var metaText = size > 0
            ? $"{(size >= 1024 * 1024 ? $"{size / (1024.0 * 1024.0):0.#} MB" : $"{Math.Max(1, size / 1024)} KB")} · {remotePath}"
            : remotePath;
        var metaTb = Ui.Caption(metaText);
        metaTb.TextWrapping = TextWrapping.NoWrap;
        metaTb.TextTrimming = TextTrimming.CharacterEllipsis;

        var actions = new List<UIElement>();
        if (MainWindow.IsImageFile(remotePath)) {
            actions.Add(Ui.ToolbarButton("预览", Symbol.Pictures, "全屏预览图片", () => window.RunNonBlocking(() => window.PreviewImageAsync(remotePath, name))));
        } else if (IsMarkdownFile(remotePath)) {
            actions.Add(Ui.ToolbarButton("阅读", Symbol.Document, "在右侧 Markdown 阅读器中打开", () => window.RunNonBlocking(() => OpenRemoteFileAsync(remotePath, name))));
        }
        actions.Add(Ui.ToolbarButton("@ 引用", null, "添加到输入框引用", () => {
            try { work.AddReference(new(remotePath, name, false)); } catch (Exception ex) { window.Error(ex); }
        }));
        actions.Add(Ui.ToolbarButton("下载", Symbol.Download, "下载到本地", () => window.RunNonBlocking(() => window.SaveRemoteAsync(remotePath, name, size > 0 ? size : null))));

        var stack = Ui.Stack(nameTb, metaTb, Ui.Wrap(6, 4, [..actions]));
        stack.Spacing = 6;
        return Ui.Surface(stack, "CardBackgroundFillColorDefaultBrush", new Thickness(10, 8, 10, 8), 10);
    }

    private void RenderNoticesTab() {
        noticesHost.Children.Clear();

        // Quick workspace docs card
        var docButtons = Ui.Wrap(6, 6,
            Ui.ToolbarButton("读取 README.md", Symbol.Document, "打开当前工作区 README.md", () => OpenWorkspaceDoc("README.md")),
            Ui.ToolbarButton("读取 AGENTS.md", Symbol.ProtectedDocument, "打开当前工作区 AGENTS.md 生产红线", () => OpenWorkspaceDoc("AGENTS.md")),
            Ui.ToolbarButton("读取 TODO.md", Symbol.Bullets, "打开当前工作区 TODO.md", () => OpenWorkspaceDoc("TODO.md")));
        noticesHost.Children.Add(Ui.SectionLabel("项目说明与规范文档"));
        noticesHost.Children.Add(Ui.Surface(docButtons, "CardBackgroundFillColorDefaultBrush", new Thickness(10, 8, 10, 8), 10));

        // Live system / hybrid status
        noticesHost.Children.Add(Ui.SectionLabel("当前会话与本机状态"));
        var statusLines = new List<string> {
            $"连接状态：{work.ConnectionLabel}",
            $"本机混合执行：{work.HybridStatus}",
            $"权限模式：{(work.IsElevated ? "管理员权限" : "标准权限（高危命令按需 UAC 提权）")}",
            $"大文件传输：{(work.EffectiveScp().IsConfigured ? $"SCP 直传已启用（≥ {work.Scp.ThresholdMB} MiB）" : "HTTP 流式直传（上限 2 GiB）")}"
        };
        if (!string.IsNullOrWhiteSpace(work.Notice)) statusLines.Add("系统提醒：" + work.Notice);
        if (!string.IsNullOrWhiteSpace(work.Selected?.Error)) statusLines.Add("会话异常：" + work.Selected.Error);
        var statusStack = Ui.Stack(statusLines.Select(l => (UIElement)Ui.Text(l, 12.5)).ToArray());
        statusStack.Spacing = 4;
        noticesHost.Children.Add(Ui.Surface(statusStack, "CardBackgroundFillColorDefaultBrush", new Thickness(10, 8, 10, 8), 10));

        // Extracted AI alerts / notices from assistant messages
        var extracted = new List<(string Tag, string Body)>();
        foreach (var msg in (work.Selected?.Messages ?? []).Reverse().Take(8)) {
            if (msg.Role != "assistant") continue;
            var text = msg.FinalText ?? msg.Text ?? "";
            var lines = text.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++) {
                var m = AlertLineRegex.Match(lines[i].Trim());
                if (!m.Success) continue;
                var tag = m.Groups[1].Value.ToUpperInvariant();
                var bodyLines = new List<string>();
                if (!string.IsNullOrWhiteSpace(m.Groups[2].Value)) bodyLines.Add(m.Groups[2].Value.Trim());
                while (i + 1 < lines.Length && lines[i + 1].TrimStart().StartsWith('>')) {
                    i++;
                    var q = lines[i].TrimStart()[1..].Trim();
                    if (q.Length > 0) bodyLines.Add(q);
                }
                if (bodyLines.Count > 0) extracted.Add((tag, string.Join("\n", bodyLines)));
            }
        }

        noticesHost.Children.Add(Ui.SectionLabel($"AI 关键提醒与 Notice ({extracted.Count})"));
        if (extracted.Count == 0) {
            noticesHost.Children.Add(Ui.Caption("当前对话暂无高亮 Notice / Warning 提示块。"));
        } else {
            foreach (var (tag, body) in extracted.Take(10)) {
                var badge = tag switch {
                    "WARNING" => "⚠️ 注意 (WARNING)",
                    "CAUTION" => "🚨 高危警告 (CAUTION)",
                    "IMPORTANT" => "📌 重要 (IMPORTANT)",
                    "TIP" => "💡 建议 (TIP)",
                    _ => "ℹ️ 说明 (NOTE)"
                };
                var cardStack = Ui.Stack(Ui.SectionLabel(badge), window.RenderMarkdown(body));
                cardStack.Spacing = 6;
                noticesHost.Children.Add(Ui.Surface(cardStack, "CardBackgroundFillColorDefaultBrush", new Thickness(10, 8, 10, 8), 10));
            }
        }
    }

    private void RenderTodoTab() {
        todoHost.Children.Clear();
        var latestAssistant = (work.Selected?.Messages ?? []).LastOrDefault(m => m.Role == "assistant");
        var steps = ExtractLatestSteps(latestAssistant);

        int doneCount = steps.Count(s => s.Status == "done");
        int total = steps.Count;
        var summaryText = total > 0
            ? $"本轮进度：{doneCount} / {total}（{(int)Math.Round(100.0 * doneCount / total)}%）"
            : "当前轮次暂无结构化 Todo 步骤";

        var progressHeader = Ui.Title(summaryText, 13.5);
        var progressBar = new ProgressBar {
            Minimum = 0,
            Maximum = Math.Max(1, total),
            Value = doneCount,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var summaryCard = Ui.Surface(Ui.Stack(progressHeader, progressBar), "CardBackgroundFillColorDefaultBrush", new Thickness(12, 10, 12, 10), 10);
        todoHost.Children.Add(summaryCard);

        if (steps.Count > 0) {
            var listStack = new StackPanel { Spacing = 6 };
            foreach (var step in steps) {
                var (glyph, color, statusLabel) = step.Status switch {
                    "done" => ("✓", Windows.UI.Color.FromArgb(255, 22, 163, 74), "已完成"),
                    "in_progress" => ("⟳", Windows.UI.Color.FromArgb(255, 59, 130, 246), "进行中"),
                    "failed" => ("✕", Windows.UI.Color.FromArgb(255, 220, 38, 38), "失败"),
                    "skipped" => ("—", Windows.UI.Color.FromArgb(255, 148, 163, 184), "已跳过"),
                    _ => ("○", Windows.UI.Color.FromArgb(255, 148, 163, 184), "待处理")
                };
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

                var iconTb = Ui.Text(glyph, 13.5);
                iconTb.FontWeight = new Windows.UI.Text.FontWeight(700);
                iconTb.Foreground = new SolidColorBrush(color);
                row.Children.Add(iconTb);

                var titleTb = Ui.Text(step.Title, 13);
                if (step.Status == "in_progress") titleTb.FontWeight = new Windows.UI.Text.FontWeight(600);
                if (step.Status == "done") titleTb.Opacity = 0.78;
                Grid.SetColumn(titleTb, 1);
                row.Children.Add(titleTb);

                var badgeTb = Ui.Caption(statusLabel);
                badgeTb.TextWrapping = TextWrapping.NoWrap;
                Grid.SetColumn(badgeTb, 2);
                row.Children.Add(badgeTb);

                listStack.Children.Add(Ui.Surface(row, "CardBackgroundFillColorDefaultBrush", new Thickness(10, 7, 10, 7), 8));
            }
            todoHost.Children.Add(listStack);
        } else {
            todoHost.Children.Add(Ui.Caption("当 AGY 执行多步任务（调用 update_steps 或输出 - [ ] 任务清单）时，这里会自动实时同步每一步的完成情况。"));
        }

        // Also show current turn edited files summary (+N -M)
        if (latestAssistant is not null) {
            var turn = TimelinePresentation.Build(latestAssistant, work.Selected?.Running == true);
            var settled = TimelinePresentation.SummarizeSettled(turn.Sections);
            if (settled.FileChanges.Length > 0) {
                todoHost.Children.Add(Ui.SectionLabel($"本轮改动文件 ({settled.FileChanges.Length} · +{settled.TotalAdded} -{settled.TotalRemoved})"));
                foreach (var fc in settled.FileChanges) {
                    var capturedPath = fc.Path;
                    var capturedName = fc.DisplayName;
                    var fileRow = new Grid { ColumnSpacing = 8 };
                    fileRow.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                    fileRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                    var fName = Ui.Text(capturedName, 12.5);
                    fName.TextWrapping = TextWrapping.NoWrap;
                    fName.TextTrimming = TextTrimming.CharacterEllipsis;
                    fileRow.Children.Add(fName);
                    var stat = Ui.Caption($"+{fc.Added} -{fc.Removed}");
                    stat.TextWrapping = TextWrapping.NoWrap;
                    Grid.SetColumn(stat, 1);
                    fileRow.Children.Add(stat);
                    var btn = new Button {
                        Content = fileRow,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        Padding = new Thickness(10, 6, 10, 6),
                        CornerRadius = new CornerRadius(8),
                        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                        BorderThickness = new Thickness(1)
                    };
                    ToolTipService.SetToolTip(btn, "点击在右侧「检视改动」查看 " + capturedPath);
                    btn.Click += (_, _) => ShowDiffInspector(capturedPath);
                    todoHost.Children.Add(btn);
                }
            }
        }
    }

    private static List<(string Title, string Status)> ExtractLatestSteps(ChatMessage? msg) {
        var result = new List<(string Title, string Status)>();
        if (msg is null) return result;

        // 1. Prefer structured update_steps tool calls (latest one wins)
        if (msg.Tools is { Length: > 0 }) {
            for (int i = msg.Tools.Length - 1; i >= 0; i--) {
                var tool = msg.Tools[i];
                if (!string.Equals(tool.Name, "update_steps", StringComparison.OrdinalIgnoreCase)) continue;
                try {
                    if (tool.Parameters.ValueKind == JsonValueKind.Object &&
                        tool.Parameters.TryGetProperty("steps", out var stepsEl) &&
                        stepsEl.ValueKind == JsonValueKind.Array) {
                        foreach (var item in stepsEl.EnumerateArray()) {
                            var title = item.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
                            var status = item.TryGetProperty("status", out var s) ? s.GetString() ?? "pending" : "pending";
                            if (!string.IsNullOrWhiteSpace(title)) result.Add((title, status.ToLowerInvariant()));
                        }
                        if (result.Count > 0) return result;
                    }
                } catch { }
            }
        }

        // 2. Fallback: Markdown task checkboxes in latest assistant reply
        var text = msg.FinalText ?? msg.Text ?? "";
        foreach (var line in text.Replace("\r\n", "\n").Split('\n')) {
            var m = TaskLineRegex.Match(line);
            if (!m.Success) continue;
            var isDone = m.Groups[1].Value is "x" or "X";
            var title = m.Groups[2].Value.Trim();
            if (title.Length > 0) result.Add((title, isDone ? "done" : "pending"));
        }
        return result;
    }
}
