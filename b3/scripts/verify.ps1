param(
    [string]$DotNet = 'dotnet',
    [string]$TypeScriptCompiler,
    [string]$RestoreSource,
    [string]$OutputDirectory,
    [Alias('ExportExamples')]
    [switch]$RefreshFixtures,
    [string]$SdkDirectory
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).ProviderPath
$project = Join-Path $root 'BehaviorTreeEditor.csproj'
$tests = Join-Path $root 'tests'
$examples = Join-Path $root 'examples\learning'
$learning = Join-Path $examples 'Learning.btproj'
if (-not $SdkDirectory) { $SdkDirectory = Join-Path $root 'sdk' }
$sdk = (Resolve-Path -LiteralPath $SdkDirectory).ProviderPath
if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path $root ('.build\verify-' + [guid]::NewGuid().ToString('N'))
}
$output = [IO.Path]::GetFullPath($OutputDirectory)
$null = New-Item -Path $output -ItemType Directory -Force
$fixtures = Join-Path $output 'fixtures'
$javascript = Join-Path $output 'javascript'
$verificationBin = Join-Path $output 'verification-bin'
$verification = Join-Path $verificationBin 'BehaviorTreeEditor.dll'

if (-not $TypeScriptCompiler) {
    $command = Get-Command tsc.cmd -ErrorAction SilentlyContinue
    $TypeScriptCompiler = if ($command) { $command.Source }
        else { 'D:\CocosCreatorDownload\Creator\3.8.8\resources\app.asar.unpacked\node_modules\typescript\lib\tsc.js' }
}
if (-not (Test-Path -LiteralPath $TypeScriptCompiler -PathType Leaf)) {
    throw 'Pass the path to a locally installed tsc.js or tsc.cmd via -TypeScriptCompiler.'
}

$restore = @()
if ($RestoreSource) { $restore = @('--source', $RestoreSource) }
& $DotNet build $project -c Release --nologo --artifacts-path (Join-Path $output 'dotnet-artifacts') `
    -o $verificationBin -p:IncludeVerification=true "-p:SdkDirectory=$sdk" @restore
if ($LASTEXITCODE -ne 0) { throw 'B3 verification build failed.' }

$verificationArgs = @($learning, $fixtures)
if ($RefreshFixtures) { $verificationArgs += Join-Path $examples 'json' }
& $DotNet $verification --sdk @verificationArgs
if ($LASTEXITCODE -ne 0) { throw 'C# verification failed.' }

& $DotNet $verification $learning (Join-Path $output 'editor-view.png')
if ($LASTEXITCODE -ne 0) { throw 'WPF editor verification failed.' }

$typescriptSource = Join-Path $output 'typescript-source'
$typescriptSdk = Join-Path $typescriptSource 'sdk'
$typescriptExamples = Join-Path $typescriptSource 'examples\learning'
$null = New-Item -Path $typescriptSdk, $typescriptExamples -ItemType Directory -Force
Copy-Item -LiteralPath (Join-Path $sdk 'behavior-tree.ts') -Destination $typescriptSdk
Copy-Item -LiteralPath (Join-Path $examples 'learning-demo.ts') -Destination $typescriptExamples
$compilerArgs = @('--strict', '--target', 'es2017', '--module', 'commonjs', '--rootDir', $typescriptSource, '--outDir', $javascript,
    (Join-Path $typescriptSdk 'behavior-tree.ts'), (Join-Path $typescriptExamples 'learning-demo.ts'))
if ([IO.Path]::GetExtension($TypeScriptCompiler) -eq '.js') {
    & node $TypeScriptCompiler @compilerArgs
} else {
    & $TypeScriptCompiler @compilerArgs
}
if ($LASTEXITCODE -ne 0) { throw 'TypeScript compilation failed.' }

$runtimeArgs = @((Join-Path $javascript 'sdk\behavior-tree.js'), $fixtures,
    (Join-Path $javascript 'examples\learning\learning-demo.js'))
& node (Join-Path $tests 'verify.mjs') @runtimeArgs
if ($LASTEXITCODE -ne 0) { throw 'TypeScript verification failed.' }
Write-Output "Verified BehaviorTreeEditor and both SDKs in $output"
