$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    $vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    if (!$vs) { throw 'Install Visual Studio Build Tools with Desktop development with C++.' }
    New-Item obj,publish -ItemType Directory -Force | Out-Null
    & cmd.exe /d /c "call `"$vs\VC\Auxiliary\Build\vcvars64.bat`" >nul && cl /nologo /std:c++20 /utf-8 /EHsc /O2 /MT /LD /Fo:obj\Panel.obj Panel.cpp /link /out:publish\QuotaPanel.Xaml4.dll /implib:obj\Panel.lib windowsapp.lib ole32.lib user32.lib"
    if ($LASTEXITCODE) { throw 'XAML build failed' }
    dotnet publish .\QuotaPanel.csproj -c Release -r win-x64 --self-contained true -o .\publish --source https://api.nuget.org/v3/index.json
    if ($LASTEXITCODE) { throw 'Host build failed' }
} finally { Pop-Location }
