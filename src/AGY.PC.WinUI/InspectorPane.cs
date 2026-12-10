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
    private static readonly HashSet<string> CodeTextExts = new(StringComparer.OrdinalIgnoreCase) {
        ".md", ".markdown", ".txt", ".json", ".xml", ".yaml", ".yml", ".toml", ".ini", ".cfg", ".conf",
        ".cs", ".csproj", ".props", ".targets", ".manifest", ".xaml", ".py", ".js", ".ts", ".tsx", ".jsx",
        ".css", ".html", ".htm", ".sh", ".ps1", ".cmd", ".bat", ".sql", ".swift", ".rs", ".go", ".c", ".h", ".cpp", ".hpp", ".log", ".csv"
    };

    private static readonly Regex FileLinkRegex = new(@"\[([^\]]{1,200})\]\((file://[^\)\s]+)\)", RegexOptions.Compiled);
    private static readonly Regex LineAnchorRegex = new(@"#L(\d+)(?:-L?(\d+))?", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex AlertLineRegex = new(@"^>\s*\[!(NOTE|TIP|IMPORTANT|WARNING|CAUTION)\]\s*(.*)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CodeTokenRegex = new(
        @"(?<comment>//[^\n]*|/\*[\s\S]*?\*/|<!--[\s\S]*?-->|#[^\n]*)|(?<jkey>""(?:\\.|[^""\\\n])*""(?=\s*:))|(?<str>""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])*')|(?<kw>\b(?:using|namespace|class|struct|record|interface|enum|public|private|internal|protected|static|readonly|sealed|abstract|override|virtual|async|await|return|var|if|else|for|foreach|while|do|switch|case|break|continue|try|catch|finally|throw|new|null|true|false|void|in|is|not|and|or|def|import|from|as|with|yield|lambda|pass|None|True|False|self|function|const|let|export|default|typeof|extends|implements|param|begin|process|end|func|fn|pub|mut|impl|match|SELECT|FROM|WHERE|INSERT|UPDATE|DELETE|CREATE|TABLE)\b)|(?<type>\b(?:string|int|long|double|float|decimal|bool|byte|char|object|dynamic|Task|ValueTask|List|Dictionary|HashSet|Action|Func|CancellationToken|TimeSpan|DateTime|DateTimeOffset|Guid|Path|File|Directory|JsonElement|UIElement|Grid|StackPanel|Border|Button|TextBlock|TextBox|ScrollViewer|RichTextBlock)\b)|(?<num>\b0x[0-9a-fA-F]+\b|\b\d+(?:\.\d+)?\b)",
        RegexOptions.Compiled, TimeSpan.FromMilliseconds(250));

    private static readonly Regex TaskLineRegex = new(@"^\s*[-*+]\s+\[(x|X| )\]\s+(.+)$", RegexOptions.Compiled);
    private readonly MainWindow window;
    private readonly Workspace work;
    private readonly Dictionary<string, Button> tabButtons = new(StringComparer.Ordinal);
    private readonly Dictionary<string, UIElement> tabViews = new(StringComparer.Ordinal);
    private string activeTab = "md";

    // Tab 1: Unified Markdown / Code Reader + aligned "显示改动" toggle + Editor
    private readonly TextBlock mdTitle = Ui.Title("文档 / 代码阅读器", 13);
    private readonly Button showChangesBtn;
    private readonly Button mdEditToggle;
    private readonly Button expandBtn;
    private bool wideMode;
    private bool showChanges;
    private bool mdEditMode;
    private DateTimeOffset lastRefreshAt = DateTimeOffset.MinValue;
    private bool refreshScheduled;
    private readonly ScrollViewer mdPreviewScroll;
    private readonly StackPanel mdPreviewHost = new() { Spacing = 10 };
    private readonly TextBox mdEditor = new() {
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        FontFamily = new FontFamily("Cascadia Code, Consolas, monospace"),
        FontSize = 13,
        PlaceholderText = "在此编写或粘贴 Markdown 内容，关闭「编辑」即可实时预览…",
        CornerRadius = new CornerRadius(10)
    };
    private string? currentRemotePath;
    private string currentDocName = "notes.md";
    private int highlightStartLine, highlightEndLine;

    // Tab 2: Artifacts & I/O Timeline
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
        rootGrid.RowDefinitions.Add(new() { Height = GridLength.Auto }); // Compact unified top bar
        rootGrid.RowDefinitions.Add(new() { Height = GridLength.Auto }); // Divider
        rootGrid.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) }); // Body

        // Single compact top bar: 4 tabs + Widen + Close
        var topBar = new Grid { ColumnSpacing = 4 };
        topBar.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        topBar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        topBar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        var tabGrid = new Grid { ColumnSpacing = 2 };
        for (int i = 0; i < 4; i++) tabGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        var specs = new[] {
            ("md", "阅读", "\uE70F", "Markdown / 代码传统视图阅读、本轮改动叠加与编辑"),
            ("artifacts", "时间轴", "\uE8B7", "按对话轮次时间轴检视上传、改动(+N/-M)与产物预览"),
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

        // Tab 1: Single compact doc bar (title + aligned pill [显示改动] + [编辑] + [⋯])
        mdTitle.TextWrapping = TextWrapping.NoWrap;
        mdTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        mdTitle.VerticalAlignment = VerticalAlignment.Center;

        showChangesBtn = Ui.Button("显示改动", () => SetShowChanges(!showChanges));
        showChangesBtn.MinHeight = 26;
        showChangesBtn.Height = 26;
        showChangesBtn.Padding = new Thickness(8, 2, 8, 2);
        showChangesBtn.FontSize = 11.5;
        showChangesBtn.CornerRadius = new CornerRadius(6);
        showChangesBtn.BorderThickness = new Thickness(0);
        showChangesBtn.VerticalAlignment = VerticalAlignment.Center;
        ToolTipService.SetToolTip(showChangesBtn, "开启后直接在下方以绿/红(+N/-M)标出本轮改动");

        mdEditToggle = Ui.Button("编辑", () => SetEditMode(!mdEditMode));
        mdEditToggle.MinHeight = 26;
        mdEditToggle.Height = 26;
        mdEditToggle.Padding = new Thickness(8, 2, 8, 2);
        mdEditToggle.FontSize = 11.5;
        mdEditToggle.CornerRadius = new CornerRadius(6);
        mdEditToggle.BorderThickness = new Thickness(0);
        mdEditToggle.VerticalAlignment = VerticalAlignment.Center;
        ToolTipService.SetToolTip(mdEditToggle, "切换 Markdown 源码编辑 / 预览");

        var moreMenu = new MenuFlyout();
        void AddMenuItem(string text, Symbol sym, Action act) {
            var mi = new MenuFlyoutItem { Text = text, Icon = new SymbolIcon(sym) };
            mi.Click += (_, _) => act();
            moreMenu.Items.Add(mi);
        }
        AddMenuItem("复制全文", Symbol.Copy, () => window.Copy(mdEditor.Text));
        AddMenuItem("保存到本地", Symbol.Save, () => window.RunNonBlocking(SaveCurrentDocAsync));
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
            highlightStartLine = highlightEndLine = 0;
            mdTitle.Text = "Markdown 便签";
            ToolTipService.SetToolTip(mdTitle, "本地临时便签");
            mdEditor.Text = "# 便签\n\n- [ ] 待办事项 1\n- [ ] 待办事项 2\n";
            SetEditMode(true);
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
        var modeControls = Ui.Inline(showChangesBtn, mdEditToggle, moreBtn);
        modeControls.Spacing = 4;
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
            if (!mdEditMode) RenderDocumentView();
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

        // Tab 2: Artifacts & I/O Timeline
        var artScroll = new ScrollViewer {
            Content = artifactsHost,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(2, 4, 10, 14)
        };
        tabViews["artifacts"] = artScroll;

        // Tab 3: Notices & Docs
        var noticeScroll = new ScrollViewer {
            Content = noticesHost,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(2, 4, 10, 14)
        };
        tabViews["notices"] = noticeScroll;

        // Tab 4: Todo & Steps
        var todoScroll = new ScrollViewer {
            Content = todoHost,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(2, 4, 10, 14)
        };
        tabViews["todo"] = todoScroll;

        var bodyHost = new Grid();
        foreach (var v in tabViews.Values) bodyHost.Children.Add(v);
        Grid.SetRow(bodyHost, 2);
        rootGrid.Children.Add(bodyHost);

        View = (Border)XamlReader.Load("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource LayerFillColorDefaultBrush}' BorderBrush='{ThemeResource DividerStrokeColorDefaultBrush}' BorderThickness='1,0,0,0'/>");
        View.Width = 460;
        View.Child = rootGrid;

        mdEditor.Text = "# 文档 / 代码阅读器\n\n- 点击对话中任意 **Markdown 或代码超链接**，直接在此阅读（Markdown 按富文本渲染，代码按传统带行号视图渲染）。\n- 勾选右上角 **「显示本轮改动」**，即可直观看到本轮对文件做的红绿 Diff 修改。";
        SetEditMode(false);
        SelectTab("md");
    }

    public static bool IsMarkdownFile(string pathOrName) {
        var clean = pathOrName.Split('#')[0];
        var ext = Path.GetExtension(clean);
        return !string.IsNullOrEmpty(ext) && MarkdownExts.Contains(ext);
    }

    public static bool CanReadInSidebar(string pathOrName) {
        var clean = pathOrName.Split('#')[0];
        var ext = Path.GetExtension(clean);
        return !string.IsNullOrEmpty(ext) && CodeTextExts.Contains(ext);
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

    private void SetShowChanges(bool enabled) {
        showChanges = enabled;
        var activeBg = new SolidColorBrush(Windows.UI.Color.FromArgb(40, 22, 163, 74));
        var clearBg = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        showChangesBtn.Background = enabled ? activeBg : clearBg;
        showChangesBtn.Content = enabled ? "✓ 显示改动" : "显示改动";
        if (!mdEditMode) RenderDocumentView();
    }

    private void SetEditMode(bool edit) {
        mdEditMode = edit;
        mdEditor.Visibility = edit ? Visibility.Visible : Visibility.Collapsed;
        mdPreviewScroll.Visibility = edit ? Visibility.Collapsed : Visibility.Visible;
        var activeBg = new SolidColorBrush(Windows.UI.Color.FromArgb(34, 59, 130, 246));
        var clearBg = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        mdEditToggle.Background = edit ? activeBg : clearBg;
        mdEditToggle.Content = edit ? "完成" : "编辑";
        if (!edit) RenderDocumentView();
    }

    private void RenderDocumentView() {
        mdPreviewHost.Children.Clear();

        var raw = mdEditor.Text ?? "";
        if (showChanges) {
            var (matchedChange, allChanges) = FindTurnChanges(currentRemotePath);
            if (matchedChange is not null) {
                // Directly replace the reading area with this file's green/red tinted diff — zero duplicate content below!
                var diffLines = matchedChange.Tools.SelectMany(t => TimelinePresentation.ComputeToolDiff(t).Lines).ToArray();
                var header = new Grid { ColumnSpacing = 8 };
                header.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                header.Children.Add(Ui.SectionLabel("本轮改动视图（绿增 / 红删）"));
                var badge = MainWindow.RenderDiffBadgePublic(matchedChange.Added, matchedChange.Removed);
                Grid.SetColumn(badge, 1);
                header.Children.Add(badge);
                mdPreviewHost.Children.Add(header);
                mdPreviewHost.Children.Add(diffLines.Length > 0
                    ? RenderFastDiffSurface(diffLines)
                    : Ui.Caption("（暂无行级差异详情）"));
                return;
            }
            // Current file wasn't edited this turn: show full file first, and put turn-wide +N/-M list below.
            if (!string.IsNullOrWhiteSpace(raw)) {
                mdPreviewHost.Children.Add(string.IsNullOrEmpty(currentRemotePath) || IsMarkdownFile(currentRemotePath)
                    ? window.RenderMarkdown(raw)
                    : RenderTraditionalCodeView(raw, highlightStartLine, highlightEndLine));
            }
            if (allChanges is { Length: > 0 }) {
                mdPreviewHost.Children.Add(BuildBottomChangesSummaryCard(allChanges));
            }
            return;
        }

        if (string.IsNullOrWhiteSpace(raw)) {
            mdPreviewHost.Children.Add(Ui.Caption("（内容为空，点击「编辑」开始输入）"));
            return;
        }

        if (string.IsNullOrEmpty(currentRemotePath) || IsMarkdownFile(currentRemotePath)) {
            mdPreviewHost.Children.Add(window.RenderMarkdown(raw));
        } else {
            mdPreviewHost.Children.Add(RenderTraditionalCodeView(raw, highlightStartLine, highlightEndLine));
        }
    }

    private (FileDiffStat? Matched, FileDiffStat[] All) FindTurnChanges(string? filterPath) {
        var latestAssistant = (work.Selected?.Messages ?? []).LastOrDefault(m => m.Role == "assistant");
        if (latestAssistant is null) return (null, []);
        var turn = TimelinePresentation.Build(latestAssistant, work.Selected?.Running == true);
        var settled = TimelinePresentation.SummarizeSettled(turn.Sections);
        if (settled.FileChanges.Length == 0) return (null, []);
        var matched = string.IsNullOrWhiteSpace(filterPath)
            ? null
            : settled.FileChanges.FirstOrDefault(fc => PathsMatch(fc.Path, filterPath));
        return (matched, settled.FileChanges);
    }

    private UIElement BuildBottomChangesSummaryCard(FileDiffStat[] changes) {
        var totalAdd = changes.Sum(c => c.Added);
        var totalRem = changes.Sum(c => c.Removed);
        var stack = new StackPanel { Spacing = 6 };
        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        head.Children.Add(Ui.SectionLabel($"本轮改动文件 ({changes.Length})"));
        var totalBadge = MainWindow.RenderDiffBadgePublic(totalAdd, totalRem);
        Grid.SetColumn(totalBadge, 1);
        head.Children.Add(totalBadge);
        stack.Children.Add(head);

        foreach (var fc in changes) {
            var capturedPath = fc.Path;
            var capturedName = fc.DisplayName;
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            var nameTb = Ui.Text(capturedName, 12);
            nameTb.TextWrapping = TextWrapping.NoWrap;
            nameTb.TextTrimming = TextTrimming.CharacterEllipsis;
            row.Children.Add(nameTb);
            var badge = MainWindow.RenderDiffBadgePublic(fc.Added, fc.Removed);
            Grid.SetColumn(badge, 1);
            row.Children.Add(badge);
            var btn = new Button {
                Content = row,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8, 5, 8, 5),
                CornerRadius = new CornerRadius(7),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(1)
            };
            btn.Click += (_, _) => window.RunNonBlocking(() => OpenRemoteFileAsync(capturedPath, capturedName, enableChangesOverlay: true));
            stack.Children.Add(btn);
        }
        return Ui.Surface(stack, "CardBackgroundFillColorDefaultBrush", new Thickness(10, 8, 10, 8), 10);
    }

    // Chunked contiguous-block diff: full-width green/red tinted row backgrounds (exact IDE diff look) with ~5-15 XAML nodes instead of hundreds!
    private UIElement RenderFastDiffSurface(DiffLine[] lines) {
        var greenBg = new SolidColorBrush(Windows.UI.Color.FromArgb(34, 16, 185, 129));
        var redBg = new SolidColorBrush(Windows.UI.Color.FromArgb(38, 239, 68, 68));
        var greenFg = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 34, 197, 94));
        var redFg = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 248, 113, 113));
        var mono = new FontFamily("Cascadia Code, Consolas, monospace");
        var stack = new StackPanel { Spacing = 0 };
        int cap = Math.Min(lines.Length, 400);
        int i = 0;
        while (i < cap) {
            var kind = lines[i].Kind;
            var sb = new System.Text.StringBuilder();
            while (i < cap && lines[i].Kind == kind) {
                var prefix = kind switch { '+' => "+  ", '-' => "-  ", _ => "   " };
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(prefix).Append(Ui.Sanitize(lines[i].Text));
                i++;
            }
            var tb = new TextBlock {
                Text = sb.ToString(),
                FontFamily = mono,
                FontSize = 12.5,
                LineHeight = 19,
                TextWrapping = TextWrapping.NoWrap,
                IsTextSelectionEnabled = true
            };
            if (kind == '+') tb.Foreground = greenFg;
            else if (kind == '-') tb.Foreground = redFg;
            else tb.Opacity = 0.68;

            var block = new Border {
                Padding = new Thickness(10, 3, 12, 3),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Child = tb
            };
            if (kind == '+') block.Background = greenBg;
            else if (kind == '-') block.Background = redBg;
            stack.Children.Add(block);
        }
        if (lines.Length > cap) {
            stack.Children.Add(new Border {
                Padding = new Thickness(10, 6, 10, 6),
                Child = Ui.Caption($"… 共 {lines.Length} 行改动，已折叠其余 {lines.Length - cap} 行以保持流畅")
            });
        }
        var scroller = new ScrollViewer {
            Content = stack,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Disabled
        };
        ForwardWheelToOuter(scroller);
        return Ui.Surface(scroller, "CardBackgroundFillColorDefaultBrush", new Thickness(0), 10);
    }

    private static bool PathsMatch(string a, string b) {
        var na = a.Replace('\\', '/').TrimEnd('/');
        var nb = b.Replace('\\', '/').TrimEnd('/');
        return na.Equals(nb, StringComparison.OrdinalIgnoreCase)
            || na.EndsWith("/" + nb, StringComparison.OrdinalIgnoreCase)
            || nb.EndsWith("/" + na, StringComparison.OrdinalIgnoreCase);
    }

    // Ultra-fast 2-element code viewer (1 TextBlock for line numbers + 1 RichTextBlock for code) so 1500+ lines never freeze UI!
    private UIElement RenderTraditionalCodeView(string content, int hlStart, int hlEnd) {
        var lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var mono = new FontFamily("Cascadia Code, Consolas, monospace");
        var hlFg = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 96, 165, 250));
        var palette = (
            Comment: new SolidColorBrush(Windows.UI.Color.FromArgb(255, 106, 153, 85)),
            Str: new SolidColorBrush(Windows.UI.Color.FromArgb(255, 206, 145, 120)),
            Kw: new SolidColorBrush(Windows.UI.Color.FromArgb(255, 86, 156, 214)),
            Type: new SolidColorBrush(Windows.UI.Color.FromArgb(255, 78, 201, 176)),
            Num: new SolidColorBrush(Windows.UI.Color.FromArgb(255, 181, 206, 168)),
            Key: new SolidColorBrush(Windows.UI.Color.FromArgb(255, 156, 220, 254))
        );
        int limit = Math.Min(lines.Length, 1200);
        int numDigits = Math.Max(3, limit.ToString().Length);

        var nums = new System.Text.StringBuilder(limit * (numDigits + 1));
        var rtb = new RichTextBlock {
            FontFamily = mono,
            FontSize = 12.5,
            LineHeight = 19,
            TextWrapping = TextWrapping.NoWrap,
            IsTextSelectionEnabled = true
        };
        var p = new Microsoft.UI.Xaml.Documents.Paragraph();
        var normalBuf = new System.Text.StringBuilder();

        void FlushNormal() {
            if (normalBuf.Length == 0) return;
            p.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = normalBuf.ToString() });
            normalBuf.Clear();
        }

        for (int i = 0; i < limit; i++) {
            int lineNo = i + 1;
            nums.Append(lineNo.ToString().PadLeft(numDigits));
            if (i + 1 < limit) nums.Append('\n');
            var safeLine = Ui.Sanitize(lines[i]);
            var suffix = i + 1 < limit ? "\n" : "";
            bool highlighted = hlStart > 0 && lineNo >= hlStart && lineNo <= Math.Max(hlStart, hlEnd);
            if (highlighted) {
                FlushNormal();
                p.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run {
                    Text = safeLine + suffix,
                    Foreground = hlFg,
                    FontWeight = new Windows.UI.Text.FontWeight(600)
                });
            } else if (safeLine.Length == 0) {
                normalBuf.Append(suffix);
            } else {
                AppendSyntaxHighlightedLine(safeLine, suffix, p, normalBuf, FlushNormal, palette);
            }
        }
        FlushNormal();
        if (lines.Length > limit) {
            p.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $"\n… 仅展示前 {limit} 行（共 {lines.Length} 行）" });
        }
        rtb.Blocks.Add(p);

        var numTb = new TextBlock {
            Text = nums.ToString(),
            FontFamily = mono,
            FontSize = 12.5,
            LineHeight = 19,
            Opacity = 0.42,
            IsTextSelectionEnabled = false,
            Margin = new Thickness(6, 0, 10, 0)
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(numTb);
        Grid.SetColumn(rtb, 1);
        grid.Children.Add(rtb);

        var scroller = new ScrollViewer {
            Content = grid,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Disabled
        };
        ForwardWheelToOuter(scroller);
        return Ui.Surface(scroller, "CardBackgroundFillColorDefaultBrush", new Thickness(4, 8, 8, 8), 10);
    }

    private static void AppendSyntaxHighlightedLine(
        string line,
        string suffix,
        Microsoft.UI.Xaml.Documents.Paragraph p,
        System.Text.StringBuilder normalBuf,
        Action flushNormal,
        (SolidColorBrush Comment, SolidColorBrush Str, SolidColorBrush Kw, SolidColorBrush Type, SolidColorBrush Num, SolidColorBrush Key) palette) {
        try {
            int pos = 0;
            foreach (Match m in CodeTokenRegex.Matches(line)) {
                if (m.Index > pos) normalBuf.Append(line, pos, m.Index - pos);
                SolidColorBrush? brush = null;
                if (m.Groups["comment"].Success) brush = palette.Comment;
                else if (m.Groups["jkey"].Success) brush = palette.Key;
                else if (m.Groups["str"].Success) brush = palette.Str;
                else if (m.Groups["kw"].Success) brush = palette.Kw;
                else if (m.Groups["type"].Success) brush = palette.Type;
                else if (m.Groups["num"].Success) brush = palette.Num;

                if (brush is not null) {
                    flushNormal();
                    p.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = m.Value, Foreground = brush });
                } else {
                    normalBuf.Append(m.Value);
                }
                pos = m.Index + m.Length;
            }
            if (pos < line.Length) normalBuf.Append(line, pos, line.Length - pos);
            normalBuf.Append(suffix);
        } catch (RegexMatchTimeoutException) {
            normalBuf.Append(line).Append(suffix);
        }
    }

    private void ForwardWheelToOuter(ScrollViewer inner) {
        inner.PointerWheelChanged += (_, e) => {
            var props = e.GetCurrentPoint(inner).Properties;
            if (props.IsHorizontalMouseWheel) return;
            var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            if (shift) return;
            var delta = props.MouseWheelDelta;
            if (delta == 0) return;
            var targetY = Math.Clamp(mdPreviewScroll.VerticalOffset - delta * 0.85, 0, mdPreviewScroll.ScrollableHeight);
            mdPreviewScroll.ChangeView(null, targetY, null, disableAnimation: true);
            e.Handled = true;
        };
    }

    public async Task OpenRemoteFileAsync(string remotePath, string? displayName = null, bool enableChangesOverlay = false) {
        highlightStartLine = highlightEndLine = 0;
        var anchorMatch = LineAnchorRegex.Match(remotePath);
        if (anchorMatch.Success) {
            int.TryParse(anchorMatch.Groups[1].Value, out highlightStartLine);
            highlightEndLine = anchorMatch.Groups[2].Success && int.TryParse(anchorMatch.Groups[2].Value, out var endVal) ? endVal : highlightStartLine;
        }
        var cleanPath = remotePath.Split('#')[0];
        if (!CanReadInSidebar(cleanPath)) {
            await window.SaveRemoteAsync(cleanPath, displayName ?? Path.GetFileName(cleanPath));
            return;
        }
        SelectTab("md");
        if (enableChangesOverlay && !showChanges) SetShowChanges(true);
        var name = !string.IsNullOrWhiteSpace(displayName) ? displayName : Path.GetFileName(cleanPath);
        currentRemotePath = cleanPath;
        currentDocName = string.IsNullOrWhiteSpace(name) ? "document.md" : name;
        mdTitle.Text = highlightStartLine > 0 ? $"{currentDocName} :L{highlightStartLine}" : currentDocName;
        ToolTipService.SetToolTip(mdTitle, cleanPath);
        mdPreviewHost.Children.Clear();
        mdPreviewHost.Children.Add(Ui.Caption("正在加载 " + currentDocName + " …"));
        SetEditMode(false);
        try {
            var text = await work.ReadRemoteTextAsync(cleanPath);
            mdEditor.Text = text;
            RenderDocumentView();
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

    private async Task SaveCurrentDocAsync() {
        if (!string.IsNullOrWhiteSpace(currentRemotePath) && !mdEditMode) {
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
            var art = await work.BrowseAsync("artifacts", "");
            var up = await work.BrowseAsync("uploads", "");
            remoteArtifacts = art.Entries.Where(e => !e.Directory).OrderByDescending(e => e.Modified).Take(20).ToArray();
            remoteUploads = up.Entries.Where(e => !e.Directory).OrderByDescending(e => e.Modified).Take(20).ToArray();
            window.DispatcherQueue.TryEnqueue(RenderArtifactsTab);
        } catch { }
    }

    public void RefreshFromWorkspace(bool force = false) {
        var sel = work.Selected;
        var key = $"{sel?.Id}:{sel?.Revision}:{sel?.Running}:{work.HybridOutputs.Length}:{work.HybridStatus}:{work.Notice}:{activeTab}:{showChanges}";
        if (!force && key == lastSyncKey) return;

        // Throttle inspector refreshes during live streaming (600ms) so SSE ticks never stutter or freeze the UI thread.
        var now = DateTimeOffset.UtcNow;
        if (!force && sel?.Running == true && (now - lastRefreshAt).TotalMilliseconds < 600) {
            if (!refreshScheduled) {
                refreshScheduled = true;
                _ = Task.Delay(620).ContinueWith(_ => window.DispatcherQueue.TryEnqueue(() => {
                    refreshScheduled = false;
                    RefreshFromWorkspace(force: true);
                }));
            }
            return;
        }
        lastSyncKey = key;
        lastRefreshAt = now;

        if (activeTab == "artifacts") RenderArtifactsTab();
        else if (activeTab == "notices") RenderNoticesTab();
        else if (activeTab == "todo") RenderTodoTab();
        else if (activeTab == "md" && !mdEditMode && showChanges) RenderDocumentView();
    }

    private void RenderArtifactsTab() {
        artifactsHost.Children.Clear();

        var topBar = Ui.Wrap(6, 6,
            Ui.ToolbarButton("刷新", Symbol.Refresh, "刷新产物与上传列表", () => window.RunNonBlocking(RefreshRemoteListingsAsync)),
            Ui.ToolbarButton("上传文件", Symbol.Upload, "上传本地文件到当前会话", () => window.RunNonBlocking(window.UploadAsync)),
            Ui.ToolbarButton("本机产物目录", Symbol.Folder, "打开 Windows Downloads\\AGY-Builds", () => {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "AGY-Builds");
                Directory.CreateDirectory(dir);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
            }));
        artifactsHost.Children.Add(topBar);

        // Group messages into chronological turns (user prompt + assistant reply) and show newest first!
        var messages = work.Selected?.Messages ?? [];
        var turns = new List<(int TurnNumber, ChatMessage? User, ChatMessage? Assistant)>();
        int turnIdx = 0;
        for (int i = 0; i < messages.Length; i++) {
            var m = messages[i];
            if (m.Role == "user") {
                turnIdx++;
                ChatMessage? reply = (i + 1 < messages.Length && messages[i + 1].Role == "assistant") ? messages[++i] : null;
                turns.Add((turnIdx, m, reply));
            } else if (m.Role == "assistant") {
                turnIdx++;
                turns.Add((turnIdx, null, m));
            }
        }

        artifactsHost.Children.Add(Ui.SectionLabel($"每轮输入、改动与产物时间轴（共 {turns.Count} 轮）"));
        if (turns.Count == 0) {
            artifactsHost.Children.Add(Ui.Caption("当前会话暂无轮次记录。"));
        } else {
            for (int t = turns.Count - 1; t >= 0; t--) {
                var (num, userMsg, aiMsg) = turns[t];
                artifactsHost.Children.Add(BuildTurnTimelineCard(num, userMsg, aiMsg, isLatest: t == turns.Count - 1));
            }
        }

        // Local Windows Hybrid Outputs
        if (work.HybridOutputs.Length > 0) {
            artifactsHost.Children.Add(Ui.SectionLabel($"Windows 本机产物 ({work.HybridOutputs.Length})"));
            foreach (var localPath in work.HybridOutputs) {
                var captured = localPath;
                var nameTb = Ui.Text(Path.GetFileName(captured), 12.5);
                nameTb.FontWeight = new Windows.UI.Text.FontWeight(600);
                nameTb.TextWrapping = TextWrapping.NoWrap;
                nameTb.TextTrimming = TextTrimming.CharacterEllipsis;
                var openBtn = Ui.ToolbarButton("定位", Symbol.Folder, "在资源管理器中选中此文件", () => {
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{captured}\"") { UseShellExecute = true }); } catch { }
                });
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                row.Children.Add(nameTb);
                Grid.SetColumn(openBtn, 1);
                row.Children.Add(openBtn);
                artifactsHost.Children.Add(Ui.Surface(row, "CardBackgroundFillColorDefaultBrush", new Thickness(10, 7, 10, 7), 9));
            }
        }
    }

    private UIElement BuildTurnTimelineCard(int turnNum, ChatMessage? userMsg, ChatMessage? aiMsg, bool isLatest) {
        var cardStack = new StackPanel { Spacing = 8 };

        // Header: Turn # + prompt snippet + (+N -M)
        var settled = aiMsg is not null
            ? TimelinePresentation.SummarizeSettled(TimelinePresentation.Build(aiMsg, isLatest && work.Selected?.Running == true).Sections)
            : null;
        var promptSnippet = FileRules.CleanText(userMsg?.Text);
        if (promptSnippet.Length > 48) promptSnippet = promptSnippet[..48] + "…";
        if (string.IsNullOrWhiteSpace(promptSnippet)) promptSnippet = "（附件/系统轮次）";

        var headerGrid = new Grid { ColumnSpacing = 8 };
        headerGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var titleTb = Ui.Text($"第 {turnNum} 轮 · {promptSnippet}", 12.5);
        titleTb.FontWeight = new Windows.UI.Text.FontWeight(600);
        titleTb.TextWrapping = TextWrapping.NoWrap;
        titleTb.TextTrimming = TextTrimming.CharacterEllipsis;
        headerGrid.Children.Add(titleTb);
        if (settled is { FileChanges.Length: > 0 }) {
            var diffBadge = MainWindow.RenderDiffBadgePublic(settled.TotalAdded, settled.TotalRemoved);
            Grid.SetColumn(diffBadge, 1);
            headerGrid.Children.Add(diffBadge);
        }
        cardStack.Children.Add(headerGrid);

        // 1. User uploads (with inline image thumbnail previews!)
        var userAtts = (userMsg?.Attachments ?? []).Where(a => !string.IsNullOrWhiteSpace(a.Path)).ToArray();
        if (userAtts.Length > 0) {
            cardStack.Children.Add(Ui.Caption($"输入上传 ({userAtts.Length})"));
            var upWrap = new WrapPanel { HorizontalSpacing = 6, VerticalSpacing = 6 };
            foreach (var att in userAtts) {
                upWrap.Children.Add(BuildCompactMediaOrFileTile(att.Name, att.Path!, att.Size));
            }
            cardStack.Children.Add(upWrap);
        }

        // 2. Edited files with +N -M (click opens code/MD in Tab 1 with "显示本轮改动" checked!)
        if (settled is { FileChanges.Length: > 0 }) {
            cardStack.Children.Add(Ui.Caption($"改动文件 ({settled.FileChanges.Length})"));
            foreach (var fc in settled.FileChanges) {
                var capturedPath = fc.Path;
                var capturedName = fc.DisplayName;
                var fRow = new Grid { ColumnSpacing = 8 };
                fRow.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                fRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                var nameTb = Ui.Text(capturedName, 12);
                nameTb.TextWrapping = TextWrapping.NoWrap;
                nameTb.TextTrimming = TextTrimming.CharacterEllipsis;
                fRow.Children.Add(nameTb);
                var badge = MainWindow.RenderDiffBadgePublic(fc.Added, fc.Removed);
                Grid.SetColumn(badge, 1);
                fRow.Children.Add(badge);
                var btn = new Button {
                    Content = fRow,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(8, 5, 8, 5),
                    CornerRadius = new CornerRadius(7),
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    BorderThickness = new Thickness(1)
                };
                ToolTipService.SetToolTip(btn, "点击阅读并显示本轮改动：" + capturedPath);
                btn.Click += (_, _) => window.RunNonBlocking(() => OpenRemoteFileAsync(capturedPath, capturedName, enableChangesOverlay: true));
                cardStack.Children.Add(btn);
            }
        }

        // 3. AI outputs / linked files & images
        var outputs = new List<(string Name, string Path, long Size)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (aiMsg is not null) {
            foreach (var att in aiMsg.Attachments ?? []) {
                if (!string.IsNullOrWhiteSpace(att.Path) && seen.Add(att.Path))
                    outputs.Add((att.Name, att.Path, att.Size));
            }
            var body = aiMsg.FinalText ?? aiMsg.Text ?? "";
            foreach (Match m in FileLinkRegex.Matches(body)) {
                var resolved = window.ResolveRemotePathPublic(m.Groups[2].Value);
                if (!string.IsNullOrWhiteSpace(resolved) && seen.Add(resolved))
                    outputs.Add((m.Groups[1].Value, resolved, 0));
            }
        }
        if (outputs.Count > 0) {
            cardStack.Children.Add(Ui.Caption($"产出与引用 ({outputs.Count})"));
            var outWrap = new WrapPanel { HorizontalSpacing = 6, VerticalSpacing = 6 };
            foreach (var o in outputs.Take(10)) {
                outWrap.Children.Add(BuildCompactMediaOrFileTile(o.Name, o.Path, o.Size));
            }
            cardStack.Children.Add(outWrap);
        }

        if (userAtts.Length == 0 && (settled?.FileChanges.Length ?? 0) == 0 && outputs.Count == 0) {
            cardStack.Children.Add(Ui.Caption("纯对话轮次，无文件上传或改动。"));
        }

        return Ui.Surface(cardStack, "CardBackgroundFillColorDefaultBrush", new Thickness(10, 8, 10, 8), 10);
    }

    private UIElement BuildCompactMediaOrFileTile(string name, string remotePath, long size) {
        if (MainWindow.IsImageFile(remotePath)) {
            var thumb = new Image { Stretch = Stretch.UniformToFill, Width = 54, Height = 40 };
            var placeholder = Ui.Glyph(Symbol.Pictures, 15);
            placeholder.Opacity = 0.55;
            var imgBox = new Border {
                Width = 54,
                Height = 40,
                CornerRadius = new CornerRadius(6),
                Child = new Grid { Children = { placeholder, thumb } }
            };
            _ = window.LoadImageThumbnailPublicAsync(remotePath, thumb, placeholder);

            var lbl = Ui.Caption(name);
            lbl.TextWrapping = TextWrapping.NoWrap;
            lbl.TextTrimming = TextTrimming.CharacterEllipsis;
            lbl.MaxWidth = 140;
            lbl.VerticalAlignment = VerticalAlignment.Center;

            var btn = new Button {
                Content = Ui.Inline(imgBox, lbl),
                Padding = new Thickness(5, 4, 8, 4),
                CornerRadius = new CornerRadius(8)
            };
            ToolTipService.SetToolTip(btn, "点击全屏预览图片：" + name);
            btn.Click += (_, _) => window.RunNonBlocking(() => window.PreviewImageAsync(remotePath, name));
            return btn;
        }

        var isReadable = CanReadInSidebar(remotePath);
        var btnFile = Ui.ToolbarButton(name, isReadable ? Symbol.Document : Symbol.Download,
            isReadable ? "在右侧阅读器中打开：" + remotePath : "下载文件：" + remotePath,
            () => window.RunNonBlocking(() => isReadable
                ? OpenRemoteFileAsync(remotePath, name)
                : window.SaveRemoteAsync(remotePath, name, size > 0 ? size : null)));
        return btnFile;
    }

    private void RenderNoticesTab() {
        noticesHost.Children.Clear();

        var docButtons = Ui.Wrap(6, 6,
            Ui.ToolbarButton("README.md", Symbol.Document, "打开当前工作区 README.md", () => OpenWorkspaceDoc("README.md")),
            Ui.ToolbarButton("AGENTS.md", Symbol.ProtectedDocument, "打开当前工作区 AGENTS.md 生产红线", () => OpenWorkspaceDoc("AGENTS.md")),
            Ui.ToolbarButton("TODO.md", Symbol.Bullets, "打开当前工作区 TODO.md", () => OpenWorkspaceDoc("TODO.md")));
        noticesHost.Children.Add(Ui.SectionLabel("项目说明与规范文档"));
        noticesHost.Children.Add(Ui.Surface(docButtons, "CardBackgroundFillColorDefaultBrush", new Thickness(10, 8, 10, 8), 10));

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
            todoHost.Children.Add(Ui.Caption("当 AGY 执行多步任务时，这里会自动实时同步每一步的完成情况。"));
        }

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
                    var stat = MainWindow.RenderDiffBadgePublic(fc.Added, fc.Removed);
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
                    ToolTipService.SetToolTip(btn, "点击打开代码并显示本轮改动：" + capturedPath);
                    btn.Click += (_, _) => window.RunNonBlocking(() => OpenRemoteFileAsync(capturedPath, capturedName, enableChangesOverlay: true));
                    todoHost.Children.Add(btn);
                }
            }
        }
    }

    private static List<(string Title, string Status)> ExtractLatestSteps(ChatMessage? msg) {
        var result = new List<(string Title, string Status)>();
        if (msg is null) return result;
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
