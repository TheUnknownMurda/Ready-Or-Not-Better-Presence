# Crée dist\Ready-Or-Not-Better-Presence-Setup.exe : l'app avec .NET inclus, puis l'installateur.
# Prérequis : SDK .NET 10 et Inno Setup 6.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$stage = "$root\build\app"

$iscc = "$env:LOCALAPPDATA\Programs", ${env:ProgramFiles(x86)}, $env:ProgramFiles |
    ForEach-Object { "$_\Inno Setup 6\ISCC.exe" } | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 est introuvable : https://jrsoftware.org/isdl.php' }

if (Test-Path $stage) { Remove-Item $stage -Recurse }
dotnet publish "$root\RonPresence.csproj" -c Release -r win-x64 --self-contained true -o $stage -nologo -v q
if ($LASTEXITCODE) { throw 'La compilation a échoué.' }

& $iscc /Qp "/DStage=$stage" "$PSScriptRoot\setup.iss"
if ($LASTEXITCODE) { throw "L'installateur n'a pas pu être créé." }

Get-FileHash "$root\dist\Ready-Or-Not-Better-Presence-Setup.exe" | Format-List Path, Hash
