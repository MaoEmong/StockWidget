function Find-WidgetMenuItem($root, [string]$name) {
    $automation = [System.Windows.Automation.AutomationElement]
    $nameMatch = [System.Windows.Automation.PropertyCondition]::new($automation::NameProperty, $name)
    $itemMatch = [System.Windows.Automation.PropertyCondition]::new($automation::ControlTypeProperty, [System.Windows.Automation.ControlType]::MenuItem)
    $condition = [System.Windows.Automation.AndCondition]::new($nameMatch, $itemMatch)
    $process = [System.Windows.Automation.PropertyCondition]::new($automation::ProcessIdProperty, $root.Current.ProcessId)
    for ($i = 0; $i -lt 20; $i++) {
        $windows = $automation::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $process)
        foreach ($window in @($root) + @($windows | ForEach-Object { $_ })) {
            $item = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
            if ($item -and -not $item.Current.IsOffscreen) { return $item }
        }
        Start-Sleep -Milliseconds 80
    }
    throw "표시된 메뉴 항목을 찾지 못했습니다. $name"
}

function Invoke-WidgetCommand($root, [string]$name) {
    $automation = [System.Windows.Automation.AutomationElement]
    $condition = [System.Windows.Automation.PropertyCondition]::new($automation::NameProperty, '위젯 메뉴')
    $button = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
    if (-not $button) { throw '위젯 메뉴 버튼을 찾지 못했습니다.' }
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $item = Find-WidgetMenuItem $root $name
    $item.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 200
}

Add-Type @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class WidgetTestWindows {
    private delegate bool EnumProc(IntPtr handle, IntPtr state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr state);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint pid);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetWindowText(IntPtr handle, StringBuilder text, int max);
    public static IntPtr Find(int pid, string title) {
        IntPtr result = IntPtr.Zero;
        EnumWindows((h, s) => {
            GetWindowThreadProcessId(h, out uint process);
            if (process != pid) return true;
            var text = new StringBuilder(256);
            GetWindowText(h, text, text.Capacity);
            if (text.ToString() != title) return true;
            result = h;
            return false;
        }, IntPtr.Zero);
        return result;
    }
}
'@

function Find-WidgetTestWindow([int]$processId, [string]$title) {
    for ($i = 0; $i -lt 30; $i++) {
        $handle = [WidgetTestWindows]::Find($processId, $title)
        if ($handle -ne [IntPtr]::Zero) { return [System.Windows.Automation.AutomationElement]::FromHandle($handle) }
        Start-Sleep -Milliseconds 150
    }
    throw "검사 창 없음: $title"
}

function Select-WidgetOption($combo, [string]$text) {
    $expand = $combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    $expand.Expand()
    Start-Sleep -Milliseconds 180
    $condition = [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, $text),
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem))
    $item = $combo.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
    if (-not $item) { throw "선택 항목 없음: $text" }
    $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    if ($expand.Current.ExpandCollapseState -eq [System.Windows.Automation.ExpandCollapseState]::Expanded) { $expand.Collapse() }
}
