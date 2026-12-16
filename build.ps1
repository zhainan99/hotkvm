$ErrorActionPreference = 'Stop'
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$out = Join-Path $PSScriptRoot 'HotKvm.exe'
$sources = @('Program.cs','Native.cs','Protocol.cs','Log.cs','Settings.cs','Server.cs','Client.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
& $csc /nologo /target:winexe /platform:x64 /optimize+ "/out:$out" /r:System.Windows.Forms.dll /r:System.Drawing.dll $sources
if ($LASTEXITCODE -ne 0) { throw "csc failed: $LASTEXITCODE" }
Get-Item $out | Select-Object FullName,Length,LastWriteTime
