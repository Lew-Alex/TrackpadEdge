# Builds TrackpadEdge.exe using the C# compiler that ships with Windows (no SDK needed).
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $csc /nologo /target:winexe /platform:x64 /optimize+ /out:"$PSScriptRoot\TrackpadEdge.exe" `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Management.dll `
    "$PSScriptRoot\TrackpadEdge.cs"
if ($LASTEXITCODE -eq 0) { Write-Host "Built TrackpadEdge.exe" }
