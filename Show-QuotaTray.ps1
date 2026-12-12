#Requires -Version 7.2
param(
    [ValidateRange(0, 100)]
    [int]$PreviewPercent,
    [ValidateRange(1, 3600)]
    [int]$SwitchSeconds = 15
)

$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

if (-not ('QuotaTrayNative' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class QuotaTrayNative
{
    [DllImport("user32.dll")]
    public static extern bool DestroyIcon(IntPtr handle);
}
'@
}

$null = [System.Windows.Forms.Application]::SetHighDpiMode('PerMonitorV2')

# Five-row glyphs keep strokes aligned to whole pixels in a 32 px tray icon.
$glyphs = @{
    '0' = '111','101','101','101','111'
    '1' = '010','110','010','010','111'
    '2' = '111','001','111','100','111'
    '3' = '111','001','111','001','111'
    '4' = '101','101','111','001','001'
    '5' = '111','100','111','001','111'
    '6' = '111','100','111','101','111'
    '7' = '111','001','010','010','010'
    '8' = '111','101','111','101','111'
    '9' = '111','101','111','001','111'
    '%' = '11001','11010','00100','01011','10011'
    ':' = '0','1','0','1','0'
    '-' = '000','000','111','000','000'
    '?' = '111','001','011','000','010'
}

function Draw-IconLine($graphics, $label, $top, $height) {
    $letters = $label.ToCharArray()
    $columns = 0
    foreach ($letter in $letters) { $columns += $glyphs[[string]$letter][0].Length }
    $gap = 2
    if (2 * $columns + $gap * ($letters.Length - 1) -gt 32) { $gap = 1 }
    $space = $gap * ($letters.Length - 1)
    $width = [int][Math]::Min(3, [Math]::Floor((32 - $space) / $columns))
    $x = [int][Math]::Floor((32 - $columns * $width - $space) / 2)
    foreach ($letter in $letters) {
        $rows = $glyphs[[string]$letter]
        for ($row = 0; $row -lt $rows.Length; $row++) {
            for ($col = 0; $col -lt $rows[$row].Length; $col++) {
                if ($rows[$row][$col] -eq '1') {
                    $graphics.FillRectangle([System.Drawing.Brushes]::White,
                        $x + $col * $width, $top + $row * $height, $width, $height)
                }
            }
        }
        $x += $rows[0].Length * $width + $gap
    }
}

function New-QuotaIcon($label) {
    $bitmap = [System.Drawing.Bitmap]::new(32, 32, 'Format32bppArgb')
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)

    try {
        $graphics.Clear([System.Drawing.Color]::Transparent)
        Draw-IconLine $graphics $label 3 5

        $iconHandle = $bitmap.GetHicon()
        $icon = [System.Drawing.Icon]::FromHandle($iconHandle)
        try {
            return $icon.Clone()
        }
        finally {
            $icon.Dispose()
            $null = [QuotaTrayNative]::DestroyIcon($iconHandle)
        }
    }
    finally {
        $graphics.Dispose()
        $bitmap.Dispose()
    }
}

$preview = $PSBoundParameters.ContainsKey('PreviewPercent')
$quotaScript = Join-Path $PSScriptRoot 'Get-ChatGptQuota.ps1'
$state = @{
    Remaining = $null
    Reset = $null
    Updated = $null
    NextRead = [DateTimeOffset]::MinValue
    Request = $null
    Failed = $false
    IconLabel = ''
    DisplayClock = [Diagnostics.Stopwatch]::new()
}
$worker = [powershell]::Create()
$null = $worker.AddCommand($quotaScript)
$tray = [System.Windows.Forms.NotifyIcon]::new()
$timer = [System.Windows.Forms.Timer]::new()
$timer.Interval = 1000
$menu = [System.Windows.Forms.ContextMenuStrip]::new()
$exitItem = $menu.Items.Add('Выход')
$exitItem.Add_Click({ [System.Windows.Forms.Application]::ExitThread() })

function Update-QuotaTray {
    $now = [DateTimeOffset]::Now
    if ($null -ne $state.Request -and $state.Request.IsCompleted) {
        try {
            $quota = $worker.EndInvoke($state.Request) | ConvertFrom-Json
            if ($null -eq $quota.remainingPercent -or $null -eq $quota.resetsAt) {
                throw 'В ответе нет данных о квоте'
            }
            $reset = [DateTimeOffset]::FromUnixTimeSeconds($quota.resetsAt)
            $notifyReset = $null -ne $state.Reset -and $now -ge $state.Reset -and
                $reset -gt $now -and $quota.remainingPercent -gt 0
            $state.Remaining = $quota.remainingPercent
            $state.Reset = $reset
            $state.Updated = $now
            $state.Failed = $false
            if ($reset -gt $now -and $reset -lt $state.NextRead) {
                $state.NextRead = $reset
            }
            if ($notifyReset) {
                $tray.ShowBalloonTip(6000, 'ChatGPT: пятичасовой лимит обновился',
                    "Можно продолжать. Доступно $($state.Remaining)% пятичасового лимита.",
                    [System.Windows.Forms.ToolTipIcon]::Info)
            }
        }
        catch {
            $state.Failed = $true
        }
        finally {
            $state.Request = $null
            $worker.Streams.ClearStreams()
        }
    }
    if (-not $preview -and $null -eq $state.Request -and $now -ge $state.NextRead) {
        $state.NextRead = $now.AddMinutes(2)
        try { $state.Request = $worker.BeginInvoke() }
        catch { $state.Failed = $true }
    }
    if ($preview) {
        $percentText = "$PreviewPercent%"
        $timeText = '0:40'
        $tray.Text = "Предпросмотр: осталось $PreviewPercent% · до сброса 40 мин"
    }
    elseif ($null -eq $state.Updated) {
        $tray.Text = if ($state.Failed) { 'Лимит ChatGPT: нет данных. Повтор через 2 мин' } else { 'Лимит ChatGPT: получение данных' }
        $percentText = '?'
        $timeText = '--'
    }
    else {
        $minutes = [int][Math]::Max(0, [Math]::Ceiling(($state.Reset - $now).TotalMinutes))
        $percentText = "$($state.Remaining)%"
        $timeText = '{0}:{1:00}' -f [int][Math]::Floor($minutes / 60), ($minutes % 60)
        $text = "Лимит ChatGPT: осталось $($state.Remaining)% · до сброса $([Math]::Floor($minutes / 60)) ч $($minutes % 60) мин"
        if ($state.Failed -or $now -ge $state.Reset) {
            $text += " · данные на $($state.Updated.ToString('HH:mm'))"
        }
        $tray.Text = $text
    }
    if (($preview -or $null -ne $state.Updated) -and -not $state.DisplayClock.IsRunning) {
        $state.DisplayClock.Start()
    }
    $phase = [Math]::Floor($state.DisplayClock.Elapsed.TotalSeconds / $SwitchSeconds) % 2
    $label = if ($phase -eq 0) { $percentText } else { $timeText }
    if ($state.IconLabel -ne $label) {
        $oldIcon = $tray.Icon
        $tray.Icon = New-QuotaIcon $label
        if ($oldIcon) { $oldIcon.Dispose() }
        $state.IconLabel = $label
    }
}

try {
    Update-QuotaTray
    if (-not $preview) {
        $tray.Add_MouseClick({
            param($sender, $eventArgs)
            if ($eventArgs.Button -eq 'Left' -and $null -eq $state.Request) {
                $state.NextRead = [DateTimeOffset]::MinValue
                Update-QuotaTray
            }
        })
    }
    $timer.Add_Tick({ Update-QuotaTray })
    $timer.Start()
    $tray.ContextMenuStrip = $menu
    $tray.Visible = $true
    [System.Windows.Forms.Application]::Run()
}
finally {
    $timer.Dispose()
    $worker.Dispose()
    $tray.Visible = $false
    $icon = $tray.Icon
    $tray.Dispose()
    $menu.Dispose()
    if ($null -ne $icon) { $icon.Dispose() }
}
