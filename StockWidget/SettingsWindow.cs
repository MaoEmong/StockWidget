using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;
using Panel = System.Windows.Controls.Panel;

namespace StockWidget;

internal sealed class SettingsWindow : WidgetPopup
{
    private readonly ComboBox target = new() { MinWidth = 230, MinHeight = 28, DisplayMemberPath = nameof(Stock.Label), Margin = new Thickness(0, 0, 8, 4) };
    private readonly TextBox average = new() { Width = 96, Margin = new Thickness(0, 0, 8, 4) };
    private readonly TextBox rise = new() { Width = 68, Margin = new Thickness(0, 0, 8, 4) };
    private readonly TextBox fall = new() { Width = 68, Margin = new Thickness(0, 0, 8, 4) };
    private readonly TextBlock alertStatus = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button holdings = new() { Content = "보유 종목 가져오기", IsEnabled = false, ToolTip = "토스 실시간 연결 뒤 사용할 수 있습니다." };

    public Stock? SelectedStock { get => target.SelectedItem as Stock; set => target.SelectedItem = value; }

    public SettingsWindow(
        Brush background, int alpha, ObservableCollection<Stock> stocks, Stock? selected,
        TextBlock quoteStatus, Action<FrameworkElement> search,
        Action<double> changeOpacity, Action demo, Action<FrameworkElement> credentials,
        Action<Stock, int> move, Action<Stock> select,
        Action<Stock> remove, Func<Stock, string, string, string, string> saveAlert, Func<Stock, string> clearAlert, Func<Stock, string> clearAverage,
        Action<FrameworkElement> showHoldings)
        : base("위젯 설정", 550, 450, background)
    {
        var panel = new StackPanel();
        SetBody(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var opacity = new Slider
        {
            Minimum = 10, Maximum = 100, SmallChange = 1, LargeChange = 10, TickFrequency = 1,
            IsSnapToTickEnabled = true, IsMoveToPointEnabled = true,
            Value = Math.Round(alpha * 100d / 255),
            Margin = new Thickness(9, 0, 9, 0),
            ToolTip = "값이 높을수록 뒤쪽 화면이 덜 비칩니다."
        };
        Describe(opacity, "OpacitySlider", "배경 불투명도");
        opacity.ValueChanged += (_, args) => changeOpacity(args.NewValue);
        var value = new TextBlock { TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        value.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(Slider.Value))
        {
            Source = opacity,
            StringFormat = "{0:0}%"
        });
        var opacityRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        AddDocked(opacityRow, Label("배경 불투명도"), Dock.Left);
        AddDocked(opacityRow, value, Dock.Right);
        opacityRow.Children.Add(opacity);
        panel.Children.Add(opacityRow);
        AddDivider(panel);

        var searchButton = MakeButton("종목 검색", sender => search(sender));
        var stockActions = new WrapPanel();
        stockActions.Children.Add(searchButton);
        Describe(holdings, "HoldingsFromSettings", "보유 종목 가져오기");
        ToolTipService.SetShowOnDisabled(holdings, true);
        holdings.Click += (_, _) => showHoldings(holdings);
        stockActions.Children.Add(holdings);
        panel.Children.Add(stockActions);

        Describe(target, "TargetStock", "대상 종목");
        Describe(average, "Average", "평단가");
        Describe(rise, "RisePercent", "상승 %");
        Describe(fall, "FallPercent", "하락 %");
        AutomationProperties.SetAutomationId(alertStatus, "AlertStatus");
        target.ItemsSource = stocks;
        var optionStyle = new Style(typeof(ComboBoxItem), (Style)FindResource(typeof(ComboBoxItem)));
        optionStyle.Setters.Add(new Setter(AutomationProperties.NameProperty, new System.Windows.Data.Binding(nameof(Stock.Label))));
        target.ItemContainerStyle = optionStyle;
        target.SelectionChanged += (_, _) =>
        {
            LoadAlert();
            if (SelectedStock is { } stock) select(stock);
        };
        target.SelectedItem = selected ?? stocks.FirstOrDefault();
        LoadAlert();

        var targetRow = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
        targetRow.Children.Add(Label("대상 종목"));
        targetRow.Children.Add(target);
        targetRow.Children.Add(MakeButton("선택 삭제", _ =>
        {
            if (SelectedStock is not { } stock) return;
            int index = target.SelectedIndex;
            remove(stock);
            target.SelectedIndex = Math.Min(index, stocks.Count - 1);
        }));
        panel.Children.Add(targetRow);

        var orderRow = new WrapPanel();
        orderRow.Children.Add(Label("표시 순서"));
        orderRow.Children.Add(MakeButton("맨 앞으로", _ => MoveTo(0)));
        orderRow.Children.Add(MakeButton("위로", _ => MoveTo(target.SelectedIndex - 1)));
        orderRow.Children.Add(MakeButton("아래로", _ => MoveTo(target.SelectedIndex + 1)));
        panel.Children.Add(orderRow);

        void MoveTo(int destination)
        {
            if (SelectedStock is not { } stock) return;
            move(stock, Math.Clamp(destination, 0, stocks.Count - 1));
            target.SelectedItem = stock;
        }

        var alertRow = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        var averageLabel = Label("평단가");
        averageLabel.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("SelectedItem.Currency")
        { Source = target, StringFormat = "평단가 ({0})", FallbackValue = "평단가" });
        alertRow.Children.Add(averageLabel);
        alertRow.Children.Add(average);
        alertRow.Children.Add(Label("상승 %"));
        alertRow.Children.Add(rise);
        alertRow.Children.Add(Label("하락 %"));
        alertRow.Children.Add(fall);
        panel.Children.Add(alertRow);
        var averagePreview = Label("");
        averagePreview.TextWrapping = TextWrapping.Wrap;
        Describe(averagePreview, "SavedAverage", "저장한 평단가");
        averagePreview.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("SelectedItem.AverageText")
        { Source = target, StringFormat = "저장 평단 {0}", FallbackValue = "" });
        averagePreview.SetBinding(ToolTipProperty, new System.Windows.Data.Binding("SelectedItem.ReferenceDescription") { Source = target });
        panel.Children.Add(averagePreview);

        var actions = new WrapPanel();
        actions.Children.Add(MakeButton("알림 저장", _ =>
        {
            if (SelectedStock is { } stock)
                alertStatus.Text = saveAlert(stock, average.Text, rise.Text, fall.Text);
        }));
        actions.Children.Add(MakeButton("알림 해제", _ =>
        {
            if (SelectedStock is not { } stock) return;
            var result = clearAlert(stock);
            LoadAlert();
            alertStatus.Text = result;
        }));
        var removeAverage = MakeButton("평단 지우기", _ =>
        {
            if (SelectedStock is not { } stock) return;
            var result = clearAverage(stock);
            LoadAlert();
            alertStatus.Text = result;
        });
        removeAverage.ToolTip = "평단가와 상승·하락 알림을 함께 지웁니다.";
        actions.Children.Add(removeAverage);
        panel.Children.Add(actions);
        panel.Children.Add(new TextBlock { Text = "빈 비율은 알림 꺼짐 · 평단 지우기는 양쪽 알림도 함께 해제", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 4) });
        panel.Children.Add(alertStatus);
        AddDivider(panel);

        var connectionRow = new WrapPanel();
        connectionRow.Children.Add(MakeButton("예시 시세", _ => demo()));
        connectionRow.Children.Add(MakeButton("토스 연결 설정", sender => credentials(sender)));
        panel.Children.Add(connectionRow);
        var connectionStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
        Describe(connectionStatus, "PopupConnectionStatus", "연결 상태");
        connectionStatus.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(TextBlock.Text)) { Source = quoteStatus });
        panel.Children.Add(connectionStatus);
        Loaded += (_, _) => opacity.Focus();
    }

    internal void SetHoldingsAvailable(bool available) => holdings.IsEnabled = available;

    internal void RefreshSelectedAlert() => LoadAlert();

    private void LoadAlert()
    {
        average.Text = SelectedStock?.Average?.ToString(CultureInfo.CurrentCulture) ?? "";
        rise.Text = SelectedStock?.Thresholds?.RisePercent?.ToString(CultureInfo.CurrentCulture) ?? "";
        fall.Text = SelectedStock?.Thresholds?.FallPercent?.ToString(CultureInfo.CurrentCulture) ?? "";
        alertStatus.Text = SelectedStock is null ? "관심종목을 추가한 뒤 대상을 선택하세요." : "";
    }

    private static void Describe(FrameworkElement element, string id, string name)
    {
        AutomationProperties.SetAutomationId(element, id);
        AutomationProperties.SetName(element, name);
    }

    private static TextBlock Label(string text) => new()
    {
        Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 4)
    };

    private static Button MakeButton(string text, Action<Button> action)
    {
        var button = new Button { Content = text };
        button.Click += (_, _) => action(button);
        return button;
    }

    private static void AddDocked(DockPanel panel, UIElement element, Dock dock)
    {
        DockPanel.SetDock(element, dock);
        panel.Children.Add(element);
    }

    private static void AddDivider(Panel panel)
    {
        var divider = new Border { Height = 1, Margin = new Thickness(0, 7, 0, 10) };
        divider.SetResourceReference(Border.BackgroundProperty, "OutlineBrush");
        panel.Children.Add(divider);
    }
}
