# Cria um atalho "FutureFrame" no Ambiente de Trabalho e no Menu Iniciar.
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe  = Join-Path $root 'dist\FutureFrame.exe'
$bat  = Join-Path $root 'Iniciar FutureFrame.bat'

$shell = New-Object -ComObject WScript.Shell
$targets = @(
    [Environment]::GetFolderPath('Desktop'),
    (Join-Path ([Environment]::GetFolderPath('Programs')) '')
)

foreach ($dir in $targets) {
    $lnk = $shell.CreateShortcut((Join-Path $dir 'FutureFrame.lnk'))
    if (Test-Path $exe) { $lnk.TargetPath = $exe; $lnk.IconLocation = "$exe,0" }
    else                { $lnk.TargetPath = $bat }
    $lnk.WorkingDirectory = $root
    $lnk.Description = 'FutureFrame - Upscaling e geracao de frames'
    $lnk.Save()
    Write-Host "Atalho criado em: $dir"
}
