param(
    [ValidateSet('en', 'fr', 'es')]
    [string] $Language = 'en'
)

$ErrorActionPreference = 'Stop'

$text = @{
    en = @{
        title = 'Usage Widget - Claude Code connection'
        missing = 'Bridge not found'
        backup = 'Backup'
        existing = 'A custom Claude status line already exists:'
        replace = 'Replace it with the Usage Widget bridge? (y/N)'
        cancelled = 'Setup cancelled. No changes were made.'
        configured = 'Claude Code is configured.'
        next = 'Start Claude Code and send a message so the widget can receive the usage limits.'
        status = 'The Claude Code status line will also display the percentages.'
        close = 'Press Enter to close'
    }
    fr = @{
        title = 'Usage Widget - connexion Claude Code'
        missing = 'Bridge introuvable'
        backup = 'Sauvegarde'
        existing = 'Une barre de statut Claude personnalisée existe déjà :'
        replace = 'La remplacer par le bridge Usage Widget ? (o/N)'
        cancelled = 'Configuration annulée. Aucun changement appliqué.'
        configured = 'Claude Code est configuré.'
        next = 'Lancez Claude Code et envoyez un message afin que le widget reçoive les quotas.'
        status = 'La barre de statut Claude Code affichera aussi les pourcentages.'
        close = 'Appuyez sur Entrée pour fermer'
    }
    es = @{
        title = 'Usage Widget - conexión con Claude Code'
        missing = 'No se encontró el bridge'
        backup = 'Copia de seguridad'
        existing = 'Ya existe una barra de estado personalizada de Claude:'
        replace = '¿Sustituirla por el bridge de Usage Widget? (s/N)'
        cancelled = 'Configuración cancelada. No se ha realizado ningún cambio.'
        configured = 'Claude Code está configurado.'
        next = 'Inicia Claude Code y envía un mensaje para que el widget reciba los límites.'
        status = 'La barra de estado de Claude Code también mostrará los porcentajes.'
        close = 'Pulsa Intro para cerrar'
    }
}[$Language]

$bridgePath = Join-Path $PSScriptRoot 'ClaudeStatuslineBridge.ps1'
$settingsDirectory = Join-Path $env:USERPROFILE '.claude'
$settingsPath = Join-Path $settingsDirectory 'settings.json'
$timestamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$backupPath = Join-Path $settingsDirectory ("settings.before-usage-widget.$timestamp.json")

Write-Host ''
Write-Host $text.title -ForegroundColor Cyan
Write-Host ('-' * $text.title.Length)

if (-not (Test-Path -LiteralPath $bridgePath)) {
    throw "$($text.missing): $bridgePath"
}

New-Item -ItemType Directory -Force -Path $settingsDirectory | Out-Null

if (Test-Path -LiteralPath $settingsPath) {
    $settingsText = Get-Content -Raw -LiteralPath $settingsPath
    $settings = $settingsText | ConvertFrom-Json
    Copy-Item -LiteralPath $settingsPath -Destination $backupPath
    Write-Host "$($text.backup): $backupPath" -ForegroundColor DarkGray
}
else {
    $settings = [pscustomobject]@{}
}

if ($null -ne $settings.statusLine -and $settings.statusLine.command -notlike "*$bridgePath*") {
    Write-Host ''
    Write-Host $text.existing -ForegroundColor Yellow
    Write-Host $settings.statusLine.command
    $confirmation = Read-Host $text.replace
    if ($confirmation -notmatch '^(o|oui|y|yes|s|si|sí)$') {
        Write-Host $text.cancelled
        Read-Host $text.close
        exit 0
    }
}

$escapedBridgePath = $bridgePath.Replace('"', '\"')
$statusLine = [pscustomobject]@{
    type = 'command'
    command = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$escapedBridgePath`" -Language $Language"
    refreshInterval = 60
}

if ($null -eq $settings.PSObject.Properties['statusLine']) {
    $settings | Add-Member -NotePropertyName statusLine -NotePropertyValue $statusLine
}
else {
    $settings.statusLine = $statusLine
}

$json = $settings | ConvertTo-Json -Depth 100
[IO.File]::WriteAllText($settingsPath, $json, [Text.UTF8Encoding]::new($false))

Write-Host ''
Write-Host $text.configured -ForegroundColor Green
Write-Host $text.next
Write-Host $text.status
Write-Host ''
Read-Host $text.close
