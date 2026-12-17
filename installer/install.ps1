# Установка Orbit для текущего пользователя (права администратора не нужны)
$ErrorActionPreference = 'Stop'
$src = Split-Path -Parent $MyInvocation.MyCommand.Path
$dir = Join-Path $env:LOCALAPPDATA 'Programs\Orbit'
$exe = Join-Path $dir 'Orbit.exe'

# закрыть ранее установленную копию, если она запущена (для обновления)
Get-Process Orbit -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } | ForEach-Object { $_.CloseMainWindow() | Out-Null; Start-Sleep -Milliseconds 800; if (!$_.HasExited) { $_.Kill() } }

New-Item -ItemType Directory -Force -Path $dir | Out-Null
Copy-Item (Join-Path $src 'Orbit.exe') $exe -Force

$uninstall = @'
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe = Join-Path $dir 'Orbit.exe'
Get-Process Orbit -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } | ForEach-Object { $_.Kill() }
Start-Sleep -Milliseconds 500
Remove-Item (Join-Path ([Environment]::GetFolderPath('Desktop')) 'Orbit.lnk') -ErrorAction SilentlyContinue
Remove-Item (Join-Path ([Environment]::GetFolderPath('Programs')) 'Orbit.lnk') -ErrorAction SilentlyContinue
Remove-Item 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Orbit' -Recurse -ErrorAction SilentlyContinue
Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
# Ваши данные (события, цели, привычки) остаются в %LOCALAPPDATA%\Orbit — удалите эту папку вручную, если они больше не нужны.
'@
Set-Content -Path (Join-Path $dir 'uninstall.ps1') -Value $uninstall -Encoding UTF8

$shell = New-Object -ComObject WScript.Shell
foreach ($folder in @([Environment]::GetFolderPath('Desktop'), [Environment]::GetFolderPath('Programs'))) {
    $lnk = $shell.CreateShortcut((Join-Path $folder 'Orbit.lnk'))
    $lnk.TargetPath = $exe
    $lnk.WorkingDirectory = $dir
    $lnk.IconLocation = "$exe,0"
    $lnk.Description = 'Orbit — личный помощник'
    $lnk.Save()
}

$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Orbit'
New-Item -Path $key -Force | Out-Null
Set-ItemProperty $key DisplayName 'Orbit — личный помощник'
Set-ItemProperty $key DisplayIcon $exe
Set-ItemProperty $key DisplayVersion '1.0.0'
Set-ItemProperty $key Publisher 'Orbit'
Set-ItemProperty $key InstallLocation $dir
Set-ItemProperty $key UninstallString ('powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + (Join-Path $dir 'uninstall.ps1') + '"')
Set-ItemProperty $key NoModify 1 -Type DWord
Set-ItemProperty $key NoRepair 1 -Type DWord
Set-ItemProperty $key EstimatedSize ([int]((Get-Item $exe).Length / 1KB)) -Type DWord

Write-Host "Orbit установлен в $dir" -ForegroundColor Green
Write-Host 'Ярлыки: рабочий стол и меню «Пуск».'
Start-Process $exe
