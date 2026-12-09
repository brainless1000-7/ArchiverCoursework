# Збирання готового до запуску застосунку «Архіватор» (виконується програмістом, не користувачем).
# Результат: publish\win-x64\ArchiverApp.exe та publish\win-x86\ArchiverApp.exe —
# самодостатні збірки, яким не потрібен встановлений .NET.
# Запуск: PowerShell у корені рішення →  .\build\publish.ps1

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

dotnet run -c Release --project "$root\tests\Archiver.Tests"
if ($LASTEXITCODE -ne 0) { throw "Тести не пройшли — публікацію скасовано." }

foreach ($rid in @("win-x64", "win-x86")) {
    dotnet publish "$root\src\Archiver.App\Archiver.App.csproj" `
        -c Release -r $rid --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -o "$root\publish\$rid"
}

Write-Host "Готово. Інсталятор: відкрийте build\installer.iss в Inno Setup і натисніть Compile."
