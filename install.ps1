# Adds Cbubble to the Start menu, makes it start with Windows, and launches it.
# Run from a normal PowerShell window:  powershell -ExecutionPolicy Bypass -File C:\work\Cbubble\install.ps1
$exe = Join-Path $PSScriptRoot 'bin\Release\net8.0-windows\Cbubble.exe'
if (-not (Test-Path $exe)) {
    Write-Host "Cbubble.exe not found. Build it first: dotnet build -c Release" -ForegroundColor Red
    exit 1
}

# Start menu shortcut (this is what makes it show up in Start search).
$programs = [Environment]::GetFolderPath('Programs')
$link = Join-Path $programs 'Cbubble.lnk'
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($link)
$shortcut.TargetPath = $exe
$shortcut.WorkingDirectory = Split-Path $exe
$shortcut.Description = 'Claude Code usage in the taskbar'
$shortcut.Save()
Write-Host "Start menu shortcut: $link"

# Start with Windows.
New-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'Cbubble' `
    -Value ('"{0}"' -f $exe) -PropertyType String -Force | Out-Null
Write-Host 'Start with Windows: on'

# Launch through the Windows shell, so it does not depend on the window that ran this script.
if (-not (Get-Process Cbubble -ErrorAction SilentlyContinue)) {
    Start-Process explorer.exe -ArgumentList ('"{0}"' -f $exe)
    Write-Host 'Cbubble started.'
} else {
    Write-Host 'Cbubble is already running.'
}
