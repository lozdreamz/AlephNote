param(
    [string] $BuildDirectory = (Join-Path $PSScriptRoot '..\Bin\Debug'),
    [Guid] $InterruptedRunId = [Guid]::Empty
)

$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -ne 'Desktop') {
    throw 'Run this script with Windows PowerShell 5.1 (powershell.exe).'
}

$references = @()
foreach ($assembly in @(
    'LanguageUtils.dll',
    'WPFUtils.dll',
    'AlephNote.PluginInterface.dll',
    'AlephNote.Common.dll',
    'YamlDotNet.dll',
    'Plugins\FilesystemPlugin.dll'
)) {
    $assemblyPath = Join-Path $BuildDirectory $assembly
    if (-not (Test-Path -LiteralPath $assemblyPath -PathType Leaf)) {
        throw "Missing $assemblyPath. Build AlephNote.App in Visual Studio first."
    }

    $assemblyPath = (Resolve-Path -LiteralPath $assemblyPath).ProviderPath
    [void] [System.Reflection.Assembly]::LoadFrom($assemblyPath)
    $references += $assemblyPath
}

$framework = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8'
$facade = Join-Path $framework 'Facades\netstandard.dll'
if (-not (Test-Path -LiteralPath $facade -PathType Leaf)) {
    throw "Missing $facade. The checks use the .NET Framework 4.8 targeting pack from the Visual Studio build."
}
$compiler = New-Object System.CodeDom.Compiler.CompilerParameters
$compiler.CompilerOptions = '/nostdlib+'
foreach ($assembly in @('mscorlib.dll', 'System.dll', 'System.Core.dll', 'System.Xml.dll', 'System.Xml.Linq.dll')) {
    [void] $compiler.ReferencedAssemblies.Add((Join-Path $framework $assembly))
}
foreach ($assemblyPath in ($references + $facade)) {
    [void] $compiler.ReferencedAssemblies.Add($assemblyPath)
}

Add-Type -LiteralPath (Join-Path $PSScriptRoot 'FilesystemPluginChecks.cs') -CompilerParameters $compiler
if ($InterruptedRunId -ne [Guid]::Empty) {
    [AlephNote.Checks.FilesystemPluginChecks]::InterruptAfterDetaching($InterruptedRunId)
    throw 'The interruption check returned unexpectedly.'
}

$buildPath = (Resolve-Path -LiteralPath $BuildDirectory).ProviderPath
exit [AlephNote.Checks.FilesystemPluginChecks]::Run($PSCommandPath, $buildPath)
