param(
    [ValidateSet('en', 'fr', 'es')]
    [string] $Language = 'en'
)

$ErrorActionPreference = 'Stop'

$labels = @{
    en = @{ week = '7 d'; waiting = 'limits pending'; unavailable = 'sync unavailable'; reached = 'limit reached' }
    fr = @{ week = '7 j'; waiting = 'quotas en attente'; unavailable = 'synchronisation indisponible'; reached = 'limite atteinte' }
    es = @{ week = '7 d'; waiting = 'límites pendientes'; unavailable = 'sincronización no disponible'; reached = 'límite alcanzado' }
}[$Language]

function Get-ActiveQuotaRejection {
    param([string] $TranscriptPath)

    if ([string]::IsNullOrWhiteSpace($TranscriptPath) -or
        -not (Test-Path -LiteralPath $TranscriptPath)) {
        return $null
    }

    try {
        $lines = @(Get-Content -LiteralPath $TranscriptPath -Tail 100 -ErrorAction Stop)
        for ($index = $lines.Count - 1; $index -ge 0; $index--) {
            try {
                $entry = $lines[$index] | ConvertFrom-Json -ErrorAction Stop
                $quota = $entry.quotaLimits
                if ($null -eq $quota) {
                    $quota = $entry.quota_limits
                }

                $reset = 0L
                if ($null -ne $quota -and
                    $quota.status -eq 'rejected' -and
                    [long]::TryParse([string]$quota.resetsAt, [ref]$reset) -and
                    $reset -gt [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()) {
                    return [pscustomobject]@{
                        RateLimitType = [string]$quota.rateLimitType
                        ResetsAt = $reset
                    }
                }
            }
            catch {
                # A partial transcript line should not prevent status-line updates.
            }
        }
    }
    catch {
        # The transcript is optional and can be momentarily locked by Claude Code.
    }

    return $null
}

function Set-ObjectProperty {
    param(
        [object] $InputObject,
        [string] $Name,
        [object] $Value
    )

    $property = $InputObject.PSObject.Properties[$Name]
    if ($null -eq $property) {
        $InputObject | Add-Member -NotePropertyName $Name -NotePropertyValue $Value
    }
    else {
        $property.Value = $Value
    }
}

function Set-RejectedWindow {
    param(
        [object] $RateLimits,
        [object] $Rejection
    )

    $windowName = $Rejection.RateLimitType
    if ([string]::IsNullOrWhiteSpace($windowName) -or
        $windowName -notmatch '^[a-z0-9_]+$') {
        return
    }

    $windowProperty = $RateLimits.PSObject.Properties[$windowName]
    if ($null -eq $windowProperty -or $null -eq $windowProperty.Value) {
        $window = [pscustomobject][ordered]@{
            used_percentage = 100
            resets_at = $Rejection.ResetsAt
            status = 'rejected'
        }
        Set-ObjectProperty $RateLimits $windowName $window
        return
    }

    Set-ObjectProperty $windowProperty.Value 'resets_at' $Rejection.ResetsAt
    Set-ObjectProperty $windowProperty.Value 'status' 'rejected'
}

function Merge-PreviousActiveLimits {
    param(
        [object] $RateLimits,
        [string] $CachePath
    )

    if (-not (Test-Path -LiteralPath $CachePath)) {
        return
    }

    try {
        $previousPayload = Get-Content -Raw -LiteralPath $CachePath | ConvertFrom-Json
        $previousLimits = $previousPayload.rateLimits
        if ($null -eq $previousLimits) {
            $previousLimits = $previousPayload.rate_limits
        }

        $now = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
        foreach ($previousProperty in $previousLimits.PSObject.Properties) {
            $previousWindow = $previousProperty.Value
            $previousReset = 0L
            if ($null -eq $previousWindow -or
                -not [long]::TryParse([string]$previousWindow.resets_at, [ref]$previousReset) -or
                $previousReset -le $now) {
                continue
            }

            $currentProperty = $RateLimits.PSObject.Properties[$previousProperty.Name]
            $currentReset = 0L
            if ($null -eq $currentProperty -or
                $null -eq $currentProperty.Value -or
                -not [long]::TryParse([string]$currentProperty.Value.resets_at, [ref]$currentReset) -or
                $currentReset -lt $previousReset) {
                Set-ObjectProperty $RateLimits $previousProperty.Name $previousWindow
                continue
            }

            if ($currentReset -ne $previousReset) {
                continue
            }

            $previousPercent = 0.0
            $currentPercent = 0.0
            if ([double]::TryParse([string]$previousWindow.used_percentage, [ref]$previousPercent) -and
                [double]::TryParse([string]$currentProperty.Value.used_percentage, [ref]$currentPercent) -and
                $previousPercent -gt $currentPercent) {
                Set-ObjectProperty $currentProperty.Value 'used_percentage' $previousPercent
            }

            if ($previousWindow.status -eq 'rejected') {
                Set-ObjectProperty $currentProperty.Value 'status' 'rejected'
            }
        }
    }
    catch {
        # A corrupt previous cache must not prevent a fresh atomic write.
    }
}

function Remove-ExpiredLimits {
    param([object] $RateLimits)

    $now = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
    foreach ($property in @($RateLimits.PSObject.Properties)) {
        $reset = 0L
        if ($null -ne $property.Value -and
            [long]::TryParse([string]$property.Value.resets_at, [ref]$reset) -and
            $reset -le $now) {
            $RateLimits.PSObject.Properties.Remove($property.Name)
        }
    }
}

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

    $rateLimits = $session.rate_limits
    if ($null -eq $rateLimits) {
        $rateLimits = [pscustomobject]@{}
    }

    $rejection = Get-ActiveQuotaRejection $session.transcript_path
    if ($null -ne $rejection) {
        Set-RejectedWindow $rateLimits $rejection
    }
    Remove-ExpiredLimits $rateLimits

    $mutex = [Threading.Mutex]::new($false, 'Local\UsageWidget-ClaudeUsageCache')
    $lockTaken = $false
    try {
        try {
            $lockTaken = $mutex.WaitOne(2000)
        }
        catch [Threading.AbandonedMutexException] {
            $lockTaken = $true
        }

        if (-not $lockTaken) {
            throw 'Timed out waiting for the Claude usage cache lock.'
        }

        Merge-PreviousActiveLimits $rateLimits $cachePath
        $payload = [ordered]@{
            updatedAt = [DateTimeOffset]::Now.ToString('O')
            rateLimits = $rateLimits
        }

        $json = $payload | ConvertTo-Json -Depth 12
        [IO.File]::WriteAllText($temporaryPath, $json, [Text.UTF8Encoding]::new($false))
        Move-Item -Force -LiteralPath $temporaryPath -Destination $cachePath
    }
    finally {
        if ($lockTaken) {
            $mutex.ReleaseMutex()
        }
        $mutex.Dispose()
        if (Test-Path -LiteralPath $temporaryPath) {
            Remove-Item -LiteralPath $temporaryPath -Force
        }
    }

    $fiveHour = $rateLimits.five_hour.used_percentage
    $sevenDay = $rateLimits.seven_day.used_percentage
    $segments = @()
    if ($null -ne $fiveHour) { $segments += ('5 h {0:N0} %' -f [double]$fiveHour) }
    if ($null -ne $sevenDay) { $segments += ('{0} {1:N0} %' -f $labels.week, [double]$sevenDay) }

    if ($segments.Count -gt 0) {
        $prefix = if ($null -ne $rejection) { $labels.reached + '  |  ' } else { '' }
        '[Claude] ' + $prefix + ($segments -join '  |  ')
    }
    else {
        '[Claude] ' + $labels.waiting
    }
}
catch {
    '[Claude] ' + $labels.unavailable
}
