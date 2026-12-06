# Copyright (C) 2026 Remote Buddy Contributors
# SPDX-License-Identifier: GPL-3.0-only

param(
    [Parameter(Mandatory)] [string]$Package,
    [Parameter(Mandatory)] [string]$ExtractTo,
    [switch]$TestNormalStartup
)

$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $ExtractTo) {
    throw "Smoke tests require a fresh extraction directory: $ExtractTo"
}

Expand-Archive -LiteralPath $Package -DestinationPath $ExtractTo
$exe = Join-Path $ExtractTo 'RemoteBuddy.App.exe'
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) {
    throw 'The final Windows ZIP does not contain RemoteBuddy.App.exe.'
}

$requiredNotices = @(
    'LICENSE'
    'THIRD_PARTY_NOTICES.md'
    'licenses/HIDMaestro-LICENSE.txt'
    'licenses/HIDMaestro-THIRD-PARTY-NOTICES.txt'
    'licenses/dotnet/NETCore-LICENSE.TXT'
    'licenses/dotnet/NETCore-THIRD-PARTY-NOTICES.TXT'
    'licenses/dotnet/WindowsDesktop-LICENSE.TXT'
    'licenses/dotnet/WPF-THIRD-PARTY-NOTICES.TXT'
)
foreach ($notice in $requiredNotices) {
    $path = Join-Path $ExtractTo $notice
    if (!(Test-Path -LiteralPath $path -PathType Leaf) -or (Get-Item -LiteralPath $path).Length -eq 0) {
        throw "Missing or empty notice in published Windows ZIP: $notice"
    }
}

$process = Start-Process -FilePath $exe -ArgumentList '--release-smoke-test' -WorkingDirectory $ExtractTo -WindowStyle Hidden -PassThru
try {
    if (!$process.WaitForExit(30000)) {
        $process.Kill()
        throw 'The published Windows executable did not exit within 30 seconds.'
    }
    if ($process.ExitCode -ne 0) {
        throw ('The published Windows executable failed to start or shut down. Exit code: 0x{0:X8}' -f $process.ExitCode)
    }
    Write-Host 'Published Windows executable loaded its main window and exited successfully.'
}
finally { $process.Dispose() }

if (!$TestNormalStartup) { return }
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'Normal startup testing requires a fresh GitHub-hosted Windows profile.'
}

function Wait-MainWindow([Diagnostics.Process]$ApplicationProcess, [string]$Title) {
    $deadline = [Diagnostics.Stopwatch]::StartNew()
    do {
        $ApplicationProcess.Refresh()
        if ($ApplicationProcess.HasExited) {
            throw "Remote Buddy exited before showing $Title (exit $($ApplicationProcess.ExitCode))."
        }
        if ($ApplicationProcess.MainWindowTitle -eq $Title) { return }
        Start-Sleep -Milliseconds 100
    } while ($deadline.Elapsed.TotalSeconds -lt 15)
    throw "Remote Buddy did not show $Title. Current window: $($ApplicationProcess.MainWindowTitle)"
}

function Close-Application([Diagnostics.Process]$ApplicationProcess) {
    if (!$ApplicationProcess.CloseMainWindow() -or !$ApplicationProcess.WaitForExit(10000) -or $ApplicationProcess.ExitCode -ne 0) {
        throw 'Remote Buddy did not close normally.'
    }
}

function Stop-TestProcess([Diagnostics.Process]$ApplicationProcess) {
    if (!$ApplicationProcess) { return }
    if (!$ApplicationProcess.HasExited) { $ApplicationProcess.Kill() }
    $ApplicationProcess.Dispose()
}

$profileDirectory = Join-Path ([Environment]::GetFolderPath('ApplicationData')) 'RemoteBuddy'
if (Test-Path -LiteralPath $profileDirectory) {
    throw 'Normal startup testing requires an unused Remote Buddy profile.'
}
$firstRun = $background = $activation = $null
try {
    $uiCulture = [Globalization.CultureInfo]::CurrentUICulture
    $expectedWizardTitle = if ($uiCulture.TwoLetterISOLanguageName -eq 'zh' -or $uiCulture.Name -like 'zh*') {
        '设置向导 - Remote Buddy'
    } else {
        'Setup Wizard - Remote Buddy'
    }
    $firstRun = Start-Process -FilePath $exe -WorkingDirectory $ExtractTo -PassThru
    Wait-MainWindow $firstRun $expectedWizardTitle
    Close-Application $firstRun

    @{
        HasSkippedOnboarding = $true
        MinimizeToTrayOnClose = $false
        ReceiveUpdateNotifications = $false
        DiagnosticLoggingEnabled = $false
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $profileDirectory 'config.json') -Encoding utf8

    $background = Start-Process -FilePath $exe -ArgumentList '--minimized' -WorkingDirectory $ExtractTo -PassThru
    $deadline = [Diagnostics.Stopwatch]::StartNew()
    $showEvent = $null
    do {
        if ($background.HasExited) { throw 'Remote Buddy exited during minimized startup.' }
        if ([Threading.EventWaitHandle]::TryOpenExisting('Local\RemoteBuddy.Windows.ShowWindow', [ref]$showEvent)) { break }
        Start-Sleep -Milliseconds 100
    } while ($deadline.Elapsed.TotalSeconds -lt 15)
    if (!$showEvent) { throw 'The minimized instance did not register for activation.' }
    $showEvent.Dispose()
    $background.Refresh()
    if ($background.MainWindowHandle -ne 0) { throw 'Minimized startup unexpectedly showed its main window.' }

    $activation = Start-Process -FilePath $exe -WorkingDirectory $ExtractTo -PassThru
    if (!$activation.WaitForExit(15000) -or $activation.ExitCode -ne 0) {
        throw 'The second Remote Buddy process did not hand off to the running instance.'
    }
    Wait-MainWindow $background 'Remote Buddy (Windows)'
    Close-Application $background
    Write-Host 'Published Windows executable passed first-run and minimized single-instance startup checks.'
}
finally {
    Stop-TestProcess $activation
    Stop-TestProcess $background
    Stop-TestProcess $firstRun
    if (Test-Path -LiteralPath $profileDirectory) {
        Remove-Item -LiteralPath $profileDirectory -Recurse -Force
    }
}
