param(
    [string]$DotNet = 'dotnet',
    [string]$RestoreSource,
    [string]$TypeScriptCompiler,
    [ValidatePattern('\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z')]
    [string]$Version,
    [ValidateSet('SelfContained', 'FrameworkDependent')]
    [string]$Mode = 'SelfContained'
)

$ErrorActionPreference = 'Stop'
$editorRoot = (Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).ProviderPath
$project = Join-Path $editorRoot 'BehaviorTreeEditor.csproj'
$sdk = Join-Path $editorRoot 'sdk'
$dist = Join-Path $editorRoot 'dist'
$buildRoot = Join-Path $editorRoot '.build'
if (-not (Test-Path -LiteralPath $buildRoot)) {
    $null = New-Item -Path $buildRoot -ItemType Directory
}
$buildItem = Get-Item -LiteralPath $buildRoot
if (-not $buildItem.PSIsContainer -or ($buildItem.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw "Expected a regular staging directory at $buildRoot."
}

$lockPath = Join-Path $buildRoot 'publish.lock'
$publishLock = [IO.File]::Open($lockPath, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
$work = Join-Path $buildRoot ('publish-' + [guid]::NewGuid().ToString('N'))
$package = Join-Path $work 'package'
$verificationPackage = Join-Path $work 'verification-package'
$verification = Join-Path $work 'verification'
$previous = Join-Path $work 'previous'
$keepWork = $false
try {
    $sdkPackage = Join-Path $package 'sdk'
    $null = New-Item -Path $sdkPackage -ItemType Directory -Force
    Copy-Item -LiteralPath (Join-Path $sdk 'BehaviorTree.cs'), (Join-Path $sdk 'behavior-tree.ts') -Destination $sdkPackage

    $checks = @{
        DotNet = $DotNet
        OutputDirectory = (Join-Path $work 'checks')
        SdkDirectory = $sdkPackage
    }
    if ($RestoreSource) { $checks.RestoreSource = $RestoreSource }
    if ($TypeScriptCompiler) { $checks.TypeScriptCompiler = $TypeScriptCompiler }
    & (Join-Path $PSScriptRoot 'verify.ps1') @checks

    $selfContained = ($Mode -eq 'SelfContained').ToString().ToLowerInvariant()
    $arguments = @('publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', $selfContained, '--nologo',
        '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:PublishTrimmed=false',
        "-p:EnableCompressionInSingleFile=$selfContained", '-p:DebugType=None', '-o', $package)
    if ($RestoreSource) { $arguments += @('--source', $RestoreSource) }
    if ($Version) { $arguments += "-p:Version=$Version" }
    & $DotNet @arguments
    if ($LASTEXITCODE -ne 0) { throw "BehaviorTreeEditor publish failed (exit $LASTEXITCODE)." }

    if (-not (Test-Path -LiteralPath (Join-Path $package 'BehaviorTreeEditor.exe') -PathType Leaf)) {
        throw 'The staged release is missing BehaviorTreeEditor.exe.'
    }
    Copy-Item -LiteralPath (Join-Path $editorRoot 'README.md') -Destination $package
    # Run an identical copy so Windows can release its image mapping without blocking the publish.
    Copy-Item -LiteralPath $package -Destination $verificationPackage -Recurse
    $verifiedExecutable = Join-Path $verificationPackage 'BehaviorTreeEditor.exe'
    $exampleProject = Join-Path $editorRoot 'examples\learning\Learning.btproj'
    $null = New-Item -Path $verification -ItemType Directory
    $run = Start-Process -FilePath $verifiedExecutable -ArgumentList ('--verify "{0}" "{1}"' -f $verification, $exampleProject) -WindowStyle Hidden -PassThru
    try {
        if (-not $run.WaitForExit(60000)) {
            $run.Kill()
            $run.WaitForExit()
            throw 'BehaviorTreeEditor verification timed out.'
        }
        if ($run.ExitCode -ne 0 -or
            -not (Test-Path -LiteralPath (Join-Path $verification 'verification-passed.txt') -PathType Leaf)) {
            $details = Join-Path $verification 'verification-error.txt'
            if (Test-Path -LiteralPath $details -PathType Leaf) {
                Get-Content -LiteralPath $details | Write-Host
            }
            throw "BehaviorTreeEditor verification failed (exit $($run.ExitCode))."
        }
    }
    finally { $run.Dispose() }

    if (Test-Path -LiteralPath $dist) {
        $distItem = Get-Item -LiteralPath $dist
        if (-not $distItem.PSIsContainer -or ($distItem.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Expected a regular release directory at $dist."
        }
        [IO.Directory]::Move($distItem.FullName, $previous)
    }
    try {
        [IO.Directory]::Move($package, $dist)
    }
    catch {
        if (Test-Path -LiteralPath $previous -PathType Container) {
            try { [IO.Directory]::Move($previous, $dist) }
            catch {
                $keepWork = $true
                throw "Could not restore $dist. The previous release is available at $previous. $($_.Exception.Message)"
            }
        }
        throw
    }
    Write-Output "Published $(Join-Path $dist 'BehaviorTreeEditor.exe')"
}
finally {
    try {
        if (-not $keepWork -and (Test-Path -LiteralPath $work -PathType Container)) {
            $resolvedWork = (Resolve-Path -LiteralPath $work).ProviderPath
            if ((Split-Path -Parent $resolvedWork) -ne $buildItem.FullName -or $resolvedWork -ne $work) {
                throw "Unexpected staging directory at $resolvedWork."
            }
            for ($attempt = 1; $attempt -le 3; $attempt++) {
                try {
                    Remove-Item -LiteralPath $resolvedWork -Recurse -Force
                    break
                }
                catch [IO.IOException], [UnauthorizedAccessException] {
                    if ($attempt -eq 3) { throw }
                    Start-Sleep -Milliseconds 500
                }
            }
        }
    }
    catch { Write-Warning "Could not remove staging files at ${work}. $($_.Exception.Message)" }
    finally { $publishLock.Dispose() }
}
