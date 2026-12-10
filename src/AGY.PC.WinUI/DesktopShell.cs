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
    internal Grid RightPaneHost { get; } = new() { Visibility = Visibility.Collapsed };
    private readonly Button inspectorToggleBtn;
    public bool IsInspectorOpen {
        get => RightPaneHost.Visibility == Visibility.Visible;
        set {
            RightPaneHost.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            inspectorToggleBtn.Background = value
                ? new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(34, 59, 130, 246))
                : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
            InspectorToggled?.Invoke(value);
        }
    }
    internal event Action<bool>? InspectorToggled;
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

        var paneGrid = new Grid { Padding = new Thickness(12, 14, 12, 12), RowSpacing = 8 };
        foreach (var size in new[] {
            GridLength.Auto,
            GridLength.Auto,
            GridLength.Auto,
            new GridLength(1, GridUnitType.Star),
            GridLength.Auto
        }) {
            paneGrid.RowDefinitions.Add(new() { Height = size });
        }

        // Codex-style minimal brand header + compact New Thread button
        var brandRow = new Grid { Margin = new Thickness(6, 0, 2, 2), ColumnSpacing = 8 };
        brandRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        brandRow.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        brandRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        brandRow.Children.Add(Ui.Logo(22));
        var brandTitle = Ui.Title("AGY", 16.5);
        brandTitle.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(brandTitle, 1);
        brandRow.Children.Add(brandTitle);
        var newThreadBtn = Ui.Icon(Symbol.Add, "新建线程 (Ctrl+N)", newChat);
        newThreadBtn.Width = 30;
        newThreadBtn.Height = 30;
        newThreadBtn.MinWidth = 30;
        newThreadBtn.MinHeight = 30;
        Grid.SetColumn(newThreadBtn, 2);
        brandRow.Children.Add(newThreadBtn);
        paneGrid.Children.Add(brandRow);

        // Quiet borderless vertical navigation items (comfortable touch/click height)
        var navList = Ui.Stack();
        navList.Spacing = 4;
        foreach (var spec in new[] {
            ("chat", "线程对话", "\uE8BD"),
            ("files", "工作区文件", "\uE8B7"),
            ("skills", "技能与指令", "\uE945"),
            ("build", "本机混合构建", "\uE90F")
        }) {
            var icon = Ui.FluentGlyph(spec.Item3, 15.5);
            var label = Ui.Text(spec.Item2, 14);
            label.FontWeight = new() { Weight = 500 };
            var row = Ui.Inline(icon, label);
            row.Spacing = 12;
            var btn = new Button {
                Content = row,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Height = 40,
                MinHeight = 40,
                Padding = new Thickness(12, 8, 12, 8),
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(0),
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent)
            };
            var targetPage = spec.Item1;
            btn.Click += (_, _) => Navigate(targetPage);
            navList.Children.Add(btn);
            navButtons[targetPage] = btn;
        }
        Grid.SetRow(navList, 1);
        paneGrid.Children.Add(navList);

        // Threads header + compact search
        search.PlaceholderText = "筛选线程…";
        Ui.StyleSearchBox(search);
        search.MinHeight = 30;
        search.Padding = new Thickness(10, 4, 10, 4);
        var sectionHeaderRow = new Grid { Margin = new Thickness(8, 4, 2, 0) };
        sectionHeaderRow.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        sectionHeaderRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var sectionTitle = Ui.SectionLabel("最近线程");
        sectionTitle.VerticalAlignment = VerticalAlignment.Center;
        sectionHeaderRow.Children.Add(sectionTitle);
        if (refreshHistory is not null) {
            var refreshBtn = Ui.Icon(Symbol.Refresh, "刷新历史会话列表", refreshHistory);
            refreshBtn.Width = 24;
            refreshBtn.Height = 24;
            refreshBtn.MinWidth = 24;
            refreshBtn.MinHeight = 24;
            Grid.SetColumn(refreshBtn, 1);
            sectionHeaderRow.Children.Add(refreshBtn);
        }
        var historyHeader = Ui.Stack(Ui.Divider(), sectionHeaderRow, search);
        historyHeader.Spacing = 6;
        Grid.SetRow(historyHeader, 2);
        paneGrid.Children.Add(historyHeader);

        // Clean single-line thread list (concise, calm, zero clutter)
        history.MaxHeight = double.PositiveInfinity;
        history.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        history.ItemTemplate = (DataTemplate)XamlReader.Load(
            "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" +
            "<Grid Padding='8,6,6,6'>" +
            "<TextBlock Text='{Binding DisplayName}' FontSize='13' TextWrapping='NoWrap' TextTrimming='CharacterEllipsis' VerticalAlignment='Center' ToolTipService.ToolTip='{Binding DisplayName}'/>" +
            "</Grid></DataTemplate>");
        Grid.SetRow(history, 3);
        paneGrid.Children.Add(history);

        // Minimal footer bar: status dot + connection on left, Network & Settings icons on right
        statusDot = new Border {
            Width = 7,
            Height = 7,
            CornerRadius = new CornerRadius(3.5),
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, 34, 197, 94)),
            VerticalAlignment = VerticalAlignment.Center
        };
        connection.FontSize = 11.5;
        connection.Opacity = 0.72;
        connection.TextWrapping = TextWrapping.NoWrap;
        connection.TextTrimming = TextTrimming.CharacterEllipsis;
        var statusLeft = Ui.Inline(statusDot, connection);
        statusLeft.Spacing = 7;

        var footerGrid = new Grid { ColumnSpacing = 4, Padding = new Thickness(6, 4, 2, 0) };
        footerGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        footerGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        footerGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        footerGrid.Children.Add(statusLeft);

        var quickNet = Ui.Icon(Symbol.World, "配置 DNS / DoH 与网络链路", () => (openNetwork ?? (() => Navigate("settings")))());
        quickNet.Width = 28;
        quickNet.Height = 28;
        quickNet.MinWidth = 28;
        quickNet.MinHeight = 28;
        Grid.SetColumn(quickNet, 1);
        footerGrid.Children.Add(quickNet);

        var settingsBtn = Ui.Icon(Symbol.Setting, "配置与账号额度", () => Navigate("settings"));
        settingsBtn.Width = 28;
        settingsBtn.Height = 28;
        settingsBtn.MinWidth = 28;
        settingsBtn.MinHeight = 28;
        Grid.SetColumn(settingsBtn, 2);
        footerGrid.Children.Add(settingsBtn);
        navButtons["settings"] = settingsBtn;

        var footerStack = Ui.Stack(Ui.Divider(), footerGrid);
        footerStack.Spacing = 4;
        Grid.SetRow(footerStack, 4);
        paneGrid.Children.Add(footerStack);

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

        inspectorToggleBtn = Ui.ToolbarButton("检视", null, "展开或收起右侧检视边栏（MD 阅读/检视改动/产物/Todo）", () => IsInspectorOpen = !IsInspectorOpen);
        inspectorToggleBtn.Content = Ui.Inline(Ui.FluentGlyph("\uE89F", 13.5), Ui.Text("检视", 12));
        inspectorToggleBtn.MinHeight = 30;
        inspectorToggleBtn.Height = 30;

        var topRight = Ui.Inline(policyBtn, projectBtn, inspectorToggleBtn);
        topRight.Spacing = 8;
        Grid.SetColumn(topRight, 2);
        top.Children.Add(topRight);

        content.Children.Add(top);

        var topDivider = Ui.Divider();
        Grid.SetRow(topDivider, 1);
        content.Children.Add(topDivider);

        var bodyRow = new Grid();
        bodyRow.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        bodyRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Pages.Margin = new Thickness(20, 8, 20, 14);
        bodyRow.Children.Add(Pages);
        Grid.SetColumn(RightPaneHost, 1);
        bodyRow.Children.Add(RightPaneHost);
        Grid.SetRow(bodyRow, 2);
        content.Children.Add(bodyRow);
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
