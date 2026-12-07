# Prints the text of the Notepad window in front (UI Automation). P0 checks only.
[Console]::OutputEncoding = [Text.Encoding]::UTF8
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$p = Get-Process notepad | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$root = [Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
$cond = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Document)
$doc = $root.FindFirst([Windows.Automation.TreeScope]::Descendants, $cond)
if (-not $doc) {
  $cond = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Edit)
  $doc = $root.FindFirst([Windows.Automation.TreeScope]::Descendants, $cond)
}
$tp = $doc.GetCurrentPattern([Windows.Automation.TextPattern]::Pattern)
"[" + $tp.DocumentRange.GetText(-1) + "]"
