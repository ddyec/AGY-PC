using System.Text.Json;
using AGY.PC.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace AGY.PC.WinUI;

internal sealed class MainWindow : Window {
    private readonly Workspace work;
    private readonly Grid root = Ui.Root(), host = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly DesktopShell shell;
    private readonly Grid conversationBody = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock quickModelLabel = new() { TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock quickPresentationLabel = new() { TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly ScrollViewer approvalScroll = new() { MaxHeight = 180, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        referenceScroll = new() { MaxHeight = 128, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        queueScroll = new() { MaxHeight = 156, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Button quickModel = new() { MinHeight = 30, Height = 30, Padding = new Thickness(9, 3, 9, 3), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    private readonly Button quickPresentation = new() { MinHeight = 30, Height = 30, Padding = new Thickness(9, 3, 9, 3), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    private UIElement welcome = null!;
    private UIElement? activeImageOverlay;
    private string historySignature = "", effortFamily = "", dismissedNoticeKey = "";
    private ModelFamily[]? catalog;
    private readonly InfoBar notice = new() { IsClosable = true };
    private readonly TextBox composer = new() {
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        MinHeight = 52,
        MaxHeight = 180,
        FontSize = 14,
        Padding = new Thickness(2, 2, 2, 8),
        PlaceholderText = "输入消息，输入 @ 引用文件，或按 Ctrl+V 直接粘贴图片/截图…"
    };
    private readonly StackPanel messages = new() { Spacing = 22, HorizontalAlignment = HorizontalAlignment.Stretch },
        references = new() { Orientation = Orientation.Horizontal, Spacing = 6 },
        approvals = new() { Spacing = 8 },
        pending = new() { Spacing = 8 },
        queuePanel = new() { Spacing = 6 };
    private readonly ScrollViewer transcript = new() {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
    private readonly TextBlock heading = Ui.Title("新对话", 16), connection = Ui.Caption("尚未连接");
    private readonly ComboBox model = new() { Header = "模型", HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(8) },
        effort = new() { Header = "思考强度", HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(8) },
        permission = new() { Header = "审批策略", HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(8) },
        mode = new() { Header = "执行方式", HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(8) },
        theme = new() { Header = "界面主题", HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(8) },
        presentation = new() { Header = "输出展示方式", HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(8) },
        sendShortcut = new() { Header = "发送快捷键", HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(8) };
    private readonly TextBox customWorkspaceBox = new() { Header = "服务器工作区目录路径", PlaceholderText = "/home/ubuntu/project", CornerRadius = new CornerRadius(8) };
    private readonly TextBox address = new() { Header = "服务器地址", Text = "https://agy.yectech.uk", PlaceholderText = "https://你的服务器", CornerRadius = new CornerRadius(8) };
    private readonly PasswordBox token = new() { Header = "连接密钥", PasswordRevealMode = PasswordRevealMode.Peek, CornerRadius = new CornerRadius(8) };
    private readonly ProgressRing progress = new() { IsActive = false, Width = 20, Height = 20 };
    private readonly ListView history = new() { IsItemClickEnabled = true, SelectionMode = ListViewSelectionMode.Single, MaxHeight = 440 };
    private readonly TextBox historySearch = new() { PlaceholderText = "搜索历史对话…" };
    private readonly Button send, queueBtn, steerBtn, btwBtn, stop, save, latest;
    private readonly FileBrowser files;
    private readonly BuildPane builds;
    private readonly InspectorPane inspector;
    private readonly StackPanel customSkillsHost = new() { Spacing = 8 }, workspaceSkillsHost = new() { Spacing = 8 };
    private AgySkillItem[] discoveredSkills = [];
    private readonly bool uiCheck;
    private bool busy, rendering, following = true, mentionOpen, loadingSession, pendingMessageRender, imeComposing;
    private bool? lastStackedSuggestions;
    private int sessionLoadEpoch, renderEnqueued, scrollEpoch;
    private DateTimeOffset lastMessageRenderAt;
    private Session[] currentHistoryItems = [];
    private string signature = "", session = "", appliedTheme = "", renderedSessionId = "", renderedPresentation = "";
    private readonly List<(string Fingerprint, UIElement Element)> renderedMessageCache = [];
    private static readonly System.Text.RegularExpressions.Regex MarkdownLinkRegex = new(@"!?\[([^\]\n]{1,1024})\]\(([^\)\n]{1,8192})\)", System.Text.RegularExpressions.RegexOptions.Compiled, TimeSpan.FromMilliseconds(250));
    private static readonly System.Text.RegularExpressions.Regex MarkdownInlineTokenRegex = new(@"(?<link>!?\[(?<label>[^\]\n]{1,1024})\]\((?<url>[^\)\n]{1,8192})\))|(?<code>`[^`\n]+`)|(?<bold>\*\*[^*\n]+\*\*)|(?<strike>~~[^~\n]+~~)|(?<italic>\*[^*\n]+\*)|(?<bareurl>https?://[^\s<>\)\]]+)", System.Text.RegularExpressions.RegexOptions.Compiled, TimeSpan.FromMilliseconds(250));
    private static readonly System.Text.RegularExpressions.Regex MarkdownListLineRegex = new(@"^(\s*)([-*+]|\d+\.)\s+(.*)$", System.Text.RegularExpressions.RegexOptions.Compiled, TimeSpan.FromMilliseconds(250));
    private static readonly System.Text.RegularExpressions.Regex MarkdownListPrefixRegex = new(@"^(\s*)([-*+]|\d+\.)\s+", System.Text.RegularExpressions.RegexOptions.Compiled, TimeSpan.FromMilliseconds(250));
    private static readonly System.Text.RegularExpressions.Regex MarkdownHrRegex = new(@"^\s*([-*_])\s*\1\s*\1[\s\1]*$", System.Text.RegularExpressions.RegexOptions.Compiled, TimeSpan.FromMilliseconds(250));
    private int activeBackgroundOps;
    private readonly UIElement login, chat, skillsPage, settings;

    public MainWindow(Workspace work, bool uiCheck) {
        StartupLog.Mark("window.constructor.enter");
        this.work = work;
        this.uiCheck = uiCheck;
        Title = "AGY - PC";
        try {
            var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary)?.WorkArea;
            if (area is { Width: > 0, Height: > 0 } w) {
                var targetW = Math.Clamp((int)(w.Width * 0.86), 1440, 2240);
                var targetH = Math.Clamp((int)(w.Height * 0.86), 900, 1360);
                var posX = w.X + Math.Max(0, (w.Width - targetW) / 2);
                var posY = w.Y + Math.Max(0, (w.Height - targetH) / 2);
                AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(posX, posY, targetW, targetH));
            } else {
                AppWindow.Resize(new Windows.Graphics.SizeInt32(1680, 980));
            }
        } catch {
            AppWindow.Resize(new Windows.Graphics.SizeInt32(1680, 980));
        }
        try { AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AGY.ico")); } catch (Exception e) { StartupLog.Error("window.icon.optional", e); }
        try { if (Microsoft.UI.Composition.SystemBackdrops.MicaController.IsSupported()) SystemBackdrop = new MicaBackdrop(); } catch (Exception e) { StartupLog.Error("window.mica.optional", e); }

        Ui.CleanEditableBox(composer);
        Content = root;
        root.ActualThemeChanged += (_, _) => { SyncTitleBar(); DispatcherQueue.TryEnqueue(SyncTitleBar); };
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        notice.Margin = new Thickness(16, 8, 16, 0);
        notice.Closed += (_, _) => dismissedNoticeKey = CurrentNoticeKey();
        root.Children.Add(notice);
        Grid.SetRow(host, 1);
        root.Children.Add(host);

        login = MakeLogin();
        host.Children.Add(login);

        send = Ui.Button("发送", () => Run(async () => { FlushDraft(); following = true; await work.SendAsync(); }), true);
        send.Content = Ui.FluentGlyph("\uE74A", 13.5);
        send.Width = 32;
        send.Height = 32;
        send.MinWidth = 32;
        send.MinHeight = 32;
        send.Padding = new Thickness(0);
        send.CornerRadius = new CornerRadius(16);

        queueBtn = Ui.ToolbarButton("排队", Symbol.Clock, "当前回复完成后自动按顺序发送", () => Run(async () => {
            FlushDraft();
            following = true;
            await work.EnqueueAsync();
        }));
        queueBtn.Height = 30;
        queueBtn.MinHeight = 30;
        queueBtn.BorderThickness = new Thickness(0);
        queueBtn.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

        steerBtn = Ui.Action("引导", Symbol.Forward, () => Run(async () => {
            FlushDraft();
            following = true;
            await work.SteerNowAsync();
        }), true);
        steerBtn.MinHeight = 30;
        steerBtn.Height = 30;
        steerBtn.Padding = new Thickness(11, 3, 11, 3);
        steerBtn.CornerRadius = new CornerRadius(15);
        ToolTipService.SetToolTip(steerBtn, "立即按新输入的方向引导当前对话（Ctrl+Shift+Enter）");

        stop = Ui.ToolbarButton("停止", Symbol.Stop, "停止当前生成", () => RunNonBlocking(work.StopAsync));
        stop.Height = 30;
        stop.MinHeight = 30;
        stop.BorderThickness = new Thickness(0);
        stop.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

        var btwIcon = Ui.FluentGlyph("\uE8BD", 11.5);
        btwIcon.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 59, 130, 246));
        var btwLabel = Ui.Text("顺便问一句", 12);
        btwLabel.FontWeight = new Windows.UI.Text.FontWeight(500);
        btwLabel.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 59, 130, 246));
        var btwContent = Ui.Inline(btwIcon, btwLabel);
        btwContent.Spacing = 5;
        btwBtn = new Button {
            Content = btwContent,
            Height = 26,
            MinHeight = 26,
            Padding = new Thickness(11, 2, 11, 2),
            CornerRadius = new CornerRadius(13),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(24, 59, 130, 246))
        };
        btwBtn.Click += (_, _) => Run(async () => {
            FlushDraft(persistImmediately: true);
            await work.BtwAsync();
        });
        btwBtn.Visibility = Visibility.Collapsed;
        ToolTipService.SetToolTip(btwBtn, "不中断当前任务，顺便询问进度或插话提问（输入框为空时一键催报进度）");

        save = Ui.Action("保存配置", Symbol.Accept, () => Run(SaveSettingsAsync), true);
        latest = Ui.Button("↓ 回到最新消息", () => ScrollToBottom(false), true);
        latest.HorizontalAlignment = HorizontalAlignment.Center;
        latest.VerticalAlignment = VerticalAlignment.Bottom;
        latest.Margin = new Thickness(0, 0, 0, 14);
        latest.Padding = new Thickness(16, 6, 16, 6);
        latest.CornerRadius = new CornerRadius(18);
        latest.Visibility = Visibility.Collapsed;

        ConfigureQuickModelButton();
        ConfigureQuickPresentationButton();

        shell = new DesktopShell(
            history,
            historySearch,
            connection,
            heading,
            () => { work.NewConversation(); ChatPage(); Render(); },
            () => Run(ChooseWorkspaceAsync),
            () => Run(work.ReloadAsync),
            () => Run(NetworkSettingsAsync));
        host.Children.Add(shell.View);

        chat = MakeChat();
        skillsPage = MakeSkillsPage();
        settings = MakeSettings();
        files = new FileBrowser(this, work, false, false);
        builds = new BuildPane(this, work);
        inspector = new InspectorPane(this, work, () => shell.IsInspectorOpen = false);
        shell.RightPaneHost.Children.Add(inspector.View);
        shell.InspectorToggled += open => { if (open) inspector.RefreshFromWorkspace(force: true); };
        shell.Pages.Children.Add(chat);
        shell.Pages.Children.Add(files.View);
        shell.Pages.Children.Add(skillsPage);
        shell.Pages.Children.Add(builds.View);
        shell.Pages.Children.Add(settings);
        shell.Navigated += ShowPage;
        shell.Navigate("chat");

        root.SizeChanged += (_, _) => shell.Resize(root.ActualWidth);
        root.KeyDown += (_, e) => {
            if (e.Key == VirtualKey.Escape && activeImageOverlay is not null) {
                e.Handled = true;
                CloseImageOverlay();
                return;
            }
            if (e.Key == VirtualKey.N && Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down) && work.Connected && work.Pending is null) {
                e.Handled = true;
                work.NewConversation();
                ChatPage();
                Render();
            }
        };

        composer.TextChanged += (_, _) => {
            if (rendering || !work.Connected) return;
            try {
                FlushDraft(persistImmediately: false);
                UpdateSendState();
                if (composer.Text.EndsWith('@') && !mentionOpen) Run(MentionAsync);
            } catch (Exception e) { Error(e); }
        };
        composer.Paste += (_, e) => {
            if (TryHandleClipboardAttachmentPaste()) {
                e.Handled = true;
            }
        };
        ConfigureComposerContextMenu();
        composer.TextCompositionStarted += (_, e) => imeComposing = e.Length > 0;
        composer.TextCompositionChanged += (_, e) => imeComposing = e.Length > 0;
        composer.TextCompositionEnded += (_, _) => imeComposing = false;
        composer.LostFocus += (_, _) => imeComposing = false;
        composer.PreviewKeyDown += (_, e) => {
            if (e.Key == VirtualKey.V) {
                var ctrlDown = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
                var shiftDown = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
                if (ctrlDown && !shiftDown && TryHandleClipboardAttachmentPaste()) {
                    e.Handled = true;
                    return;
                }
            }
            if (e.Key == VirtualKey.Enter && e.OriginalKey != (VirtualKey)229) {
                var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
                var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
                var alt = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
                if (ComposerShortcuts.ShouldSuppressEditorNewline(work.SendShortcut, ctrl, shift, alt, imeComposing)) {
                    e.Handled = true;
                }
                UpdateSendState();
                var action = ComposerShortcuts.ResolveEnterAction(
                    work.SendShortcut,
                    ctrl,
                    shift,
                    alt,
                    imeComposing,
                    e.KeyStatus.WasKeyDown,
                    work.Selected?.Running == true,
                    send.IsEnabled,
                    queueBtn.IsEnabled,
                    steerBtn.IsEnabled);
                switch (action) {
                    case ComposerKeyAction.Send:
                        Run(async () => { FlushDraft(); following = true; await work.SendAsync(); });
                        break;
                    case ComposerKeyAction.Enqueue:
                        Run(async () => {
                            FlushDraft(persistImmediately: true);
                            following = true;
                            if (work.Draft.Text.TrimStart().StartsWith("/btw", StringComparison.OrdinalIgnoreCase) && work.Status?.Capabilities.Steering == true)
                                await work.BtwAsync();
                            else
                                await work.EnqueueAsync();
                        });
                        break;
                    case ComposerKeyAction.Steer:
                        Run(async () => { FlushDraft(); following = true; await work.SteerNowAsync(); });
                        break;
                }
            }
        };
        composer.AllowDrop = true;
        composer.DragOver += (_, e) => e.AcceptedOperation = e.DataView.Contains(StandardDataFormats.StorageItems) ? DataPackageOperation.Copy : DataPackageOperation.None;
        composer.Drop += (_, e) => Run(async () => {
            var items = await e.DataView.GetStorageItemsAsync();
            if (items.Count > 8) throw new InvalidOperationException("每批最多 8 个文件。");
            foreach (var item in items) {
                if (item is not StorageFile file) throw new InvalidOperationException("本地文件夹请先压缩；服务器目录可直接 @ 引用。");
                await work.UploadAsync(file.Path, true);
            }
        });

        transcript.ViewChanged += (_, _) => {
            if (rendering || loadingSession) return;
            following = transcript.ScrollableHeight - transcript.VerticalOffset < 64;
            latest.Visibility = following ? Visibility.Collapsed : Visibility.Visible;
        };
        model.SelectionChanged += (_, _) => {
            if (rendering) return;
            Efforts(work.Settings.Effort);
            AutoSaveSettings();
        };
        effort.SelectionChanged += (_, _) => { if (!rendering) AutoSaveSettings(); };
        permission.SelectionChanged += (_, _) => { if (!rendering) AutoSaveSettings(); };
        mode.SelectionChanged += (_, _) => { if (!rendering) AutoSaveSettings(); };

        var historyMenu = new MenuFlyout();
        var refreshItem = new MenuFlyoutItem { Text = "重新从服务器读取此会话" };
        refreshItem.Click += (_, _) => {
            if (history.SelectedItem is Session s) SelectSessionAsync(s.Id, forceRefresh: true);
        };
        var rename = new MenuFlyoutItem { Text = "重命名" };
        rename.Click += (_, _) => Run(RenameAsync);
        var delete = new MenuFlyoutItem { Text = "删除会话历史" };
        delete.Click += (_, _) => Run(DeleteAsync);
        historyMenu.Items.Add(refreshItem);
        historyMenu.Items.Add(rename);
        historyMenu.Items.Add(delete);
        history.ContextFlyout = historyMenu;

        historySearch.TextChanged += (_, _) => History();
        history.SelectionChanged += (_, _) => {
            if (!rendering && history.SelectedItem is Session s && s.Id != work.Selected?.Id)
                SelectSessionAsync(s.Id);
        };
        history.ItemClick += (_, e) => {
            if (e.ClickedItem is Session selected) {
                if (selected.Id != work.Selected?.Id) SelectSessionAsync(selected.Id);
                else ChatPage();
            }
        };
        theme.SelectionChanged += (_, _) => {
            if (rendering) return;
            try { work.SetTheme((theme.SelectedItem as Choice)?.Id ?? "Default"); ApplyTheme(); } catch (Exception e) { Error(e); }
        };
        presentation.SelectionChanged += (_, _) => {
            if (rendering) return;
            try {
                var chosen = (presentation.SelectedItem as Choice)?.Id ?? (presentation.SelectedItem as string) ?? "原版";
                work.SetPresentation(chosen);
                signature = "";
                Render();
            } catch (Exception e) { Error(e); }
        };
        sendShortcut.SelectionChanged += (_, _) => {
            if (rendering) return;
            try {
                work.SetSendShortcut((sendShortcut.SelectedItem as Choice)?.Id ?? "enter");
                UpdateSendState();
            } catch (Exception e) { Error(e); }
        };

        work.Changed += () => {
            if (Interlocked.Exchange(ref renderEnqueued, 1) != 0) return;
            DispatcherQueue.TryEnqueue(() => {
                Interlocked.Exchange(ref renderEnqueued, 0);
                Render();
            });
        };
        work.LocalUacConfirmHandler = (job, risks) => {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            DispatcherQueue.TryEnqueue(async () => {
                try {
                    var body = Ui.Stack(
                        Ui.Text("检测到 AI 正在请求在 Windows 本机执行高危/系统级命令：", 13.5),
                        Ui.Caption("风险类型：" + string.Join(" · ", risks)),
                        Ui.Text("模型理由：" + (string.IsNullOrWhiteSpace(job.UacReason) ? "（未提供理由）" : job.UacReason), 13),
                        new TextBox {
                            Text = job.Command,
                            IsReadOnly = true,
                            TextWrapping = TextWrapping.Wrap,
                            FontFamily = new FontFamily("Cascadia Code, Consolas, monospace"),
                            MaxHeight = 140
                        });
                    var res = await DialogAsync("Windows UAC 安全拦截确认", body, "批准执行（仅此一次）");
                    tcs.TrySetResult(res == ContentDialogResult.Primary);
                } catch {
                    tcs.TrySetResult(false);
                }
            });
            return tcs.Task;
        };
        root.Loaded += (_, _) => {
            SyncTitleBar();
            if (uiCheck) { _ = CaptureThemesAsync(); return; }
            if (work.SavedConnection is { } saved) {
                RunNonBlocking(async () => {
                    for (int attempt = 0; attempt < 12 && !work.Connected; attempt++) {
                        try {
                            await work.ConnectAsync(saved);
                            return;
                        } catch (Exception ex) {
                            if (attempt == 11) { Error(ex); return; }
                            await Task.Delay(TimeSpan.FromSeconds(Math.Min(15, 3 + attempt * 2)));
                        }
                    }
                });
            }
        };
        Closed += (_, _) => { FlushDraft(persistImmediately: true); builds.Cancel(); work.Dispose(); };
        Render();
        StartupLog.Mark("window.constructor.ready");
    }

    internal sealed record Choice(string Id, string Name) { public override string ToString() => Name; }

    private void ConfigureQuickModelButton() {
        var chevron = Ui.FluentGlyph("\uE70E", 10);
        chevron.Opacity = 0.75;
        var contentRow = Ui.Inline(quickModelLabel, chevron);
        contentRow.Spacing = 6;
        quickModel.Content = contentRow;
        ToolTipService.SetToolTip(quickModel, "选择模型与思考强度");

        var flyoutModels = new ComboBox {
            Header = "模型",
            DisplayMemberPath = "Name",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinWidth = 240,
            CornerRadius = new CornerRadius(8)
        };
        var flyoutEfforts = new ComboBox {
            Header = "思考强度",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinWidth = 240,
            CornerRadius = new CornerRadius(8)
        };
        var syncingFlyout = false;

        void PopulateFlyoutEfforts(string preferredEffort) {
            if (flyoutModels.SelectedItem is not ModelFamily fam) return;
            var items = fam.Efforts.Select(e => new Choice(e, FileRules.EffortLabel(e))).ToArray();
            flyoutEfforts.ItemsSource = items;
            flyoutEfforts.SelectedItem = items.FirstOrDefault(x => x.Id == preferredEffort)
                ?? items.FirstOrDefault(x => x.Id == fam.DefaultEffort)
                ?? items.FirstOrDefault();
        }

        async void ApplyFlyoutSelection() {
            if (syncingFlyout || !work.Connected || work.Pending is not null) return;
            if (flyoutModels.SelectedItem is not ModelFamily fam || flyoutEfforts.SelectedItem is not Choice eff) return;
            try {
                var next = work.Settings with { Model = fam.Id, Effort = eff.Id };
                if (next == work.Settings) return;
                await work.ConfigureAsync(next);
                Render();
            } catch (Exception err) {
                Error(err);
            }
        }

        flyoutModels.SelectionChanged += (_, _) => {
            if (syncingFlyout) return;
            syncingFlyout = true;
            PopulateFlyoutEfforts(work.Settings.Effort);
            syncingFlyout = false;
            ApplyFlyoutSelection();
        };
        flyoutEfforts.SelectionChanged += (_, _) => {
            if (!syncingFlyout) ApplyFlyoutSelection();
        };

        var flyoutPanel = Ui.Stack(flyoutModels, flyoutEfforts);
        flyoutPanel.Spacing = 12;
        flyoutPanel.MinWidth = 250;

        var flyout = new Flyout {
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.TopEdgeAlignedLeft,
            Content = flyoutPanel
        };
        flyout.Opening += (_, _) => {
            syncingFlyout = true;
            flyoutModels.ItemsSource = work.Families;
            flyoutModels.SelectedItem = work.Families.FirstOrDefault(f => f.Id == work.Settings.Model) ?? work.Families.FirstOrDefault();
            PopulateFlyoutEfforts(work.Settings.Effort);
            syncingFlyout = false;
        };
        quickModel.Flyout = flyout;
    }

    private void ConfigureComposerContextMenu() {
        var menu = new MenuFlyout();
        var cutItem = new MenuFlyoutItem { Text = "剪切", Icon = new SymbolIcon(Symbol.Cut) };
        cutItem.Click += (_, _) => {
            if (composer.SelectionLength <= 0) return;
            Copy(composer.SelectedText);
            var start = composer.SelectionStart;
            composer.Text = composer.Text.Remove(start, composer.SelectionLength);
            composer.SelectionStart = start;
            composer.SelectionLength = 0;
        };
        var copyItem = new MenuFlyoutItem { Text = "复制", Icon = new SymbolIcon(Symbol.Copy) };
        copyItem.Click += (_, _) => {
            if (composer.SelectionLength > 0) Copy(composer.SelectedText);
        };
        var pasteItem = new MenuFlyoutItem { Text = "粘贴", Icon = new SymbolIcon(Symbol.Paste) };
        pasteItem.Click += (_, _) => {
            if (TryHandleClipboardAttachmentPaste()) return;
            Run(async () => {
                var content = Clipboard.GetContent();
                if (!content.Contains(StandardDataFormats.Text)) return;
                var pasted = await content.GetTextAsync();
                if (string.IsNullOrEmpty(pasted)) return;
                var start = composer.SelectionStart;
                var len = composer.SelectionLength;
                var current = composer.Text ?? "";
                if (start < 0 || start > current.Length) start = current.Length;
                if (len < 0 || start + len > current.Length) len = 0;
                composer.Text = current.Remove(start, len).Insert(start, pasted);
                composer.SelectionStart = start + pasted.Length;
                composer.SelectionLength = 0;
                FlushDraft(persistImmediately: false);
                UpdateSendState();
            });
        };
        var selectAllItem = new MenuFlyoutItem { Text = "全选", Icon = new SymbolIcon(Symbol.SelectAll) };
        selectAllItem.Click += (_, _) => composer.SelectAll();
        var mentionItem = new MenuFlyoutItem { Text = "@ 引用工作区文件", Icon = new SymbolIcon(Symbol.Folder) };
        mentionItem.Click += (_, _) => Run(MentionAsync);
        var clearItem = new MenuFlyoutItem { Text = "清空输入", Icon = new SymbolIcon(Symbol.Delete) };
        clearItem.Click += (_, _) => {
            composer.Text = "";
            FlushDraft(persistImmediately: false);
            UpdateSendState();
        };

        menu.Items.Add(cutItem);
        menu.Items.Add(copyItem);
        menu.Items.Add(pasteItem);
        menu.Items.Add(selectAllItem);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(mentionItem);
        menu.Items.Add(clearItem);

        menu.Opening += (_, _) => {
            var hasSel = composer.SelectionLength > 0;
            var hasText = !string.IsNullOrEmpty(composer.Text);
            cutItem.IsEnabled = !composer.IsReadOnly && hasSel;
            copyItem.IsEnabled = hasSel;
            pasteItem.IsEnabled = !composer.IsReadOnly;
            selectAllItem.IsEnabled = hasText;
            clearItem.IsEnabled = !composer.IsReadOnly && hasText;
            mentionItem.IsEnabled = work.Connected && !busy && work.Pending is null;
        };

        composer.ContextFlyout = menu;
    }

    private void ConfigureQuickPresentationButton() {
        var icon = Ui.FluentGlyph("\uE8FD", 12.5);
        icon.Opacity = 0.8;
        var chevron = Ui.FluentGlyph("\uE70E", 10);
        chevron.Opacity = 0.72;
        var contentRow = Ui.Inline(icon, quickPresentationLabel, chevron);
        contentRow.Spacing = 5;
        quickPresentation.Content = contentRow;
        ToolTipService.SetToolTip(quickPresentation, "切换思考与执行展示模式");

        var menu = new MenuFlyout {
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.TopEdgeAlignedLeft
        };
        void AddModeItem(string id, string label) {
            var item = new ToggleMenuFlyoutItem { Text = label, Tag = id };
            item.Click += (_, _) => {
                if (rendering || work.Presentation == id) return;
                try {
                    work.SetPresentation(id);
                    signature = "";
                    Render();
                } catch (Exception err) {
                    Error(err);
                }
            };
            menu.Items.Add(item);
        }
        AddModeItem("步骤摘要", "思考与执行（按时间线交错展示）");
        AddModeItem("结论优先", "结论优先（顶部展示结论）");
        AddModeItem("原版", "原版（完整展开全部步骤）");
        menu.Opening += (_, _) => {
            var current = work.Presentation == "思考与执行" ? "步骤摘要" : work.Presentation;
            foreach (var entry in menu.Items.OfType<ToggleMenuFlyoutItem>()) {
                entry.IsChecked = string.Equals(entry.Tag as string, current, StringComparison.Ordinal);
            }
        };
        quickPresentation.Flyout = menu;
    }

    private UIElement MakeLogin() {
        var title = Ui.Title("连接 AGY 工作区", 24);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        title.TextAlignment = TextAlignment.Center;

        var subtitle = Ui.Caption("连接现有 AGY 服务器，与你的 iPhone 共用会话、项目和文件。");
        subtitle.HorizontalAlignment = HorizontalAlignment.Center;
        subtitle.TextAlignment = TextAlignment.Center;

        var header = Ui.Stack(Ui.BrandBadge(64, 38), title, subtitle);
        header.Spacing = 10;
        header.Margin = new Thickness(0, 0, 0, 6);

        if (work.SavedConnection is { } credentials) {
            address.Text = credentials.Address;
            token.Password = credentials.Token;
        }

        var connect = Ui.Button("连接 AGY", () => Run(() => work.ConnectAsync(Credentials.Validate(address.Text, token.Password))), true);
        connect.HorizontalAlignment = HorizontalAlignment.Stretch;
        connect.MinHeight = 38;
        connect.CornerRadius = new CornerRadius(10);

        var netBtn = Ui.Action("网络设置 · DoH", Symbol.World, () => Run(NetworkSettingsAsync));
        netBtn.HorizontalAlignment = HorizontalAlignment.Stretch;

        var statusRow = Ui.Inline(netBtn, progress);
        statusRow.HorizontalAlignment = HorizontalAlignment.Center;

        var note = Ui.Caption("连接密钥保存在当前 Windows 用户的加密存储中。Google 账号由服务器统一管理。");
        note.HorizontalAlignment = HorizontalAlignment.Center;
        note.TextAlignment = TextAlignment.Center;
        note.FontSize = 11.5;

        var form = Ui.Stack(header, address, token, connect, statusRow, note);
        form.Spacing = 14;

        var card = Ui.Card(form, 32, 18);
        card.MaxWidth = 440;
        card.HorizontalAlignment = HorizontalAlignment.Center;
        card.VerticalAlignment = VerticalAlignment.Center;

        return new ScrollViewer {
            Content = card,
            Padding = new Thickness(24, 32, 24, 32),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
    }

    private UIElement MakeChat() {
        var page = new Grid { RowSpacing = 12, HorizontalAlignment = HorizontalAlignment.Stretch };
        page.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        page.RowDefinitions.Add(new() { Height = GridLength.Auto });

        transcript.Content = messages;
        transcript.Padding = new Thickness(0, 8, 8, 16);
        conversationBody.Children.Add(transcript);

        // Centered Hero Empty State
        var heroTitle = Ui.Title("今天，一起完成什么？", 26);
        heroTitle.HorizontalAlignment = HorizontalAlignment.Center;
        heroTitle.TextAlignment = TextAlignment.Center;

        var heroSubtitle = Ui.Caption("关联当前项目上下文，分析代码架构、上传参考资料或浏览工作区文件。");
        heroSubtitle.FontSize = 13;
        heroSubtitle.HorizontalAlignment = HorizontalAlignment.Center;
        heroSubtitle.TextAlignment = TextAlignment.Center;

        var heroHeader = Ui.Stack(Ui.BrandBadge(60, 34), heroTitle, heroSubtitle);
        heroHeader.Spacing = 10;
        heroHeader.HorizontalAlignment = HorizontalAlignment.Center;

        var card1 = Ui.StarterCard(Symbol.Document, "梳理项目结构", "阅读当前目录层级与主要程序入口", () => {
            work.UpdateDraft("请阅读当前项目，说明它的结构和主要入口。");
            composer.Text = work.Draft.Text;
            composer.Focus(FocusState.Programmatic);
        });
        var card2 = Ui.StarterCard(Symbol.Attach, "上传参考资料", "添加文档、截图或待处理的附件", () => Run(UploadAsync));
        var card3 = Ui.StarterCard(Symbol.Folder, "浏览项目文件", "查看远程工作区文件或 @ 整个文件夹", () => shell.Navigate("files"));
        var cards = new[] { card1, card2, card3 };

        var suggestionsGrid = new Grid { ColumnSpacing = 12, RowSpacing = 10, HorizontalAlignment = HorizontalAlignment.Stretch, MaxWidth = 680 };
        void LayoutSuggestions(double width) {
            var stackVertically = width > 0 && width < 560;
            if (lastStackedSuggestions == stackVertically) return;
            lastStackedSuggestions = stackVertically;
            suggestionsGrid.ColumnDefinitions.Clear();
            suggestionsGrid.RowDefinitions.Clear();
            if (stackVertically) {
                suggestionsGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                for (var i = 0; i < cards.Length; i++) {
                    suggestionsGrid.RowDefinitions.Add(new() { Height = GridLength.Auto });
                    Grid.SetRow(cards[i], i);
                    Grid.SetColumn(cards[i], 0);
                }
            } else {
                suggestionsGrid.RowDefinitions.Add(new() { Height = GridLength.Auto });
                for (var i = 0; i < cards.Length; i++) {
                    suggestionsGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                    Grid.SetRow(cards[i], 0);
                    Grid.SetColumn(cards[i], i);
                }
            }
        }
        foreach (var c in cards) suggestionsGrid.Children.Add(c);
        LayoutSuggestions(680);

        var greeting = Ui.Stack(heroHeader, suggestionsGrid);
        greeting.Spacing = 24;
        greeting.MaxWidth = 680;
        greeting.HorizontalAlignment = HorizontalAlignment.Stretch;
        greeting.VerticalAlignment = VerticalAlignment.Center;
        greeting.Margin = new Thickness(12, 20, 12, 20);

        var emptyFrame = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        emptyFrame.Children.Add(greeting);
        conversationBody.SizeChanged += (_, _) => {
            var nextMinH = Math.Max(280, conversationBody.ActualHeight - 16);
            if (Math.Abs(emptyFrame.MinHeight - nextMinH) >= 1) emptyFrame.MinHeight = nextMinH;
            LayoutSuggestions(conversationBody.ActualWidth);
            if (conversationBody.ActualWidth > 32) {
                var targetW = Math.Min(980, Math.Max(280, conversationBody.ActualWidth - 24));
                if (double.IsNaN(messages.Width) || Math.Abs(messages.Width - targetW) >= 1) {
                    messages.Width = targetW;
                    messages.MaxWidth = targetW;
                    messages.HorizontalAlignment = HorizontalAlignment.Center;
                }
            }
            var nextModelMaxW = Math.Max(120, Math.Min(280, conversationBody.ActualWidth - 360));
            if (Math.Abs(quickModel.MaxWidth - nextModelMaxW) >= 1) quickModel.MaxWidth = nextModelMaxW;
        };
        welcome = new ScrollViewer {
            Content = emptyFrame,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        conversationBody.Children.Add(welcome);
        Canvas.SetZIndex(latest, 10);
        conversationBody.Children.Add(latest);
        page.Children.Add(conversationBody);

        // Sleek Unified Composer Island
        approvalScroll.Content = approvals;
        referenceScroll.Content = references;
        referenceScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        referenceScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        queueScroll.Content = queuePanel;

        var toolbar = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        toolbar.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        quickModel.MaxWidth = 260;

        var plusMenu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.TopEdgeAlignedLeft };
        var uploadItem = new MenuFlyoutItem { Text = "上传本地文件", Icon = new SymbolIcon(Symbol.Attach) };
        uploadItem.Click += (_, _) => Run(UploadAsync);
        var pasteItem = new MenuFlyoutItem { Text = "粘贴剪贴板图片 / 文件 (Ctrl+V)", Icon = new SymbolIcon(Symbol.Paste) };
        pasteItem.Click += (_, _) => Run(() => PasteClipboardAsync(Clipboard.GetContent(), true));
        var mentionItem = new MenuFlyoutItem { Text = "@ 引用工作区文件或目录", Icon = new SymbolIcon(Symbol.Folder) };
        mentionItem.Click += (_, _) => Run(MentionAsync);
        var skillsItem = new MenuFlyoutItem { Text = "/ 技能与斜杠工作流", Icon = new SymbolIcon(Symbol.Setting) };
        skillsItem.Click += (_, _) => Run(SkillsPickerAsync);
        plusMenu.Items.Add(uploadItem);
        plusMenu.Items.Add(pasteItem);
        plusMenu.Items.Add(new MenuFlyoutSeparator());
        plusMenu.Items.Add(mentionItem);
        plusMenu.Items.Add(skillsItem);

        var plusBtn = new Button {
            Content = Ui.FluentGlyph("\uE710", 13.5),
            Width = 30,
            Height = 30,
            MinWidth = 30,
            MinHeight = 30,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Flyout = plusMenu
        };
        ToolTipService.SetToolTip(plusBtn, "添加附件、粘贴截图、@ 引用或 / 技能");

        var mentionBtn = Ui.ToolbarButton("@", null, "引用工作区文件、文件夹或指定路径", () => Run(MentionAsync));
        mentionBtn.BorderThickness = new Thickness(0);
        mentionBtn.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        mentionBtn.Height = 30;
        mentionBtn.MinHeight = 30;
        mentionBtn.Padding = new Thickness(8, 3, 8, 3);

        var skillsBtn = Ui.ToolbarButton("/", null, "选择斜杠工作流或 Skills", () => Run(SkillsPickerAsync));
        skillsBtn.BorderThickness = new Thickness(0);
        skillsBtn.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        skillsBtn.Height = 30;
        skillsBtn.MinHeight = 30;
        skillsBtn.Padding = new Thickness(8, 3, 8, 3);

        var actions = Ui.Inline(plusBtn, mentionBtn, skillsBtn, quickModel, quickPresentation);
        actions.Spacing = 2;
        var actionsScroll = new ScrollViewer {
            Content = actions,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        toolbar.Children.Add(actionsScroll);

        var submit = Ui.Inline(btwBtn, queueBtn, steerBtn, stop, send);
        submit.Spacing = 6;
        Grid.SetColumn(submit, 1);
        toolbar.Children.Add(submit);

        var input = Ui.Stack(approvalScroll, pending, queueScroll, referenceScroll, composer, toolbar);
        input.Spacing = 6;

        var box = Ui.Surface(input, "CardBackgroundFillColorDefaultBrush", new Thickness(16, 12, 14, 10), 16);
        box.HorizontalAlignment = HorizontalAlignment.Stretch;
        box.MaxWidth = 980;
        var boxHost = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        boxHost.Children.Add(box);
        Grid.SetRow(boxHost, 1);
        page.Children.Add(boxHost);

        return page;
    }

    private UIElement CreateSkillRowCard(AgySkillItem item, Action? onDelete = null) {
        var topRow = new Grid { ColumnSpacing = 10 };
        topRow.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        var catTag = Ui.Surface(Ui.Caption(item.Category), "LayerFillColorDefaultBrush", new Thickness(7, 2, 7, 2), 6);
        var titleStack = Ui.Inline(Ui.Title(item.Name, 14), catTag);
        titleStack.Spacing = 8;
        topRow.Children.Add(titleStack);

        var useBtn = Ui.Button("填入对话", () => {
            work.ApplySkill(item);
            ChatPage();
            Render();
            composer.Focus(FocusState.Programmatic);
        }, true);
        useBtn.MinHeight = 30;
        useBtn.Height = 30;
        useBtn.Padding = new Thickness(12, 4, 12, 4);

        if (onDelete is not null) {
            var delBtn = Ui.ToolbarButton("删除", Symbol.Delete, "删除此自定义技能", onDelete);
            var btnRow = Ui.Inline(useBtn, delBtn);
            btnRow.Spacing = 6;
            Grid.SetColumn(btnRow, 1);
            topRow.Children.Add(btnRow);
        } else {
            Grid.SetColumn(useBtn, 1);
            topRow.Children.Add(useBtn);
        }

        var desc = Ui.Caption(item.Description);
        desc.LineHeight = 19;
        var body = Ui.Stack(topRow, desc);
        body.Spacing = 6;
        return Ui.Surface(body, "LayerFillColorAltBrush", new Thickness(14, 10, 12, 10), 10);
    }

    private void RenderCustomSkills() {
        customSkillsHost.Children.Clear();
        if (work.CustomSkills.Count == 0) {
            customSkillsHost.Children.Add(Ui.Caption("尚未创建自定义技能。点击上方「新建自定义技能 / 指令」可自由添加常用提示词、专属工作流或自定义 SKILL 模板，并自动持久记忆。"));
            return;
        }
        foreach (var skill in work.CustomSkills) {
            var skillId = skill.Id;
            customSkillsHost.Children.Add(CreateSkillRowCard(skill, () => {
                work.RemoveCustomSkill(skillId);
                RenderCustomSkills();
            }));
        }
    }

    private void RenderWorkspaceSkills() {
        workspaceSkillsHost.Children.Clear();
        if (discoveredSkills.Length == 0) {
            workspaceSkillsHost.Children.Add(Ui.Caption("点击「扫描当前工作区 Skills 与规则」可自动检测项目下的 .agents/skills/、.agent/skills/、AGENTS.md 与 GEMINI.md。"));
            return;
        }
        foreach (var item in discoveredSkills) {
            workspaceSkillsHost.Children.Add(CreateSkillRowCard(item));
        }
    }

    private async Task RefreshWorkspaceSkillsAsync() {
        discoveredSkills = await work.DiscoverWorkspaceSkillsAsync();
        RenderWorkspaceSkills();
    }

    private async Task NewCustomSkillAsync() {
        var nameBox = new TextBox { Header = "技能或指令名称", PlaceholderText = "如：/code-review  或  深度重构规范", CornerRadius = new CornerRadius(8) };
        var descBox = new TextBox { Header = "用途说明", PlaceholderText = "简要说明该技能适用的场景…", CornerRadius = new CornerRadius(8) };
        var triggerBox = new TextBox {
            Header = "触发提示词或指令内容（填入对话框的文本）",
            PlaceholderText = "输入点击该技能后自动填入对话输入框的完整指令…",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 96,
            CornerRadius = new CornerRadius(8)
        };
        var fileBox = new TextBox {
            Header = "自动关联引用文件路径（可选，支持自由指定 SKILL.md 或规则文件）",
            PlaceholderText = "如 .agents/skills/my-skill/SKILL.md 或留空",
            CornerRadius = new CornerRadius(8)
        };
        var stack = Ui.Stack(nameBox, descBox, triggerBox, fileBox);
        stack.MinWidth = 420;
        if (await DialogAsync("新建自定义技能 / 指令", stack, "保存技能") != ContentDialogResult.Primary) return;
        work.SaveCustomSkill(nameBox.Text, descBox.Text, triggerBox.Text, fileBox.Text);
        RenderCustomSkills();
    }

    private async Task SkillsPickerAsync() {
        var listStack = Ui.Stack();
        listStack.Spacing = 8;
        listStack.MinWidth = 480;

        if (work.CustomSkills.Count > 0) {
            listStack.Children.Add(Ui.SectionLabel("自定义技能与常用指令"));
            foreach (var item in work.CustomSkills) listStack.Children.Add(CreateSkillRowCard(item));
        }

        listStack.Children.Add(Ui.SectionLabel("ANTIGRAVITY 官方斜杠工作流"));
        foreach (var item in AgyCatalog.OfficialSlashCommands) listStack.Children.Add(CreateSkillRowCard(item));

        listStack.Children.Add(Ui.SectionLabel("ANTIGRAVITY 官方内置 SKILLS 与定制模板"));
        foreach (var item in AgyCatalog.BuiltinSkills) listStack.Children.Add(CreateSkillRowCard(item));

        if (discoveredSkills.Length > 0) {
            listStack.Children.Add(Ui.SectionLabel("当前工作区 SKILLS 与规则"));
            foreach (var item in discoveredSkills) listStack.Children.Add(CreateSkillRowCard(item));
        }

        var result = await DialogAsync("选择技能与斜杠工作流", new ScrollViewer { Content = listStack, MaxHeight = 500 }, "关闭", "打开技能与扩展页");
        if (result == ContentDialogResult.Secondary) shell.Navigate("skills");
    }

    private UIElement MakeSkillsPage() {
        var customHeader = new Grid { ColumnSpacing = 12 };
        customHeader.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        customHeader.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        customHeader.Children.Add(Ui.Title("自定义技能与常用指令", 16));
        var addCustomBtn = Ui.Action("新建自定义技能 / 指令", Symbol.Add, () => Run(NewCustomSkillAsync), true);
        Grid.SetColumn(addCustomBtn, 1);
        customHeader.Children.Add(addCustomBtn);
        RenderCustomSkills();
        var customCard = Ui.Card(Ui.Stack(customHeader, customSkillsHost));

        var wsHeader = new Grid { ColumnSpacing = 12 };
        wsHeader.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        wsHeader.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        wsHeader.Children.Add(Ui.Title("当前项目工作区 Skills 与规则（SKILL.md / AGENTS.md / GEMINI.md）", 16));
        var scanBtn = Ui.Action("扫描当前工作区", Symbol.Refresh, () => Run(RefreshWorkspaceSkillsAsync));
        Grid.SetColumn(scanBtn, 1);
        wsHeader.Children.Add(scanBtn);
        RenderWorkspaceSkills();
        var wsCard = Ui.Card(Ui.Stack(wsHeader, workspaceSkillsHost));

        var builtinStack = Ui.Stack(Ui.Title("Antigravity 官方内置 Skills", 16));
        foreach (var item in AgyCatalog.BuiltinSkills) builtinStack.Children.Add(CreateSkillRowCard(item));
        var builtinCard = Ui.Card(builtinStack);

        var slashStack = Ui.Stack(Ui.Title("Antigravity 官方斜杠工作流", 16));
        foreach (var item in AgyCatalog.OfficialSlashCommands) slashStack.Children.Add(CreateSkillRowCard(item));
        var slashCard = Ui.Card(slashStack);

        var panel = Ui.Stack(customCard, wsCard, builtinCard, slashCard);
        panel.Spacing = 16;
        panel.HorizontalAlignment = HorizontalAlignment.Stretch;
        panel.Margin = new Thickness(0, 4, 12, 16);
        return new ScrollViewer {
            Content = panel,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
    }

    private UIElement MakeSettings() {
        permission.Items.Add(new Choice("review", "Restriction · 逐项审批"));
        permission.Items.Add(new Choice("turbo", "Turbo · 自动执行"));
        mode.Items.Add(new Choice("plan", "先做计划"));
        mode.Items.Add(new Choice("accept-edits", "直接实施"));
        mode.Items.Add(new Choice("auto", "Auto · 智能自主执行"));
        theme.Items.Add(new Choice("Default", "跟随 Windows"));
        theme.Items.Add(new Choice("Light", "浅色"));
        theme.Items.Add(new Choice("Dark", "深色"));
        presentation.Items.Add(new Choice("步骤摘要", "思考与执行 · 按时间线交错展示思考与工具步骤"));
        presentation.Items.Add(new Choice("结论优先", "结论优先 · 顶部展示结论，底部折叠过程"));
        presentation.Items.Add(new Choice("原版", "原版 · 完整展开全部思考、工具与结论"));
        sendShortcut.Items.Add(new Choice("enter", "Enter 发送 · Shift+Enter 换行（Ctrl+Enter 亦可发送）"));
        sendShortcut.Items.Add(new Choice("ctrl-enter", "Ctrl+Enter 发送 · Enter 换行"));

        var taskButtons = Ui.Inline(save, Ui.Action("刷新可用模型", Symbol.Refresh, () => Run(work.RefreshModelsAsync)));
        var tasks = Ui.Stack(
            Ui.Title("模型与默认任务策略", 16),
            Ui.Pair(model, effort),
            Ui.Pair(permission, mode),
            taskButtons);
        tasks.Spacing = 14;

        var workspaceActions = Ui.Inline(
            Ui.Button("使用指定路径", () => Run(async () => {
                if (string.IsNullOrWhiteSpace(customWorkspaceBox.Text)) throw new InvalidOperationException("请输入服务器工作区路径。");
                await work.ConfigureAsync(work.Settings with { Workspace = customWorkspaceBox.Text.Trim() });
            }), true),
            Ui.Action("浏览服务器目录…", Symbol.Folder, () => Run(ChooseWorkspaceAsync)));
        var project = Ui.Stack(
            Ui.Title("当前服务器工作区", 16),
            customWorkspaceBox,
            workspaceActions);
        project.Spacing = 12;

        var appearance = Ui.Stack(
            Ui.Title("界面外观与输入交互", 16),
            theme,
            presentation,
            sendShortcut,
            Ui.Action("打开技能与扩展（Skills / 斜杠指令）", Symbol.Setting, () => shell.Navigate("skills")));
        appearance.Spacing = 12;

        var accountActions = Ui.Inline(
            Ui.Action("查看真实账号额度", Symbol.Contact, () => Run(LimitsAsync), true),
            Ui.Action("网络设置 · DoH", Symbol.World, () => Run(NetworkSettingsAsync)),
            Ui.Action("切换服务器或连接密钥", Symbol.Switch, () => { work.Disconnect(); Render(); }));
        var account = Ui.Stack(
            Ui.Title("连接、网络与账号额度", 16),
            accountActions);
        account.Spacing = 12;

        var panel = Ui.Stack(
            Ui.Card(tasks),
            Ui.Pair(Ui.Card(project), Ui.Card(appearance)),
            Ui.Card(account));
        panel.Spacing = 16;
        panel.HorizontalAlignment = HorizontalAlignment.Stretch;
        panel.Margin = new Thickness(0, 4, 12, 16);
        return new ScrollViewer {
            Content = panel,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
    }

    private void Efforts(string preferred) {
        if (model.SelectedItem is not ModelFamily family) return;
        if (effortFamily != family.Id) {
            effortFamily = family.Id;
            effort.Items.Clear();
            foreach (var e in family.Efforts) effort.Items.Add(new Choice(e, FileRules.EffortLabel(e)));
        }
        effort.SelectedItem = effort.Items.Cast<Choice>().FirstOrDefault(e => e.Id == preferred) ?? effort.Items.Cast<Choice>().FirstOrDefault(e => e.Id == family.DefaultEffort);
    }

    private async void AutoSaveSettings() {
        if (rendering || !work.Connected || work.Pending is not null) return;
        try {
            if (model.SelectedItem is not ModelFamily fam || effort.SelectedItem is not Choice e || permission.SelectedItem is not Choice p || mode.SelectedItem is not Choice m)
                return;
            var workspacePath = !string.IsNullOrWhiteSpace(customWorkspaceBox.Text)
                ? customWorkspaceBox.Text.Trim()
                : work.Settings.Workspace;
            var candidate = new TaskSettings(fam.Id, e.Id, p.Id, m.Id, workspacePath);
            if (candidate == work.Settings) return;
            await work.ConfigureAsync(candidate);
            Render();
        } catch (Exception error) {
            Render();
            Error(error);
        }
    }

    private async Task SaveSettingsAsync() {
        if (model.SelectedItem is not ModelFamily fam || effort.SelectedItem is not Choice e || permission.SelectedItem is not Choice p || mode.SelectedItem is not Choice m)
            throw new InvalidOperationException("请选择有效的模型、思考强度和策略。");
        var workspacePath = !string.IsNullOrWhiteSpace(customWorkspaceBox.Text)
            ? customWorkspaceBox.Text.Trim()
            : work.Settings.Workspace;
        await work.ConfigureAsync(new(fam.Id, e.Id, p.Id, m.Id, workspacePath));
    }

    private void ShowPage(string page) {
        chat.Visibility = page == "chat" ? Visibility.Visible : Visibility.Collapsed;
        files.View.Visibility = page == "files" ? Visibility.Visible : Visibility.Collapsed;
        skillsPage.Visibility = page == "skills" ? Visibility.Visible : Visibility.Collapsed;
        builds.View.Visibility = page == "build" ? Visibility.Visible : Visibility.Collapsed;
        settings.Visibility = page == "settings" ? Visibility.Visible : Visibility.Collapsed;
        if (page == "files" && !uiCheck) Run(files.LoadAsync);
        if (page == "skills") {
            RenderCustomSkills();
            if (!uiCheck && work.Connected && discoveredSkills.Length == 0) Run(RefreshWorkspaceSkillsAsync);
        }
    }

    internal void ChatPage() { shell.Navigate("chat"); }

    private void ScrollToBottom(bool disableAnimation = true) {
        following = true;
        latest.Visibility = Visibility.Collapsed;
        var epoch = ++scrollEpoch;
        void DoScroll() {
            if (!following || epoch != scrollEpoch) return;
            var targetY = transcript.ScrollableHeight;
            if (targetY <= 0) return;
            if (Math.Abs(transcript.VerticalOffset - targetY) < 1) {
                latest.Visibility = Visibility.Collapsed;
                return;
            }
            var old = rendering;
            rendering = true;
            try {
                transcript.ChangeView(null, targetY, null, disableAnimation);
                latest.Visibility = Visibility.Collapsed;
            } finally {
                rendering = old;
            }
        }
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, DoScroll);
        _ = Task.Delay(120).ContinueWith(_ => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, DoScroll));
    }

    private async void SelectSessionAsync(string id, bool forceRefresh = false) {
        if (string.IsNullOrWhiteSpace(id) || !work.Connected) return;
        var epoch = ++sessionLoadEpoch;
        loadingSession = true;
        following = true;
        latest.Visibility = Visibility.Collapsed;
        notice.IsOpen = false;
        signature = "";
        ChatPage();
        Render();
        try {
            await work.SelectAsync(id, forceRefresh);
            if (epoch == sessionLoadEpoch) {
                following = true;
                signature = "";
                ChatPage();
            }
        } catch (Exception error) {
            if (epoch == sessionLoadEpoch) Error(error);
        } finally {
            if (epoch == sessionLoadEpoch) {
                loadingSession = false;
                following = true;
                signature = "";
                Render();
                ScrollToBottom(true);
            }
        }
    }

    internal async void Run(Func<Task> action) {
        if (busy) return;
        busy = true;
        notice.IsOpen = false;
        Render();
        try { await action(); } catch (Exception error) { Error(error); } finally { busy = false; Render(); }
    }

    internal async void RunNonBlocking(Func<Task> action) {
        Interlocked.Increment(ref activeBackgroundOps);
        progress.IsActive = true;
        try {
            await action();
        } catch (Exception error) {
            Error(error);
        } finally {
            Interlocked.Decrement(ref activeBackgroundOps);
            progress.IsActive = busy || loadingSession || Volatile.Read(ref activeBackgroundOps) > 0;
        }
    }

    internal async void RunApprovalAction(Func<Task> action) {
        try {
            await Task.Run(action);
        } catch (Exception error) {
            DispatcherQueue.TryEnqueue(() => Error(error));
        }
    }

    internal void Error(Exception error) {
        notice.Title = "操作未完成";
        notice.Message = error is OperationCanceledException ? "操作已取消或超时；不会自动重发任务。" : error.Message;
        notice.Severity = InfoBarSeverity.Error;
        notice.IsOpen = true;
    }

    private string CurrentNoticeKey() =>
        (work.Selected?.Id ?? "none") + ":" + (work.Selected?.Revision ?? 0) + ":" + (work.Selected?.Error ?? work.Notice ?? "");

    private void UpdateSendState() {
        var hasInput = !string.IsNullOrWhiteSpace(composer.Text) || work.Draft.References.Length > 0;
        var isRunning = work.Selected?.Running == true;
        var canAct = work.Connected && !busy && work.Pending is null;
        var ctrlOnly = work.SendShortcut == "ctrl-enter";
        ToolTipService.SetToolTip(send, ctrlOnly ? "发送消息（Ctrl+Enter，可在设置切换为 Enter 发送）" : "发送消息（Enter 或 Ctrl+Enter，Shift+Enter 换行）");
        ToolTipService.SetToolTip(queueBtn, ctrlOnly ? "当前回复完成后自动按顺序发送（Ctrl+Enter）" : "当前回复完成后自动按顺序发送（运行中按 Enter 或 Ctrl+Enter）");
        ToolTipService.SetToolTip(steerBtn, work.Status?.Capabilities.Steering == true ? "不中断当前工具执行，在下一步模型调用时无损注入引导（Ctrl+Shift+Enter）" : "打断当前运行并立即发送引导（Ctrl+Shift+Enter）");
        if (isRunning) {
            send.Visibility = Visibility.Collapsed;
            btwBtn.Visibility = Visibility.Visible;
            btwBtn.IsEnabled = canAct && work.Status?.Capabilities.Steering == true;
            queueBtn.Visibility = Visibility.Visible;
            queueBtn.IsEnabled = canAct && hasInput;
            steerBtn.Visibility = Visibility.Visible;
            steerBtn.IsEnabled = canAct && (hasInput || work.Queue.Count > 0);
            stop.Visibility = Visibility.Visible;
            stop.IsEnabled = true;
            composer.PlaceholderText = ctrlOnly ? "运行中：按 Ctrl+Enter 排队，Ctrl+Shift+Enter 引导，或点「顺便问一句」…" : "运行中：按 Enter 排队，Ctrl+Shift+Enter 引导，或点「顺便问一句」…";
        } else {
            send.Visibility = Visibility.Visible;
            send.IsEnabled = canAct && (hasInput || work.Queue.Count > 0);
            btwBtn.Visibility = Visibility.Collapsed;
            queueBtn.Visibility = Visibility.Visible;
            queueBtn.IsEnabled = canAct && hasInput;
            steerBtn.Visibility = Visibility.Collapsed;
            stop.Visibility = Visibility.Collapsed;
            composer.PlaceholderText = ctrlOnly ? "输入消息（Ctrl+Enter 发送，Enter 换行），支持 @ 引用与 Ctrl+V 粘贴截图…" : "输入消息（Enter 或 Ctrl+Enter 发送，Shift+Enter 换行），支持 @ 引用与 Ctrl+V 粘贴截图…";
        }
    }

    private void FlushDraft(bool persistImmediately = true) {
        if (!work.Connected || rendering) return;
        if (persistImmediately) work.UpdateDraft(composer.Text);
        else work.UpdateDraftDebounced(composer.Text);
    }

    private void History() {
        var key = historySearch.Text + "/" + string.Join("|", work.Sessions.Select(s => s.Id + ":" + s.DisplayName + ":" + s.Modified));
        var old = rendering;
        rendering = true;
        try {
            if (key != historySignature) {
                historySignature = key;
                currentHistoryItems = work.Sessions
                    .Where(s => s.DisplayName.Contains(historySearch.Text, StringComparison.CurrentCultureIgnoreCase))
                    .OrderByDescending(s => s.Modified)
                    .ToArray();
                history.ItemsSource = currentHistoryItems;
            }
            var target = currentHistoryItems.FirstOrDefault(s => s.Id == work.Selected?.Id);
            if (!ReferenceEquals(history.SelectedItem, target)) {
                history.SelectedItem = target;
            }
        } finally {
            rendering = old;
        }
    }

    private void RenderQueue() {
        queuePanel.Children.Clear();
        var pendingInbox = (work.Selected?.Inbox ?? [])
            .Where(i => i.Status is "pending" or "held")
            .ToArray();
        if (work.Queue.Count == 0 && pendingInbox.Length == 0) {
            queueScroll.Visibility = Visibility.Collapsed;
            return;
        }
        queueScroll.Visibility = Visibility.Visible;

        foreach (var inboxItem in pendingInbox) {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

            var isSteer = string.Equals(inboxItem.Delivery, "steer", StringComparison.OrdinalIgnoreCase);
            var tagText = Ui.Text(inboxItem.Status == "held" ? "已暂停引导" : isSteer ? "待生效引导" : "待发送跟进", 11.5);
            tagText.FontWeight = new Windows.UI.Text.FontWeight(600);
            tagText.Foreground = new SolidColorBrush(inboxItem.Status == "held"
                ? Windows.UI.Color.FromArgb(255, 224, 122, 0)
                : Windows.UI.Color.FromArgb(255, 59, 130, 246));
            var badge = new Border {
                Child = tagText,
                Padding = new Thickness(7, 2, 7, 2),
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(inboxItem.Status == "held"
                    ? Windows.UI.Color.FromArgb(24, 224, 122, 0)
                    : Windows.UI.Color.FromArgb(24, 59, 130, 246)),
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(badge);

            var cleanPreview = FileRules.CleanText(inboxItem.Text).Replace('\r', ' ').Replace('\n', ' ');
            var preview = Ui.Text(cleanPreview.Length > 0 ? cleanPreview : "（仅附件 / 引用）", 12.5);
            preview.TextWrapping = TextWrapping.NoWrap;
            preview.TextTrimming = TextTrimming.CharacterEllipsis;
            preview.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(preview, 1);
            row.Children.Add(preview);

            var capturedInbox = inboxItem;
            var recallBtn = Ui.ToolbarButton("移回输入框", Symbol.Undo, "撤回此条尚未生效的引导并放回输入框重新编辑", () => Run(async () => {
                await work.RecallInboxItemAsync(capturedInbox);
                composer.Focus(FocusState.Programmatic);
            }));
            recallBtn.Height = 26;
            recallBtn.MinHeight = 26;
            recallBtn.Padding = new Thickness(9, 2, 9, 2);
            recallBtn.BorderThickness = new Thickness(0);
            recallBtn.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            Grid.SetColumn(recallBtn, 2);
            row.Children.Add(recallBtn);

            queuePanel.Children.Add(Ui.Surface(row, "LayerFillColorAltBrush", new Thickness(10, 6, 8, 6), 9));
        }

        if (work.Queue.Count == 0) return;

        var topRow = new Grid { ColumnSpacing = 8 };
        topRow.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var queueHeader = Ui.Caption($"排队中的对话 · {work.Queue.Count} 条");
        queueHeader.FontWeight = new() { Weight = 600 };
        topRow.Children.Add(queueHeader);
        if (work.Selected?.Running != true && work.Pending is null) {
            var runNow = Ui.ToolbarButton("立即发送排队", Symbol.Send, "立即发送排队中的第一条消息", () => Run(work.DrainQueueAsync));
            Grid.SetColumn(runNow, 1);
            topRow.Children.Add(runNow);
        }
        queuePanel.Children.Add(topRow);

        for (var i = 0; i < work.Queue.Count; i++) {
            var item = work.Queue[i];
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

            var indexBadge = Ui.Surface(Ui.Caption($"#{i + 1}"), "LayerFillColorDefaultBrush", new Thickness(6, 2, 6, 2), 6);
            row.Children.Add(indexBadge);

            var previewText = FileRules.CleanText(item.Text).Replace('\r', ' ').Replace('\n', ' ');
            if (item.References.Length > 0)
                previewText = (previewText.Length > 0 ? previewText + " " : "") + $"[+{item.References.Length} 个引用]";
            var preview = Ui.Text(previewText.Length > 0 ? previewText : "（仅引用文件）", 12.5);
            preview.TextWrapping = TextWrapping.NoWrap;
            preview.TextTrimming = TextTrimming.CharacterEllipsis;
            preview.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(preview, 1);
            row.Children.Add(preview);

            var itemId = item.Id;
            var steerTip = work.Status?.Capabilities.Steering == true ? "不中断当前工具执行，在下一步模型调用时无损注入此条引导" : "打断当前运行并立即发送此条消息";
            var itemActions = Ui.Inline(
                Ui.ToolbarButton("立即引导", Symbol.Forward, steerTip, () => Run(() => work.SteerNowAsync(itemId))),
                Ui.ToolbarButton("编辑", Symbol.Edit, "放回输入框编辑", () => Run(() => { work.EditQueued(itemId); return Task.CompletedTask; })),
                Ui.ToolbarButton("移除", Symbol.Cancel, "取消排队此条消息", () => Run(() => { work.RemoveQueued(itemId); return Task.CompletedTask; })));
            itemActions.Spacing = 4;
            Grid.SetColumn(itemActions, 2);
            row.Children.Add(itemActions);

            queuePanel.Children.Add(Ui.Surface(row, "LayerFillColorAltBrush", new Thickness(10, 6, 8, 6), 10));
        }
    }

    private void Render() {
        if (rendering) return;
        rendering = true;
        try {
            login.Visibility = work.Connected ? Visibility.Collapsed : Visibility.Visible;
            shell.View.Visibility = work.Connected ? Visibility.Visible : Visibility.Collapsed;
            progress.IsActive = busy || loadingSession || Volatile.Read(ref activeBackgroundOps) > 0;
            connection.Text = uiCheck && work.Connected ? "离线预览 · 示例数据" : (busy || loadingSession) ? "正在处理…" : work.ConnectionLabel;
            shell.SetConnectionTone(
                !work.Connected || work.ConnectionLabel.Contains("中断") || work.ConnectionLabel.Contains("失败") ? "error"
                : work.Selected?.Approvals?.Length > 0 ? "approval"
                : work.Selected?.Running == true || busy || loadingSession ? "running"
                : "ready");

            var rawError = work.Selected?.Error ?? work.Notice;
            var noticeKey = CurrentNoticeKey();
            if (!notice.IsOpen && noticeKey != dismissedNoticeKey && !string.IsNullOrWhiteSpace(rawError)) {
                if (rawError.Contains("The stream was interrupted", StringComparison.OrdinalIgnoreCase)) {
                    notice.Title = "上一轮流式传输曾中断";
                    notice.Message = "该对话上一轮生成时流式传输被中断。你可直接输入新消息，或点右侧按钮让 AGY 继续完成任务。";
                    notice.Severity = InfoBarSeverity.Informational;
                    notice.ActionButton = Ui.Button("继续完成任务", () => Run(async () => {
                        dismissedNoticeKey = CurrentNoticeKey();
                        notice.IsOpen = false;
                        work.UpdateDraft("请继续完成刚才中断的任务。");
                        await work.SendAsync();
                    }), true);
                } else {
                    notice.Title = "服务器状态";
                    notice.Message = rawError;
                    notice.Severity = InfoBarSeverity.Warning;
                    notice.ActionButton = null;
                }
                notice.IsOpen = true;
            }
            heading.Text = work.Selected?.DisplayName ?? "新对话";
            ToolTipService.SetToolTip(heading, heading.Text);
            shell.SetProject(work.Connected ? Ui.Tail(work.Settings.Workspace) : "工作区");
            var approvalTag = work.Settings.ApprovalMode == "turbo" ? "Turbo" : "逐项审批";
            var modeTag = work.Settings.Mode switch { "accept-edits" => "直接实施", "auto" => "Auto", _ => "先做计划" };
            shell.SetPolicy($"{approvalTag} · {modeTag}");

            var matchedFamily = work.Families.FirstOrDefault(f => f.Id == work.Settings.Model);
            var familyName = matchedFamily?.Name ?? (string.IsNullOrWhiteSpace(work.Settings.Model) ? "选择模型" : work.Settings.Model);
            quickModelLabel.Text = familyName + " · " + FileRules.EffortLabel(work.Settings.Effort);
            ToolTipService.SetToolTip(quickModel, "切换模型与思考强度");
            quickModel.IsEnabled = !busy && work.Pending is null;
            quickPresentationLabel.Text = FileRules.PresentationLabel(work.Presentation);
            composer.IsReadOnly = busy || work.Pending is not null;

            if (!ReferenceEquals(catalog, work.Families)) {
                catalog = work.Families;
                model.ItemsSource = catalog;
                effortFamily = "";
            }
            model.SelectedItem = matchedFamily ?? work.Families.FirstOrDefault();
            customWorkspaceBox.Text = work.Settings.Workspace;
            Efforts(work.Settings.Effort);
            permission.SelectedItem = permission.Items.Cast<Choice>().FirstOrDefault(x => x.Id == work.Settings.ApprovalMode);
            mode.SelectedItem = mode.Items.Cast<Choice>().FirstOrDefault(x => x.Id == work.Settings.Mode);
            save.IsEnabled = !busy && work.Pending is null;
            model.IsEnabled = effort.IsEnabled = permission.IsEnabled = mode.IsEnabled = customWorkspaceBox.IsEnabled = save.IsEnabled;
            theme.SelectedItem = theme.Items.Cast<Choice>().FirstOrDefault(x => x.Id == work.Theme);
            presentation.SelectedItem = presentation.Items.Cast<Choice>().FirstOrDefault(x => x.Id == work.Presentation);
            sendShortcut.SelectedItem = sendShortcut.Items.Cast<Choice>().FirstOrDefault(x => x.Id == work.SendShortcut);
            ApplyTheme();

            if (composer.Text != work.Draft.Text) composer.Text = work.Draft.Text;

            references.Children.Clear();
            foreach (var r in work.Draft.References) {
                var capturedRef = r;
                if (!r.Directory && IsImageFile(r.Path)) {
                    var thumbImg = new Image {
                        Stretch = Stretch.UniformToFill,
                        Width = 36,
                        Height = 36,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    var thumbHost = new Border {
                        Width = 36,
                        Height = 36,
                        CornerRadius = new CornerRadius(6),
                        Child = new Grid {
                            Children = { }
                        }
                    };
                    var thumbIcon = Ui.Glyph(Symbol.Pictures, 15);
                    thumbIcon.Opacity = 0.6;
                    ((Grid)thumbHost.Child).Children.Add(thumbIcon);
                    ((Grid)thumbHost.Child).Children.Add(thumbImg);
                    if (!uiCheck) _ = LoadImageThumbnailAsync(capturedRef.Path, thumbImg, thumbIcon);

                    var labelTb = Ui.Caption(capturedRef.Label);
                    labelTb.TextWrapping = TextWrapping.NoWrap;
                    labelTb.TextTrimming = TextTrimming.CharacterEllipsis;
                    labelTb.MaxWidth = 200;
                    labelTb.VerticalAlignment = VerticalAlignment.Center;

                    var previewBtn = new Button {
                        Content = Ui.Inline(thumbHost, labelTb),
                        Padding = new Thickness(2, 2, 6, 2),
                        MinHeight = 36,
                        CornerRadius = new CornerRadius(6),
                        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                        BorderThickness = new Thickness(0)
                    };
                    previewBtn.Click += (_, _) => RunNonBlocking(() => PreviewImageAsync(capturedRef.Path, capturedRef.Label));
                    ToolTipService.SetToolTip(previewBtn, "点击全屏完整预览此图片");

                    var removeBtn = new Button {
                        Content = Ui.Text("×", 13),
                        Width = 26,
                        Height = 26,
                        MinWidth = 26,
                        MinHeight = 26,
                        Padding = new Thickness(0),
                        CornerRadius = new CornerRadius(6),
                        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                        BorderThickness = new Thickness(0),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    removeBtn.Click += (_, _) => RunNonBlocking(() => { work.RemoveReference(capturedRef.Path); return Task.CompletedTask; });
                    ToolTipService.SetToolTip(removeBtn, "移除此图片");

                    var chipRow = Ui.Inline(previewBtn, removeBtn);
                    chipRow.Spacing = 2;
                    references.Children.Add(Ui.Surface(chipRow, "CardBackgroundFillColorDefaultBrush", new Thickness(6, 4, 6, 4), 10));
                } else {
                    var chip = Ui.ToolbarButton("@ " + capturedRef.Label + "  ×", null, "移除此引用", () => Run(() => { work.RemoveReference(capturedRef.Path); return Task.CompletedTask; }));
                    references.Children.Add(chip);
                }
            }

            pending.Children.Clear();
            if (work.Pending is { } waiting) {
                var pendingActions = Ui.Wrap(8, 6,
                    Ui.Caption("发送结果待确认，不会自动重发。"),
                    Ui.ToolbarButton("核对会话", null, "切换到该会话检查状态", () => SelectSessionAsync(waiting.SessionID, forceRefresh: true)),
                    Ui.ToolbarButton("按原编号重试", null, "使用原请求编号安全重发", () => Run(work.SubmitPendingAsync)),
                    Ui.ToolbarButton("取消并解锁输入", Symbol.Cancel, "清除待确认状态并解锁输入框", () => { work.ClearPending(); Render(); }));
                pending.Children.Add(pendingActions);
            }

            RenderQueue();

            approvals.Children.Clear();
            foreach (var approval in work.Selected?.Approvals ?? []) {
                approvals.Children.Add(BuildApprovalOrQuestionCard(approval));
            }

            referenceScroll.Visibility = references.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            pending.Visibility = pending.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            approvalScroll.Visibility = approvals.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            var key = (work.Selected?.Id ?? "new") + ":" + (work.Selected?.Revision ?? 0) + ":" + (work.Selected?.Running == true ? "run" : "idle") + ":" + work.Presentation + ":" + (loadingSession ? "loading" : "ready");
            if (signature != key) {
                var now = DateTimeOffset.UtcNow;
                var sessionChanged = session != (work.Selected?.Id ?? "new");
                if (!sessionChanged && work.Selected?.Running == true && (now - lastMessageRenderAt).TotalMilliseconds < 850) {
                    if (!pendingMessageRender) {
                        pendingMessageRender = true;
                        _ = Task.Delay(880).ContinueWith(_ => DispatcherQueue.TryEnqueue(() => {
                            pendingMessageRender = false;
                            Render();
                        }));
                    }
                } else {
                    signature = key;
                    lastMessageRenderAt = now;
                    RenderMessages();
                }
            }
            History();
            history.IsEnabled = true;
            UpdateSendState();
            if (shell.IsInspectorOpen) inspector.RefreshFromWorkspace();
        } finally {
            rendering = false;
        }
    }

    private void ApplyTheme() {
        if (appliedTheme == work.Theme) return;
        appliedTheme = work.Theme;
        root.RequestedTheme = work.Theme switch {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
        SyncTitleBar();
    }

    private void SyncTitleBar() {
        try {
            var bar = AppWindow.TitleBar;
            if (Windows.Foundation.Metadata.ApiInformation.IsPropertyPresent("Microsoft.UI.Windowing.AppWindowTitleBar", "PreferredTheme"))
                bar.PreferredTheme = root.ActualTheme == ElementTheme.Dark ? Microsoft.UI.Windowing.TitleBarTheme.Dark : Microsoft.UI.Windowing.TitleBarTheme.Light;
            if (new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast) { bar.ResetToDefault(); return; }
            if (!Microsoft.UI.Windowing.AppWindowTitleBar.IsCustomizationSupported()) return;
            var background = (root.Background as SolidColorBrush)?.Color ?? (root.ActualTheme == ElementTheme.Dark ? Microsoft.UI.Colors.Black : Microsoft.UI.Colors.White);
            var foreground = root.ActualTheme == ElementTheme.Dark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
            bar.BackgroundColor = bar.InactiveBackgroundColor = bar.ButtonBackgroundColor = bar.ButtonInactiveBackgroundColor = background;
            bar.ForegroundColor = bar.ButtonForegroundColor = foreground;
            bar.InactiveForegroundColor = bar.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(255, 128, 128, 128);
            bar.ButtonHoverBackgroundColor = bar.ButtonPressedBackgroundColor = null;
            bar.ButtonHoverForegroundColor = bar.ButtonPressedForegroundColor = null;
        } catch (Exception e) { StartupLog.Error("window.titlebar.theme", e); }
    }

    private async Task NetworkSettingsAsync() {
        var current = work.Network;
        var proxyBox = new TextBox {
            Header = "HTTP 代理策略（留空自动跟随系统代理，填 direct 强制直连，或指定代理地址）",
            PlaceholderText = "留空自动跟随系统代理 / direct / http://127.0.0.1:7890",
            Text = current.ProxyUrl ?? "",
            CornerRadius = new CornerRadius(8)
        };
        var enable = new ToggleSwitch { Header = "加密 DNS（DoH，支持 RFC 8484 Wireformat 与 JSON）", IsOn = current.UseDoh, OnContent = "优先使用 DoH 解析", OffContent = "仅使用系统 DNS" };
        var provider = new ComboBox {
            Header = "DoH 服务商",
            ItemsSource = new[] { "AliDNS", "DNSPod", "Cloudflare", "Google", "Custom" },
            SelectedItem = new[] { "AliDNS", "DNSPod", "Cloudflare", "Google", "Custom" }.Contains(current.Provider) ? current.Provider : "Cloudflare",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(8)
        };
        var customUrl = new TextBox {
            Header = "自定义 DoH 地址（可选）",
            PlaceholderText = "如 https://edge.1molchuan.top/linuxdo 或 https://dns.alidns.com/dns-query",
            Text = current.CustomUrl ?? "",
            CornerRadius = new CornerRadius(8)
        };
        var fallback = new CheckBox { Content = "DoH 不可达时自动回退至系统 DNS", IsChecked = current.SystemFallback };
        var scpCurrent = work.Scp;
        var scpEnable = new ToggleSwitch {
            Header = "大文件 SCP 直传（超过阈值自动通过 OpenSSH scp 对拷）",
            IsOn = scpCurrent.Enabled,
            OnContent = work.ScpAvailable ? "已启用 · 检测到系统 scp.exe" : "已启用 · 未检测到 scp.exe",
            OffContent = "仅使用 HTTP 流式传输（支持最大 2 GiB）"
        };
        var scpHost = new TextBox { Header = "SCP 服务器地址", PlaceholderText = work.Status?.Scp?.Host ?? "例如 192.168.1.10 或 server.example.com", Text = scpCurrent.Host, CornerRadius = new CornerRadius(8) };
        var scpPort = new TextBox { Header = "SSH 端口", PlaceholderText = "22", Text = (scpCurrent.Port > 0 ? scpCurrent.Port : 22).ToString(), CornerRadius = new CornerRadius(8) };
        var scpUser = new TextBox { Header = "SSH 用户名", PlaceholderText = work.Status?.Scp?.User ?? "ubuntu", Text = scpCurrent.Username, CornerRadius = new CornerRadius(8) };
        var scpKey = new TextBox { Header = "私钥文件路径（可选，默认使用系统 SSH 配置）", PlaceholderText = @"C:\Users\你\.ssh\id_ed25519", Text = scpCurrent.IdentityFile, CornerRadius = new CornerRadius(8) };
        var scpThreshold = new TextBox { Header = "大文件分流阈值（MiB）", PlaceholderText = "25", Text = Math.Max(1, scpCurrent.ThresholdMB).ToString(), CornerRadius = new CornerRadius(8) };
        void SyncNetControls() {
            provider.IsEnabled = customUrl.IsEnabled = fallback.IsEnabled = enable.IsOn;
            scpHost.IsEnabled = scpPort.IsEnabled = scpUser.IsEnabled = scpKey.IsEnabled = scpThreshold.IsEnabled = scpEnable.IsOn;
        }
        SyncNetControls();
        enable.Toggled += (_, _) => SyncNetControls();
        scpEnable.Toggled += (_, _) => SyncNetControls();
        var dialogContent = new ScrollViewer {
            MaxHeight = 520,
            Content = Ui.Stack(
                proxyBox,
                enable,
                provider,
                customUrl,
                fallback,
                Ui.Divider(),
                scpEnable,
                Ui.Pair(scpHost, scpPort),
                Ui.Pair(scpUser, scpThreshold),
                scpKey)
        };
        var dialog = new ContentDialog {
            XamlRoot = root.XamlRoot,
            Title = "网络链路、DNS 与 SCP 大文件直传设置",
            PrimaryButtonText = work.Connected ? "保存并重新连接" : "保存",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            Content = dialogContent
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var selectedProvider = provider.SelectedItem as string ?? "Cloudflare";
        var customUrlText = string.IsNullOrWhiteSpace(customUrl.Text) ? null : customUrl.Text.Trim();
        var proxyUrlText = string.IsNullOrWhiteSpace(proxyBox.Text) ? null : proxyBox.Text.Trim();
        work.SetNetwork(new(enable.IsOn, selectedProvider, fallback.IsChecked == true, customUrlText, proxyUrlText));
        var parsedPort = int.TryParse(scpPort.Text.Trim(), out var p) && p is > 0 and <= 65535 ? p : 22;
        var parsedThreshold = int.TryParse(scpThreshold.Text.Trim(), out var th) && th >= 1 ? th : 25;
        work.SetScp(new ScpSettings(scpEnable.IsOn, scpHost.Text.Trim(), parsedPort, scpUser.Text.Trim(), scpKey.Text.Trim(), parsedThreshold));
        if (work.Connected && work.SavedConnection is { } saved) await work.ConnectAsync(saved);
    }

    private UIElement BuildApprovalOrQuestionCard(Approval approval) {
        if (approval.IsUacQuestion) {
            var headerRow = Ui.Inline(
                Ui.FluentGlyph("\uE72E", 16),
                Ui.Title(string.IsNullOrWhiteSpace(approval.Title) ? "Windows UAC 危险操作审批" : approval.Title, 15));
            var items = new List<UIElement> { headerRow };
            if (!string.IsNullOrWhiteSpace(approval.Question)) {
                items.Add(Ui.Text(approval.Question, 13.5));
            }
            if (approval.Risks is { Length: > 0 }) {
                var riskChips = approval.Risks.Select(r => {
                    var lbl = Ui.Text(r, 11.5);
                    lbl.FontWeight = new Windows.UI.Text.FontWeight(600);
                    lbl.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 217, 119, 6));
                    return (UIElement)Ui.Surface(lbl, "LayerFillColorAltBrush", new Thickness(8, 3, 8, 3), 999);
                }).ToArray();
                items.Add(Ui.Wrap(6, 6, riskChips));
            }
            var reasonTitle = Ui.Caption("模型给出的执行理由");
            var reasonText = Ui.Prose(string.IsNullOrWhiteSpace(approval.Reason) ? "（模型未附带说明）" : approval.Reason, 13.5);
            items.Add(Ui.Surface(Ui.Stack(reasonTitle, reasonText), "LayerFillColorAltBrush", new Thickness(12, 8, 12, 8), 10));
            var cmd = !string.IsNullOrWhiteSpace(approval.Command) ? approval.Command : approval.Parameters.ToString();
            items.Add(new TextBox {
                Header = "待执行的 Windows 命令",
                Text = cmd,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                FontFamily = new FontFamily("Cascadia Code, Consolas, monospace"),
                FontSize = 12.5,
                MaxHeight = 150
            });
            var row = Ui.Inline(
                Ui.Button("拒绝操作", () => RunApprovalAction(() => work.AnswerAsync(approval, false, "用户拒绝了 Windows UAC 审批"))),
                Ui.Button("批准执行（UAC 仅此一次）", () => RunApprovalAction(() => work.AnswerAsync(approval, true, "用户已批准一次性 Windows UAC 权限")), true));
            items.Add(row);
            return Ui.Card(Ui.Stack([..items]), 14, 12);
        }

        if (approval.IsInteractiveQuestion) {
            var headerRow = Ui.Inline(
                Ui.FluentGlyph("\uE897", 16),
                Ui.Title(string.IsNullOrWhiteSpace(approval.Title) ? "AGY 向你提问" : approval.Title, 15));
            var stack = new StackPanel { Spacing = 10 };
            stack.Children.Add(headerRow);
            var parsedQuestions = ExtractQuestions(approval);
            var collectors = new List<Func<(string Question, string Answer)>>();
            int qIndex = 0;
            foreach (var q in parsedQuestions) {
                qIndex++;
                var qStack = new StackPanel { Spacing = 6 };
                var qTitle = Ui.Text($"{qIndex}. {q.Question}", 13.5);
                qTitle.FontWeight = new Windows.UI.Text.FontWeight(600);
                qStack.Children.Add(qTitle);
                var customBox = new TextBox { PlaceholderText = "其他 / 补充说明（可选）", CornerRadius = new CornerRadius(8), FontSize = 12.5 };
                if (q.IsMultiSelect) {
                    var checks = new List<CheckBox>();
                    foreach (var opt in q.Options) {
                        var cb = new CheckBox { Content = opt };
                        checks.Add(cb);
                        qStack.Children.Add(cb);
                    }
                    qStack.Children.Add(customBox);
                    var capturedQ = q.Question;
                    collectors.Add(() => {
                        var selected = checks.Where(c => c.IsChecked == true).Select(c => c.Content?.ToString() ?? "").Where(s => s.Length > 0).ToList();
                        if (!string.IsNullOrWhiteSpace(customBox.Text)) selected.Add(customBox.Text.Trim());
                        return (capturedQ, string.Join("；", selected));
                    });
                } else {
                    var groupName = $"agy_q_{approval.Id}_{qIndex}";
                    var radios = new List<RadioButton>();
                    for (int i = 0; i < q.Options.Length; i++) {
                        var rb = new RadioButton { Content = q.Options[i], GroupName = groupName, IsChecked = i == 0 };
                        radios.Add(rb);
                        qStack.Children.Add(rb);
                    }
                    qStack.Children.Add(customBox);
                    var capturedQ = q.Question;
                    collectors.Add(() => {
                        var picked = radios.FirstOrDefault(r => r.IsChecked == true)?.Content?.ToString() ?? "";
                        var extra = customBox.Text.Trim();
                        var combined = string.IsNullOrEmpty(extra) ? picked : (string.IsNullOrEmpty(picked) ? extra : $"{picked}（补充：{extra}）");
                        return (capturedQ, combined);
                    });
                }
                stack.Children.Add(Ui.Surface(qStack, "LayerFillColorAltBrush", new Thickness(12, 10, 12, 10), 10));
            }
            if (parsedQuestions.Length == 0) {
                var fallbackBox = new TextBox { Header = "你的回答", PlaceholderText = "输入你的回复…", CornerRadius = new CornerRadius(8) };
                stack.Children.Add(fallbackBox);
                collectors.Add(() => ("提问", fallbackBox.Text.Trim()));
            }
            var actions = Ui.Inline(
                Ui.Button("取消", () => RunApprovalAction(() => work.AnswerAsync(approval, false))),
                Ui.Button("提交回答", () => RunApprovalAction(() => {
                    var answers = collectors.Select(fn => fn()).Where(x => !string.IsNullOrWhiteSpace(x.Answer)).ToArray();
                    var summary = string.Join("\n", answers.Select(a => $"{a.Question}: {a.Answer}"));
                    return work.AnswerAsync(approval, true, summary);
                }), true));
            stack.Children.Add(actions);
            return Ui.Card(stack, 14, 12);
        }

        var details = new Expander {
            Header = "查看实际参数 · 仅批准这一次",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new TextBox { Text = approval.Parameters.ToString(), IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 150 }
        };
        var rowStd = Ui.Inline(
            Ui.Button("拒绝", () => RunApprovalAction(() => work.AnswerAsync(approval, false))),
            Ui.Button("允许这一次", () => RunApprovalAction(() => work.AnswerAsync(approval, true)), true));
        return Ui.Card(Ui.Stack(Ui.Title("等待审批 · " + approval.Tool, 15), details, rowStd), 14, 12);
    }

    private static QuestionPrompt[] ExtractQuestions(Approval approval) {
        if (approval.Questions is { Length: > 0 }) return approval.Questions;
        try {
            if (approval.Parameters.ValueKind == System.Text.Json.JsonValueKind.Object &&
                approval.Parameters.TryGetProperty("questions", out var qEl) &&
                qEl.ValueKind == System.Text.Json.JsonValueKind.Array) {
                var list = new List<QuestionPrompt>();
                foreach (var item in qEl.EnumerateArray()) {
                    var qText = item.TryGetProperty("question", out var qt) ? qt.GetString() ?? "" : "";
                    var multi = item.TryGetProperty("is_multi_select", out var ms) && ms.ValueKind == System.Text.Json.JsonValueKind.True;
                    var opts = item.TryGetProperty("options", out var oe) && oe.ValueKind == System.Text.Json.JsonValueKind.Array
                        ? oe.EnumerateArray().Select(o => o.GetString() ?? "").Where(s => s.Length > 0).ToArray()
                        : [];
                    if (!string.IsNullOrWhiteSpace(qText)) list.Add(new(qText, opts, multi));
                }
                return [..list];
            }
        } catch { }
        return [];
    }

    private static StackPanel RenderDiffBadge(int added, int removed, bool alwaysShowBoth = false, double fontSize = 12) {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        var showBoth = alwaysShowBoth && (added > 0 || removed > 0);
        if (showBoth || added > 0) {
            var addText = Ui.Text($"+{added}", fontSize);
            addText.FontFamily = new FontFamily("Cascadia Code, Consolas, monospace");
            addText.FontWeight = new Windows.UI.Text.FontWeight(500);
            addText.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 22, 163, 74));
            row.Children.Add(addText);
        }
        if (showBoth || removed > 0) {
            var remText = Ui.Text($"-{removed}", fontSize);
            remText.FontFamily = new FontFamily("Cascadia Code, Consolas, monospace");
            remText.FontWeight = new Windows.UI.Text.FontWeight(500);
            remText.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 220, 38, 38));
            row.Children.Add(remText);
        }
        return row;
    }

    private static UIElement RenderUnifiedDiffView(DiffLine[] lines) {
        var greenBg = new SolidColorBrush(Windows.UI.Color.FromArgb(34, 16, 185, 129));
        var redBg = new SolidColorBrush(Windows.UI.Color.FromArgb(38, 239, 68, 68));
        var greenFg = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 34, 197, 94));
        var redFg = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 248, 113, 113));
        var mono = new FontFamily("Cascadia Code, Consolas, monospace");
        var stack = new StackPanel { Spacing = 0 };
        int cap = Math.Min(lines.Length, 240);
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
                FontSize = 12,
                LineHeight = 18,
                TextWrapping = TextWrapping.NoWrap,
                IsTextSelectionEnabled = true
            };
            if (kind == '+') tb.Foreground = greenFg;
            else if (kind == '-') tb.Foreground = redFg;
            else tb.Opacity = 0.65;
            var block = new Border {
                Padding = new Thickness(10, 3, 10, 3),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Child = tb
            };
            if (kind == '+') block.Background = greenBg;
            else if (kind == '-') block.Background = redBg;
            stack.Children.Add(block);
        }
        if (lines.Length > cap) {
            stack.Children.Add(new Border {
                Padding = new Thickness(10, 4, 10, 4),
                Child = Ui.Caption($"… 其余 {lines.Length - cap} 行已折叠以保持流畅")
            });
        }

        return new ScrollViewer {
            Content = stack,
            MaxHeight = 260,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
    }

    private static UIElement RenderToolDetails(ToolCall tool) {
        var (_, _, diffLines) = TimelinePresentation.ComputeToolDiff(tool);
        if (diffLines.Length > 0) {
            var diffStack = Ui.Stack();
            diffStack.Spacing = 6;
            diffStack.Children.Add(RenderUnifiedDiffView(diffLines));
            var errText = tool.IsError == true ? FileRules.CleanText(tool.Output) : "";
            if (errText.Length > 0) {
                diffStack.Children.Add(Ui.SectionLabel("错误输出"));
                diffStack.Children.Add(Ui.Caption(errText));
            }
            return diffStack;
        }
        var stack = Ui.Stack();
        stack.Spacing = 6;
        var paramText = tool.Parameters.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? "" : tool.Parameters.ToString();
        if (!string.IsNullOrWhiteSpace(paramText) && paramText != "{}") {
            stack.Children.Add(Ui.SectionLabel("调用参数"));
            stack.Children.Add(new TextBox {
                Text = paramText,
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                FontFamily = new FontFamily("Cascadia Code, Consolas, monospace"),
                FontSize = 12,
                MaxHeight = 160,
                CornerRadius = new CornerRadius(6)
            });
        }
        var outputText = FileRules.CleanText(tool.Output);
        if (outputText.Length > 0) {
            stack.Children.Add(Ui.SectionLabel(tool.IsError == true ? "错误输出" : "执行结果"));
            stack.Children.Add(new TextBox {
                Text = outputText.Length > 4000 ? outputText[..4000] + "\n…（输出已截断）" : outputText,
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                FontFamily = new FontFamily("Cascadia Code, Consolas, monospace"),
                FontSize = 12,
                MaxHeight = 220,
                CornerRadius = new CornerRadius(6)
            });
        }
        if (stack.Children.Count == 0) {
            stack.Children.Add(Ui.Caption("已完成调用，无额外输出文本。"));
        }
        return stack;
    }

    private static Expander LazyExpander(string header, Func<UIElement> contentFactory, int radius = 8) {
        var host = new Border();
        var loaded = false;
        var expander = new Expander {
            Header = header,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(radius),
            Content = host
        };
        expander.Expanding += (_, _) => {
            if (loaded) return;
            loaded = true;
            host.Child = contentFactory();
        };
        return expander;
    }

    private UIElement RenderThinkingCard(string text, bool initiallyExpanded) {
        var full = text.Trim();
        var excerpt = TimelinePresentation.Excerpt(full, 420);
        var truncated = !string.Equals(excerpt, full, StringComparison.Ordinal);
        var expanded = initiallyExpanded || !truncated;

        var headerGrid = new Grid { ColumnSpacing = 8 };
        headerGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        var brainIcon = Ui.FluentGlyph("\uEA80", 13);
        brainIcon.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 147, 112, 219));
        var titleText = Ui.Text("思考", 12.5);
        titleText.FontWeight = new Windows.UI.Text.FontWeight(600);
        titleText.Opacity = 0.76;
        var leftHeader = Ui.Inline(brainIcon, titleText);
        leftHeader.Spacing = 6;
        headerGrid.Children.Add(leftHeader);

        var bodyHost = new Border {
            Opacity = 0.86,
            Child = MessageText(expanded ? full : excerpt)
        };

        if (truncated) {
            var toggleLabel = Ui.Text(expanded ? "收起" : "展开", 12);
            toggleLabel.FontWeight = new Windows.UI.Text.FontWeight(500);
            var toggleBtn = new Button {
                Content = toggleLabel,
                Padding = new Thickness(8, 2, 8, 2),
                MinHeight = 24,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0)
            };
            toggleBtn.Click += (_, _) => {
                expanded = !expanded;
                toggleLabel.Text = expanded ? "收起" : "展开";
                bodyHost.Child = MessageText(expanded ? full : excerpt);
            };
            Grid.SetColumn(toggleBtn, 1);
            headerGrid.Children.Add(toggleBtn);
        }

        var stack = Ui.Stack(headerGrid, bodyHost);
        stack.Spacing = 6;

        var accentBar = new Border {
            Width = 2,
            CornerRadius = new CornerRadius(1),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(140, 147, 112, 219)),
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(4, 2, 0, 2)
        };
        var layout = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 2, 0, 2) };
        layout.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        layout.Children.Add(accentBar);
        Grid.SetColumn(stack, 1);
        layout.Children.Add(stack);

        return layout;
    }

    private UIElement RenderStepCard(string text, bool initiallyExpanded) {
        var full = text.Trim();
        var excerpt = TimelinePresentation.Excerpt(full, 420);
        var truncated = !string.Equals(excerpt, full, StringComparison.Ordinal);
        var expanded = initiallyExpanded || !truncated;

        var headerGrid = new Grid { ColumnSpacing = 8 };
        headerGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        var stepIcon = Ui.FluentGlyph("\uE8BD", 12.5);
        stepIcon.Opacity = 0.78;
        var titleText = Ui.Text("阶段进展", 12.5);
        titleText.FontWeight = new Windows.UI.Text.FontWeight(600);
        titleText.Opacity = 0.76;
        var leftHeader = Ui.Inline(stepIcon, titleText);
        leftHeader.Spacing = 6;
        headerGrid.Children.Add(leftHeader);

        var bodyHost = new Border {
            Child = MessageText(expanded ? full : excerpt)
        };

        if (truncated) {
            var toggleLabel = Ui.Text(expanded ? "收起" : "展开", 12);
            toggleLabel.FontWeight = new Windows.UI.Text.FontWeight(500);
            var toggleBtn = new Button {
                Content = toggleLabel,
                Padding = new Thickness(8, 2, 8, 2),
                MinHeight = 24,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0)
            };
            toggleBtn.Click += (_, _) => {
                expanded = !expanded;
                toggleLabel.Text = expanded ? "收起" : "展开";
                bodyHost.Child = MessageText(expanded ? full : excerpt);
            };
            Grid.SetColumn(toggleBtn, 1);
            headerGrid.Children.Add(toggleBtn);
        }

        var stack = Ui.Stack(headerGrid, bodyHost);
        stack.Spacing = 8;

        var accentBar = new Border {
            Width = 3,
            CornerRadius = new CornerRadius(1.5),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(165, 59, 130, 246)),
            VerticalAlignment = VerticalAlignment.Stretch
        };
        var layout = new Grid { ColumnSpacing = 12 };
        layout.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        layout.Children.Add(accentBar);
        Grid.SetColumn(stack, 1);
        layout.Children.Add(stack);

        return Ui.Surface(layout, "LayerFillColorAltBrush", new Thickness(12, 11, 14, 11), 12);
    }

    private UIElement RenderGuidanceCard(string text) {
        var icon = Ui.FluentGlyph("\uE72A", 12.5);
        icon.Opacity = 0.85;
        var label = Ui.Text("运行中补充引导", 12.5);
        label.FontWeight = new Windows.UI.Text.FontWeight(600);
        label.Opacity = 0.82;
        var header = Ui.Inline(icon, label);
        header.Spacing = 6;
        var stack = Ui.Stack(header, MessageText(text));
        stack.Spacing = 6;
        return Ui.Surface(stack, "LayerFillColorAltBrush", new Thickness(14, 10, 14, 10), 12);
    }

    private static UIElement RenderToolActionRow(ToolCall tool) {
        var brief = TimelinePresentation.DescribeTool(tool);
        var expanded = false;
        var loaded = false;

        var (addedLines, removedLines, _) = TimelinePresentation.ComputeToolDiff(tool);

        var rowGrid = new Grid { ColumnSpacing = 8, HorizontalAlignment = HorizontalAlignment.Stretch };
        rowGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        rowGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        rowGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        rowGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        rowGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        rowGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        UIElement iconEl;
        if (brief.Active) {
            iconEl = new ProgressRing { Width = 14, Height = 14, IsActive = true, VerticalAlignment = VerticalAlignment.Center };
        } else if (brief.Failed) {
            var warn = Ui.FluentGlyph("\uE7BA", 13);
            warn.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 224, 122, 0));
            iconEl = warn;
        } else {
            var glyph = Ui.FluentGlyph(brief.Glyph, 13);
            glyph.Foreground = brief.Action switch {
                "写入" or "修改" => new SolidColorBrush(Windows.UI.Color.FromArgb(255, 16, 185, 129)),
                "命令" => new SolidColorBrush(Windows.UI.Color.FromArgb(255, 139, 92, 246)),
                "读取" or "搜索内容" or "查找文件" or "浏览目录" or "网页搜索" or "读取网页" => new SolidColorBrush(Windows.UI.Color.FromArgb(255, 59, 130, 246)),
                _ => glyph.Foreground
            };
            if (glyph.Foreground is null) glyph.Opacity = 0.82;
            iconEl = glyph;
        }
        rowGrid.Children.Add(iconEl);

        var actionText = Ui.Text(brief.Action, 12.5);
        actionText.FontWeight = new Windows.UI.Text.FontWeight(600);
        actionText.TextWrapping = TextWrapping.NoWrap;
        actionText.VerticalAlignment = VerticalAlignment.Center;
        if (brief.Failed) actionText.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 224, 122, 0));
        Grid.SetColumn(actionText, 1);
        rowGrid.Children.Add(actionText);

        if (brief.Detail.Length > 0) {
            var detailText = Ui.Text(brief.Detail, 12);
            detailText.FontFamily = new FontFamily("Cascadia Code, Consolas, monospace");
            detailText.TextWrapping = TextWrapping.NoWrap;
            detailText.TextTrimming = TextTrimming.CharacterEllipsis;
            detailText.Opacity = 0.7;
            detailText.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(detailText, 2);
            rowGrid.Children.Add(detailText);
        }

        if (addedLines > 0 || removedLines > 0) {
            var diffBadge = RenderDiffBadge(addedLines, removedLines);
            Grid.SetColumn(diffBadge, 3);
            rowGrid.Children.Add(diffBadge);
        }

        if (brief.Failed) {
            var failBadge = Ui.Text("失败", 11.5);
            failBadge.FontWeight = new Windows.UI.Text.FontWeight(600);
            failBadge.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 224, 122, 0));
            failBadge.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(failBadge, 4);
            rowGrid.Children.Add(failBadge);
        }

        var chevron = Ui.FluentGlyph("\uE76C", 10);
        chevron.Opacity = 0.55;
        Grid.SetColumn(chevron, 5);
        rowGrid.Children.Add(chevron);

        var headerBtn = new Button {
            Content = rowGrid,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 5, 8, 5),
            MinHeight = 28,
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0)
        };

        var detailHost = new Border();
        var detailSurface = Ui.Surface(detailHost, "LayerFillColorAltBrush", new Thickness(12, 9, 12, 10), 8);
        detailSurface.Margin = new Thickness(22, 4, 0, 6);
        detailSurface.Visibility = Visibility.Collapsed;

        var capturedTool = tool;
        headerBtn.Click += (_, _) => {
            expanded = !expanded;
            chevron.Glyph = expanded ? "\uE70E" : "\uE76C";
            if (expanded && !loaded) {
                loaded = true;
                detailHost.Child = RenderToolDetails(capturedTool);
            }
            detailSurface.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        };

        var container = Ui.Stack(headerBtn, detailSurface);
        container.Spacing = 0;
        return container;
    }

    private static UIElement RenderToolGroup(TimelineSection section, bool defaultExpanded) {
        var expanded = defaultExpanded;
        var loaded = defaultExpanded;
        var tools = section.Tools;
        var active = tools.Any(t => TimelinePresentation.DescribeTool(t).Active);
        var hasError = tools.Any(t => t.IsError == true);

        var headerGrid = new Grid { ColumnSpacing = 8, HorizontalAlignment = HorizontalAlignment.Stretch };
        headerGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        UIElement iconEl;
        if (active) {
            iconEl = new ProgressRing { Width = 14, Height = 14, IsActive = true, VerticalAlignment = VerticalAlignment.Center };
        } else if (hasError) {
            var warn = Ui.FluentGlyph("\uE7BA", 13);
            warn.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 224, 122, 0));
            iconEl = warn;
        } else {
            var hammer = Ui.FluentGlyph("\uE90F", 13);
            hammer.Opacity = 0.85;
            iconEl = hammer;
        }
        headerGrid.Children.Add(iconEl);

        var titleText = Ui.Text($"执行步骤 · {tools.Length} 项", 12.5);
        titleText.FontWeight = new Windows.UI.Text.FontWeight(600);
        if (hasError) titleText.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 224, 122, 0));

        var previewText = Ui.Caption(TimelinePresentation.ToolGroupPreview(tools));
        previewText.FontSize = 11.5;
        previewText.TextWrapping = TextWrapping.NoWrap;
        previewText.TextTrimming = TextTrimming.CharacterEllipsis;
        previewText.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;

        var titleStack = Ui.Stack(titleText, previewText);
        titleStack.Spacing = 2;
        Grid.SetColumn(titleStack, 1);
        headerGrid.Children.Add(titleStack);

        var chevron = Ui.FluentGlyph(expanded ? "\uE70E" : "\uE70D", 10.5);
        chevron.Opacity = 0.6;
        Grid.SetColumn(chevron, 2);
        headerGrid.Children.Add(chevron);

        var toggleBtn = new Button {
            Content = headerGrid,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 5, 8, 5),
            MinHeight = 30,
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0)
        };

        var rowsStack = Ui.Stack();
        rowsStack.Spacing = 2;
        rowsStack.Margin = new Thickness(6, 0, 0, 0);

        var railBar = new Border {
            Width = 1.5,
            CornerRadius = new CornerRadius(1),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(64, 128, 128, 128)),
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(12, 2, 0, 2)
        };
        var rowsFrame = new Grid { ColumnSpacing = 4 };
        rowsFrame.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        rowsFrame.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        rowsFrame.Children.Add(railBar);
        Grid.SetColumn(rowsStack, 1);
        rowsFrame.Children.Add(rowsStack);
        rowsFrame.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;

        void PopulateRows() {
            foreach (var tool in tools) {
                rowsStack.Children.Add(RenderToolActionRow(tool));
            }
        }
        if (loaded) PopulateRows();

        toggleBtn.Click += (_, _) => {
            expanded = !expanded;
            chevron.Glyph = expanded ? "\uE70E" : "\uE70D";
            previewText.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
            if (expanded && !loaded) {
                loaded = true;
                PopulateRows();
            }
            rowsFrame.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        };

        var groupStack = Ui.Stack(toggleBtn, rowsFrame);
        groupStack.Spacing = 2;
        return groupStack;
    }

    private UIElement RenderTimelineSection(TimelineSection section, bool defaultExpandTools, bool expandThinkingByDefault) => section.Kind switch {
        TimelineSectionKind.Thinking => RenderThinkingCard(section.Text, expandThinkingByDefault),
        TimelineSectionKind.Step => RenderStepCard(section.Text, expandThinkingByDefault),
        TimelineSectionKind.Guidance => RenderGuidanceCard(section.Text),
        TimelineSectionKind.ToolGroup => RenderToolGroup(section, defaultExpandTools),
        _ => new Grid()
    };

    private UIElement RenderTimelineSections(TimelineSection[] sections, bool isRunning, bool expandAllThinking, int maxInlineSections) {
        var stack = Ui.Stack();
        stack.Spacing = 10;
        var inlineStart = maxInlineSections > 0 && sections.Length > maxInlineSections
            ? sections.Length - Math.Max(6, maxInlineSections / 2)
            : 0;
        if (inlineStart > 0) {
            var early = sections.Take(inlineStart).ToArray();
            var earlyToolCount = early.Where(s => s.Kind == TimelineSectionKind.ToolGroup).Sum(s => s.Tools.Length);
            var earlyThinkCount = early.Count(s => s.Kind == TimelineSectionKind.Thinking);
            var parts = new List<string>();
            if (earlyThinkCount > 0) parts.Add($"{earlyThinkCount} 段思考");
            if (earlyToolCount > 0) parts.Add($"{earlyToolCount} 项执行");
            var label = parts.Count > 0
                ? $"展开更早的过程（{string.Join(" · ", parts)}）"
                : $"展开更早的 {early.Length} 组过程";
            stack.Children.Add(LazyExpander(
                label,
                () => {
                    var earlyStack = Ui.Stack();
                    earlyStack.Spacing = 10;
                    foreach (var s in early) {
                        var expandTools = expandAllThinking || s.Tools.Length <= 6;
                        earlyStack.Children.Add(RenderTimelineSection(s, expandTools, expandAllThinking));
                    }
                    return earlyStack;
                },
                10));
        }

        for (var i = inlineStart; i < sections.Length; i++) {
            var s = sections[i];
            var expandTools = isRunning || expandAllThinking || s.Tools.Length <= 6;
            stack.Children.Add(RenderTimelineSection(s, expandTools, expandAllThinking));
        }
        return stack;
    }

    private UIElement RenderSettledProcessSummary(TimelineSection[] sections) {
        var summary = TimelinePresentation.SummarizeSettled(sections);
        var hasError = summary.FailedCount > 0;
        var expanded = false;
        var loaded = false;

        var headerGrid = new Grid { ColumnSpacing = 8, HorizontalAlignment = HorizontalAlignment.Stretch };
        headerGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        var icon = Ui.FluentGlyph(hasError ? "\uE7BA" : "\uE90F", 12);
        if (hasError) icon.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 224, 122, 0));
        else icon.Opacity = 0.72;
        headerGrid.Children.Add(icon);

        var titleText = Ui.Text(summary.Title, 12.5);
        titleText.FontWeight = new Windows.UI.Text.FontWeight(500);
        titleText.Opacity = hasError ? 1.0 : 0.78;
        titleText.TextWrapping = TextWrapping.NoWrap;
        titleText.TextTrimming = TextTrimming.CharacterEllipsis;
        titleText.VerticalAlignment = VerticalAlignment.Center;
        if (hasError) titleText.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 224, 122, 0));
        Grid.SetColumn(titleText, 1);
        headerGrid.Children.Add(titleText);

        var toggleHint = Ui.Caption("展开过程");
        toggleHint.FontSize = 11.5;
        toggleHint.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(toggleHint, 2);
        headerGrid.Children.Add(toggleHint);

        var chevron = Ui.FluentGlyph("\uE70D", 10);
        chevron.Opacity = 0.55;
        Grid.SetColumn(chevron, 3);
        headerGrid.Children.Add(chevron);

        var toggleBtn = new Button {
            Content = headerGrid,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 6, 10, 6),
            MinHeight = 30,
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0)
        };
        var headerCard = Ui.Surface(toggleBtn, "LayerFillColorAltBrush", new Thickness(0), 9);

        var bodyHost = new Border { Visibility = Visibility.Collapsed };
        var capturedSections = sections;
        toggleBtn.Click += (_, _) => {
            expanded = !expanded;
            chevron.Glyph = expanded ? "\uE70E" : "\uE70D";
            toggleHint.Text = expanded ? "收起过程" : "展开过程";
            if (expanded && !loaded) {
                loaded = true;
                bodyHost.Child = RenderTimelineSections(capturedSections, isRunning: false, expandAllThinking: false, maxInlineSections: 0);
            }
            bodyHost.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        };

        var container = Ui.Stack(headerCard, bodyHost);
        container.Spacing = 8;
        return container;
    }

    private static (string DirPrefix, string FileName) SplitDisplayPath(string rawPath, string fallback) {
        var normalized = (rawPath ?? "").Replace('\\', '/').Trim();
        if (normalized.Length == 0) normalized = fallback;
        // Strip leading workspace mount prefixes like /home/ubuntu/test/ so relative path is crisp
        var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return ("", fallback);
        var fileName = parts[^1];
        if (parts.Length == 1) return ("", fileName);
        var takeDirs = parts.Length > 4 ? parts[^4..^1] : parts[..^1];
        return (string.Join('/', takeDirs) + "/", fileName);
    }

    private static UIElement? RenderBottomFileChangesCard(TimelineSection[] sections) {
        var summary = TimelinePresentation.SummarizeSettled(sections);
        if (summary.FileChanges.Length == 0) return null;

        // Header row matching reference: [±] icon badge | "已编辑 N 个文件" + "+X -Y" | [查看变更] pill button
        var headerGrid = new Grid { ColumnSpacing = 12, Padding = new Thickness(14, 12, 14, 12), HorizontalAlignment = HorizontalAlignment.Stretch };
        headerGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        var plusMinus = Ui.Text("±", 13);
        plusMinus.FontWeight = new Windows.UI.Text.FontWeight(600);
        plusMinus.HorizontalAlignment = HorizontalAlignment.Center;
        plusMinus.VerticalAlignment = VerticalAlignment.Center;
        plusMinus.Opacity = 0.78;
        var innerSquare = new Border {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1.3),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(140, 128, 128, 128)),
            Child = plusMinus,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var iconBadge = Ui.Surface(innerSquare, "LayerFillColorAltBrush", new Thickness(0), 9, bordered: false);
        iconBadge.Width = 36;
        iconBadge.Height = 36;
        iconBadge.VerticalAlignment = VerticalAlignment.Center;
        headerGrid.Children.Add(iconBadge);

        var titleText = Ui.Text($"已编辑 {summary.FileChanges.Length} 个文件", 14);
        titleText.FontWeight = new Windows.UI.Text.FontWeight(600);
        var totalDiff = RenderDiffBadge(summary.TotalAdded, summary.TotalRemoved, alwaysShowBoth: true, fontSize: 12.5);
        var titleStack = Ui.Stack(titleText, totalDiff);
        titleStack.Spacing = 2;
        titleStack.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(titleStack, 1);
        headerGrid.Children.Add(titleStack);

        var allExpanded = false;
        var rowTogglers = new List<Action<bool>>();

        var viewChangesLabel = Ui.Text("查看变更", 12.5);
        viewChangesLabel.FontWeight = new Windows.UI.Text.FontWeight(500);
        var viewChangesBtn = new Button {
            Content = viewChangesLabel,
            Height = 32,
            MinHeight = 32,
            Padding = new Thickness(14, 4, 14, 4),
            CornerRadius = new CornerRadius(16),
            VerticalAlignment = VerticalAlignment.Center
        };
        viewChangesBtn.Click += (_, _) => {
            allExpanded = !allExpanded;
            viewChangesLabel.Text = allExpanded ? "收起变更" : "查看变更";
            foreach (var toggle in rowTogglers) toggle(allExpanded);
        };
        Grid.SetColumn(viewChangesBtn, 2);
        headerGrid.Children.Add(viewChangesBtn);

        var filesList = Ui.Stack();
        filesList.Spacing = 0;
        filesList.Padding = new Thickness(0, 4, 0, 4);

        foreach (var change in summary.FileChanges.Take(12)) {
            var fileExpanded = false;
            var fileLoaded = false;

            var fGrid = new Grid { ColumnSpacing = 12, HorizontalAlignment = HorizontalAlignment.Stretch };
            fGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            fGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

            var (dirPrefix, fileName) = SplitDisplayPath(change.Path, change.DisplayName);
            var pathTb = new TextBlock {
                FontSize = 13.5,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (dirPrefix.Length > 0) {
                pathTb.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run {
                    Text = dirPrefix,
                    Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(140, 128, 128, 128))
                });
            }
            pathTb.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run {
                Text = fileName,
                FontWeight = new Windows.UI.Text.FontWeight(500)
            });
            fGrid.Children.Add(pathTb);

            var fDiff = RenderDiffBadge(change.Added, change.Removed, alwaysShowBoth: true, fontSize: 13);
            Grid.SetColumn(fDiff, 1);
            fGrid.Children.Add(fDiff);

            var fBtn = new Button {
                Content = fGrid,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(16, 9, 16, 9),
                MinHeight = 36,
                CornerRadius = new CornerRadius(0),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0)
            };

            var diffHost = new Border { Visibility = Visibility.Collapsed };
            var capturedTools = change.Tools;
            void SetExpanded(bool state) {
                fileExpanded = state;
                if (fileExpanded && !fileLoaded) {
                    fileLoaded = true;
                    var merged = new List<DiffLine>();
                    foreach (var t in capturedTools) {
                        var (_, _, dl) = TimelinePresentation.ComputeToolDiff(t);
                        if (dl.Length > 0) merged.AddRange(dl);
                    }
                    diffHost.Child = merged.Count > 0
                        ? RenderUnifiedDiffView([.. merged])
                        : RenderToolDetails(capturedTools[^1]);
                }
                diffHost.Visibility = fileExpanded ? Visibility.Visible : Visibility.Collapsed;
            }
            rowTogglers.Add(SetExpanded);
            fBtn.Click += (_, _) => SetExpanded(!fileExpanded);

            filesList.Children.Add(fBtn);
            filesList.Children.Add(diffHost);
        }

        if (summary.FileChanges.Length > 12) {
            var more = Ui.Caption($"另有 {summary.FileChanges.Length - 12} 个文件变更，可展开上方过程查看全部");
            more.Margin = new Thickness(16, 4, 16, 8);
            filesList.Children.Add(more);
        }

        var cardStack = Ui.Stack(headerGrid, Ui.Divider(), filesList);
        cardStack.Spacing = 0;
        return Ui.Surface(cardStack, "CardBackgroundFillColorDefaultBrush", new Thickness(0), 14, bordered: true);
    }

    private static string MessageFingerprint(ChatMessage message, bool isRunningHere) {
        var sb = new System.Text.StringBuilder(160);
        sb.Append(message.Id).Append('|').Append(message.Role).Append('|').Append(isRunningHere ? '1' : '0').Append('|');
        sb.Append(message.Text?.Length ?? 0).Append(':').Append(message.Text?.GetHashCode(StringComparison.Ordinal) ?? 0).Append('|');
        sb.Append(message.FinalText?.Length ?? 0).Append(':').Append(message.FinalText?.GetHashCode(StringComparison.Ordinal) ?? 0).Append('|');
        var steps = message.Steps;
        if (steps is { Length: > 0 }) {
            sb.Append('S').Append(steps.Length).Append(':');
            long totalLen = 0;
            foreach (var st in steps) totalLen += (st.Text?.Length ?? 0) + (st.Thinking?.Length ?? 0);
            var last = steps[^1];
            sb.Append(totalLen).Append(':').Append(last.Index).Append(':').Append(last.Text?.GetHashCode(StringComparison.Ordinal) ?? 0).Append(':').Append(last.Thinking?.GetHashCode(StringComparison.Ordinal) ?? 0);
        }
        var tools = message.Tools;
        if (tools is { Length: > 0 }) {
            sb.Append("|T").Append(tools.Length).Append(':');
            foreach (var t in tools) {
                sb.Append(t.Id).Append(',').Append(t.State).Append(',').Append(t.IsError == true ? 'E' : 'O').Append(',').Append(t.Output?.Length ?? 0).Append(';');
            }
        }
        var guidance = message.Guidance;
        if (guidance is { Length: > 0 }) {
            sb.Append("|G").Append(guidance.Length).Append(':').Append(guidance[^1].Id);
        }
        var attachments = message.Attachments;
        if (attachments is { Length: > 0 }) {
            sb.Append("|A").Append(attachments.Length).Append(':').Append(attachments[^1].Path);
        }
        return sb.ToString();
    }

    private UIElement BuildMessageCard(ChatMessage message, bool isRunningHere) {
        var turn = TimelinePresentation.Build(message, isRunningHere);
        var cleanMessageText = turn.FinalAnswer;
        var sections = turn.Sections;

        var hasAttachments = (message.Attachments?.Length ?? 0) > 0;
        if (message.Role != "user" && cleanMessageText.Length == 0 && sections.Length == 0 && !hasAttachments && !isRunningHere) {
            var skippedBanner = Ui.Surface(
                Ui.Caption("上一轮对话已在生成前中断，紧接下一条消息。"),
                "LayerFillColorAltBrush",
                new Thickness(12, 6, 12, 6),
                8);
            skippedBanner.HorizontalAlignment = HorizontalAlignment.Left;
            return skippedBanner;
        }

        var headerGrid = new Grid { ColumnSpacing = 8 };
        headerGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        UIElement roleHeader;
        if (message.Role == "user") {
            roleHeader = Ui.SectionLabel("你");
        } else if (isRunningHere) {
            roleHeader = Ui.Inline(Ui.Logo(17), Ui.Title("AGY", 13.5), new ProgressRing { Width = 12, Height = 12, IsActive = true });
        } else {
            roleHeader = Ui.Inline(Ui.Logo(17), Ui.Title("AGY", 13.5));
        }
        headerGrid.Children.Add(roleHeader);

        var copyPayload = cleanMessageText.Length > 0
            ? cleanMessageText
            : string.Join("\n\n", sections.Where(s => s.Text.Length > 0).Select(s => s.Text));
        Button? copyBtn = null;
        copyBtn = Ui.Icon(Symbol.Copy, "复制消息", () => {
            Copy(copyPayload);
            if (copyBtn is null) return;
            var check = Ui.Glyph(Symbol.Accept, 14);
            copyBtn.Content = check;
            _ = Task.Delay(1400).ContinueWith(_ => DispatcherQueue.TryEnqueue(() => {
                if (copyBtn is not null) copyBtn.Content = Ui.Glyph(Symbol.Copy, 15);
            }));
        });
        copyBtn.Width = 28;
        copyBtn.Height = 28;
        copyBtn.MinWidth = 28;
        copyBtn.MinHeight = 28;
        Grid.SetColumn(copyBtn, 1);
        headerGrid.Children.Add(copyBtn);

        var panel = Ui.Stack(headerGrid);
        panel.Spacing = 10;
        var messageLinks = new List<(string Label, string Link)>();

        if (message.Role == "user") {
            if (cleanMessageText.Length > 0) panel.Children.Add(MessageText(cleanMessageText, messageLinks));
        } else if (isRunningHere) {
            // Ultra-lightweight pseudo-streaming running view: zero Markdown regex / Expander churn while generating!
            // Full rich Markdown + Codex Diff renders ONCE when the turn finishes.
            var recentTools = sections
                .Where(s => s.Kind == TimelineSectionKind.ToolGroup)
                .SelectMany(s => s.Tools)
                .TakeLast(4)
                .ToArray();
            var totalTools = sections.Where(s => s.Kind == TimelineSectionKind.ToolGroup).Sum(s => s.Tools.Length);
            var statusSummary = totalTools > 0 ? $"AGY 正在执行（已进行 {totalTools} 项操作）…" : "AGY 正在思考…";
            var liveStack = new StackPanel { Spacing = 6 };
            liveStack.Children.Add(Ui.Inline(new ProgressRing { Width = 14, Height = 14, IsActive = true }, Ui.Caption(statusSummary)));
            foreach (var t in recentTools) {
                var brief = TimelinePresentation.DescribeTool(t);
                var line = Ui.Caption((brief.Active ? "⟳ " : brief.Failed ? "✕ " : "✓ ") + brief.Combined);
                line.TextWrapping = TextWrapping.NoWrap;
                line.TextTrimming = TextTrimming.CharacterEllipsis;
                liveStack.Children.Add(line);
            }
            panel.Children.Add(Ui.Surface(liveStack, "LayerFillColorAltBrush", new Thickness(12, 8, 12, 8), 10));
            if (cleanMessageText.Length > 0) {
                var liveText = cleanMessageText.Length > 4000 ? "…\n" + cleanMessageText[^4000..] : cleanMessageText;
                panel.Children.Add(Ui.Prose(liveText, 14));
            }
        } else if (work.Presentation == "原版") {
            // 原版：按时间线交错完整展开全部思考、工具步骤、阶段进展与最终答复
            if (sections.Length > 0) {
                panel.Children.Add(RenderTimelineSections(sections, isRunningHere, expandAllThinking: true, maxInlineSections: 0));
            }
            if (cleanMessageText.Length > 0) {
                panel.Children.Add(MessageText(cleanMessageText, messageLinks));
            }
            if (isRunningHere) {
                panel.Children.Add(Ui.Inline(new ProgressRing { Width = 16, Height = 16, IsActive = true }, Ui.Caption("AGY 正在输出…")));
            }
        } else if (work.Presentation is "步骤摘要" or "思考与执行") {
            // 思考与执行（两阶段交错时间线）：
            // 1) 执行中 (isRunningHere == true)：实时按时间线交错展示 思考 -> 执行步骤（逐行工具） -> 思考 -> 执行步骤；
            // 2) 最终结论产出后 (!isRunningHere && cleanMessageText.Length > 0)：上方折叠为精简操作摘要条，中间展示结论，下方展示 Codex 风格增减文件 Diff 列表。
            if (isRunningHere) {
                if (sections.Length > 0) {
                    panel.Children.Add(RenderTimelineSections(sections, isRunning: true, expandAllThinking: false, maxInlineSections: 24));
                }
                if (cleanMessageText.Length > 0) {
                    panel.Children.Add(MessageText(cleanMessageText, messageLinks));
                }
            } else if (cleanMessageText.Length > 0) {
                if (sections.Length > 0) {
                    panel.Children.Add(RenderSettledProcessSummary(sections));
                }
                panel.Children.Add(MessageText(cleanMessageText, messageLinks));
            } else if (sections.Length > 0) {
                panel.Children.Add(RenderTimelineSections(sections, isRunning: false, expandAllThinking: false, maxInlineSections: 16));
                panel.Children.Add(Ui.Caption("本轮未产生额外总结，上方已展示完整思考与执行步骤。"));
            }
        } else {
            // 结论优先：顶部直接展示最终结论，中间交错的思考与执行过程收起在底部折叠面板
            if (cleanMessageText.Length > 0) {
                panel.Children.Add(MessageText(cleanMessageText, messageLinks));
            } else if (isRunningHere) {
                var toolCount = sections.Where(s => s.Kind == TimelineSectionKind.ToolGroup).Sum(s => s.Tools.Length);
                var statusText = toolCount > 0
                    ? $"AGY 正在执行（已完成 {toolCount} 项操作）…"
                    : "AGY 正在思考…";
                panel.Children.Add(Ui.Inline(new ProgressRing { Width = 16, Height = 16, IsActive = true }, Ui.Caption(statusText)));
            }

            if (sections.Length > 0) {
                panel.Children.Add(RenderSettledProcessSummary(sections));
            }
        }

        if (!isRunningHere && message.Role != "user" && sections.Length > 0 && RenderBottomFileChangesCard(sections) is { } fileChangesCard) {
            panel.Children.Add(fileChangesCard);
        }

        if (BuildGroupedArtifacts(messageLinks, message.Attachments ?? []) is { } groupedArtifacts) {
            panel.Children.Add(groupedArtifacts);
        }

        if (message.Role == "user") {
            var bubble = Ui.Surface(panel, "LayerFillColorAltBrush", new Thickness(16, 11, 14, 11), 14, bordered: false);
            bubble.MaxWidth = 720;
            bubble.HorizontalAlignment = HorizontalAlignment.Right;
            return bubble;
        }

        // Codex-style borderless editorial assistant stream (no nested box clutter)
        var assistantFlow = new Border {
            Padding = new Thickness(4, 2, 4, 6),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Child = panel
        };
        return assistantFlow;
    }

    private void RenderMessages() {
        var id = work.Selected?.Id ?? "new";
        if (session != id) { session = id; following = true; }
        var offset = transcript.VerticalOffset;
        var tail = following;
        if (conversationBody.ActualWidth > 32) {
            var targetW = Math.Min(980, Math.Max(280, conversationBody.ActualWidth - 24));
            if (double.IsNaN(messages.Width) || Math.Abs(messages.Width - targetW) >= 1) {
                messages.Width = targetW;
                messages.MaxWidth = targetW;
                messages.HorizontalAlignment = HorizontalAlignment.Center;
            }
        }

        var allMessages = work.Selected?.Messages ?? [];
        var canPatchIncrementally = allMessages.Length > 0
            && renderedSessionId == id
            && renderedPresentation == work.Presentation
            && renderedMessageCache.Count > 0
            && renderedMessageCache.Count <= allMessages.Length
            && messages.Children.Count == renderedMessageCache.Count;

        if (!canPatchIncrementally) {
            renderedMessageCache.Clear();
            messages.Children.Clear();
            renderedSessionId = id;
            renderedPresentation = work.Presentation;
        }

        for (var idx = 0; idx < allMessages.Length; idx++) {
            var message = allMessages[idx];
            var isLast = idx == allMessages.Length - 1;
            var isRunningHere = isLast && work.Selected?.Running == true && message.Role != "user";
            var fp = MessageFingerprint(message, isRunningHere);

            if (idx < renderedMessageCache.Count) {
                if (renderedMessageCache[idx].Fingerprint == fp) {
                    continue;
                }
                var updated = BuildMessageCard(message, isRunningHere);
                renderedMessageCache[idx] = (fp, updated);
                messages.Children[idx] = updated;
            } else {
                var built = BuildMessageCard(message, isRunningHere);
                renderedMessageCache.Add((fp, built));
                messages.Children.Add(built);
            }
        }

        if (allMessages.Length == 0) {
            renderedMessageCache.Clear();
            messages.Children.Clear();
            if (loadingSession) {
                var loadRow = Ui.Inline(new ProgressRing { Width = 18, Height = 18, IsActive = true }, Ui.Title("正在从服务器读取历史对话记录…", 14.5));
                loadRow.Spacing = 10;
                messages.Children.Add(Ui.Card(loadRow, 18, 14));
            } else if (work.Selected is { } emptySession) {
                var emptyTitle = Ui.Title($"历史会话「{emptySession.DisplayName}」暂无消息记录", 15.5);
                var emptyDesc = Ui.Caption($"此会话创建于工作区 {emptySession.Cwd}（模型：{emptySession.Model}），目前在服务器上尚未保存任何对话消息。你可以直接在下方输入框发送消息继续该会话，或使用下方操作。");
                emptyDesc.LineHeight = 20;
                var emptyActions = Ui.Inline(
                    Ui.Action("重新从服务器读取", Symbol.Refresh, () => SelectSessionAsync(emptySession.Id, forceRefresh: true), true),
                    Ui.Action("删除此空会话", Symbol.Delete, () => Run(() => work.DeleteAsync(emptySession))));
                messages.Children.Add(Ui.Card(Ui.Stack(emptyTitle, emptyDesc, emptyActions), 20, 14));
            }
        }

        welcome.Visibility = messages.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        transcript.Visibility = messages.Children.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (tail) {
            ScrollToBottom(true);
        } else {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => {
                var old = rendering;
                rendering = true;
                try {
                    transcript.ChangeView(null, offset, null, true);
                } finally {
                    rendering = old;
                }
            });
        }
    }

    internal static bool IsImageFile(string? nameOrPath, string? mime = null) {
        if (mime?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true) return true;
        if (string.IsNullOrWhiteSpace(nameOrPath)) return false;
        var clean = nameOrPath.Split('#', '?')[0];
        var ext = Path.GetExtension(clean).ToLowerInvariant();
        return ext is ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" or ".bmp";
    }

    private string? ResolveRemotePath(string link) {
        if (string.IsNullOrWhiteSpace(link)) return null;
        var cleanLink = link.Split('#')[0];
        if (Uri.TryCreate(cleanLink, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https") return null;
        if (cleanLink.StartsWith("file://", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(cleanLink, UriKind.Absolute, out var file) && string.IsNullOrEmpty(file.Host))
            return Uri.UnescapeDataString(file.AbsolutePath);
        if (cleanLink.StartsWith("sandbox:", StringComparison.OrdinalIgnoreCase))
            return Uri.UnescapeDataString(cleanLink[8..]);
        if (cleanLink.StartsWith('/'))
            return Uri.UnescapeDataString(cleanLink);
        if (!cleanLink.Contains(':'))
            return work.Settings.Workspace.TrimEnd('/') + "/" + Uri.UnescapeDataString(cleanLink);
        return null;
    }

    private UIElement? BuildGroupedArtifacts(List<(string Label, string Link)> links, Attachment[] attachments) {
        var imageItems = new List<(string DisplayName, string RemotePath)>();
        var seenImages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fileButtons = new List<UIElement>();
        var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var a in attachments) {
            if (a.Path is not { Length: > 0 } path) continue;
            if (IsImageFile(a.Name, a.Mime)) {
                if (seenImages.Add(path)) imageItems.Add((a.Name, path));
            } else {
                if (!seenTargets.Add(path)) continue;
                var capturedPath = path;
                var capturedName = a.Name;
                var isDir = a.Mime == "inode/directory";
                fileButtons.Add(Ui.ToolbarButton(
                    (isDir ? "@ " : "") + capturedName,
                    isDir ? Symbol.Folder : Symbol.Download,
                    capturedPath,
                    () => Run(async () => {
                        if (isDir) {
                            shell.Navigate("files");
                            await files.ShowFolderAsync(capturedPath);
                        } else {
                            await SaveRemoteAsync(capturedPath, capturedName);
                        }
                    })));
            }
        }

        foreach (var (rawLabel, rawLink) in links) {
            var remotePath = ResolveRemotePath(rawLink);
            if (remotePath is not null && IsImageFile(remotePath, null)) {
                if (seenImages.Add(remotePath)) {
                    var imgName = string.IsNullOrWhiteSpace(rawLabel) ? Path.GetFileName(remotePath) : rawLabel.Trim('`', ' ');
                    imageItems.Add((imgName, remotePath));
                }
            }
        }

        if (imageItems.Count == 0 && fileButtons.Count == 0) return null;

        var container = Ui.Stack();
        container.Spacing = 10;

        if (imageItems.Count > 0) {
            var imageWrap = Ui.Wrap(10, 10);
            foreach (var (displayName, remotePath) in imageItems) {
                imageWrap.Children.Add(CreateImageThumbnailCard(remotePath, displayName));
            }
            container.Children.Add(imageWrap);
        }

        if (fileButtons.Count > 0) {
            container.Children.Add(Ui.Wrap(8, 8, fileButtons.ToArray()));
        }

        return container;
    }

    private UIElement CreateImageThumbnailCard(string remotePath, string displayName) {
        var previewFrame = new Grid {
            MinWidth = 140,
            MinHeight = 84,
            MaxWidth = 520,
            MaxHeight = 360,
            CornerRadius = new CornerRadius(8)
        };
        var placeholder = Ui.Stack(
            Ui.Glyph(Symbol.Pictures, 22),
            Ui.Caption("点击预览完整大图"));
        placeholder.Spacing = 4;
        placeholder.HorizontalAlignment = HorizontalAlignment.Center;
        placeholder.VerticalAlignment = VerticalAlignment.Center;
        placeholder.Opacity = 0.65;

        var image = new Image {
            Stretch = Stretch.Uniform,
            MaxWidth = 520,
            MaxHeight = 360,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        previewFrame.Children.Add(placeholder);
        previewFrame.Children.Add(image);

        var thumbBox = Ui.Surface(previewFrame, "LayerFillColorDefaultBrush", new Thickness(4), 8);

        var titleText = Ui.Text(displayName, 12);
        titleText.TextWrapping = TextWrapping.NoWrap;
        titleText.TextTrimming = TextTrimming.CharacterEllipsis;
        var bottomRow = new Grid { ColumnSpacing = 6, MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Stretch };
        bottomRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        bottomRow.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        bottomRow.Children.Add(Ui.FluentGlyph("\uE8B9", 12));
        Grid.SetColumn(titleText, 1);
        bottomRow.Children.Add(titleText);

        var cardBody = Ui.Stack(thumbBox, bottomRow);
        cardBody.Spacing = 6;

        var cardButton = Ui.Button(displayName, () => Run(() => PreviewImageAsync(remotePath, displayName)));
        cardButton.Content = cardBody;
        cardButton.Padding = new Thickness(8, 8, 8, 7);
        cardButton.CornerRadius = new CornerRadius(10);
        ToolTipService.SetToolTip(cardButton, $"点击全屏完整预览（无裁切）：{displayName}");

        if (!uiCheck) {
            _ = LoadImageThumbnailAsync(remotePath, image, placeholder);
        }

        return cardButton;
    }

    private async Task LoadImageThumbnailAsync(string remotePath, Image targetImage, UIElement placeholder) {
        var localFile = await work.GetCachedImageFileAsync(remotePath);
        if (string.IsNullOrWhiteSpace(localFile) || !File.Exists(localFile)) return;
        DispatcherQueue.TryEnqueue(() => {
            try {
                var bmp = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
                bmp.UriSource = new Uri(localFile);
                targetImage.Source = bmp;
                placeholder.Visibility = Visibility.Collapsed;
                if (following) ScrollToBottom(true);
            } catch { }
        });
    }

    private void CloseImageOverlay() {
        if (activeImageOverlay is not null) {
            root.Children.Remove(activeImageOverlay);
            activeImageOverlay = null;
        }
    }

    internal async Task PreviewImageAsync(string remotePath, string displayName) {
        var localFile = await work.GetCachedImageFileAsync(remotePath);
        if (string.IsNullOrWhiteSpace(localFile) || !File.Exists(localFile)) {
            await SaveRemoteAsync(remotePath, displayName);
            return;
        }

        CloseImageOverlay();

        var overlay = new Grid {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(240, 10, 12, 16)),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        Grid.SetRowSpan(overlay, 2);
        Canvas.SetZIndex(overlay, 1200);

        var bmp = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(localFile));
        var dimCaption = Ui.Text("适应窗口", 12);
        dimCaption.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(180, 255, 255, 255));
        dimCaption.VerticalAlignment = VerticalAlignment.Center;

        var fitImg = new Image {
            Source = bmp,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(32, 64, 32, 76)
        };

        var zoomImg = new Image {
            Source = bmp,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var zoomViewer = new ScrollViewer {
            Content = zoomImg,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(24, 60, 24, 72),
            Visibility = Visibility.Collapsed
        };

        int pixelW = 1280, pixelH = 720;
        double zoomScale = 1.0;
        bool isFitMode = true;

        void UpdateViewMode() {
            if (isFitMode) {
                fitImg.Visibility = Visibility.Visible;
                zoomViewer.Visibility = Visibility.Collapsed;
                dimCaption.Text = pixelW > 0 && pixelH > 0
                    ? $"{pixelW} × {pixelH}  ·  适应窗口"
                    : "适应窗口";
            } else {
                fitImg.Visibility = Visibility.Collapsed;
                zoomViewer.Visibility = Visibility.Visible;
                zoomImg.Width = Math.Max(64, Math.Round(pixelW * zoomScale));
                zoomImg.Height = Math.Max(64, Math.Round(pixelH * zoomScale));
                dimCaption.Text = $"{pixelW} × {pixelH}  ·  {Math.Round(zoomScale * 100)}%";
            }
        }

        bmp.ImageOpened += (_, _) => {
            if (bmp.PixelWidth > 0 && bmp.PixelHeight > 0) {
                pixelW = bmp.PixelWidth;
                pixelH = bmp.PixelHeight;
                UpdateViewMode();
            }
        };

        Button MakeLightPillBtn(string text, string tip, Action onClick) {
            var lbl = Ui.Text(text, 12.5);
            lbl.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(235, 255, 255, 255));
            lbl.FontWeight = new Windows.UI.Text.FontWeight(500);
            var b = new Button {
                Content = lbl,
                Height = 30,
                MinHeight = 30,
                Padding = new Thickness(12, 3, 12, 3),
                CornerRadius = new CornerRadius(15),
                BorderThickness = new Thickness(0),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent)
            };
            b.Click += (_, _) => onClick();
            ToolTipService.SetToolTip(b, tip);
            return b;
        }

        var fitBtn = MakeLightPillBtn("适应", "适应窗口完整显示", () => { isFitMode = true; UpdateViewMode(); });
        var actualBtn = MakeLightPillBtn("1:1", "按原始像素 100% 显示", () => { isFitMode = false; zoomScale = 1.0; UpdateViewMode(); });
        var zoomOutBtn = MakeLightPillBtn("−", "缩小", () => { isFitMode = false; zoomScale = Math.Clamp(zoomScale * 0.8, 0.2, 5.0); UpdateViewMode(); });
        var zoomInBtn = MakeLightPillBtn("+", "放大", () => { isFitMode = false; zoomScale = Math.Clamp(zoomScale * 1.25, 0.2, 5.0); UpdateViewMode(); });
        var saveBtn = MakeLightPillBtn("保存", "另存为本地文件", () => Run(() => SaveRemoteAsync(remotePath, displayName)));

        var stageGrid = new Grid {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(1, 0, 0, 0))
        };
        stageGrid.Tapped += (_, e) => {
            if (ReferenceEquals(e.OriginalSource, stageGrid)) CloseImageOverlay();
        };
        stageGrid.DoubleTapped += (_, _) => {
            isFitMode = !isFitMode;
            if (!isFitMode) zoomScale = 1.0;
            UpdateViewMode();
        };
        stageGrid.PointerWheelChanged += (_, e) => {
            var delta = e.GetCurrentPoint(stageGrid).Properties.MouseWheelDelta;
            if (delta == 0) return;
            isFitMode = false;
            zoomScale = Math.Clamp(zoomScale * (delta > 0 ? 1.15 : 0.87), 0.2, 5.0);
            UpdateViewMode();
            e.Handled = true;
        };
        stageGrid.Children.Add(fitImg);
        stageGrid.Children.Add(zoomViewer);
        overlay.Children.Add(stageGrid);

        // Minimal translucent top chrome
        var titleLbl = Ui.Text(displayName, 13.5);
        titleLbl.FontWeight = new Windows.UI.Text.FontWeight(600);
        titleLbl.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(245, 255, 255, 255));
        titleLbl.TextWrapping = TextWrapping.NoWrap;
        titleLbl.TextTrimming = TextTrimming.CharacterEllipsis;
        var titleStack = Ui.Inline(titleLbl, dimCaption);
        titleStack.Spacing = 12;

        var closeGlyph = Ui.FluentGlyph("\uE711", 13);
        closeGlyph.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(235, 255, 255, 255));
        var closeBtn = new Button {
            Content = closeGlyph,
            Width = 34,
            Height = 34,
            MinWidth = 34,
            MinHeight = 34,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(17),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(40, 255, 255, 255)),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(140, 30, 32, 38))
        };
        closeBtn.Click += (_, _) => CloseImageOverlay();
        ToolTipService.SetToolTip(closeBtn, "关闭 (Esc)");

        var topBar = new Grid {
            Padding = new Thickness(22, 16, 22, 10),
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topBar.Children.Add(titleStack);
        Grid.SetColumn(closeBtn, 1);
        topBar.Children.Add(closeBtn);
        overlay.Children.Add(topBar);

        // Floating centered bottom glass pill dock
        var dockRow = Ui.Inline(fitBtn, actualBtn, zoomOutBtn, zoomInBtn, saveBtn);
        dockRow.Spacing = 2;
        var bottomDock = new Border {
            Child = dockRow,
            Padding = new Thickness(8, 5, 8, 5),
            CornerRadius = new CornerRadius(20),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(212, 26, 28, 34)),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(38, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 20)
        };
        overlay.Children.Add(bottomDock);

        activeImageOverlay = overlay;
        root.Children.Add(overlay);
    }

    private bool TryHandleClipboardAttachmentPaste() {
        if (!work.Connected || busy || work.Pending is not null) return false;
        try {
            var dataView = Clipboard.GetContent();
            if (dataView.Contains(StandardDataFormats.StorageItems)) {
                Run(() => PasteClipboardAsync(dataView, true));
                return true;
            }
            if (dataView.Contains(StandardDataFormats.Bitmap) && !dataView.Contains(StandardDataFormats.Text)) {
                Run(() => PasteClipboardAsync(dataView, true));
                return true;
            }
        } catch { }
        return false;
    }

    private async Task PasteClipboardAsync(DataPackageView dataView, bool forceImageOrFile = false) {
        if (dataView.Contains(StandardDataFormats.StorageItems)) {
            var items = await dataView.GetStorageItemsAsync();
            if (items.Count > 8) throw new InvalidOperationException("每批最多粘贴 8 个文件。");
            foreach (var item in items) {
                if (item is not StorageFile file) throw new InvalidOperationException("本地文件夹请先压缩；服务器目录可直接 @ 引用。");
                await work.UploadAsync(file.Path, true);
            }
            return;
        }
        if (dataView.Contains(StandardDataFormats.Bitmap)) {
            var streamRef = await dataView.GetBitmapAsync();
            using var bmpStream = await streamRef.OpenReadAsync();
            var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(bmpStream);
            var softBmp = await decoder.GetSoftwareBitmapAsync(
                Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
                Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied);
            var tempDir = Path.Combine(Path.GetTempPath(), "AGY-PC-Paste");
            Directory.CreateDirectory(tempDir);
            var fileName = $"粘贴图片-{DateTime.Now:HHmmss}-{Guid.NewGuid().ToString("N")[..4]}.png";
            var folder = await StorageFolder.GetFolderFromPathAsync(tempDir);
            var outFile = await folder.CreateFileAsync(fileName, CreationCollisionOption.ReplaceExisting);
            using (var outStream = await outFile.OpenAsync(FileAccessMode.ReadWrite)) {
                var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, outStream);
                encoder.SetSoftwareBitmap(softBmp);
                await encoder.FlushAsync();
            }
            try {
                await work.UploadAsync(outFile.Path, true);
            } finally {
                try { if (File.Exists(outFile.Path)) File.Delete(outFile.Path); } catch { }
            }
            return;
        }
        if (forceImageOrFile) {
            throw new InvalidOperationException("剪贴板中当前没有可粘贴的截图或文件。可先截图（Win+Shift+S）或复制图片后再按 Ctrl+V。");
        }
    }

    private TextBlock RenderMarkdownInlines(string raw, List<(string Label, string Link)> localLinks, double fontSize = 14, bool boldBase = false) {
        var tb = new TextBlock {
            FontSize = fontSize,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            LineHeight = Math.Round(fontSize * 1.62)
        };
        if (boldBase) tb.FontWeight = new Windows.UI.Text.FontWeight(600);

        int pos = 0;
        try {
            foreach (System.Text.RegularExpressions.Match m in MarkdownInlineTokenRegex.Matches(raw)) {
                if (m.Index > pos) {
                    tb.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = Ui.Sanitize(raw[pos..m.Index]) });
                }
                if (m.Groups["link"].Success) {
                    var label = m.Groups["label"].Value;
                    var link = m.Groups["url"].Value.Trim();
                    localLinks.Add((label, link));
                    var display = string.IsNullOrWhiteSpace(label) ? link : label;
                    var hl = new Microsoft.UI.Xaml.Documents.Hyperlink {
                        UnderlineStyle = Microsoft.UI.Xaml.Documents.UnderlineStyle.Single
                    };
                    var capturedLink = link;
                    var capturedLabel = display;
                    hl.Click += (_, _) => RunNonBlocking(() => OpenLinkAsync(capturedLink, capturedLabel));
                    if (display.StartsWith('`') && display.EndsWith('`') && display.Length > 2) {
                        hl.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run {
                            Text = Ui.Sanitize(display[1..^1]),
                            FontFamily = new FontFamily("Cascadia Code, Consolas, monospace"),
                            FontWeight = new Windows.UI.Text.FontWeight(600)
                        });
                    } else if (display.StartsWith("**") && display.EndsWith("**") && display.Length > 4) {
                        hl.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run {
                            Text = Ui.Sanitize(display[2..^2]),
                            FontWeight = new Windows.UI.Text.FontWeight(700)
                        });
                    } else {
                        hl.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = Ui.Sanitize(display) });
                    }
                    tb.Inlines.Add(hl);
                } else if (m.Groups["bareurl"].Success) {
                    var url = m.Groups["bareurl"].Value;
                    var trimmedUrl = url.TrimEnd('.', ',', ';', ':', '!', '?', '）', '。', '，');
                    var trailing = url[trimmedUrl.Length..];
                    localLinks.Add((trimmedUrl, trimmedUrl));
                    var hl = new Microsoft.UI.Xaml.Documents.Hyperlink {
                        UnderlineStyle = Microsoft.UI.Xaml.Documents.UnderlineStyle.Single
                    };
                    var capturedUrl = trimmedUrl;
                    hl.Click += (_, _) => RunNonBlocking(() => OpenLinkAsync(capturedUrl, capturedUrl));
                    hl.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = Ui.Sanitize(trimmedUrl) });
                    tb.Inlines.Add(hl);
                    if (trailing.Length > 0) {
                        tb.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = Ui.Sanitize(trailing) });
                    }
                } else if (m.Groups["code"].Success) {
                    var token = m.Value;
                    tb.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run {
                        Text = Ui.Sanitize(token[1..^1]),
                        FontFamily = new FontFamily("Cascadia Code, Consolas, monospace"),
                        FontWeight = new Windows.UI.Text.FontWeight(600)
                    });
                } else if (m.Groups["bold"].Success) {
                    var token = m.Value[2..^2].Replace("`", "");
                    tb.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run {
                        Text = Ui.Sanitize(token),
                        FontWeight = new Windows.UI.Text.FontWeight(700)
                    });
                } else if (m.Groups["strike"].Success) {
                    var token = m.Value;
                    tb.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run {
                        Text = Ui.Sanitize(token[2..^2]),
                        TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough
                    });
                } else if (m.Groups["italic"].Success) {
                    var token = m.Value;
                    tb.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run {
                        Text = Ui.Sanitize(token[1..^1]),
                        FontStyle = Windows.UI.Text.FontStyle.Italic
                    });
                } else {
                    tb.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = Ui.Sanitize(m.Value) });
                }
                pos = m.Index + m.Length;
            }
        } catch (System.Text.RegularExpressions.RegexMatchTimeoutException) {
            tb.Inlines.Clear();
            pos = 0;
        }
        if (pos < raw.Length) {
            tb.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = Ui.Sanitize(raw[pos..]) });
        }
        return tb;
    }

    private static string[]? SplitMarkdownTableRow(string line) {
        var trimmed = line.Trim();
        if (!trimmed.Contains('|')) return null;
        if (trimmed.StartsWith('|')) trimmed = trimmed[1..];
        if (trimmed.EndsWith('|')) trimmed = trimmed[..^1];
        return trimmed.Split('|').Select(c => c.Trim()).ToArray();
    }

    private static TextAlignment[]? ParseMarkdownTableDelimiter(string line) {
        var cells = SplitMarkdownTableRow(line);
        if (cells is null || cells.Length == 0) return null;
        var aligns = new TextAlignment[cells.Length];
        for (int i = 0; i < cells.Length; i++) {
            var c = cells[i].Trim();
            if (c.Length < 3) return null;
            var core = c.Trim(':');
            if (core.Length < 3 || core.Any(ch => ch != '-')) return null;
            bool left = c.StartsWith(':'), right = c.EndsWith(':');
            aligns[i] = left && right ? TextAlignment.Center : right ? TextAlignment.Right : TextAlignment.Left;
        }
        return aligns;
    }

    private UIElement RenderMarkdownTable(string[] headers, TextAlignment[] alignments, List<string[]> rows, List<(string Label, string Link)> localLinks) {
        int cols = Math.Max(headers.Length, alignments.Length);
        var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        for (int c = 0; c < cols; c++) {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int r = 0; r < rows.Count; r++) {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        for (int c = 0; c < cols; c++) {
            var hText = c < headers.Length ? headers[c] : "";
            var align = c < alignments.Length ? alignments[c] : TextAlignment.Left;
            var tb = RenderMarkdownInlines(hText, localLinks, 12.5, true);
            tb.TextAlignment = align;
            var cell = Ui.Surface(tb, "LayerFillColorAltBrush", new Thickness(10, 8, 10, 8), 0);
            Grid.SetRow(cell, 0);
            Grid.SetColumn(cell, c);
            grid.Children.Add(cell);
        }

        for (int r = 0; r < rows.Count; r++) {
            var row = rows[r];
            var brush = r % 2 == 1 ? "LayerFillColorAltBrush" : "CardBackgroundFillColorDefaultBrush";
            for (int c = 0; c < cols; c++) {
                var cText = c < row.Length ? row[c] : "";
                var align = c < alignments.Length ? alignments[c] : TextAlignment.Left;
                var tb = RenderMarkdownInlines(cText, localLinks, 13);
                tb.TextAlignment = align;
                var cell = Ui.Surface(tb, brush, new Thickness(10, 7, 10, 7), 0);
                Grid.SetRow(cell, r + 1);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }
        return Ui.Surface(grid, "CardBackgroundFillColorDefaultBrush", new Thickness(0), 8);
    }

    private UIElement MessageText(string value, List<(string Label, string Link)>? collectedLinks = null) {
        var panel = Ui.Stack();
        panel.Spacing = 10;
        var clean = FileRules.CleanText(value);
        if (clean.Length == 0) return panel;
        var localLinks = collectedLinks ?? [];
        var normalized = clean.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n');
        int i = 0;

        while (i < lines.Length) {
            var line = lines[i];
            var trimmed = line.Trim();
            if (trimmed.Length == 0) { i++; continue; }

            // 1. Fenced code block (``` or ````)
            if (trimmed.StartsWith("```")) {
                var fence = trimmed.StartsWith("````") ? "````" : "```";
                var lang = trimmed[fence.Length..].Trim();
                if (lang.Length == 0) lang = "CODE";
                var codeLines = new List<string>();
                i++;
                while (i < lines.Length) {
                    var candidate = lines[i].Trim();
                    if (candidate.StartsWith(fence) && candidate[fence.Length..].Trim().Length == 0) {
                        i++;
                        break;
                    }
                    codeLines.Add(lines[i]);
                    i++;
                }
                var code = string.Join("\n", codeLines);
                var codeTb = new TextBlock {
                    Text = Ui.Sanitize(code),
                    IsTextSelectionEnabled = true,
                    TextWrapping = TextWrapping.Wrap,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    FontFamily = new FontFamily("Cascadia Code, Consolas, monospace"),
                    FontSize = 12.5,
                    LineHeight = 19,
                    Padding = new Thickness(12, 10, 12, 10)
                };
                var codeScroll = new ScrollViewer {
                    Content = codeTb,
                    MaxHeight = 420,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    HorizontalScrollMode = ScrollMode.Disabled,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalScrollMode = ScrollMode.Auto
                };
                var wrapped = true;
                Button? wrapBtn = null;
                wrapBtn = Ui.ToolbarButton("已换行", null, "点击切换 自动换行 / 横向滚动", () => {
                    wrapped = !wrapped;
                    codeTb.TextWrapping = wrapped ? TextWrapping.Wrap : TextWrapping.NoWrap;
                    codeScroll.HorizontalScrollBarVisibility = wrapped ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
                    codeScroll.HorizontalScrollMode = wrapped ? ScrollMode.Disabled : ScrollMode.Auto;
                    codeTb.InvalidateMeasure();
                    codeScroll.InvalidateMeasure();
                    if (wrapBtn is not null) wrapBtn.Content = Ui.Text(wrapped ? "已换行" : "不换行", 12);
                });
                wrapBtn.BorderThickness = new Thickness(0);
                wrapBtn.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                wrapBtn.Height = 26;
                wrapBtn.MinHeight = 26;
                wrapBtn.Padding = new Thickness(8, 2, 8, 2);

                var codeTop = new Grid { ColumnSpacing = 8, Padding = new Thickness(12, 6, 8, 6) };
                codeTop.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                codeTop.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                var langLabel = Ui.SectionLabel(lang.ToUpperInvariant());
                langLabel.VerticalAlignment = VerticalAlignment.Center;
                codeTop.Children.Add(langLabel);
                Button? copyCodeBtn = null;
                copyCodeBtn = Ui.ToolbarButton("复制", Symbol.Copy, "复制此代码块", () => {
                    Copy(code);
                    if (copyCodeBtn is null) return;
                    copyCodeBtn.Content = Ui.Inline(Ui.Glyph(Symbol.Accept, 13), Ui.Text("已复制", 12));
                    _ = Task.Delay(1400).ContinueWith(_ => DispatcherQueue.TryEnqueue(() => {
                        if (copyCodeBtn is not null) copyCodeBtn.Content = Ui.Inline(Ui.Glyph(Symbol.Copy, 13), Ui.Text("复制", 12));
                    }));
                });
                copyCodeBtn.BorderThickness = new Thickness(0);
                copyCodeBtn.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                copyCodeBtn.Height = 26;
                copyCodeBtn.MinHeight = 26;
                copyCodeBtn.Padding = new Thickness(8, 2, 8, 2);
                var codeTools = Ui.Inline(wrapBtn, copyCodeBtn);
                codeTools.Spacing = 2;
                Grid.SetColumn(codeTools, 1);
                codeTop.Children.Add(codeTools);

                var codeStack = Ui.Stack(codeTop, Ui.Divider(), codeScroll);
                codeStack.Spacing = 0;
                var codeCard = Ui.Surface(codeStack, "LayerFillColorAltBrush", new Thickness(0), 10);
                panel.Children.Add(codeCard);
                continue;
            }

            // 2. GFM Table
            if (i + 1 < lines.Length && line.Contains('|') && ParseMarkdownTableDelimiter(lines[i + 1]) is { } alignments) {
                var headers = SplitMarkdownTableRow(line);
                if (headers is { Length: > 0 }) {
                    i += 2;
                    var rows = new List<string[]>();
                    while (i < lines.Length) {
                        var rLine = lines[i];
                        var rTrim = rLine.Trim();
                        if (rTrim.Length == 0 || !rLine.Contains('|') || rTrim.StartsWith("```") || rTrim.StartsWith('#')) break;
                        if (SplitMarkdownTableRow(rLine) is { } cells) rows.Add(cells);
                        i++;
                    }
                    panel.Children.Add(RenderMarkdownTable(headers, alignments, rows, localLinks));
                    continue;
                }
            }

            // 3. Horizontal rule (---, ***, ___)
            if (trimmed.Length >= 3 && (trimmed.All(c => c == '-' || c == ' ') && trimmed.Count(c => c == '-') >= 3
                || trimmed.All(c => c == '*' || c == ' ') && trimmed.Count(c => c == '*') >= 3
                || trimmed.All(c => c == '_' || c == ' ') && trimmed.Count(c => c == '_') >= 3)) {
                panel.Children.Add(Ui.Divider());
                i++;
                continue;
            }

            // 4. ATX Heading (# ... ######)
            if (trimmed.StartsWith('#')) {
                int level = 0;
                while (level < trimmed.Length && level < 6 && trimmed[level] == '#') level++;
                if (level < trimmed.Length && trimmed[level] == ' ') {
                    var hText = trimmed[(level + 1)..].Trim();
                    double hSize = level switch { 1 => 20, 2 => 17.5, 3 => 15.5, _ => 14.5 };
                    var headingTb = RenderMarkdownInlines(hText, localLinks, hSize, true);
                    if (level <= 2) {
                        var hStack = Ui.Stack(headingTb, Ui.Divider());
                        hStack.Spacing = 6;
                        panel.Children.Add(hStack);
                    } else {
                        panel.Children.Add(headingTb);
                    }
                    i++;
                    continue;
                }
            }

            // 5. Blockquote / GitHub Alert (> ...)
            if (trimmed.StartsWith('>')) {
                var quoteLines = new List<string>();
                while (i < lines.Length && lines[i].Trim().StartsWith('>')) {
                    var q = lines[i].Trim()[1..];
                    if (q.StartsWith(' ')) q = q[1..];
                    quoteLines.Add(q);
                    i++;
                }
                string? alertBadge = null;
                if (quoteLines.Count > 0) {
                    var first = quoteLines[0].Trim();
                    foreach (var (tag, label) in new[] { ("NOTE", "ℹ️ 说明"), ("TIP", "💡 提示"), ("IMPORTANT", "📌 重要"), ("WARNING", "⚠️ 注意"), ("CAUTION", "🚨 警告") }) {
                        var prefix = $"[!{tag}]";
                        if (first.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) {
                            alertBadge = label;
                            var rest = first[prefix.Length..].Trim();
                            if (rest.Length == 0) quoteLines.RemoveAt(0);
                            else quoteLines[0] = rest;
                            break;
                        }
                    }
                }
                var quoteStack = Ui.Stack();
                quoteStack.Spacing = 4;
                if (alertBadge is not null) quoteStack.Children.Add(Ui.SectionLabel(alertBadge));
                var quoteBody = string.Join("\n", quoteLines).Trim();
                if (quoteBody.Length > 0) quoteStack.Children.Add(RenderMarkdownInlines(quoteBody, localLinks, 13.5));
                panel.Children.Add(Ui.Surface(quoteStack, "LayerFillColorAltBrush", new Thickness(14, 10, 14, 10), 8));
                continue;
            }

            // 6. Lists (-, *, +, 1., - [x], - [ ])
            var listMatch = MarkdownListLineRegex.Match(line);
            if (listMatch.Success) {
                var listStack = Ui.Stack();
                listStack.Spacing = 6;
                while (i < lines.Length) {
                    var cur = lines[i];
                    if (string.IsNullOrWhiteSpace(cur)) {
                        if (i + 1 < lines.Length && MarkdownListPrefixRegex.IsMatch(lines[i + 1])) {
                            i++;
                            continue;
                        }
                        break;
                    }
                    var m = MarkdownListLineRegex.Match(cur);
                    if (!m.Success) break;
                    int indent = m.Groups[1].Value.Replace("\t", "  ").Length / 2;
                    var marker = m.Groups[2].Value;
                    var itemText = m.Groups[3].Value;
                    string bullet = marker.EndsWith('.') ? marker : "•";
                    if (itemText.StartsWith("[x] ", StringComparison.OrdinalIgnoreCase)) {
                        bullet = "☑";
                        itemText = itemText[4..];
                    } else if (itemText.StartsWith("[ ] ")) {
                        bullet = "☐";
                        itemText = itemText[4..];
                    }
                    var rowGrid = new Grid { ColumnSpacing = 8, Margin = new Thickness(indent * 18, 0, 0, 0) };
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    var bulletTb = Ui.Text(bullet, 13.5);
                    bulletTb.FontWeight = new Windows.UI.Text.FontWeight(600);
                    bulletTb.Opacity = 0.78;
                    var contentTb = RenderMarkdownInlines(itemText, localLinks, 14);
                    Grid.SetColumn(contentTb, 1);
                    rowGrid.Children.Add(bulletTb);
                    rowGrid.Children.Add(contentTb);
                    listStack.Children.Add(rowGrid);
                    i++;
                }
                panel.Children.Add(listStack);
                continue;
            }

            // 7. Standard paragraph
            var paraLines = new List<string>();
            while (i < lines.Length) {
                var pLine = lines[i];
                var pTrim = pLine.Trim();
                if (pTrim.Length == 0 || pTrim.StartsWith("```") || pTrim.StartsWith('#') || pTrim.StartsWith('>')
                    || MarkdownListPrefixRegex.IsMatch(pLine)
                    || (i + 1 < lines.Length && pLine.Contains('|') && ParseMarkdownTableDelimiter(lines[i + 1]) is not null)) {
                    break;
                }
                paraLines.Add(pLine);
                i++;
            }
            var paraText = string.Join("\n", paraLines).Trim();
            if (paraText.Length > 0) {
                panel.Children.Add(RenderMarkdownInlines(paraText, localLinks, 14));
            }
        }

        if (collectedLinks is null && localLinks.Count > 0 && BuildGroupedArtifacts(localLinks, []) is { } standaloneArtifacts) {
            panel.Children.Add(standaloneArtifacts);
        }
        return panel;
    }

    internal UIElement RenderMarkdown(string value) => MessageText(value, []);
    internal string? ResolveRemotePathPublic(string link) => ResolveRemotePath(link);
    internal UIElement RenderUnifiedDiffViewPublic(DiffLine[] lines) => RenderUnifiedDiffView(lines);
    internal Task LoadImageThumbnailPublicAsync(string remotePath, Image targetImage, UIElement placeholder) => LoadImageThumbnailAsync(remotePath, targetImage, placeholder);
    internal static StackPanel RenderDiffBadgePublic(int added, int removed) => RenderDiffBadge(added, removed);

    private async Task OpenLinkAsync(string link, string label) {
        if (Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && string.IsNullOrEmpty(uri.UserInfo)) {
            await Launcher.LaunchUriAsync(uri);
            return;
        }
        var path = ResolveRemotePath(link);
        if (path is not null) {
            if (IsImageFile(path, null)) {
                await PreviewImageAsync(path, Path.GetFileName(path));
            } else if (InspectorPane.CanReadInSidebar(path)) {
                var anchorIdx = link.IndexOf('#');
                var pathWithAnchor = anchorIdx >= 0 ? path + link[anchorIdx..] : path;
                shell.IsInspectorOpen = true;
                await inspector.OpenRemoteFileAsync(pathWithAnchor, Path.GetFileName(path) is { Length: > 0 } docName ? docName : label);
            } else {
                var saveName = Path.GetFileName(path) is { Length: > 0 } fName ? fName : label;
                await SaveRemoteAsync(path, saveName);
            }
        }
    }

    internal void Copy(string text) {
        var data = new DataPackage();
        data.SetText(text);
        Clipboard.SetContent(data);
    }

    internal async Task<ContentDialogResult> DialogAsync(string title, UIElement content, string primary = "完成", string? secondary = null) {
        var dialog = new ContentDialog {
            XamlRoot = root.XamlRoot,
            Title = title,
            Content = content,
            PrimaryButtonText = primary,
            CloseButtonText = primary == "关闭" ? "" : "取消",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = root.RequestedTheme,
            CornerRadius = new CornerRadius(14)
        };
        dialog.Resources["ContentDialogMaxWidth"] = 760d;
        dialog.Resources["ContentDialogMinWidth"] = 480d;
        if (secondary is not null) dialog.SecondaryButtonText = secondary;
        return await dialog.ShowAsync();
    }

    internal async Task UploadAsync() {
        string[] paths;
        try {
            var picker = new FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            picker.FileTypeFilter.Add("*");
            var picked = await picker.PickMultipleFilesAsync();
            paths = picked.Select(p => p.Path).ToArray();
        } catch (Exception ex) when (ex is UnauthorizedAccessException or System.Runtime.InteropServices.COMException) {
            paths = NativeFileDialogs.PickOpenFiles(WinRT.Interop.WindowNative.GetWindowHandle(this));
        }
        if (paths.Length == 0) return;
        if (paths.Length > 8) throw new InvalidOperationException("每批最多 8 个文件。");
        foreach (var path in paths) await work.UploadAsync(path, true).ConfigureAwait(false);
    }

    internal async Task<string?> PickFolderAsync() {
        try {
            var picker = new FolderPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            picker.FileTypeFilter.Add("*");
            return (await picker.PickSingleFolderAsync())?.Path;
        } catch (Exception ex) when (ex is UnauthorizedAccessException or System.Runtime.InteropServices.COMException) {
            return NativeFileDialogs.PickFolder(WinRT.Interop.WindowNative.GetWindowHandle(this));
        }
    }

    internal async Task SaveRemoteAsync(string path, string name, long? knownSize = null) {
        string? destPath;
        try {
            var picker = new FileSavePicker { SuggestedFileName = FileRules.SafeName(name) };
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            picker.FileTypeChoices.Add("文件", new List<string> { Path.GetExtension(name) is { Length: > 0 } ext ? ext : ".bin" });
            destPath = (await picker.PickSaveFileAsync())?.Path;
        } catch (Exception ex) when (ex is UnauthorizedAccessException or System.Runtime.InteropServices.COMException) {
            destPath = NativeFileDialogs.PickSaveFile(WinRT.Interop.WindowNative.GetWindowHandle(this), FileRules.SafeName(name));
        }
        if (!string.IsNullOrEmpty(destPath)) await work.DownloadAsync(path, destPath, knownSize).ConfigureAwait(false);
    }

    private async Task MentionAsync() {
        mentionOpen = true;
        try {
            var browser = new FileBrowser(this, work, true, false);
            await browser.LoadAsync();
            await DialogAsync("引用文件或整个文件夹", browser.View, "关闭");
            ChatPage();
        } finally { mentionOpen = false; }
    }

    private async Task ChooseWorkspaceAsync() {
        if (work.Pending is not null || work.Selected?.Running == true)
            throw new InvalidOperationException("请先结束当前任务或核对待确认发送。");
        var browser = new FileBrowser(this, work, false, true);
        await browser.LoadAsync();
        await DialogAsync("选择或自由指定服务器项目", browser.View, "完成");
    }

    private async Task RenameAsync() {
        if (history.SelectedItem is not Session selected) return;
        var input = new TextBox { Text = selected.DisplayName, Header = "会话名称", CornerRadius = new CornerRadius(8) };
        if (await DialogAsync("重命名会话", input, "保存") == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(input.Text))
            await work.RenameAsync(selected, input.Text);
    }

    private async Task DeleteAsync() {
        if (history.SelectedItem is not Session selected) return;
        if (await DialogAsync("删除会话历史", Ui.Text("只删除网关历史条目，不删除项目文件。"), "删除") == ContentDialogResult.Primary)
            await work.DeleteAsync(selected);
    }

    private async Task LimitsAsync() {
        var forceRefresh = false;
        while (true) {
            var reply = await work.LimitsAsync(forceRefresh);
            var panel = Ui.Stack();
            panel.Spacing = 14;
            panel.MinWidth = 460;

            foreach (var group in reply.Groups) {
                var groupStack = Ui.Stack();
                groupStack.Spacing = 10;

                var titleRow = new Grid { ColumnSpacing = 8 };
                titleRow.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                titleRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                titleRow.Children.Add(Ui.Title(group.DisplayName, 15.5));
                if (group.DisplayName != group.Name) {
                    var rawTag = Ui.Caption(group.Name);
                    Grid.SetColumn(rawTag, 1);
                    titleRow.Children.Add(rawTag);
                }
                groupStack.Children.Add(titleRow);

                if (!string.IsNullOrWhiteSpace(group.DisplayDescription)) {
                    groupStack.Children.Add(Ui.Caption(group.DisplayDescription!));
                }

                foreach (var bucket in group.Buckets) {
                    var bucketBox = Ui.Stack();
                    bucketBox.Spacing = 6;

                    var row = new Grid { ColumnSpacing = 10 };
                    row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                    row.Children.Add(Ui.Title(bucket.DisplayTitle, 13.5));

                    var rem = bucket.EffectiveRemaining;
                    var pctText = rem is { } f
                        ? $"剩余 {Math.Clamp(f * 100.0, 0.0, 100.0):0.#}%"
                        : "当前可用";
                    var pctLabel = Ui.Title(pctText, 13.5);
                    Grid.SetColumn(pctLabel, 1);
                    row.Children.Add(pctLabel);
                    bucketBox.Children.Add(row);

                    if (rem is { } fraction) {
                        var bar = new ProgressBar {
                            Minimum = 0,
                            Maximum = 100,
                            Value = Math.Clamp(fraction * 100.0, 0.0, 100.0),
                            Height = 8,
                            CornerRadius = new CornerRadius(4),
                            HorizontalAlignment = HorizontalAlignment.Stretch
                        };
                        bucketBox.Children.Add(bar);
                    }

                    if (DateTimeOffset.TryParse(bucket.EffectiveReset, out var reset)) {
                        var localReset = reset.ToLocalTime();
                        var remainingSpan = localReset - DateTimeOffset.Now;
                        var deltaLabel = remainingSpan.TotalHours >= 24
                            ? $"（约 {(int)remainingSpan.TotalDays} 天 {Math.Max(0, remainingSpan.Hours)} 小时后重置）"
                            : remainingSpan.TotalMinutes > 0
                                ? $"（约 {(int)remainingSpan.TotalHours} 小时 {Math.Max(1, remainingSpan.Minutes)} 分钟后重置）"
                                : "";
                        bucketBox.Children.Add(Ui.Caption($"重置时间：{localReset:yyyy-MM-dd HH:mm}{deltaLabel}"));
                    } else if (rem is >= 0.999) {
                        bucketBox.Children.Add(Ui.Caption("状态：额度满额，尚未进入计费重置周期（首次调用后开始计时）"));
                    }

                    groupStack.Children.Add(Ui.Surface(bucketBox, "LayerFillColorAltBrush", new Thickness(12, 10, 12, 10), 10));
                }

                panel.Children.Add(Ui.Card(groupStack, 16, 12));
            }

            if (reply.FetchedAt > 0) {
                var fetchedTime = DateTimeOffset.FromUnixTimeSeconds((long)reply.FetchedAt).ToLocalTime();
                panel.Children.Add(Ui.Caption($"更新于：{fetchedTime:yyyy-MM-dd HH:mm:ss}  ·  数据来源：AGY 实时账户配额"));
            }

            var result = await DialogAsync("真实账号额度", new ScrollViewer { Content = panel, MaxHeight = 520 }, "完成", "刷新额度");
            if (result != ContentDialogResult.Secondary) break;
            forceRefresh = true;
        }
    }

    private async Task CaptureThemesAsync() {
        StartupLog.Mark("ui-check.begin");
        try {
            var folder = Path.Combine(AppContext.BaseDirectory, "ui-check");
            Directory.CreateDirectory(folder);
            async Task Capture(string name) {
                await Task.Delay(600);
                root.UpdateLayout();
                SyncTitleBar();
                if (Microsoft.UI.Windowing.AppWindowTitleBar.IsCustomizationSupported() && !new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast && AppWindow.TitleBar.BackgroundColor != (root.Background as SolidColorBrush)?.Color)
                    throw new InvalidOperationException("标题栏主题未同步。");
                var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
                await bitmap.RenderAsync(root);
                await SaveImageAsync(bitmap, await bitmap.GetPixelsAsync(), Path.Combine(folder, name + ".png"));
            }
            foreach (var value in new[] { ElementTheme.Light, ElementTheme.Dark }) {
                root.RequestedTheme = value;
                await Capture("login-" + value.ToString().ToLowerInvariant());
            }
            await work.ConnectAsync(VisualPreview.Connection);
            foreach (var value in new[] { ElementTheme.Light, ElementTheme.Dark }) {
                work.SetTheme(value.ToString());
                work.NewConversation();
                shell.Navigate("chat");
                Render();
                await Capture("workspace-" + value.ToString().ToLowerInvariant());
                await work.SelectAsync(VisualPreview.SessionID);
                Render();
                await Capture("conversation-" + value.ToString().ToLowerInvariant());
                shell.Navigate("files");
                await files.LoadAsync();
                await Capture("files-" + value.ToString().ToLowerInvariant());
                shell.Navigate("build");
                await Capture("build-" + value.ToString().ToLowerInvariant());
                shell.Navigate("settings");
                await Capture("settings-" + value.ToString().ToLowerInvariant());
            }
            AppWindow.Resize(new Windows.Graphics.SizeInt32(820, 760));
            work.NewConversation();
            shell.Navigate("chat");
            Render();
            await Capture("workspace-narrow");
            File.WriteAllText(Path.Combine(folder, "report.json"), System.Text.Json.JsonSerializer.Serialize(new {
                framework = "WinUI 3",
                renderedOnWindows = true,
                data = "isolated offline examples",
                lightAndDarkCaptured = true,
                connectedPagesCaptured = new[] { "workspace", "conversation", "files", "build", "settings" },
                narrowWidthCaptured = true,
                screenshotIncludesNativeTitleBar = false
            }));
        } catch (Exception e) {
            StartupLog.Error("ui-check.failed", e);
            Environment.ExitCode = 1;
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "ui-check-error.txt"), e.ToString());
        } finally {
            Application.Current.Exit();
        }
    }

    private static async Task SaveImageAsync(Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap bitmap, Windows.Storage.Streams.IBuffer pixels, string path) {
        var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(path)!);
        var file = await folder.CreateFileAsync(Path.GetFileName(path), CreationCollisionOption.ReplaceExisting);
        using var stream = await file.OpenAsync(FileAccessMode.ReadWrite);
        var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
        var bytes = new byte[pixels.Length];
        using (var reader = Windows.Storage.Streams.DataReader.FromBuffer(pixels)) {
            reader.ReadBytes(bytes);
        }
        encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied, (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, bytes);
        await encoder.FlushAsync();
    }
}
