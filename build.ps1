# Builds SteamIdle.exe with the C# compiler that ships with Windows.
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $csc /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 `
    /out:"$PSScriptRoot\SteamIdle.exe" `
    "/win32icon:$PSScriptRoot\src\app.ico" "/resource:$PSScriptRoot\src\app.ico,app.ico" `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll `
    "$PSScriptRoot\src\*.cs"
exit $LASTEXITCODE
