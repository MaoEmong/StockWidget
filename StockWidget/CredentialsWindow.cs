using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Binding = System.Windows.Data.Binding;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace StockWidget;

internal sealed class CredentialsWindow : WidgetPopup
{
    private readonly Button holdings = new() { Content = "내 보유 종목으로 설정", Visibility = Visibility.Collapsed, HorizontalAlignment = System.Windows.HorizontalAlignment.Left };

    public CredentialsWindow(Brush background, TextBlock quoteStatus, string savedStatus,
        Func<string, string, string?> saveAndConnect, Func<string?> connectSaved, Action<FrameworkElement> showHoldings)
        : base("토스 API 연결 설정", 460, 350, background)
    {
        var panel = new StackPanel();
        SetBody(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        var id = new TextBox();
        var secret = new PasswordBox();
        AutomationProperties.SetName(id, "Client ID");
        AutomationProperties.SetName(secret, "Client secret");
        panel.Children.Add(new TextBlock { Text = "Client ID" });
        panel.Children.Add(id);
        panel.Children.Add(new TextBlock { Text = "Client secret", Margin = new Thickness(0, 8, 0, 0) });
        panel.Children.Add(secret);
        panel.Children.Add(new TextBlock
        {
            Text = "토스 PC 웹에서 키와 허용 IP를 설정하세요. 새 토큰을 발급하면 같은 키를 쓰는 다른 연결에 영향을 줄 수 있습니다.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8)
        });

        var buttons = new WrapPanel();
        var connect = new Button { Content = "저장 키로 연결" };
        var save = new Button { Content = "새 키 저장 후 연결" };
        buttons.Children.Add(connect);
        buttons.Children.Add(save);
        panel.Children.Add(buttons);

        var keyStatus = new TextBlock { Text = savedStatus, TextWrapping = TextWrapping.Wrap };
        var feedback = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var connection = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        connection.SetBinding(TextBlock.TextProperty, new Binding(nameof(TextBlock.Text)) { Source = quoteStatus, Converter = new ConnectionStatusText() });
        panel.Children.Add(keyStatus);
        panel.Children.Add(feedback);
        panel.Children.Add(connection);
        AutomationProperties.SetAutomationId(holdings, "HoldingsAfterConnect");
        holdings.Margin = new Thickness(0, 8, 0, 0);
        holdings.Click += (_, _) => showHoldings(holdings);
        panel.Children.Add(holdings);

        connect.Click += (_, _) =>
        {
            var status = connectSaved();
            feedback.Text = status == keyStatus.Text ? "Client ID와 Client secret을 입력한 뒤 새 키를 저장하세요." : status ?? "";
        };
        save.Click += (_, _) =>
        {
            var error = saveAndConnect(id.Text, secret.Password);
            feedback.Text = error ?? "";
            if (error is not null) return;
            keyStatus.Text = "새 키를 이 Windows 사용자에게 보호하여 저장했습니다.";
            id.Clear();
            secret.Clear();
        };
        Closed += (_, _) => { id.Clear(); secret.Clear(); };
    }

    internal void SetHoldingsAvailable(bool available) => holdings.Visibility = available ? Visibility.Visible : Visibility.Collapsed;

    private sealed class ConnectionStatusText : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
            value is string status && status.StartsWith("예시 시세", StringComparison.Ordinal)
                ? "현재 시세 · 예시 시세"
                : value;

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
            Binding.DoNothing;
    }
}
