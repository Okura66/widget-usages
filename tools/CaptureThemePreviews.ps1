$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class ThemeCaptureNative
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
}
'@

$workspaceRoot = Split-Path -Parent $PSScriptRoot
$previewDirectory = Join-Path $workspaceRoot 'artifacts\theme-previews'
$previewExe = Join-Path $workspaceRoot 'bin\Release\net10.0-windows\win-x64\UsageWidget.exe'
$publishedExe = Join-Path $workspaceRoot 'publish\UsageWidget.exe'
$themes = @('graphite', 'midnight', 'ember', 'frost', 'violet')

New-Item -ItemType Directory -Force -Path $previewDirectory | Out-Null

function Save-WindowCapture {
    param(
        [Diagnostics.Process] $Process,
        [string] $Path
    )

    $Process.Refresh()
    $handle = $Process.MainWindowHandle
    $rect = New-Object ThemeCaptureNative+RECT
    if ($handle -eq [IntPtr]::Zero -or
        -not [ThemeCaptureNative]::GetWindowRect($handle, [ref]$rect)) {
        throw "Cannot capture theme preview: $Path"
    }

    $bitmap = [Drawing.Bitmap]::new($rect.Right - $rect.Left, $rect.Bottom - $rect.Top)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.CopyFromScreen($rect.Left, $rect.Top, 0, 0, $bitmap.Size)
        $bitmap.Save($Path, [Drawing.Imaging.ImageFormat]::Png)
    }
    finally {
        $graphics.Dispose()
        $bitmap.Dispose()
    }
}

$runningWidgets = @(Get-Process -Name UsageWidget -ErrorAction SilentlyContinue | Where-Object {
    $_.Path -eq $publishedExe -or $_.Path -eq $previewExe
})
foreach ($widget in $runningWidgets) {
    Stop-Process -Id $widget.Id -Force
}

try {
    foreach ($theme in $themes) {
        $env:USAGE_WIDGET_THEME_PREVIEW = $theme
        $env:USAGE_WIDGET_CLAUDE_CACHE_ONLY = '1'
        $process = Start-Process -FilePath $previewExe -WorkingDirectory (Split-Path -Parent $previewExe) -PassThru
        Start-Sleep -Seconds 4

        Save-WindowCapture $process (Join-Path $previewDirectory "$theme.png")
        if (-not $process.CloseMainWindow() -or -not $process.WaitForExit(3000)) {
            Stop-Process -Id $process.Id -Force
        }
    }
}
finally {
    Remove-Item Env:\USAGE_WIDGET_THEME_PREVIEW -ErrorAction SilentlyContinue
    Remove-Item Env:\USAGE_WIDGET_CLAUDE_CACHE_ONLY -ErrorAction SilentlyContinue
    Start-Process -FilePath $publishedExe -WorkingDirectory (Split-Path -Parent $publishedExe) | Out-Null
}

Write-Host "Captured $($themes.Count) theme previews in $previewDirectory"
