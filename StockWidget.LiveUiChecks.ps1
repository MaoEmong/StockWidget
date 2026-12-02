param([string]$Exe = (Join-Path $PSScriptRoot 'dist/StockWidget-1.0.0-win-x64/StockWidget.exe'), [switch]$ChartOnly,
      [string]$OutputDirectory = (Join-Path $PSScriptRoot 'artifacts/release-ui-checks'))

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing, System.Windows.Forms, UIAutomationClient, UIAutomationTypes
. (Join-Path $PSScriptRoot 'StockWidget.MenuTestHelpers.ps1')
Add-Type @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class LiveUiNative {
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct Point { public int X, Y; public Point(int x, int y) { X = x; Y = y; } }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    private delegate bool EnumProc(IntPtr handle, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr handle, StringBuilder name, int capacity);
    public static int CountWindows(int pid, string title) {
        int count = 0;
        EnumWindows((handle, _) => {
            GetWindowThreadProcessId(handle, out uint actual);
            if (actual == pid && IsWindowVisible(handle)) {
                var name = new StringBuilder(256);
                GetWindowText(handle, name, name.Capacity);
                if (name.ToString() == title) count++;
            }
            return true;
        }, IntPtr.Zero);
        return count;
    }
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
    [StructLayout(LayoutKind.Sequential)] private struct MouseInput {
        public int X, Y; public uint Data, Flags, Time; public UIntPtr Extra;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Type; public MouseInput Mouse; }
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, Input[] values, int size);
    public static bool Wheel(int delta) {
        var input = new Input { Mouse = new MouseInput { Flags = 0x800, Data = unchecked((uint)delta) } };
        return SendInput(1, new[] { input }, Marshal.SizeOf<Input>()) == 1;
    }
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dest, int x, int y, int width, int height, IntPtr source, int left, int top, uint flags);
    public static bool Capture(IntPtr dest, Rect rect) {
        IntPtr dc = GetDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) return false;
        try { return BitBlt(dest, 0, 0, rect.Right-rect.Left, rect.Bottom-rect.Top, dc, rect.Left, rect.Top, 0x40CC0020); }
        finally { ReleaseDC(IntPtr.Zero, dc); }
    }
}
'@

$automation = [System.Windows.Automation.AutomationElement]
$descendants = [System.Windows.Automation.TreeScope]::Descendants
$output = $OutputDirectory
$isolated = Join-Path $PSScriptRoot ('artifacts/live-ui-verification/desktop-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Force -Path $output, $isolated
$settingsPath = Join-Path $isolated 'settings.json'
@'
{"Pinned":true,"BarMode":false,"BackgroundAlpha":179,"BarWidth":1210,"BarHeight":108,"Stocks":[{"Market":"KR","Symbol":"005930","Name":"삼성전자","Average":75000,"Percent":1000},{"Market":"US","Symbol":"AAPL","Name":"애플","Average":170,"Percent":1000},{"Market":"US","Symbol":"NVDA","Name":"엔비디아","Average":180,"Percent":1000,"Thresholds":{"RisePercent":null,"FallPercent":null}},{"Market":"US","Symbol":"TSLA","Name":"테슬라"},{"Market":"US","Symbol":"MSFT","Name":"마이크로소프트"},{"Market":"KR","Symbol":"000660","Name":"SK하이닉스"}]}
'@ | Set-Content -Encoding utf8 $settingsPath
@{
    FetchedAt = [DateTimeOffset]::UtcNow.ToString('o'); Country = 'KR'; Exchanges = @('KOSPI','KOSDAQ','KR_ETC');
    Items = @(@{ Symbol = '035420'; Name = '네이버'; Exchange = 'KOSPI'; Country = 'KR'; SecurityType = 'STOCK' })
} | ConvertTo-Json -Depth 6 | Set-Content -Encoding utf8 (Join-Path $isolated 'stock-catalog-KR.json')

function Check([bool]$ok, [string]$description) { if (-not $ok) { throw $description } }
function Hwnd($window) { return [IntPtr]$window.Current.NativeWindowHandle }
function Bounds([IntPtr]$handle) {
    $rect = [LiveUiNative+Rect]::new()
    Check ([LiveUiNative]::GetWindowRect($handle, [ref]$rect)) '검사 창 위치를 읽지 못했습니다.'
    return $rect
}
function Named($parent, [string]$name) {
    $match = [System.Windows.Automation.PropertyCondition]::new($automation::NameProperty, $name)
    for ($attempt = 0; $attempt -lt 8; $attempt++) {
        $control = $parent.FindFirst($descendants, $match)
        if ($control) { return $control }
        Start-Sleep -Milliseconds 80
    }
    throw "컨트롤 없음: $name"
}
function ById($parent, [string]$id) {
    $match = [System.Windows.Automation.PropertyCondition]::new($automation::AutomationIdProperty, $id)
    $control = $parent.FindFirst($descendants, $match)
    if (-not $control) { throw "자동화 ID 없음: $id" }
    return $control
}
function Invoke-Control($control) { $control.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep -Milliseconds 170 }
function Set-Input($control, [string]$text) { $control.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($text) }
function Read-Input($control) { return $control.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value }
function Saved-Stock([string]$symbol) { return (Get-Content -Raw $settingsPath | ConvertFrom-Json).Stocks | Where-Object Symbol -eq $symbol }
function Press-Key([IntPtr]$handle, [string]$key) {
    Check ([LiveUiNative]::GetForegroundWindow() -eq $handle) '검사 창이 활성화되지 않아 키 입력을 보내지 않았습니다.'
    [System.Windows.Forms.SendKeys]::SendWait($key)
    Start-Sleep -Milliseconds 160
}
function Raise([IntPtr]$handle) { Check ([LiveUiNative]::SetWindowPos($handle, [IntPtr](-1), 0, 0, 0, 0, 531)) '검사 창을 앞으로 가져오지 못했습니다.' }
function Drag([IntPtr]$handle, [int]$x, [int]$y, [int]$dx, [int]$dy) {
    Raise $handle
    $hit = [LiveUiNative]::GetAncestor([LiveUiNative]::WindowFromPoint([LiveUiNative+Point]::new($x, $y)), 2)
    Check ($hit -eq $handle) "드래그 시작점이 검사 창에 속하지 않습니다. ($x,$y), 대상=$handle, 가림=$hit"
    $null = [LiveUiNative]::SetCursorPos($x, $y)
    [LiveUiNative]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
    try {
        for ($step = 1; $step -le 12; $step++) {
            $null = [LiveUiNative]::SetCursorPos([int]($x + $dx * $step / 12), [int]($y + $dy * $step / 12))
            Start-Sleep -Milliseconds 22
        }
    } finally { [LiveUiNative]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero) }
    Start-Sleep -Milliseconds 180
}
function Move-Title($window, [int]$dx, [int]$dy) {
    $handle = Hwnd $window
    $short = [int](12 * [Math]::Sign($dx))
    foreach ($margin in @($false, $true)) {
        $thisX = if ($margin) { $dx - $short } else { $short }
        $thisY = if ($margin) { $dy } else { 0 }
        $travel = 0
        for ($attempt = 0; $attempt -lt 2 -and $travel -eq 0; $attempt++) {
            $before = Bounds $handle
            $title = (ById $window 'DragTitleText').Current.BoundingRectangle
            $y = [int]($title.Top + $title.Height / 2)
            $x = if ($margin) { [int]($title.Left - 5) } else { [int]($title.Left + 9) }
            Raise $handle
            Drag $handle $x $y $thisX $thisY
            $after = Bounds $handle
            $travel = [Math]::Sign($thisX) * ($after.Left - $before.Left)
        }
        Check ($travel -ge [Math]::Max(4, [Math]::Abs($thisX) * 0.6)) "제목 드래그가 적용되지 않았습니다. $($window.Current.Name), 여백=$margin, 이동=$travel"
    }
}
function Wheel-Chart($chart, [double]$fraction, [bool]$zoomIn) {
    $handle = Hwnd $chart
    $plot = (ById $chart 'ChartPlot').Current.BoundingRectangle
    $scale = (($plot.Width - 116) * $fraction)
    $x = [int]($plot.Left + 12 + $scale)
    # The WebView includes the OHLC readout and price legend above the interactive plot.
    $y = [int]($plot.Top + $plot.Height * 0.48)
    Raise $handle
    $target = [LiveUiNative]::GetAncestor([LiveUiNative]::WindowFromPoint([LiveUiNative+Point]::new($x, $y)), 2)
    Check ($target -eq $handle) '휠 검사 위치가 차트에 속하지 않습니다.'
    if ([LiveUiNative]::GetForegroundWindow() -ne $handle) { Drag $handle $x $y 0 0 }
    Check ([LiveUiNative]::GetForegroundWindow() -eq $handle) '휠을 보내기 전 차트 창이 활성화되지 않았습니다.'
    $null = [LiveUiNative]::SetCursorPos($x, $y)
    $delta = if ($zoomIn) { 120 } else { -120 }
    Check ([LiveUiNative]::Wheel($delta)) 'Windows에서 검사 휠 입력을 받지 않았습니다.'
    Start-Sleep -Milliseconds 230
}
function Chart-View($chart) {
    $text = (ById $chart 'ChartViewport').Current.Name
    Check ($text -match '^(최신|과거 탐색) · (\d+)개 · (\d\d[/.\-]\d\d \d\d:\d\d) ~ (\d\d[/.\-]\d\d \d\d:\d\d)$') "차트 탐색 상태 형식 오류. $text"
    $culture = [System.Globalization.CultureInfo]::InvariantCulture
    $start = [DateTime]::ParseExact(($Matches[3] -replace '[.\-]', '/'), 'MM/dd HH:mm', $culture)
    return [PSCustomObject]@{ Mode = $Matches[1]; Count = [int]$Matches[2]; Start = $start; Text = $text }
}
function Wait-Chart($chart) {
    $match = [System.Windows.Automation.PropertyCondition]::new($automation::AutomationIdProperty, 'ChartViewport')
    for ($attempt = 0; $attempt -lt 50; $attempt++) {
        $view = $chart.FindFirst($descendants, $match)
        if ($view -and $view.Current.Name -match '\d+개') { return }
        Start-Sleep -Milliseconds 120
    }
    $names = $chart.FindAll($descendants, [System.Windows.Automation.Condition]::TrueCondition) |
        ForEach-Object { $_.Current.Name } | Where-Object { $_ } | Select-Object -First 25
    throw "WebView2가 차트를 표시하지 못했습니다. Windows 요소: $($names -join ', ')"
}
function Average-AxisPixel($chart) {
    $plot = (ById $chart 'ChartPlot').Current.BoundingRectangle
    $screen = [System.Drawing.Bitmap]::new(1, [int]$plot.Height)
    $graphics = [System.Drawing.Graphics]::FromImage($screen)
    try {
        $graphics.CopyFromScreen([int]($plot.Right - 53), [int]$plot.Top, 0, 0, $screen.Size)
        for ($row = 0; $row -lt $screen.Height; $row++) {
            $pixel = $screen.GetPixel(0, $row)
            if ($pixel.R -eq 232 -and $pixel.G -eq 200 -and $pixel.B -eq 114) { return $row }
        }
        return -1
    } finally { $graphics.Dispose(); $screen.Dispose() }
}
function Scroll-Port($window) {
    $root = Named $window '관심종목 카드'
    $pattern = [System.Windows.Automation.ScrollPattern]::Pattern
    $port = $null
    if ($root.TryGetCurrentPattern($pattern, [ref]$port)) { return $port }
    $match = [System.Windows.Automation.PropertyCondition]::new($automation::IsScrollPatternAvailableProperty, $true)
    $scroll = $root.FindFirst($descendants, $match)
    if (-not $scroll) { throw '관심종목 스크롤 영역을 찾을 수 없습니다.' }
    return $scroll.GetCurrentPattern($pattern)
}
function Verify-Pan($window, [bool]$horizontal) {
    $root = Named $window '관심종목 카드'
    $selection = $root.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern)
    $before = @($selection.Current.GetSelection() | ForEach-Object { $_.Current.Name }) -join '|'
    $port = Scroll-Port $window
    $rect = $root.Current.BoundingRectangle
    if ($horizontal) {
        Check $port.Current.HorizontallyScrollable '가로 스크롤 영역이 없습니다.'
        $port.SetScrollPercent(0, -1)
        Drag (Hwnd $window) ([int]($rect.Left + 188)) ([int]($rect.Top + 38)) -155 0
        Check ($port.Current.HorizontalScrollPercent -gt 8) '좌우 드래그로 시세 카드가 이동하지 않았습니다.'
        $port.SetScrollPercent(0, -1)
    } else {
        Check $port.Current.VerticallyScrollable '세로 스크롤 영역이 없습니다.'
        $port.SetScrollPercent(-1, 0)
        Drag (Hwnd $window) ([int]($rect.Left + 76)) ([int]($rect.Top + 190)) 0 -150
        Check ($port.Current.VerticalScrollPercent -gt 15) '위아래 드래그로 시세 카드가 이동하지 않았습니다.'
        $port.SetScrollPercent(-1, 0)
    }
    $after = @($selection.Current.GetSelection() | ForEach-Object { $_.Current.Name }) -join '|'
    Check ($before -eq $after) '드래그 중 관심종목 선택이 변경됐습니다.'
    $bars = $root.FindAll($descendants, [System.Windows.Automation.PropertyCondition]::new($automation::ControlTypeProperty, [System.Windows.Automation.ControlType]::ScrollBar))
    Check (@($bars | Where-Object { -not $_.Current.IsOffscreen }).Count -eq 0) '카드 탐색 영역에 스크롤바가 표시됩니다.'
}
function Verify-Rates($window) {
    $samsung = Named $window '삼성전자 (KR 005930)'
    $prior = ById $samsung 'PriorReturn'
    $average = ById $samsung 'AverageReturn'
    Check ($prior.Current.Name -match '^전일 대비 \+.*%$' -and $average.Current.Name -match '^내 평단 대비 -.*%$') '같은 카드의 두 독립 수익률과 반대 부호가 표시되지 않습니다.'
    $bounds = $samsung.Current.BoundingRectangle
    $left = $prior.Current.BoundingRectangle
    $right = $average.Current.BoundingRectangle
    Check ($left.Left -ge $bounds.Left -and $right.Right -le $bounds.Right -and $left.Right -le $right.Left -and $right.Bottom -le $bounds.Bottom) '수익률의 두 열이 카드 영역에 나란히 들어가지 않습니다.'
    $tesla = Named $window '테슬라 (US TSLA)'
    Check ((ById $tesla 'PriorReturn').Current.Name -eq '전일 대비 —' -and (ById $tesla 'AverageReturn').Current.Name -eq '내 평단 대비 —') '비교 기준과 평단 미설정 상태가 각각 표시되지 않습니다.'
}
function Verify-NoInterference([IntPtr]$target, [IntPtr]$background, $rect) {
    $aboveTarget = $true
    for ($cursor = [LiveUiNative]::GetWindow($target, 0); $cursor -ne [IntPtr]::Zero; $cursor = [LiveUiNative]::GetWindow($cursor, 2)) {
        if ($cursor -eq $target) { $aboveTarget = $false; continue }
        if ($cursor -eq $background) { return (-not $aboveTarget) }
        if (-not [LiveUiNative]::IsWindowVisible($cursor)) { continue }
        $other = Bounds $cursor
        if ($other.Right -gt $rect.Left -and $other.Left -lt $rect.Right -and $other.Bottom -gt $rect.Top -and $other.Top -lt $rect.Bottom) { return $false }
    }
    return $false
}
function Save-Capture($window, [string]$name, $color, [bool]$keepPointer = $false, [int]$alpha = 179) {
    $target = Hwnd $window
    $rect = Bounds $target
    $width = $rect.Right - $rect.Left
    $height = $rect.Bottom - $rect.Top
    $work = [System.Windows.Forms.Screen]::FromHandle($target).WorkingArea
    $awayX = if ($rect.Left -gt $work.Left + 12) { $work.Left + 8 } else { $work.Right - 8 }
    $awayY = if ($rect.Top -gt $work.Top + 40) { $work.Top + 8 } else { $work.Bottom - 20 }
    if (-not $keepPointer) { $null = [LiveUiNative]::SetCursorPos($awayX, $awayY) }
    Start-Sleep -Milliseconds 180
    $backdrop.BackColor = $color
    $null = [LiveUiNative]::ShowWindow($backdrop.Handle, 4)
    Check ([LiveUiNative]::SetWindowPos($backdrop.Handle, [IntPtr](-1), $rect.Left, $rect.Top, $width, $height, 16)) '검사용 배경을 배치하지 못했습니다.'
    Raise $target
    [System.Windows.Forms.Application]::DoEvents()
    $backdrop.Refresh()
    Start-Sleep -Milliseconds 250
    Check (Verify-NoInterference $target $backdrop.Handle $rect) "$name 검사 창 주변에 다른 창이 있어 화면을 저장하지 않았습니다."
    $image = [System.Drawing.Bitmap]::new($width, $height)
    $graphics = [System.Drawing.Graphics]::FromImage($image)
    try {
        $dc = $graphics.GetHdc()
        try { Check ([LiveUiNative]::Capture($dc, $rect)) 'Windows 합성 캡처 실패' }
        finally { $graphics.ReleaseHdc($dc) }
        $sample = $image.GetPixel(7, [int]($height * 0.62))
        $red = $color.R * (255 - $alpha) / 255
        $green = $color.G * (255 - $alpha) / 255
        $blue = $color.B * (255 - $alpha) / 255
        Check ([Math]::Abs($sample.R - $red) -le 5 -and [Math]::Abs($sample.G - $green) -le 5 -and [Math]::Abs($sample.B - $blue) -le 5) "$name 창 배경의 합성값 불일치. 픽셀 $sample, 뒤 배경 $color, 알파 $alpha."
        $image.Save((Join-Path $output "$name.png"), [System.Drawing.Imaging.ImageFormat]::Png)
        if ($name.StartsWith('chart-')) {
            $plot = (ById $window 'ChartPlot').Current.BoundingRectangle
            $matched = 0
            $total = 0
            for ($x = 0.12; $x -lt 0.73; $x += 0.061) {
                for ($y = 0.27; $y -lt 0.73; $y += 0.043) {
                    $point = $image.GetPixel([int]($plot.Left - $rect.Left + $plot.Width * $x), [int]($plot.Top - $rect.Top + $plot.Height * $y))
                    $total++
                    if ([Math]::Abs($point.R - $red) -le 4 -and [Math]::Abs($point.G - $green) -le 4 -and [Math]::Abs($point.B - $blue) -le 4) { $matched++ }
                }
            }
            Check ($matched -ge $total * 0.55) "$name 차트 내부에 뒤 배경이 반투명으로 합성되지 않았습니다. 일치 $matched/$total, 마지막 픽셀 $point, 알파 $alpha."
            Write-Output "$name 합성 검사: 차트 빈 영역 $matched/$total, 알파 $alpha, 뒤 RGB $($color.R)/$($color.G)/$($color.B)"
        }
        Check (Verify-NoInterference $target $backdrop.Handle $rect) '캡처 직후에 다른 창이 겹쳤습니다.'
    } finally { $graphics.Dispose(); $image.Dispose(); $null = [LiveUiNative]::ShowWindow($backdrop.Handle, 0) }
}

function Test-TickerChart($main) {
    Save-Capture $main 'ticker' $dark
    $apple = Named $main '애플 (US AAPL)'
    $appleBox = $apple.Current.BoundingRectangle
    Drag (Hwnd $main) ([int]($appleBox.Left + 55)) ([int]($appleBox.Top + 41)) 0 0
    Press-Key (Hwnd $main) '{ENTER}'
    $daily = Find-WidgetTestWindow $proc.Id '애플 차트'
    $appleChartButton = (ById $apple 'OpenChart').Current.BoundingRectangle
    Drag (Hwnd $main) ([int]($appleChartButton.Left + $appleChartButton.Width / 2)) ([int]($appleChartButton.Top + $appleChartButton.Height / 2)) 0 0
    Check ([LiveUiNative]::CountWindows($proc.Id, '애플 차트') -eq 1) '가로 모드 마우스 조작에서 같은 차트가 재사용되지 않았습니다.'
    Wait-Chart $daily
    $handle = Hwnd $daily
    $before = Bounds $handle
    $work = [System.Windows.Forms.Screen]::FromHandle($handle).WorkingArea
    $side = if ($before.Left -gt $work.Left + 70) { -60 } else { 60 }
    Move-Title $daily $side 10
    $placed = Bounds $handle
    Check ([Math]::Abs($placed.Left - $before.Left) -ge 38) '가로 모드에서 연 차트를 제목으로 옮기지 못했습니다.'
    $grip = (ById $daily 'ChartResize').Current.BoundingRectangle
    $resizeX = if ($placed.Right + 34 -lt $work.Right) { 32 } else { -32 }
    $resizeY = if ($placed.Bottom + 34 -lt $work.Bottom) { 32 } else { -32 }
    Drag $handle ([int]($grip.Left + $grip.Width / 2)) ([int]($grip.Top + $grip.Height / 2)) $resizeX $resizeY
    $after = Bounds $handle
    Check ([Math]::Abs(($placed.Right - $placed.Left) - ($after.Right - $after.Left)) -ge 20 -and
        [Math]::Abs(($placed.Bottom - $placed.Top) - ($after.Bottom - $after.Top)) -ge 20) '가로 모드 차트 리사이즈 실패'
    $visible = Chart-View $daily
    Wheel-Chart $daily 0.38 $true
    Check ((Chart-View $daily).Count -lt $visible.Count) '가로 모드 차트 휠 확대 실패'
    $plot = (ById $daily 'ChartPlot').Current.BoundingRectangle
    Drag $handle ([int]($plot.Left + $plot.Width * 0.36)) ([int]($plot.Top + 85)) 130 0
    Check ((Chart-View $daily).Mode -eq '과거 탐색') '가로 모드 차트 드래그로 과거 봉을 보지 못했습니다.'
    Drag $handle ([int]($plot.Left + $plot.Width * 0.56)) ([int]($plot.Top + 85)) 0 0
    Press-Key $handle '{LEFT}'
    Save-Capture $daily 'chart-ticker-crosshair' $light $true
    Press-Key $handle '{HOME}'
    Start-Sleep -Milliseconds 400
    Check ((Chart-View $daily).Mode -eq '최신') '가로 모드 차트의 키보드 최신 복귀 실패'
    Invoke-Control (ById $daily 'ChartDay')
    Check ((ById $daily 'ChartSource').Current.Name -match 'AAPL.*USD.*예시 시세') '가로 모드의 차트 종목·통화·출처 오류'
    Check ((ById $daily 'ChartPeriod').Current.Name -match '일봉.*200개.*현지 거래일 기준') '일봉 기간과 시간대 안내 오류'
    Check ((ById $daily 'ChartFeed').Current.Name -match '일봉.*조회 기준') '일봉 조회 기준 안내가 없습니다.'
    Wait-Chart $daily
    Save-Capture $daily 'chart-day' $dark
    Save-Capture $daily 'chart-day-light' $light
    (ById $daily 'ChartDay').SetFocus()
    Press-Key (Hwnd $daily) '{ESC}'
    Check ([WidgetTestWindows]::Find($proc.Id, '애플 차트') -eq [IntPtr]::Zero) 'Esc로 차트를 닫지 못했습니다.'
}

$originalPath = $env:STOCK_WIDGET_DATA_DIR
$env:STOCK_WIDGET_DATA_DIR = $isolated
$mouse = [LiveUiNative+Point]::new(0, 0)
$null = [LiveUiNative]::GetCursorPos([ref]$mouse)
$backdrop = [System.Windows.Forms.Form]::new()
$backdrop.FormBorderStyle = 'None'
$backdrop.ShowInTaskbar = $false
$backdrop.Show()
$dark = [System.Drawing.Color]::FromArgb(36, 43, 54)
$light = [System.Drawing.Color]::FromArgb(219, 228, 238)
$proc = $null
try {
    $proc = Start-Process -FilePath (Resolve-Path -LiteralPath $Exe) -WindowStyle Hidden -PassThru
    $main = Find-WidgetTestWindow $proc.Id '주식 위젯'
    Start-Sleep -Milliseconds 300
    if (-not $ChartOnly) { Verify-Pan $main $false }
    Verify-Rates $main
    Save-Capture $main 'small' $dark
    $first = Named $main '삼성전자 (KR 005930)'
    $card = $first.Current.BoundingRectangle
    Drag (Hwnd $main) ([int]($card.Left + 70)) ([int]($card.Top + 40)) 0 0
    $selection = (Named $main '관심종목 카드').GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern)
    Check ($selection.Current.GetSelection()[0].Current.Name -eq '삼성전자 (KR 005930)') '카드 클릭으로 종목을 선택하지 못했습니다.'
    Press-Key (Hwnd $main) '{DOWN}'
    Check ($selection.Current.GetSelection()[0].Current.Name -eq '애플 (US AAPL)') '키보드 방향키로 카드를 선택하지 못했습니다.'
    Press-Key (Hwnd $main) '{UP}'
    $firstMain = Bounds (Hwnd $main)

    $chartButton = ById $first 'OpenChart'
    $chartBox = $chartButton.Current.BoundingRectangle
    Drag (Hwnd $main) ([int]($chartBox.Left + $chartBox.Width / 2)) ([int]($chartBox.Top + $chartBox.Height / 2)) 0 0
    $chart = Find-WidgetTestWindow $proc.Id '삼성전자 차트'
    Wait-Chart $chart
    Check ((ById $chart 'ChartSource').Current.Name -match '005930.*KRW.*예시 시세') '작은 창의 차트 종목·통화·출처 오류'
    Check ((ById $chart 'ChartPeriod').Current.Name -match '1분봉.*20[01]개.*PC 현지 시간') '1분봉 기간과 시간대 안내 오류'
    Check ((ById $chart 'ChartAverage').Current.Name -match '내 평단.*75[, ]?000원') '차트의 초기 평단이 잘못 표시됩니다.'
    Check ((ById $chart 'ChartCurrentPrice').Current.Name -match '현재가.*\d+원' -and (ById $chart 'ChartLastTrade').Current.Name -match '\d\d:\d\d:\d\d') '현재가 또는 체결 수신 시각이 없습니다.'
    $oldChart = Bounds (Hwnd $chart)
    $chartWork = [System.Windows.Forms.Screen]::FromHandle((Hwnd $chart)).WorkingArea
    $moveX = [int]([Math]::Min($chartWork.Right - ($oldChart.Right - $oldChart.Left) - 65, $firstMain.Right + 75) - $oldChart.Left)
    if ([Math]::Abs($moveX) -lt 25) { $moveX = -50 }
    Move-Title $chart $moveX 18
    $movedChart = Bounds (Hwnd $chart)
    Check ([Math]::Abs($movedChart.Left - $oldChart.Left) -ge 24) '차트 제목의 독립 이동이 동작하지 않습니다.'
    $grip = (ById $chart 'ChartResize').Current.BoundingRectangle
    $growX = if ($movedChart.Right + 44 -lt $chartWork.Right) { 42 } else { -42 }
    $growY = if ($movedChart.Bottom + 34 -lt $chartWork.Bottom) { 32 } else { -32 }
    Drag (Hwnd $chart) ([int]($grip.Left + $grip.Width / 2)) ([int]($grip.Top + $grip.Height / 2)) $growX $growY
    $sizedChart = Bounds (Hwnd $chart)
    Check ([Math]::Abs(($sizedChart.Right - $sizedChart.Left) - ($movedChart.Right - $movedChart.Left)) -ge 28 -and
        [Math]::Abs(($sizedChart.Bottom - $sizedChart.Top) - ($movedChart.Bottom - $movedChart.Top)) -ge 20) '차트 너비와 높이를 따로 조절하지 못했습니다.'
    Drag (Hwnd $main) ([int]($card.Left + 70)) ([int]($card.Top + 40)) 0 0
    Press-Key (Hwnd $main) '{ENTER}'
    $sameChart = Find-WidgetTestWindow $proc.Id '삼성전자 차트'
    $numberOfCharts = [LiveUiNative]::CountWindows($proc.Id, '삼성전자 차트')
    Check ((Hwnd $sameChart) -eq (Hwnd $chart) -and $numberOfCharts -eq 1) "같은 종목의 차트 창이 재사용되지 않았습니다. 표시 창 $numberOfCharts"
    Save-Capture $chart 'chart-minute' $dark
    Save-Capture $chart 'chart-minute-light' $light
    Invoke-WidgetCommand $main '설정'
    $opacitySettings = Find-WidgetTestWindow $proc.Id '위젯 설정'
    $opacityRange = (ById $opacitySettings 'OpacitySlider').GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern)
    $opacityRange.SetValue(52)
    Save-Capture $chart 'chart-minute-alpha-52' $light $false 133
    Check ((Get-Content -Raw $settingsPath | ConvertFrom-Json).BackgroundAlpha -eq 133) '공통 불투명도 설정이 저장되지 않았습니다.'
    $opacityRange.SetValue(70)
    Invoke-Control (ById $opacitySettings 'PopupClose')
    Check ([WidgetTestWindows]::Find($proc.Id, '삼성전자 차트') -eq (Hwnd $chart)) '배경 불투명도 변경 때 차트가 다시 열렸습니다.'
    Save-Capture $chart 'chart-minute-alpha-restored' $light
    $plot = (ById $chart 'ChartPlot').Current.BoundingRectangle
    Drag (Hwnd $chart) ([int]($plot.Left + $plot.Width * 0.58)) ([int]($plot.Top + $plot.Height * 0.4)) 0 0
    Press-Key (Hwnd $chart) '{LEFT}'
    Save-Capture $chart 'chart-crosshair' $dark $true
    $oldAverageY = Average-AxisPixel $chart
    Check ($oldAverageY -ge 0) '가격축에서 평단 라벨을 확인할 수 없습니다.'
    Drag (Hwnd $chart) ([int]($plot.Right - 35)) ([int]($plot.Top + $plot.Height * 0.45)) 0 84
    Start-Sleep -Milliseconds 240
    $manualAverageY = Average-AxisPixel $chart
    Check ($manualAverageY -lt 0 -or [Math]::Abs($manualAverageY - $oldAverageY) -ge 5) '가격축을 끌어 확대할 때 평단 위치가 바뀌지 않았습니다.'
    Invoke-Control (Named $chart '최신으로')
    Check ((Average-AxisPixel $chart) -ge 0) '최신 복귀 이후 가격축이 자동 범위로 돌아오지 않았습니다.'
    $beforeZoom = Chart-View $chart
    Wheel-Chart $chart 0.40 $true
    $afterZoom = Chart-View $chart
    Check ($afterZoom.Count -lt $beforeZoom.Count) "마우스 휠 확대가 되지 않았습니다. 전 $($beforeZoom.Text), 후 $($afterZoom.Text)"
    $oldAnchor = $beforeZoom.Start.AddMinutes([Math]::Floor(0.40 * $beforeZoom.Count))
    $newAnchor = $afterZoom.Start.AddMinutes([Math]::Floor(0.40 * $afterZoom.Count))
    Check ([Math]::Abs(($oldAnchor - $newAnchor).TotalMinutes) -le 4) '확대 중 커서 아래 시점이 이동했습니다.'
    Wheel-Chart $chart 0.40 $false
    $zoomedOut = Chart-View $chart
    Check ($zoomedOut.Count -gt $afterZoom.Count) '마우스 휠 축소가 되지 않았습니다.'
    $plot = (ById $chart 'ChartPlot').Current.BoundingRectangle
    Drag (Hwnd $chart) ([int]($plot.Left + $plot.Width * 0.35)) ([int]($plot.Top + 85)) 140 0
    $past = Chart-View $chart
    Check ($past.Start -lt $zoomedOut.Start) '드래그로 과거 봉을 탐색하지 못했습니다.'
    Start-Sleep -Milliseconds 2200
    Check ((Chart-View $chart).Text -eq $past.Text -and (ById $chart 'ChartAverage').Current.Name -match '원') '새 예시 체결이 과거 위치나 평단선을 바꿨습니다.'
    Save-Capture $chart 'chart-past-zoom' $dark
    Invoke-Control (Named $chart '최신으로')
    Start-Sleep -Milliseconds 430
    Check ((Chart-View $chart).Mode -eq '최신' -and (Chart-View $chart).Start -gt $past.Start) '최신 봉 복귀가 되지 않았습니다.'
    $beforeTimeScale = Chart-View $chart
    Drag (Hwnd $chart) ([int]($plot.Left + $plot.Width * 0.50)) ([int]($plot.Bottom - 8)) -105 0
    Start-Sleep -Milliseconds 240
    Check ([Math]::Abs((Chart-View $chart).Count - $beforeTimeScale.Count) -ge 3) '하단 시간축을 좌우로 끌어 확대 범위를 바꾸지 못했습니다.'
    foreach ($unit in 3,5,10,15,30) {
        Select-WidgetOption (ById $chart 'ChartIntervals') "${unit}분봉"
        Check ((ById $chart 'ChartPeriod').Current.Name -match "^${unit}분봉.+개") "${unit}분봉 전환이 실패했습니다."
    }
    Save-Capture $chart 'chart-30min' $dark
    Raise (Hwnd $chart)
    (ById $chart 'ChartIntervals').SetFocus()
    Press-Key (Hwnd $chart) '{HOME}'
    Check ((ById $chart 'ChartPeriod').Current.Name -match '^1분봉') '키보드 분봉 단위 변경이 실패했습니다.'
    if ($ChartOnly) {
        Invoke-Control (ById $chart 'PopupClose')
        Invoke-WidgetCommand $main '작은 창 / 가로 모드'
        $main = Find-WidgetTestWindow $proc.Id '주식 위젯'
        Test-TickerChart $main
        Invoke-WidgetCommand $main '닫기'
        Check ($proc.WaitForExit(5000)) '차트 검사가 종료되지 않았습니다.'
        Write-Output "Windows x64 차트 검사 통과. Deploy: $Exe`nFixture: $isolated`nCapture: $output"
        return
    }
    Verify-Pan $main $false

    Invoke-WidgetCommand $main '설정'
    $settings = Find-WidgetTestWindow $proc.Id '위젯 설정'
    $old = Bounds (Hwnd $settings)
    Move-Title $settings 90 45
    $movedSettings = Bounds (Hwnd $settings)
    Check ($movedSettings.Left -gt $old.Left + 45) '설정 창 제목으로 독립 이동할 수 없습니다.'
    $target = ById $settings 'TargetStock'
    Select-WidgetOption $target '삼성전자 (KR 005930)'
    $averageBox = ById $settings 'Average'
    $riseBox = ById $settings 'RisePercent'
    $fallBox = ById $settings 'FallPercent'
    Check ((Read-Input $riseBox) -eq '1000' -and (Read-Input $fallBox) -eq '1000') '이전 단일 ±값이 양쪽에 복원되지 않았습니다.'
    Set-Input $riseBox '5'
    Set-Input $fallBox '7'
    Invoke-Control (Named $settings '알림 저장')
    $samsung = Saved-Stock '005930'
    Check ($samsung.Thresholds.RisePercent -eq 5 -and $samsung.Thresholds.FallPercent -eq 7 -and
        $null -eq $samsung.PSObject.Properties['Percent']) '방향별 저장 또는 이전 필드 제거 실패'
    Save-Capture $settings 'settings' $light
    Set-Input $averageBox '64000'
    Set-Input $riseBox '8'
    Set-Input $fallBox '-3'
    Invoke-Control (Named $settings '알림 저장')
    $unchangedSamsung = Saved-Stock '005930'
    Check ((ById $settings 'AlertStatus').Current.Name -match '하락 %' -and $unchangedSamsung.Average -eq 75000 -and
        $unchangedSamsung.Thresholds.RisePercent -eq 5 -and $unchangedSamsung.Thresholds.FallPercent -eq 7) '무효 입력이 기존 설정의 일부를 바꿨습니다.'
    foreach ($invalidRise in @('0', 'abc')) {
        Set-Input $riseBox $invalidRise
        Set-Input $fallBox '7'
        Invoke-Control (Named $settings '알림 저장')
        Check ((ById $settings 'AlertStatus').Current.Name -match '상승 %' -and (Saved-Stock '005930').Thresholds.RisePercent -eq 5) '0 또는 숫자가 아닌 상승 입력을 허용했습니다.'
    }
    Set-Input $averageBox '-2500'
    Set-Input $riseBox '8'
    Invoke-Control (Named $settings '알림 저장')
    Check ((ById $settings 'AlertStatus').Current.Name -match '평단가' -and (Saved-Stock '005930').Average -eq 75000 -and
        (Saved-Stock '005930').Thresholds.RisePercent -eq 5) '무효 평단과 함께 임계값의 변경을 허용했습니다.'
    Invoke-Control (Named $settings '종목 검색')
    $search = Find-WidgetTestWindow $proc.Id '종목 검색'
    $old = Bounds (Hwnd $search)
    Move-Title $search 115 -52
    Check ((Bounds (Hwnd $search)).Left -gt $old.Left + 65) '검색 창 제목으로 독립 이동할 수 없습니다.'
    Set-Input (ById $search 'SearchQuery') '네이버'
    Invoke-Control (Named $search '검색')
    $resultItems = (ById $search 'SearchResults').FindAll($descendants, [System.Windows.Automation.PropertyCondition]::new($automation::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem))
    Check ($resultItems.Count -eq 1) '격리 국내 종목 검색 결과 개수 불일치'
    $resultItems[0].GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Save-Capture $search 'search' $dark
    Invoke-Control (Named $settings '토스 연결 설정')
    $toss = Find-WidgetTestWindow $proc.Id '토스 API 연결 설정'
    $old = Bounds (Hwnd $toss)
    Move-Title $toss 120 42
    Check ((Bounds (Hwnd $toss)).Left -gt $old.Left + 75) '토스 연결 창 제목으로 독립 이동할 수 없습니다.'
    Check ((Bounds (Hwnd $settings)).Left -eq $movedSettings.Left) '다른 창 이동이 설정 창에 영향을 주었습니다.'
    foreach ($window in @($settings, $search, $toss)) {
        Check (([LiveUiNative]::GetWindowLong((Hwnd $window), -16) -band 0x00C00000) -eq 0) 'Windows 제목표시줄이 표시됩니다.'
    }
    Invoke-Control (Named $toss '저장 키로 연결')
    $null = Named $toss '저장된 토스 키가 없습니다. 토스 연결 설정에서 입력하세요.'
    Save-Capture $toss 'toss-connection' $light

    Invoke-Control (ById $toss 'PopupClose')
    Invoke-Control (Named $search '선택 종목 추가')
    Check (((Get-Content -Raw $settingsPath | ConvertFrom-Json).Stocks[-1].Symbol) -eq '035420') '종목 검색 선택이 관심종목에 저장되지 않았습니다.'
    $target = ById $settings 'TargetStock'
    Select-WidgetOption $target '삼성전자 (KR 005930)'
    Set-Input $averageBox '70000'
    Set-Input $riseBox '1000'
    Set-Input $fallBox '1000'
    Invoke-Control (Named $settings '알림 저장')
    Check ((ById $chart 'ChartAverage').Current.Name -match '내 평단.*70[, ]?000원') '차트 평단 수정이 즉시 반영되지 않았습니다.'
    Invoke-Control (Named $settings '알림 해제')
    $cleared = Saved-Stock '005930'
    Check ($cleared.Average -eq 70000 -and $null -eq $cleared.Thresholds.RisePercent -and $null -eq $cleared.Thresholds.FallPercent -and
        (ById $chart 'ChartAverage').Current.Name -match '70[, ]?000' -and (ById (Named $main '삼성전자 (KR 005930)') 'AverageReturn').Current.Name -match '\+.*%') '알림 해제 후 평단선 또는 내 평단 대비가 사라졌습니다.'
    Invoke-Control (Named $settings '평단 지우기')
    $deleted = Saved-Stock '005930'
    Check ($null -eq $deleted.Average -and $null -eq $deleted.Thresholds.RisePercent -and $null -eq $deleted.Thresholds.FallPercent -and
        (ById $chart 'ChartAverage').Current.Name -match '미설정' -and (ById (Named $main '삼성전자 (KR 005930)') 'AverageReturn').Current.Name -eq '내 평단 대비 —') '평단 삭제가 차트·카드 및 알림에 적용되지 않았습니다.'
    Set-Input $averageBox '75000'
    Invoke-Control (Named $settings '알림 저장')
    Check ((Saved-Stock '005930').Average -eq 75000 -and $null -eq (Saved-Stock '005930').Thresholds.RisePercent -and
        $null -eq (Saved-Stock '005930').Thresholds.FallPercent) '두 칸을 비운 저장에서 평단이 유지되지 않았습니다.'
    Select-WidgetOption $target '애플 (US AAPL)'
    Check ((Read-Input $riseBox) -eq '1000' -and (Read-Input $fallBox) -eq '1000') '다른 종목의 저장 설정이 바뀌었습니다.'
    Set-Input $riseBox '6'
    Set-Input $fallBox ''
    Invoke-Control (Named $settings '알림 저장')
    Check ((Saved-Stock 'AAPL').Thresholds.RisePercent -eq 6 -and $null -eq (Saved-Stock 'AAPL').Thresholds.FallPercent) '한쪽만 활성인 설정이 저장되지 않았습니다.'
    Select-WidgetOption $target '엔비디아 (US NVDA)'
    Check ((Read-Input $riseBox) -eq '' -and (Read-Input $fallBox) -eq '') '새 형식의 비활성 방향이 이전 ± 값 때문에 다시 켜졌습니다.'
    Select-WidgetOption $target '마이크로소프트 (US MSFT)'
    Set-Input $averageBox '200'
    Set-Input $fallBox '12'
    Invoke-Control (Named $settings '알림 저장')
    Select-WidgetOption $target '네이버 (KR 035420)'
    Set-Input (ById $settings 'Average') '1000000'
    Set-Input $fallBox '1000'
    Invoke-Control (Named $settings '알림 저장')
    Check ((Saved-Stock '035420').Thresholds.FallPercent -eq 1000 -and $null -eq (Saved-Stock '035420').Thresholds.RisePercent) '하락 방향만 저장하는 검사 실패'
    Invoke-Control (Named $settings '선택 삭제')
    Check (@((Get-Content -Raw $settingsPath | ConvertFrom-Json).Stocks | Where-Object Symbol -eq '035420').Count -eq 0) '선택 종목 삭제 회귀 검사 실패'
    Select-WidgetOption $target '테슬라 (US TSLA)'
    $move = Named $settings '맨 앞으로'
    Raise (Hwnd $settings)
    $move.SetFocus()
    Press-Key (Hwnd $settings) '{ENTER}'
    Check (((Get-Content -Raw $settingsPath | ConvertFrom-Json).Stocks[0].Symbol) -eq 'TSLA') '키보드 맨 앞으로 명령이 저장되지 않았습니다.'
    Check ([WidgetTestWindows]::Find($proc.Id, '삼성전자 차트') -eq (Hwnd $chart)) '차트를 연 상태에서 기존 위젯을 조작하지 못했습니다.'
    Press-Key (Hwnd $settings) '{ESC}'
    Invoke-Control (ById $chart 'PopupClose')
    Invoke-WidgetCommand $main '작은 창 / 가로 모드'
    $main = Find-WidgetTestWindow $proc.Id '주식 위젯'
    Verify-Pan $main $true
    Verify-Rates $main
    Test-TickerChart $main
    $barBefore = Bounds (Hwnd $main)
    Invoke-WidgetCommand $main '설정'
    $settings = Find-WidgetTestWindow $proc.Id '위젯 설정'
    Invoke-Control (Named $settings '토스 연결 설정')
    $toss = Find-WidgetTestWindow $proc.Id '토스 API 연결 설정'
    Invoke-Control (ById $toss 'PopupClose')
    Invoke-Control (ById $settings 'PopupClose')
    $barAfter = Bounds (Hwnd $main)
    Check ($barBefore.Left -eq $barAfter.Left -and $barBefore.Top -eq $barAfter.Top -and $barBefore.Right -eq $barAfter.Right -and $barBefore.Bottom -eq $barAfter.Bottom) '보조 창을 열고 닫은 후 시세바 크기나 위치가 바뀌었습니다.'
    Invoke-WidgetCommand $main '닫기'
    Check ($proc.WaitForExit(5000)) '검사 앱이 종료되지 않았습니다.'

    $proc = Start-Process -FilePath (Resolve-Path -LiteralPath $Exe) -WindowStyle Hidden -PassThru
    $main = Find-WidgetTestWindow $proc.Id '주식 위젯'
    $saved = Get-Content -Raw $settingsPath | ConvertFrom-Json
    Check ($saved.BarMode -and $saved.Stocks[0].Symbol -eq 'TSLA' -and $saved.BackgroundAlpha -eq 179) '모드·종목 순서·불투명도 복원 설정 불일치'
    $restart = Bounds (Hwnd $main)
    Check ($barBefore.Left -eq $restart.Left -and $barBefore.Top -eq $restart.Top -and $barBefore.Right -eq $restart.Right -and $barBefore.Bottom -eq $restart.Bottom) '재실행 후 시세바 크기나 위치 불일치'
    $rows = (Named $main '관심종목 카드').FindAll($descendants, [System.Windows.Automation.PropertyCondition]::new($automation::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem))
    Check ($rows.Count -eq 6 -and $rows[0].Current.Name -eq '테슬라 (US TSLA)') "재실행 후 첫 종목 위치 불일치. 표시 항목 $($rows.Count), 첫 이름 $($rows[0].Current.Name)"
    Invoke-WidgetCommand $main '설정'
    $settings = Find-WidgetTestWindow $proc.Id '위젯 설정'
    $target = ById $settings 'TargetStock'
    Select-WidgetOption $target '애플 (US AAPL)'
    Check ((Read-Input (ById $settings 'Average')) -eq '170' -and (Read-Input (ById $settings 'RisePercent')) -eq '6' -and
        (Read-Input (ById $settings 'FallPercent')) -eq '') '재실행 후 한쪽 비활성 복원 실패'
    Select-WidgetOption $target '삼성전자 (KR 005930)'
    Check ((Read-Input (ById $settings 'Average')) -eq '75000' -and (Read-Input (ById $settings 'RisePercent')) -eq '' -and
        (Read-Input (ById $settings 'FallPercent')) -eq '') '재실행 후 두 방향 비활성과 평단 복원 실패'
    Select-WidgetOption $target '마이크로소프트 (US MSFT)'
    Check ((Read-Input (ById $settings 'Average')) -eq '200' -and (Read-Input (ById $settings 'RisePercent')) -eq '' -and
        (Read-Input (ById $settings 'FallPercent')) -eq '12') '재실행 후 하락 방향만 켠 설정 복원 실패'
    Invoke-Control (ById $settings 'PopupClose')
    Invoke-WidgetCommand $main '닫기'
    Check ($proc.WaitForExit(5000)) '재실행 검사 앱이 종료되지 않았습니다.'
    Write-Output 'Windows x64 격리 검사 통과: 가격축·시간축 드래그, 실제 휠 커서 기준 확대·축소, 과거 드래그·동일 시점 유지, 최신 복귀, 1·3·5·10·15·30분 및 일봉, 평단선과 창 조작, 기존 검색·시세·방향별 알림 회귀, 합성 캡처.'
    Write-Output "Deploy: $Exe`nFixture: $isolated`nCapture: $output"
} finally {
    if ($proc -and -not $proc.HasExited) { $proc.Kill(); $proc.WaitForExit(4000) | Out-Null }
    $backdrop.Dispose()
    $null = [LiveUiNative]::SetCursorPos($mouse.X, $mouse.Y)
    $env:STOCK_WIDGET_DATA_DIR = $originalPath
}
