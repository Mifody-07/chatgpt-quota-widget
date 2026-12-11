#Requires -Version 7.2
param(
    [ValidateRange(0, 100)]
    [int]$PreviewPercent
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

function New-QuotaIcon($remaining) {
    $bitmap = [System.Drawing.Bitmap]::new(32, 32, 'Format32bppArgb')
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $fontFamily = [System.Drawing.FontFamily]::new('Segoe UI')
    $digits = [System.Drawing.Drawing2D.GraphicsPath]::new()

    try {
        $graphics.Clear([System.Drawing.Color]::Transparent)
        $digits.AddString(
            $(if ($null -eq $remaining) { '?' } else { "$remaining" }),
            $fontFamily, [int][System.Drawing.FontStyle]::Bold, 18,
            [System.Drawing.PointF]::Empty, [System.Drawing.StringFormat]::GenericTypographic
        )
        $bounds = $digits.GetBounds()
        $scaleY = 23.0 / $bounds.Height
        $scaleX = [Math]::Min($scaleY, 30.0 / $bounds.Width)
        $x = (32 - $bounds.Width * $scaleX) / 2 - $bounds.X * $scaleX
        $y = 1 - $bounds.Y * $scaleY
        $graphics.TranslateTransform($x, $y)
        $graphics.ScaleTransform($scaleX, $scaleY)
        $graphics.SmoothingMode = 'AntiAlias'
        $graphics.FillPath([System.Drawing.Brushes]::White, $digits)
        $graphics.ResetTransform()
        $graphics.SmoothingMode = 'None'

        $barWidth = 30
        $graphics.FillRectangle([System.Drawing.Brushes]::SlateGray, 1, 27, $barWidth, 3)
        $fillWidth = [int][Math]::Round($barWidth * $remaining / 100)
        if ($fillWidth -gt 0) {
            $graphics.FillRectangle([System.Drawing.Brushes]::DeepSkyBlue, 1, 27, $fillWidth, 3)
        }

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
        $digits.Dispose()
        $fontFamily.Dispose()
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
            if ($quota.remainingPercent -ne $state.Remaining) {
                $oldIcon = $tray.Icon
                $tray.Icon = New-QuotaIcon $quota.remainingPercent
                $oldIcon.Dispose()
            }
            $state.Remaining = $quota.remainingPercent
            $state.Reset = $reset
            $state.Updated = $now
            $state.Failed = $false
        }
        catch {
            $state.Failed = $true
        }
        finally {
            $state.Request = $null
            $worker.Streams.ClearStreams()
        }
    }
    if ($null -eq $state.Request -and $now -ge $state.NextRead) {
        $state.NextRead = $now.AddMinutes(2)
        try { $state.Request = $worker.BeginInvoke() }
        catch { $state.Failed = $true }
    }
    if ($null -eq $state.Updated) {
        $tray.Text = if ($state.Failed) { 'Лимит ChatGPT: нет данных. Повтор через 2 мин' } else { 'Лимит ChatGPT: получение данных' }
    }
    else {
        $minutes = [int][Math]::Max(0, [Math]::Ceiling(($state.Reset - $now).TotalMinutes))
        $text = "Лимит ChatGPT: осталось $($state.Remaining)% · до сброса $([Math]::Floor($minutes / 60)) ч $($minutes % 60) мин"
        if ($state.Failed -or $now -ge $state.Reset) {
            $text += " · данные на $($state.Updated.ToString('HH:mm'))"
        }
        $tray.Text = $text
    }
}

try {
    if ($preview) {
        $tray.Icon = New-QuotaIcon $PreviewPercent
        $tray.Text = "Лимит ChatGPT: осталось $PreviewPercent% (предпросмотр)"
    }
    else {
        $tray.Icon = New-QuotaIcon $null
        Update-QuotaTray
        $timer.Add_Tick({ Update-QuotaTray })
        $timer.Start()
    }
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
