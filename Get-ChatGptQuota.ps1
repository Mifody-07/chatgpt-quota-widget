#Requires -Version 7.2
$ErrorActionPreference = 'Stop'

function Read-CodexReply($server, $id) {
    do {
        $line = $server.StandardOutput.ReadLineAsync().WaitAsync(
            [TimeSpan]::FromSeconds(30)
        ).GetAwaiter().GetResult()

        if ($null -eq $line) {
            throw 'Codex закрыл соединение до получения ответа'
        }

        $reply = ConvertFrom-Json -InputObject $line
    } until ($reply.id -eq $id)

    if ($reply.error) {
        throw $reply.error.message
    }

    return $reply.result
}

$startInfo = [System.Diagnostics.ProcessStartInfo]::new()
$startInfo.FileName = "$env:LOCALAPPDATA\Programs\OpenAI\Codex\bin\codex.exe"
$startInfo.Arguments = 'app-server --listen stdio://'
$startInfo.UseShellExecute = $false
$startInfo.RedirectStandardInput = $true
$startInfo.RedirectStandardOutput = $true
$startInfo.Environment['RUST_LOG'] = 'error'

$server = [System.Diagnostics.Process]::Start($startInfo)
try {
    $server.StandardInput.AutoFlush = $true
    $server.StandardInput.WriteLine('{"id":1,"method":"initialize","params":{"clientInfo":{"name":"chatgpt_quota_tray","version":"0.1.0"}}}')
    $null = Read-CodexReply $server 1

    $server.StandardInput.WriteLine('{"method":"initialized","params":{}}')
    $server.StandardInput.WriteLine('{"id":2,"method":"account/rateLimits/read"}')

    $limits = (Read-CodexReply $server 2).rateLimits
    $window = @($limits.primary, $limits.secondary) |
        Where-Object { $_.windowDurationMins -eq 300 } |
        Select-Object -First 1

    if ($null -eq $window.usedPercent -or $null -eq $window.resetsAt) {
        throw 'Codex не вернул остаток или время сброса пятичасового окна'
    }

    [pscustomobject]@{
        remainingPercent = 100 - $window.usedPercent
        resetsAt = $window.resetsAt
    } | ConvertTo-Json -Compress
}
finally {
    $server.StandardInput.Close()
    if (-not $server.WaitForExit(2000)) {
        $server.Kill()
    }
    $server.Dispose()
}