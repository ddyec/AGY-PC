using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;

namespace AGY.PC.WinUI;

// The session list always has a full-width pane. Narrow windows use an overlay,
// never the NavigationView compact rail that clipped the custom history content.
internal sealed class DesktopShell {
    internal SplitView View { get; } = new() {
        OpenPaneLength = 264,
        CompactPaneLength = 0,
        DisplayMode = SplitViewDisplayMode.Inline,
        IsPaneOpen = true
    };
    internal Grid Pages { get; } = new();
    private readonly Dictionary<string, Button> navButtons = new(StringComparer.Ordinal);
    private readonly TextBlock location = Ui.Text("工作区", 12.5);
    private readonly TextBlock policyText = Ui.Caption("逐项审批");
    private readonly TextBlock pageName = Ui.Title("对话", 15.5);
    private readonly TextBlock chatHeading;
    private readonly Border statusDot;
    private bool narrow;
    internal string Page { get; private set; } = "chat";
    internal event Action<string>? Navigated;

    internal DesktopShell(
        ListView history,
        TextBox search,
        TextBlock connection,
        TextBlock heading,
        Action newChat,
        Action chooseProject,
        Action? refreshHistory = null,
        Action? openNetwork = null) {
        chatHeading = heading;
        chatHeading.FontSize = 16;
        chatHeading.FontWeight = new() { Weight = 600 };
        chatHeading.TextWrapping = TextWrapping.NoWrap;
        chatHeading.TextTrimming = TextTrimming.CharacterEllipsis;
        chatHeading.VerticalAlignment = VerticalAlignment.Center;

        var paneGrid = new Grid { Padding = new Thickness(14, 16, 14, 14), RowSpacing = 10 };
        foreach (var size in new[] {
            GridLength.Auto,
            GridLength.Auto,
            GridLength.Auto,
            GridLength.Auto,
            new GridLength(1, GridUnitType.Star),
            GridLength.Auto
        }) {
            paneGrid.RowDefinitions.Add(new() { Height = size });
        }

        // Brand row
        var brandRow = new Grid { Margin = new Thickness(6, 0, 4, 4), ColumnSpacing = 10 };
        brandRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        brandRow.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        brandRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        brandRow.Children.Add(Ui.Logo(26));
        var brandTitle = Ui.Title("AGY", 19);
        brandTitle.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(brandTitle, 1);
        brandRow.Children.Add(brandTitle);
        var pcTag = Ui.Surface(Ui.Caption("PC"), "LayerFillColorAltBrush", new Thickness(7, 2, 7, 2), 6);
        pcTag.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(pcTag, 2);
        brandRow.Children.Add(pcTag);
        paneGrid.Children.Add(brandRow);

        // Cohesive New Conversation button
        var createContent = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch, ColumnSpacing = 10, Margin = new Thickness(4, 0, 2, 0) };
        createContent.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        createContent.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        createContent.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var plusIcon = Ui.FluentGlyph("\uE710", 13.5);
        createContent.Children.Add(plusIcon);
        var createLabel = Ui.Title("新建对话", 13.5);
        createLabel.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(createLabel, 1);
        createContent.Children.Add(createLabel);
        var shortcutHint = Ui.Caption("Ctrl+N");
        shortcutHint.FontSize = 11;
        shortcutHint.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(shortcutHint, 2);
        createContent.Children.Add(shortcutHint);

        var create = Ui.Button("新建对话", newChat);
        create.Content = createContent;
        create.MinHeight = 38;
        create.Padding = new Thickness(12, 8, 12, 8);
        create.CornerRadius = new CornerRadius(10);
        create.HorizontalAlignment = HorizontalAlignment.Stretch;
        create.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Grid.SetRow(create, 1);
        paneGrid.Children.Add(create);

        // Compact Codex-style segmented navigation strip (frees vertical space for threads)
        var navGrid = new Grid { ColumnSpacing = 4, HorizontalAlignment = HorizontalAlignment.Stretch };
        var navSpecs = new[] {
            ("chat", "对话", "\uE8BD"),
            ("files", "文件与产物", "\uE8B7"),
            ("skills", "技能与扩展", "\uE945"),
            ("build", "混合构建", "\uE90F"),
            ("settings", "配置与额度", "\uE713")
        };
        for (var i = 0; i < navSpecs.Length; i++) {
            navGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            var spec = navSpecs[i];
            var btn = new Button {
                Content = Ui.FluentGlyph(spec.Item3, 14.5),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Height = 34,
                MinHeight = 34,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(0),
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent)
            };
            ToolTipService.SetToolTip(btn, spec.Item2);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn, spec.Item2);
            var targetPage = spec.Item1;
            btn.Click += (_, _) => Navigate(targetPage);
            Grid.SetColumn(btn, i);
            navGrid.Children.Add(btn);
            navButtons[targetPage] = btn;
        }
        var navStrip = Ui.Surface(navGrid, "CardBackgroundFillColorDefaultBrush", new Thickness(4), 10);
        Grid.SetRow(navStrip, 2);
        paneGrid.Children.Add(navStrip);

        // Recent conversations header + refresh action + clean search box
        search.PlaceholderText = "搜索线程…";
        Ui.StyleSearchBox(search);
        var sectionHeaderRow = new Grid { Margin = new Thickness(4, 2, 2, 0) };
        sectionHeaderRow.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        sectionHeaderRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var sectionTitle = Ui.SectionLabel("线程");
        sectionTitle.VerticalAlignment = VerticalAlignment.Center;
        sectionHeaderRow.Children.Add(sectionTitle);
        if (refreshHistory is not null) {
            var refreshBtn = Ui.Icon(Symbol.Refresh, "刷新历史会话列表", refreshHistory);
            refreshBtn.Width = 26;
            refreshBtn.Height = 26;
            refreshBtn.MinWidth = 26;
            refreshBtn.MinHeight = 26;
            Grid.SetColumn(refreshBtn, 1);
            sectionHeaderRow.Children.Add(refreshBtn);
        }
        var historyHeader = Ui.Stack(sectionHeaderRow, search);
        historyHeader.Spacing = 6;
        Grid.SetRow(historyHeader, 3);
        paneGrid.Children.Add(historyHeader);

        // Codex-style two-line thread list (title + workspace & time metadata)
        history.MaxHeight = double.PositiveInfinity;
        history.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        history.ItemTemplate = (DataTemplate)XamlReader.Load(
            "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" +
            "<StackPanel Padding='8,6,6,6' Spacing='2'>" +
            "<TextBlock Text='{Binding DisplayName}' FontSize='13' FontWeight='Medium' TextWrapping='NoWrap' TextTrimming='CharacterEllipsis' ToolTipService.ToolTip='{Binding DisplayName}'/>" +
            "<TextBlock Text='{Binding MetaLine}' FontSize='11' Opacity='0.58' TextWrapping='NoWrap' TextTrimming='CharacterEllipsis'/>" +
            "</StackPanel></DataTemplate>");
        Grid.SetRow(history, 4);
        paneGrid.Children.Add(history);

        // Connection status footer bar
        statusDot = new Border {
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, 34, 197, 94)),
            VerticalAlignment = VerticalAlignment.Center
        };
        connection.FontSize = 12;
        connection.TextWrapping = TextWrapping.NoWrap;
        connection.TextTrimming = TextTrimming.CharacterEllipsis;
        var statusLeft = Ui.Inline(statusDot, connection);
        statusLeft.Spacing = 8;

        var footerGrid = new Grid { ColumnSpacing = 8 };
        footerGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        footerGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        footerGrid.Children.Add(statusLeft);
        var quickNet = Ui.ToolbarButton("网络", Symbol.World, "配置 DNS / DoH 与网络链路", () => (openNetwork ?? (() => Navigate("settings")))());
        quickNet.Height = 26;
        quickNet.MinHeight = 26;
        quickNet.Padding = new Thickness(8, 2, 8, 2);
        Grid.SetColumn(quickNet, 1);
        footerGrid.Children.Add(quickNet);

        var footerCard = Ui.Surface(footerGrid, "CardBackgroundFillColorDefaultBrush", new Thickness(12, 7, 8, 7), 10);
        Grid.SetRow(footerCard, 5);
        paneGrid.Children.Add(footerCard);

        var paneWrapper = (Border)XamlReader.Load("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource LayerFillColorDefaultBrush}' BorderBrush='{ThemeResource DividerStrokeColorDefaultBrush}' BorderThickness='0,0,1,0'/>");
        paneWrapper.Child = paneGrid;
        View.Pane = paneWrapper;

        // Main workspace content area with unified top header
        var content = new Grid();
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        content.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });

        var top = new Grid { Padding = new Thickness(18, 10, 20, 10), ColumnSpacing = 12 };
        top.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        var toggle = Ui.Icon(Symbol.GlobalNavigationButton, "展开或收起会话侧栏", () => View.IsPaneOpen = !View.IsPaneOpen);
        top.Children.Add(toggle);

        var titleStack = Ui.Inline(chatHeading, pageName);
        titleStack.Spacing = 10;
        Grid.SetColumn(titleStack, 1);
        top.Children.Add(titleStack);

        policyText.FontSize = 11.5;
        policyText.TextWrapping = TextWrapping.NoWrap;
        var policyBtn = Ui.Button("策略", () => Navigate("settings"));
        policyBtn.Content = policyText;
        policyBtn.MinHeight = 30;
        policyBtn.Height = 30;
        policyBtn.Padding = new Thickness(10, 3, 10, 3);
        policyBtn.CornerRadius = new CornerRadius(8);
        ToolTipService.SetToolTip(policyBtn, "点击配置审批策略与执行方式");

        location.FontWeight = new() { Weight = 500 };
        var projectBtn = Ui.Button("项目", chooseProject);
        projectBtn.Content = Ui.Inline(Ui.Glyph(Symbol.Folder, 14), location);
        projectBtn.MinHeight = 30;
        projectBtn.Height = 30;
        projectBtn.Padding = new Thickness(10, 4, 10, 4);
        projectBtn.CornerRadius = new CornerRadius(8);
        ToolTipService.SetToolTip(projectBtn, "切换当前服务器工作区项目");

        var topRight = Ui.Inline(policyBtn, projectBtn);
        topRight.Spacing = 8;
        Grid.SetColumn(topRight, 2);
        top.Children.Add(topRight);

        content.Children.Add(top);

        var topDivider = Ui.Divider();
        Grid.SetRow(topDivider, 1);
        content.Children.Add(topDivider);

        Pages.Margin = new Thickness(20, 8, 20, 14);
        Grid.SetRow(Pages, 2);
        content.Children.Add(Pages);
        View.Content = content;
    }

    internal void Navigate(string page) {
        Page = page;
        var activeBg = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(34, 59, 130, 246));
        var clearBg = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        foreach (var (key, btn) in navButtons) {
            btn.Background = key == page ? activeBg : clearBg;
            btn.Opacity = key == page ? 1.0 : 0.68;
        }
        var isChat = page == "chat";
        chatHeading.Visibility = isChat ? Visibility.Visible : Visibility.Collapsed;
        pageName.Visibility = isChat ? Visibility.Collapsed : Visibility.Visible;
        pageName.Text = page switch {
            "files" => "文件与产物",
            "skills" => "技能与扩展",
            "build" => "混合构建",
            "settings" => "配置与额度",
            _ => "对话"
        };
        if (narrow) View.IsPaneOpen = false;
        Navigated?.Invoke(page);
    }

    internal void SetPolicy(string text) {
        if (policyText.Text != text) policyText.Text = text;
    }

    internal void SetProject(string project) {
        location.TextWrapping = TextWrapping.NoWrap;
        location.Text = project;
        location.TextTrimming = TextTrimming.CharacterEllipsis;
    }

    internal void SetConnectionTone(string tone) {
        var color = tone switch {
            "running" => Windows.UI.Color.FromArgb(255, 59, 130, 246),
            "approval" => Windows.UI.Color.FromArgb(255, 245, 158, 11),
            "error" => Windows.UI.Color.FromArgb(255, 239, 68, 68),
            _ => Windows.UI.Color.FromArgb(255, 34, 197, 94)
        };
        if (statusDot.Background is Microsoft.UI.Xaml.Media.SolidColorBrush brush && brush.Color == color) return;
        statusDot.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(color);
    }

    internal void Resize(double width) {
        location.MaxWidth = Math.Clamp(width - 420, 96, 260);
        chatHeading.MaxWidth = Math.Clamp(width - 460, 180, 680);
        var next = width < 760;
        if (next == narrow) return;
        narrow = next;
        View.DisplayMode = narrow ? SplitViewDisplayMode.Overlay : SplitViewDisplayMode.Inline;
        View.IsPaneOpen = !narrow;
    }
}
