param([string]$Output)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$compiler = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { throw 'Windows .NET Framework C# compiler not found.' }
if (!$Output) { $Output = Join-Path $root 'StartupManager.exe' }
& $compiler /nologo /target:winexe /platform:x64 /optimize+ "/out:$output" /main:StartupManager.Program "/win32manifest:$root\app.manifest" "/win32icon:$root\StartupManager.ico" /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Runtime.Serialization.dll /r:Microsoft.CSharp.dll "$root\Engine.cs" "$root\AppImages.cs" "$root\Program.cs"
if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)." }
Get-Item -LiteralPath $output | Select-Object FullName,Length