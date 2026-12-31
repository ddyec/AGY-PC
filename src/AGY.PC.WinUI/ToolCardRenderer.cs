using AGY.PC.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace AGY.PC.WinUI;

internal sealed class ToolCardRenderer {
    private static readonly FontFamily MonoFont = new("Cascadia Code, Consolas, monospace");

    private static readonly Windows.UI.Color ColorEmerald = Windows.UI.Color.FromArgb(255, 45, 190, 125);
    private static readonly Windows.UI.Color ColorBlue = Windows.UI.Color.FromArgb(255, 78, 148, 246);
    private static readonly Windows.UI.Color ColorViolet = Windows.UI.Color.FromArgb(255, 152, 114, 248);
    private static readonly Windows.UI.Color ColorCyan = Windows.UI.Color.FromArgb(255, 38, 188, 214);
    private static readonly Windows.UI.Color ColorAmber = Windows.UI.Color.FromArgb(255, 224, 134, 24);
    private static readonly Windows.UI.Color ColorRed = Windows.UI.Color.FromArgb(255, 239, 92, 92);
    private static readonly Windows.UI.Color ColorNeutral = Windows.UI.Color.FromArgb(255, 148, 163, 184);

    private readonly Action<string> copyText;
    private readonly Action<string, string> openTarget;
    private readonly Func<DiffLine[], UIElement> renderDiffView;
    private readonly Func<int, int, StackPanel> renderDiffBadge;
    private readonly DispatcherQueue dispatcher;

    public ToolCardRenderer(
        Action<string> copyText,
        Action<string, string> openTarget,
        Func<DiffLine[], UIElement> renderDiffView,
        Func<int, int, StackPanel> renderDiffBadge,
        DispatcherQueue dispatcher) {
        this.copyText = copyText;
        this.openTarget = openTarget;
        this.renderDiffView = renderDiffView;
        this.renderDiffBadge = renderDiffBadge;
        this.dispatcher = dispatcher;
    }

    public UIElement RenderToolGroup(TimelineSection section, bool defaultExpanded) {
        var expanded = defaultExpanded;
        var loaded = defaultExpanded;
        var tools = section.Tools;
        var models = tools.Select(ToolExecutionAnalyzer.Analyze).ToArray();
        var activeCount = models.Count(m => m.Brief.Active);
        var errorCount = models.Count(m => m.OutcomeTone == ToolOutcomeTone.Error || m.Brief.Failed);
        var doneCount = models.Length - activeCount;

        var headerGrid = new Grid { ColumnSpacing = 8, HorizontalAlignment = HorizontalAlignment.Stretch };
        headerGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        UIElement iconEl;
        if (activeCount > 0) {
            iconEl = new ProgressRing { Width = 13, Height = 13, IsActive = true, VerticalAlignment = VerticalAlignment.Center };
        } else if (errorCount > 0) {
            var warn = Ui.FluentGlyph("\uE7BA", 12.5);
            warn.Foreground = new SolidColorBrush(ColorAmber);
            iconEl = warn;
        } else {
            var check = Ui.FluentGlyph("\uE73E", 12);
            check.Foreground = new SolidColorBrush(ColorEmerald);
            iconEl = check;
        }
        headerGrid.Children.Add(iconEl);

        var titleText = Ui.Text($"执行过程 · {tools.Length} 项", 12.5);
        titleText.FontWeight = new Windows.UI.Text.FontWeight(600);
        if (errorCount > 0) titleText.Foreground = new SolidColorBrush(ColorAmber);

        var previewText = Ui.Caption(TimelinePresentation.ToolGroupPreview(tools));
        previewText.FontSize = 11.5;
        previewText.TextWrapping = TextWrapping.NoWrap;
        previewText.TextTrimming = TextTrimming.CharacterEllipsis;
        previewText.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;

        var titleStack = Ui.Stack(titleText, previewText);
        titleStack.Spacing = 2;
        Grid.SetColumn(titleStack, 1);
        headerGrid.Children.Add(titleStack);

        var groupStatusText = activeCount > 0
            ? $"进行中 {doneCount}/{tools.Length}"
            : errorCount > 0
                ? $"{errorCount} 项失败"
                : "全部完成";
        var groupTone = activeCount > 0
            ? ToolOutcomeTone.Running
            : errorCount > 0
                ? ToolOutcomeTone.Error
                : ToolOutcomeTone.Neutral;
        var statusText = Ui.Text(groupStatusText, 11.5);
        statusText.VerticalAlignment = VerticalAlignment.Center;
        statusText.TextWrapping = TextWrapping.NoWrap;
        if (groupTone == ToolOutcomeTone.Running) statusText.Foreground = new SolidColorBrush(ColorBlue);
        else if (groupTone == ToolOutcomeTone.Error) statusText.Foreground = new SolidColorBrush(ColorRed);
        else statusText.Opacity = 0.56;
        Grid.SetColumn(statusText, 2);
        headerGrid.Children.Add(statusText);

        var chevron = Ui.FluentGlyph(expanded ? "\uE70E" : "\uE70D", 10);
        chevron.Opacity = 0.52;
        Grid.SetColumn(chevron, 3);
        headerGrid.Children.Add(chevron);

        var toggleBtn = new Button {
            Content = headerGrid,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 5, 8, 5),
            MinHeight = 30,
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0)
        };

        var rowsStack = Ui.Stack();
        rowsStack.Spacing = 2;
        rowsStack.Margin = new Thickness(6, 2, 0, 2);

        var railBar = new Border {
            Width = 1.5,
            CornerRadius = new CornerRadius(1),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(52, 128, 128, 128)),
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(12, 4, 0, 4)
        };
        var rowsFrame = new Grid { ColumnSpacing = 4 };
        rowsFrame.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        rowsFrame.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        rowsFrame.Children.Add(railBar);
        Grid.SetColumn(rowsStack, 1);
        rowsFrame.Children.Add(rowsStack);
        rowsFrame.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;

        void PopulateRows() {
            for (int i = 0; i < tools.Length; i++) {
                rowsStack.Children.Add(RenderToolActionRow(tools[i], models[i]));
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

    public UIElement RenderToolActionRow(ToolCall tool, ToolExecutionModel? precomputed = null) {
        var model = precomputed ?? ToolExecutionAnalyzer.Analyze(tool);
        var expanded = false;
        var loaded = false;

        var accent = CategoryAccent(model.Category, model.Brief.Failed);

        var rowGrid = new Grid { ColumnSpacing = 8, HorizontalAlignment = HorizontalAlignment.Stretch };
        rowGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); // Action badge
        rowGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) }); // Headline + subline
        rowGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); // Diff badge (+N -M)
        rowGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); // Outcome badge
        rowGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); // Chevron

        // 0. Crisp borderless soft-tinted Action Tag
        UIElement badgeIcon;
        if (model.Brief.Active) {
            badgeIcon = new ProgressRing { Width = 11.5, Height = 11.5, IsActive = true, VerticalAlignment = VerticalAlignment.Center };
        } else {
            var g = Ui.FluentGlyph(model.Brief.Failed ? "\uE7BA" : model.Brief.Glyph, 11.5);
            g.Foreground = new SolidColorBrush(accent);
            badgeIcon = g;
        }
        var actionLbl = Ui.Text(model.Brief.Action, 11.5);
        actionLbl.FontWeight = new Windows.UI.Text.FontWeight(600);
        actionLbl.TextWrapping = TextWrapping.NoWrap;
        actionLbl.Foreground = new SolidColorBrush(accent);
        var badgeRow = Ui.Inline(badgeIcon, actionLbl);
        badgeRow.Spacing = 5;
        var actionTag = new Border {
            Background = new SolidColorBrush(WithAlpha(accent, 22)),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(7, 2.5, 7, 2.5),
            VerticalAlignment = VerticalAlignment.Center,
            Child = badgeRow
        };
        rowGrid.Children.Add(actionTag);

        // 1. Clean headline (+ optional muted subline)
        var titleBlock = new TextBlock {
            FontSize = 12.5,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        var isMonospaceHeadline = (model.Category is ToolCategory.Command or ToolCategory.DeviceBuild && string.IsNullOrEmpty(model.Subline))
            || model.Category is ToolCategory.Read or ToolCategory.Edit;
        var headlineRun = new Run {
            Text = Ui.Sanitize(model.Headline),
            FontWeight = new Windows.UI.Text.FontWeight((ushort)(isMonospaceHeadline ? 400 : 500))
        };
        if (isMonospaceHeadline) headlineRun.FontFamily = MonoFont;
        titleBlock.Inlines.Add(headlineRun);
        if (!string.IsNullOrEmpty(model.Subline)) {
            titleBlock.Inlines.Add(new Run { Text = "  ·  ", Foreground = new SolidColorBrush(WithAlpha(ColorNeutral, 140)) });
            titleBlock.Inlines.Add(new Run {
                Text = Ui.Sanitize(model.Subline),
                FontFamily = MonoFont,
                FontSize = 11.5,
                Foreground = new SolidColorBrush(WithAlpha(ColorNeutral, 195))
            });
        }
        Grid.SetColumn(titleBlock, 1);
        rowGrid.Children.Add(titleBlock);

        // 2. Diff badge (+N -M)
        if (model.DiffAdded > 0 || model.DiffRemoved > 0) {
            var diffBadge = renderDiffBadge(model.DiffAdded, model.DiffRemoved);
            Grid.SetColumn(diffBadge, 2);
            rowGrid.Children.Add(diffBadge);
        }

        // 3. Calm at-a-glance Outcome Tag
        if (!string.IsNullOrEmpty(model.OutcomeBadge)) {
            var outcomeTag = MakeStatusTag(model.OutcomeBadge, model.OutcomeTone, compact: true);
            Grid.SetColumn(outcomeTag, 3);
            rowGrid.Children.Add(outcomeTag);
        }

        // 4. Expand chevron
        var chevron = Ui.FluentGlyph("\uE76C", 9.5);
        chevron.Opacity = 0.48;
        Grid.SetColumn(chevron, 4);
        rowGrid.Children.Add(chevron);

        var headerBtn = new Button {
            Content = rowGrid,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(6, 5, 6, 5),
            MinHeight = 30,
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0)
        };
        if (!string.IsNullOrEmpty(model.PrimaryCommand)) {
            ToolTipService.SetToolTip(headerBtn, model.PrimaryCommand.Length > 260 ? model.PrimaryCommand[..260] + "…" : model.PrimaryCommand);
        } else if (!string.IsNullOrEmpty(model.TargetPath)) {
            ToolTipService.SetToolTip(headerBtn, model.TargetPath);
        }

        var detailHost = new Border();
        var detailSurface = Ui.Surface(detailHost, "CardBackgroundFillColorDefaultBrush", new Thickness(12, 10, 12, 10), 9);
        detailSurface.Margin = new Thickness(14, 3, 0, 7);
        detailSurface.Visibility = Visibility.Collapsed;

        var capturedTool = tool;
        var capturedModel = model;
        headerBtn.Click += (_, _) => {
            expanded = !expanded;
            chevron.Glyph = expanded ? "\uE70E" : "\uE76C";
            if (expanded && !loaded) {
                loaded = true;
                detailHost.Child = RenderToolDetails(capturedTool, capturedModel);
            }
            detailSurface.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        };

        var container = Ui.Stack(headerBtn, detailSurface);
        container.Spacing = 0;
        return container;
    }

    public UIElement RenderToolDetails(ToolCall tool, ToolExecutionModel? precomputed = null) {
        var model = precomputed ?? ToolExecutionAnalyzer.Analyze(tool);
        return model.Category switch {
            ToolCategory.Command or ToolCategory.DeviceBuild => RenderCommandDetails(model),
            ToolCategory.DeviceInspect => RenderDeviceInspectDetails(model),
            ToolCategory.Edit => RenderEditDetails(model),
            ToolCategory.Read => RenderReadDetails(model),
            ToolCategory.Checklist => RenderChecklistDetails(model),
            _ => RenderStructuredGenericDetails(model)
        };
    }

    private UIElement RenderCommandDetails(ToolExecutionModel model) {
        var stack = Ui.Stack();
        stack.Spacing = 8;

        // 1. Clean single-line status + dot-separated metadata | Ghost copy buttons
        var topGrid = new Grid { ColumnSpacing = 10 };
        topGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        topGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        var statusLabel = model.Brief.Active
            ? (model.Category == ToolCategory.DeviceBuild ? "正在本机执行…" : "正在执行…")
            : model.ExitCode is int ec
                ? (ec == 0 && !model.Brief.Failed ? $"执行成功 · 退出码 {ec}" : $"执行失败 · 退出码 {ec}")
                : (model.Brief.Failed ? "执行失败" : "执行完成");

        var leftBar = new Grid { ColumnSpacing = 10, VerticalAlignment = VerticalAlignment.Center };
        leftBar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        leftBar.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        leftBar.Children.Add(MakeStatusTag(statusLabel, model.OutcomeTone, compact: false));

        if (model.Metadata.Length > 0) {
            var metaEl = BuildInlineMetaText(model.Metadata);
            Grid.SetColumn(metaEl, 1);
            leftBar.Children.Add(metaEl);
        }
        topGrid.Children.Add(leftBar);

        var actions = Ui.Inline();
        actions.Spacing = 2;
        if (!string.IsNullOrWhiteSpace(model.PrimaryCommand)) {
            actions.Children.Add(MakeCopyGhostButton("复制命令", model.PrimaryCommand));
        }
        if (!string.IsNullOrWhiteSpace(model.OutputBody)) {
            actions.Children.Add(MakeCopyGhostButton("复制输出", model.OutputBody));
        }
        Grid.SetColumn(actions, 1);
        topGrid.Children.Add(actions);
        stack.Children.Add(topGrid);

        // 2. Recessed borderless terminal command block ($ cmd1 / $ cmd2)
        if (model.CommandSegments.Length > 0) {
            var promptSymbol = model.Category == ToolCategory.DeviceBuild ? "> " : "$ ";
            var promptColor = model.Category == ToolCategory.DeviceBuild ? ColorAmber : ColorViolet;
            var cmdBlock = new TextBlock {
                FontFamily = MonoFont,
                FontSize = 12,
                LineHeight = 19,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true
            };
            for (int i = 0; i < model.CommandSegments.Length; i++) {
                if (i > 0) cmdBlock.Inlines.Add(new LineBreak());
                cmdBlock.Inlines.Add(new Run {
                    Text = promptSymbol,
                    Foreground = new SolidColorBrush(promptColor),
                    FontWeight = new Windows.UI.Text.FontWeight(700)
                });
                cmdBlock.Inlines.Add(new Run {
                    Text = Ui.Sanitize(model.CommandSegments[i])
                });
            }
            var cmdScroll = new ScrollViewer {
                Content = cmdBlock,
                MaxHeight = 140,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            stack.Children.Add(Ui.Surface(cmdScroll, "LayerFillColorAltBrush", new Thickness(11, 8, 11, 8), 7, bordered: false));
        }

        // 3. Clean terminal output OR quiet single-line empty hint
        if (!string.IsNullOrWhiteSpace(model.OutputBody)) {
            var isErr = model.OutcomeTone == ToolOutcomeTone.Error || model.Brief.Failed;
            var outTitle = isErr ? "错误输出" : (model.Category == ToolCategory.DeviceBuild ? "构建日志" : "终端输出");
            var countSuffix = model.OutputLineCount > 0 ? $" · {model.OutputLineCount} 行" : "";
            stack.Children.Add(BuildCodeOutputPanel(outTitle + countSuffix, model.OutputBody, isErr, maxHeight: 260));
        } else {
            stack.Children.Add(BuildEmptyResultRow(model.EmptyOutputHint, model.OutcomeTone));
        }

        // 4. Artifacts line (for DeviceBuild)
        if (model.Artifacts.Length > 0) {
            var artItems = model.Artifacts.Select(a => new ToolMetaItem("产物", a, Monospace: true)).ToArray();
            stack.Children.Add(BuildInlineMetaText(artItems));
        }

        // 5. Optional raw data disclosure
        if (BuildRawDataDisclosure(model) is { } rawToggle) {
            stack.Children.Add(rawToggle);
        }

        return stack;
    }

    private UIElement RenderDeviceInspectDetails(ToolExecutionModel model) {
        var stack = Ui.Stack();
        stack.Spacing = 8;

        if (model.Devices.Length == 0) {
            stack.Children.Add(BuildEmptyResultRow(model.EmptyOutputHint, model.OutcomeTone));
        } else {
            foreach (var dev in model.Devices) {
                var devCard = Ui.Stack();
                devCard.Spacing = 6;
                var platLabel = dev.Platform.Equals("windows", StringComparison.OrdinalIgnoreCase) ? "Windows"
                    : dev.Platform.Equals("macos", StringComparison.OrdinalIgnoreCase) ? "macOS"
                    : dev.Platform;

                var meta = new List<ToolMetaItem>();
                if (dev.ScpAvailable) meta.Add(new ToolMetaItem("传输", "SCP 就绪"));
                if (dev.Elevated) meta.Add(new ToolMetaItem("权限", "管理员"));
                if (dev.LastSeenAgo is { } ago) meta.Add(new ToolMetaItem("心跳", $"{ago:0.1}s 前"));

                var head = new Grid { ColumnSpacing = 10, VerticalAlignment = VerticalAlignment.Center };
                head.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                head.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                head.Children.Add(MakeStatusTag($"{platLabel} · {dev.Architecture}", ToolOutcomeTone.Success, compact: false));
                if (meta.Count > 0) {
                    var metaEl = BuildInlineMetaText([.. meta]);
                    Grid.SetColumn(metaEl, 1);
                    head.Children.Add(metaEl);
                }
                devCard.Children.Add(head);

                if (dev.Tools.Length > 0) {
                    var toolsWrap = Ui.Wrap(6, 5);
                    foreach (var t in dev.Tools) {
                        toolsWrap.Children.Add(MakeSoftTag(t, ColorBlue, subtleNeutral: false));
                    }
                    devCard.Children.Add(toolsWrap);
                }
                stack.Children.Add(Ui.Surface(devCard, "LayerFillColorAltBrush", new Thickness(11, 8, 11, 8), 7, bordered: false));
            }
        }

        if (BuildRawDataDisclosure(model) is { } rawToggle) {
            stack.Children.Add(rawToggle);
        }
        return stack;
    }

    private UIElement RenderEditDetails(ToolExecutionModel model) {
        var stack = Ui.Stack();
        stack.Spacing = 8;

        if (!string.IsNullOrWhiteSpace(model.TargetPath)) {
            var topGrid = new Grid { ColumnSpacing = 8 };
            topGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

            var pathText = Ui.Text(model.TargetPath, 12);
            pathText.FontFamily = MonoFont;
            pathText.Opacity = 0.72;
            pathText.TextWrapping = TextWrapping.NoWrap;
            pathText.TextTrimming = TextTrimming.CharacterEllipsis;
            pathText.VerticalAlignment = VerticalAlignment.Center;
            topGrid.Children.Add(pathText);

            var openBtn = MakeGhostButton("在边栏查看", Symbol.OpenFile, () => openTarget(model.TargetPath, Path.GetFileName(model.TargetPath)));
            Grid.SetColumn(openBtn, 1);
            topGrid.Children.Add(openBtn);
            stack.Children.Add(topGrid);
        }

        if (model.DiffLines.Length > 0) {
            stack.Children.Add(Ui.Surface(renderDiffView(model.DiffLines), "LayerFillColorAltBrush", new Thickness(0), 7, bordered: false));
        } else if (!string.IsNullOrWhiteSpace(model.OutputBody)) {
            stack.Children.Add(BuildCodeOutputPanel(model.Brief.Failed ? "错误输出" : "变更结果", model.OutputBody, model.Brief.Failed, maxHeight: 200));
        } else {
            stack.Children.Add(BuildEmptyResultRow(model.EmptyOutputHint, model.OutcomeTone));
        }

        if (model.Brief.Failed && model.DiffLines.Length > 0 && !string.IsNullOrWhiteSpace(model.OutputBody)) {
            stack.Children.Add(BuildCodeOutputPanel("错误输出", model.OutputBody, isError: true, maxHeight: 160));
        }

        return stack;
    }

    private UIElement RenderReadDetails(ToolExecutionModel model) {
        var stack = Ui.Stack();
        stack.Spacing = 8;

        var topGrid = new Grid { ColumnSpacing = 8 };
        topGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        topGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        var infoBlock = new TextBlock {
            FontSize = 12,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (!string.IsNullOrWhiteSpace(model.TargetPath)) {
            infoBlock.Inlines.Add(new Run { Text = Ui.Sanitize(model.TargetPath), FontFamily = MonoFont });
        }
        if (!string.IsNullOrWhiteSpace(model.LineRangeLabel)) {
            if (infoBlock.Inlines.Count > 0) {
                infoBlock.Inlines.Add(new Run { Text = "  ·  ", Foreground = new SolidColorBrush(WithAlpha(ColorNeutral, 150)) });
            }
            infoBlock.Inlines.Add(new Run { Text = model.LineRangeLabel, Foreground = new SolidColorBrush(WithAlpha(ColorNeutral, 210)) });
        }
        topGrid.Children.Add(infoBlock);

        var actions = Ui.Inline();
        actions.Spacing = 2;
        if (!string.IsNullOrWhiteSpace(model.TargetPath)) {
            var isImg = MainWindow.IsImageFile(model.TargetPath);
            actions.Children.Add(MakeGhostButton(isImg ? "预览图片" : "在边栏打开", isImg ? Symbol.Pictures : Symbol.OpenFile,
                () => openTarget(model.TargetPath, Path.GetFileName(model.TargetPath))));
        }
        if (!string.IsNullOrWhiteSpace(model.OutputBody)) {
            actions.Children.Add(MakeCopyGhostButton("复制", model.OutputBody));
        }
        Grid.SetColumn(actions, 1);
        topGrid.Children.Add(actions);
        stack.Children.Add(topGrid);

        if (!string.IsNullOrWhiteSpace(model.OutputBody)) {
            stack.Children.Add(BuildCodeOutputPanel(
                model.Brief.Failed ? "读取错误" : $"内容预览 · {model.OutputLineCount} 行",
                model.OutputBody,
                model.Brief.Failed,
                maxHeight: 230));
        } else {
            stack.Children.Add(BuildEmptyResultRow(model.EmptyOutputHint, model.OutcomeTone));
        }

        return stack;
    }

    private UIElement RenderChecklistDetails(ToolExecutionModel model) {
        var stack = Ui.Stack();
        stack.Spacing = 6;

        if (model.ChecklistSteps.Length == 0) {
            stack.Children.Add(BuildEmptyResultRow(model.EmptyOutputHint, model.OutcomeTone));
            return stack;
        }

        foreach (var step in model.ChecklistSteps) {
            var status = step.Status.ToLowerInvariant();
            var (glyph, color, label) = status switch {
                "done" => ("\uE73E", ColorEmerald, "完成"),
                "in_progress" => ("\uE768", ColorBlue, "进行中"),
                "failed" => ("\uE711", ColorRed, "失败"),
                "skipped" => ("\uE738", ColorNeutral, "已跳过"),
                _ => ("\uEA3A", ColorNeutral, "待处理")
            };

            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

            var icon = Ui.FluentGlyph(glyph, 11.5);
            icon.Foreground = new SolidColorBrush(color);
            row.Children.Add(icon);

            var title = Ui.Text(step.Title, 12.5);
            if (status == "in_progress") title.FontWeight = new Windows.UI.Text.FontWeight(600);
            else if (status is "done" or "skipped") title.Opacity = 0.68;
            Grid.SetColumn(title, 1);
            row.Children.Add(title);

            var tag = MakeSoftTag(label, color, subtleNeutral: status is "pending" or "skipped");
            Grid.SetColumn(tag, 2);
            row.Children.Add(tag);

            stack.Children.Add(row);
        }

        return stack;
    }

    private UIElement RenderStructuredGenericDetails(ToolExecutionModel model) {
        var stack = Ui.Stack();
        stack.Spacing = 8;

        if (model.Metadata.Length > 0) {
            var kvStack = Ui.Stack();
            kvStack.Spacing = 5;
            foreach (var item in model.Metadata) {
                var row = new Grid { ColumnSpacing = 10 };
                row.ColumnDefinitions.Add(new() { Width = new GridLength(82) });
                row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

                var lbl = Ui.Text(item.Label, 11.5);
                lbl.Opacity = 0.58;
                lbl.FontWeight = new Windows.UI.Text.FontWeight(500);
                lbl.VerticalAlignment = VerticalAlignment.Top;
                row.Children.Add(lbl);

                var val = new TextBlock {
                    Text = Ui.Sanitize(item.Value.Length > 600 ? item.Value[..600] + "…" : item.Value),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                    LineHeight = 18
                };
                if (item.Monospace) val.FontFamily = MonoFont;
                Grid.SetColumn(val, 1);
                row.Children.Add(val);

                if (!string.IsNullOrWhiteSpace(item.OpenPath)) {
                    var capturedPath = item.OpenPath;
                    var openBtn = MakeGhostButton("打开", Symbol.OpenWith, () => openTarget(capturedPath, item.Value));
                    Grid.SetColumn(openBtn, 2);
                    row.Children.Add(openBtn);
                }

                kvStack.Children.Add(row);
            }
            stack.Children.Add(Ui.Surface(kvStack, "LayerFillColorAltBrush", new Thickness(11, 8, 11, 8), 7, bordered: false));
        }

        if (!string.IsNullOrWhiteSpace(model.OutputBody)) {
            var isErr = model.OutcomeTone == ToolOutcomeTone.Error || model.Brief.Failed;
            var heading = isErr ? "错误输出" : (model.OutputLineCount > 1 ? $"执行结果 · {model.OutputLineCount} 行" : "执行结果");
            stack.Children.Add(BuildCodeOutputPanel(heading, model.OutputBody, isErr, maxHeight: 240));
        } else {
            stack.Children.Add(BuildEmptyResultRow(model.EmptyOutputHint, model.OutcomeTone));
        }

        if (BuildRawDataDisclosure(model) is { } rawToggle) {
            stack.Children.Add(rawToggle);
        }

        return stack;
    }

    private UIElement BuildCodeOutputPanel(string title, string text, bool isError, double maxHeight) {
        var display = text.Length > 4000 ? text[..4000] + "\n…（输出过长，已截断前 4000 字符）" : text;
        var wrapped = true;

        var tb = new TextBlock {
            Text = Ui.Sanitize(display),
            FontFamily = MonoFont,
            FontSize = 12,
            LineHeight = 18,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Padding = new Thickness(11, 8, 11, 9)
        };
        if (isError) tb.Foreground = new SolidColorBrush(ColorRed);

        var scroll = new ScrollViewer {
            Content = tb,
            MaxHeight = maxHeight,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Auto
        };

        var headGrid = new Grid { ColumnSpacing = 8, Padding = new Thickness(11, 5, 6, 5) };
        headGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        headGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        var label = Ui.SectionLabel(title);
        label.VerticalAlignment = VerticalAlignment.Center;
        if (isError) {
            label.Foreground = new SolidColorBrush(ColorRed);
            label.Opacity = 0.92;
        }
        headGrid.Children.Add(label);

        Button? wrapBtn = null;
        wrapBtn = MakeGhostButton("已换行", null, () => {
            wrapped = !wrapped;
            tb.TextWrapping = wrapped ? TextWrapping.Wrap : TextWrapping.NoWrap;
            scroll.HorizontalScrollBarVisibility = wrapped ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
            scroll.HorizontalScrollMode = wrapped ? ScrollMode.Disabled : ScrollMode.Auto;
            tb.InvalidateMeasure();
            scroll.InvalidateMeasure();
            if (wrapBtn is not null) wrapBtn.Content = Ui.Text(wrapped ? "已换行" : "不换行", 11.5);
        });
        var copyBtn = MakeCopyGhostButton("复制", text);
        var controls = Ui.Inline(wrapBtn, copyBtn);
        controls.Spacing = 2;
        Grid.SetColumn(controls, 1);
        headGrid.Children.Add(controls);

        var inner = Ui.Stack(headGrid, Ui.Divider(), scroll);
        inner.Spacing = 0;

        var surface = Ui.Surface(inner, "LayerFillColorAltBrush", new Thickness(0), 7, bordered: isError);
        if (isError) {
            surface.BorderBrush = new SolidColorBrush(WithAlpha(ColorRed, 100));
        }
        return surface;
    }

    private static TextBlock BuildInlineMetaText(ToolMetaItem[] items) {
        var tb = new TextBlock {
            FontSize = 11.5,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        var sepBrush = new SolidColorBrush(WithAlpha(ColorNeutral, 130));
        var mutedBrush = new SolidColorBrush(WithAlpha(ColorNeutral, 215));
        for (int i = 0; i < items.Length; i++) {
            var item = items[i];
            if (i > 0) tb.Inlines.Add(new Run { Text = "  ·  ", Foreground = sepBrush });
            var valText = item.Value.Length > 40 ? item.Value[..40] + "…" : item.Value;
            if (item.Monospace) {
                tb.Inlines.Add(new Run { Text = Ui.Sanitize(valText), FontFamily = MonoFont, Foreground = mutedBrush });
            } else {
                tb.Inlines.Add(new Run { Text = Ui.Sanitize(valText), Foreground = mutedBrush });
            }
        }
        return tb;
    }

    private static UIElement BuildEmptyResultRow(string hint, ToolOutcomeTone tone) {
        var color = ToneColor(tone, ColorNeutral);
        var glyph = tone switch {
            ToolOutcomeTone.Success => "\uE73E",
            ToolOutcomeTone.Error => "\uE783",
            ToolOutcomeTone.Warning => "\uE7BA",
            ToolOutcomeTone.Running => "\uE916",
            _ => "\uE946"
        };
        var icon = Ui.FluentGlyph(glyph, 11.5);
        icon.Foreground = new SolidColorBrush(color);
        var text = Ui.Text(hint, 12);
        text.Opacity = tone == ToolOutcomeTone.Error ? 0.92 : 0.65;
        if (tone == ToolOutcomeTone.Error) text.Foreground = new SolidColorBrush(ColorRed);
        var row = Ui.Inline(icon, text);
        row.Spacing = 7;
        row.Margin = new Thickness(2, 2, 0, 0);
        return row;
    }

    private UIElement? BuildRawDataDisclosure(ToolExecutionModel model) {
        var hasParams = !string.IsNullOrWhiteSpace(model.RawParametersJson) && model.RawParametersJson != "{}";
        if (!hasParams) return null;

        var open = false;
        var toggleText = Ui.Text("查看原始参数", 11);
        toggleText.Opacity = 0.5;
        var toggleBtn = new Button {
            Content = toggleText,
            Padding = new Thickness(6, 2, 6, 2),
            MinHeight = 22,
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right
        };

        var rawHost = new Border { Visibility = Visibility.Collapsed };
        toggleBtn.Click += (_, _) => {
            open = !open;
            toggleText.Text = open ? "收起原始参数" : "查看原始参数";
            if (open && rawHost.Child is null) {
                rawHost.Child = BuildCodeOutputPanel("RAW JSON", model.RawParametersJson, isError: false, maxHeight: 160);
            }
            rawHost.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        };

        var wrap = Ui.Stack(toggleBtn, rawHost);
        wrap.Spacing = 4;
        return wrap;
    }

    private Button MakeCopyGhostButton(string label, string payload) {
        Button? btn = null;
        btn = MakeGhostButton(label, Symbol.Copy, () => {
            copyText(payload);
            if (btn is null) return;
            var ok = Ui.Inline(Ui.Glyph(Symbol.Accept, 11.5), Ui.Text("已复制", 11.5));
            ok.Spacing = 4;
            btn.Content = ok;
            _ = Task.Delay(1400).ContinueWith(_ => dispatcher.TryEnqueue(() => {
                if (btn is null) return;
                var back = Ui.Inline(Ui.Glyph(Symbol.Copy, 11.5), Ui.Text(label, 11.5));
                back.Spacing = 4;
                btn.Content = back;
            }));
        });
        return btn;
    }

    private static Button MakeGhostButton(string label, Symbol? symbol, Action onClick) {
        var text = Ui.Text(label, 11.5);
        text.TextWrapping = TextWrapping.NoWrap;
        UIElement content = symbol is { } s
            ? Ui.Inline(Ui.Glyph(s, 11.5), text)
            : text;
        if (content is StackPanel sp) sp.Spacing = 4;
        var btn = new Button {
            Content = content,
            MinHeight = 24,
            Height = 24,
            Padding = new Thickness(7, 2, 7, 2),
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Opacity = 0.76
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    // Refined Fluent 2 badge: crisp 5px corner radius (never 999 which turns into a stretched oval in WinUI 3), soft tint, no heavy outline.
    private static Border MakeStatusTag(string text, ToolOutcomeTone tone, bool compact) {
        var color = ToneColor(tone, ColorNeutral);
        var glyph = tone switch {
            ToolOutcomeTone.Success => "\uE73E",
            ToolOutcomeTone.Error => "\uE711",
            ToolOutcomeTone.Warning => "\uE7BA",
            ToolOutcomeTone.Running => "\uE915",
            _ => null
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        if (glyph is not null) {
            var ic = Ui.FluentGlyph(glyph, 10);
            ic.Foreground = new SolidColorBrush(color);
            row.Children.Add(ic);
        }
        var lbl = Ui.Text(text, compact ? 11 : 11.5);
        lbl.FontWeight = new Windows.UI.Text.FontWeight(600);
        lbl.TextWrapping = TextWrapping.NoWrap;
        if (tone == ToolOutcomeTone.Neutral) lbl.Opacity = 0.72;
        else lbl.Foreground = new SolidColorBrush(color);
        row.Children.Add(lbl);

        return new Border {
            Background = new SolidColorBrush(WithAlpha(color, tone == ToolOutcomeTone.Neutral ? (byte)20 : (byte)24)),
            CornerRadius = new CornerRadius(5),
            Padding = compact ? new Thickness(7, 2, 7, 2) : new Thickness(8, 3, 8, 3),
            VerticalAlignment = VerticalAlignment.Center,
            Child = row
        };
    }

    private static Border MakeSoftTag(string text, Windows.UI.Color color, bool subtleNeutral) {
        var lbl = Ui.Text(text, 11);
        lbl.FontWeight = new Windows.UI.Text.FontWeight(500);
        lbl.TextWrapping = TextWrapping.NoWrap;
        if (!subtleNeutral) lbl.Foreground = new SolidColorBrush(color);
        else lbl.Opacity = 0.68;
        return new Border {
            Background = new SolidColorBrush(WithAlpha(color, subtleNeutral ? (byte)18 : (byte)22)),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(7, 2, 7, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = lbl
        };
    }

    private static Windows.UI.Color CategoryAccent(ToolCategory category, bool failed) {
        if (failed) return ColorAmber;
        return category switch {
            ToolCategory.Command => ColorViolet,
            ToolCategory.DeviceBuild => ColorAmber,
            ToolCategory.DeviceInspect => ColorCyan,
            ToolCategory.Edit => ColorEmerald,
            ToolCategory.Read or ToolCategory.Search => ColorBlue,
            ToolCategory.Web => ColorCyan,
            ToolCategory.Checklist => ColorBlue,
            ToolCategory.Subagent => ColorViolet,
            ToolCategory.Task => ColorAmber,
            _ => ColorNeutral
        };
    }

    private static Windows.UI.Color ToneColor(ToolOutcomeTone tone, Windows.UI.Color fallback) => tone switch {
        ToolOutcomeTone.Success => ColorEmerald,
        ToolOutcomeTone.Error => ColorRed,
        ToolOutcomeTone.Warning => ColorAmber,
        ToolOutcomeTone.Running => ColorBlue,
        _ => fallback
    };

    private static Windows.UI.Color WithAlpha(Windows.UI.Color c, byte alpha) =>
        Windows.UI.Color.FromArgb(alpha, c.R, c.G, c.B);
}
