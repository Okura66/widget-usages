param(
    [ValidateSet('en', 'fr', 'es')]
    [string] $Language = 'en'
)

$ErrorActionPreference = 'Stop'

$labels = @{
    en = @{ week = '7 d'; waiting = 'limits pending'; unavailable = 'sync unavailable' }
    fr = @{ week = '7 j'; waiting = 'quotas en attente'; unavailable = 'synchronisation indisponible' }
    es = @{ week = '7 d'; waiting = 'límites pendientes'; unavailable = 'sincronización no disponible' }
}[$Language]

try {
    $inputJson = [Console]::In.ReadToEnd()
    if ([string]::IsNullOrWhiteSpace($inputJson)) {
        exit 0
    }

    $session = $inputJson | ConvertFrom-Json
    $cacheDirectory = Join-Path $env:LOCALAPPDATA 'UsageWidget'
    $cachePath = Join-Path $cacheDirectory 'claude-usage.json'
    $temporaryPath = Join-Path $cacheDirectory ('claude-usage-' + [guid]::NewGuid().ToString('N') + '.tmp')

    New-Item -ItemType Directory -Force -Path $cacheDirectory | Out-Null

    $payload = [ordered]@{
        updatedAt = [DateTimeOffset]::Now.ToString('O')
        rateLimits = $session.rate_limits
    }

    $json = $payload | ConvertTo-Json -Depth 12
    [IO.File]::WriteAllText($temporaryPath, $json, [Text.UTF8Encoding]::new($false))
    Move-Item -Force -LiteralPath $temporaryPath -Destination $cachePath

    $fiveHour = $session.rate_limits.five_hour.used_percentage
    $sevenDay = $session.rate_limits.seven_day.used_percentage
    $segments = @()
    if ($null -ne $fiveHour) { $segments += ('5 h {0:N0} %' -f [double]$fiveHour) }
    if ($null -ne $sevenDay) { $segments += ('{0} {1:N0} %' -f $labels.week, [double]$sevenDay) }

    if ($segments.Count -gt 0) {
        '[Claude] ' + ($segments -join '  |  ')
    }
    else {
        '[Claude] ' + $labels.waiting
    }
}
catch {
    '[Claude] ' + $labels.unavailable
}
