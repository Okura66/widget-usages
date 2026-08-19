$ErrorActionPreference = 'Stop'

$bridgePath = Join-Path (Split-Path -Parent $PSScriptRoot) 'scripts\ClaudeStatuslineBridge.ps1'
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('usage-widget-tests-' + [guid]::NewGuid().ToString('N'))
$originalLocalAppData = $env:LOCALAPPDATA

function Invoke-Bridge {
    param([hashtable] $Session)

    $json = $Session | ConvertTo-Json -Depth 12 -Compress
    $output = $json | & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $bridgePath
    if ($LASTEXITCODE -ne 0) {
        throw "Claude bridge exited with code $LASTEXITCODE."
    }

    return $output
}

function Assert-Equal {
    param(
        [object] $Expected,
        [object] $Actual,
        [string] $Message
    )

    if ($Expected -ne $Actual) {
        throw "$Message Expected '$Expected', got '$Actual'."
    }
}

try {
    New-Item -ItemType Directory -Force -Path $testRoot | Out-Null
    $env:LOCALAPPDATA = $testRoot
    $cachePath = Join-Path $testRoot 'UsageWidget\claude-usage.json'
    $transcriptPath = Join-Path $testRoot 'session.jsonl'
    $reset = [DateTimeOffset]::UtcNow.AddHours(2).ToUnixTimeSeconds()

    $rejection = [ordered]@{
        type = 'assistant'
        quotaLimits = [ordered]@{
            status = 'rejected'
            resetsAt = $reset
            rateLimitType = 'five_hour'
        }
        error = 'rate_limit'
        apiErrorStatus = 429
    } | ConvertTo-Json -Depth 6 -Compress
    [IO.File]::WriteAllText($transcriptPath, $rejection, [Text.UTF8Encoding]::new($false))

    Invoke-Bridge @{
        transcript_path = $transcriptPath
        rate_limits = @{
            five_hour = @{ used_percentage = 22; resets_at = $reset }
            seven_day = @{ used_percentage = 2; resets_at = $reset + 604800 }
        }
    } | Out-Null

    $cache = Get-Content -Raw -LiteralPath $cachePath | ConvertFrom-Json
    Assert-Equal 22 $cache.rateLimits.five_hour.used_percentage 'A rejection must retain the last reliable percentage.'
    Assert-Equal 'rejected' $cache.rateLimits.five_hour.status 'A rejection must be persisted in the cache.'
    Assert-Equal $reset $cache.rateLimits.five_hour.resets_at 'A rejection must retain its reset time.'

    Invoke-Bridge @{
        rate_limits = @{
            five_hour = @{ used_percentage = 18; resets_at = $reset }
            seven_day = @{ used_percentage = 1; resets_at = $reset + 604800 }
        }
    } | Out-Null

    $cache = Get-Content -Raw -LiteralPath $cachePath | ConvertFrom-Json
    Assert-Equal 22 $cache.rateLimits.five_hour.used_percentage 'An older parallel-session snapshot must not lower usage.'
    Assert-Equal 'rejected' $cache.rateLimits.five_hour.status 'An older parallel-session snapshot must not clear an active rejection.'
    Assert-Equal 2 $cache.rateLimits.seven_day.used_percentage 'Parallel sessions must also merge weekly usage monotonically.'

    $newReset = $reset + 18000
    Invoke-Bridge @{
        rate_limits = @{
            five_hour = @{ used_percentage = 1; resets_at = $newReset }
            seven_day = @{ used_percentage = 3; resets_at = $reset + 604800 }
        }
    } | Out-Null

    $cache = Get-Content -Raw -LiteralPath $cachePath | ConvertFrom-Json
    Assert-Equal 1 $cache.rateLimits.five_hour.used_percentage 'A new rolling window must replace the previous percentage.'
    Assert-Equal $null $cache.rateLimits.five_hour.status 'A new rolling window must clear the previous rejection.'
    Assert-Equal 3 $cache.rateLimits.seven_day.used_percentage 'A newer weekly observation must be retained.'

    Remove-Item -LiteralPath $cachePath -Force
    $expiredReset = [DateTimeOffset]::UtcNow.AddMinutes(-5).ToUnixTimeSeconds()
    Invoke-Bridge @{
        rate_limits = @{
            five_hour = @{ used_percentage = 22; resets_at = $expiredReset }
            seven_day = @{ used_percentage = 3; resets_at = $reset + 604800 }
        }
    } | Out-Null

    $cache = Get-Content -Raw -LiteralPath $cachePath | ConvertFrom-Json
    Assert-Equal $null $cache.rateLimits.five_hour 'An expired rolling window must not remain visible.'
    Assert-Equal 3 $cache.rateLimits.seven_day.used_percentage 'Removing an expired window must preserve active limits.'

    Write-Host 'Claude status-line bridge tests passed.' -ForegroundColor Green
}
finally {
    $env:LOCALAPPDATA = $originalLocalAppData
    if (Test-Path -LiteralPath $testRoot) {
        Remove-Item -LiteralPath $testRoot -Recurse -Force
    }
}
