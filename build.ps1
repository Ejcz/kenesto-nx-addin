# Builds the add-in (bin\KenestoNX.dll) and the installer (bin\KenestoNX-Setup.exe) on Windows.
# Needs only the .NET Framework 4.x compiler that ships with Windows, and NX's managed assemblies.
#
#   .\build.ps1                                   # uses %UGII_BASE_DIR%\NXBIN\managed
#   .\build.ps1 -NxManaged "C:\Program Files\Siemens\NX2306\NXBIN\managed"
param([string]$NxManaged = "$env:UGII_BASE_DIR\NXBIN\managed")
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { throw "C# compiler not found at $csc" }
if (-not (Test-Path "$NxManaged\NXOpen.dll")) { throw "NXOpen.dll not found in '$NxManaged'. Pass -NxManaged <folder that has NXOpen.dll>." }
New-Item -ItemType Directory -Force bin | Out-Null

$nx = 'NXOpen', 'NXOpenUI', 'NXOpen.UF', 'NXOpen.Utilities' | ForEach-Object { "/reference:$NxManaged\$_.dll" }
$sys = 'System.Windows.Forms', 'System.Drawing', 'System.IO.Compression', 'System.Xml' | ForEach-Object { "/reference:$_.dll" }
& $csc /nologo /target:library /platform:x64 /optimize+ /out:bin\KenestoNX.dll @sys @nx src\*.cs
if ($LASTEXITCODE) { throw "Add-in build failed" }

$res = @("/resource:bin\KenestoNX.dll,payload/startup/KenestoNX.dll")
Get-ChildItem nx\startup -File     | ForEach-Object { $res += "/resource:$($_.FullName),payload/startup/$($_.Name)" }
Get-ChildItem nx\application -File | ForEach-Object { $res += "/resource:$($_.FullName),payload/application/$($_.Name)" }
& $csc /nologo /target:winexe /platform:x64 /optimize+ /win32icon:setup\kenesto.ico /out:bin\KenestoNX-Setup.exe `
    /reference:System.Windows.Forms.dll /reference:System.Drawing.dll @res setup\Setup.cs
if ($LASTEXITCODE) { throw "Installer build failed" }
Write-Host "Built bin\KenestoNX.dll and bin\KenestoNX-Setup.exe"
