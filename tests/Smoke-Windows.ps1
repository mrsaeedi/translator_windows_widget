param(
    [string]$Executable = (Join-Path $PSScriptRoot '..\dist\windows-x64\FloatingTranslator.exe'),
    [string]$CaptureDirectory
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
if ($CaptureDirectory) {
    Add-Type -AssemblyName System.Drawing
    Add-Type -AssemblyName System.Windows.Forms
    New-Item -ItemType Directory -Force $CaptureDirectory | Out-Null
}

function Wait-Element([int]$ProcessId, [string]$AutomationId, [switch]$AllowOffscreen) {
    $tree = [System.Windows.Automation.TreeScope]
    $auto = [System.Windows.Automation.AutomationElement]
    $byProcess = New-Object System.Windows.Automation.PropertyCondition($auto::ProcessIdProperty, $ProcessId)
    $byId = New-Object System.Windows.Automation.PropertyCondition($auto::AutomationIdProperty, $AutomationId)
    for ($attempt = 0; $attempt -lt 200; $attempt++) {
        $process = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
        if ($null -eq $process) { throw "Floating Translator exited while waiting for '$AutomationId'." }
        foreach ($window in $auto::RootElement.FindAll($tree::Children, $byProcess)) {
            if ($window.Current.IsOffscreen) { continue }
            $item = $window.FindFirst($tree::Descendants, $byId)
            if ($null -ne $item -and ($AllowOffscreen -or !$item.Current.IsOffscreen)) { return $item }
        }
        Start-Sleep -Milliseconds 150
    }
    throw "Visible element '$AutomationId' not found."
}

function Invoke-Click($Item) {
    $pattern = [System.Windows.Automation.InvokePattern]::Pattern
    $Item.GetCurrentPattern($pattern).Invoke()
}

function Save-Window($Item, [string]$Name) {
    if (!$CaptureDirectory) { return }
    Start-Sleep -Milliseconds 400
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    $windowType = [System.Windows.Automation.ControlType]::Window
    while ($null -ne $Item -and $Item.Current.ControlType -ne $windowType) {
        $Item = $walker.GetParent($Item)
    }
    if ($null -eq $Item) { throw 'Window not found for capture.' }
    $bounds = $Item.Current.BoundingRectangle
    $bitmap = New-Object Drawing.Bitmap([int]$bounds.Width, [int]$bounds.Height)
    try {
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        try { $graphics.CopyFromScreen([int]$bounds.X, [int]$bounds.Y, 0, 0, $bitmap.Size) }
        finally { $graphics.Dispose() }
        $bitmap.Save((Join-Path $CaptureDirectory "$Name.png"), [Drawing.Imaging.ImageFormat]::Png)
    }
    finally { $bitmap.Dispose() }
}

$resolved = (Resolve-Path -LiteralPath $Executable).Path
$identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
try { $userId = if ($identity.User) { $identity.User.Value } else { [Environment]::UserName } }
finally { $identity.Dispose() }
$instance = $null
if ([System.Threading.Mutex]::TryOpenExisting("Local\FloatingTranslator-$userId", [ref]$instance)) {
    $instance.Dispose()
    throw 'Close Floating Translator before running the standalone UI smoke test.'
}
$app = [System.Diagnostics.Process]::Start($resolved)
try {
    $bubble = Wait-Element $app.Id 'Bubble'
    Write-Output 'PASS floating launcher'
    Invoke-Click $bubble
    $inputBox = Wait-Element $app.Id 'InputBox'
    foreach ($id in 'CloseButton', 'CollapseButton', 'CopyButton', 'SwapButton', 'MicrophoneButton', 'LiveButton', 'ClipboardButton') {
        $null = Wait-Element $app.Id $id
    }
    Save-Window $inputBox 'translator'
    Write-Output 'PASS translator panel'
    Invoke-Click (Wait-Element $app.Id 'SettingsButton')
    $baseUrl = Wait-Element $app.Id 'BaseUrl'
    Save-Window $baseUrl 'settings'
    Invoke-Click (Wait-Element $app.Id 'SpeechTab')
    $speechProfile = Wait-Element $app.Id 'Profile'
    Save-Window $speechProfile 'speech-settings'
    Invoke-Click (Wait-Element $app.Id 'GeneralTab')
    $autoSource = Wait-Element $app.Id 'AutoDetectSource'
    $manualSource = Wait-Element $app.Id 'DefaultSource'
    $toggle = $autoSource.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    $expectedEnabled = $toggle.Current.ToggleState -eq [System.Windows.Automation.ToggleState]::On
    $toggle.Toggle()
    for ($attempt = 0; $attempt -lt 20 -and $manualSource.Current.IsEnabled -ne $expectedEnabled; $attempt++) {
        Start-Sleep -Milliseconds 100
    }
    if ($manualSource.Current.IsEnabled -ne $expectedEnabled) { throw 'Manual source did not follow the automatic detection toggle.' }
    $null = Wait-Element $app.Id 'OpenShortcut' -AllowOffscreen
    $null = Wait-Element $app.Id 'TranslatorOnTop' -AllowOffscreen
    $null = Wait-Element $app.Id 'AutoStart' -AllowOffscreen
    $null = Wait-Element $app.Id 'SpeechSpeed' -AllowOffscreen
    Write-Output 'PASS settings pages'
    $second = [System.Diagnostics.Process]::Start($resolved)
    try {
        if (!$second.WaitForExit(30000)) { throw 'The second instance did not exit within 30 seconds.' }
        if ($second.ExitCode -ne 0) { throw "The second instance returned exit code $($second.ExitCode)." }
        if ($app.HasExited) { throw 'The first instance exited unexpectedly.' }
    }
    finally {
        if (!$second.HasExited) { $second.Kill() }
        $second.Dispose()
    }
    Write-Output 'PASS single instance'
    Invoke-Click (Wait-Element $app.Id 'CloseSettingsButton')
    Invoke-Click (Wait-Element $app.Id 'SettingsButton')
    $null = Wait-Element $app.Id 'BaseUrl'
    Invoke-Click (Wait-Element $app.Id 'CloseSettingsButton')
    Write-Output 'PASS settings reopen'
    Invoke-Click (Wait-Element $app.Id 'CollapseButton')
    Invoke-Click (Wait-Element $app.Id 'Bubble')
    $close = Wait-Element $app.Id 'CloseButton'
    Invoke-Click $close
    $auto = [System.Windows.Automation.AutomationElement]
    $byProcess = New-Object System.Windows.Automation.PropertyCondition($auto::ProcessIdProperty, $app.Id)
    for ($attempt = 0; $attempt -lt 30; $attempt++) {
        $visible = @($auto::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $byProcess) |
            Where-Object { !$_.Current.IsOffscreen -and $_.Current.ControlType -eq [System.Windows.Automation.ControlType]::Window })
        if (!$visible.Count) { break }
        Start-Sleep -Milliseconds 100
    }
    if ($app.HasExited -or $visible.Count) { throw 'Close did not hide the visible translator windows while keeping the app active.' }
    Write-Output 'PASS collapse, reopen and hide to tray'
}
finally {
    if (!$app.HasExited) { $app.Kill(); $null = $app.WaitForExit(7000) }
    $app.Dispose()
}
