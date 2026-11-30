param(
    [string]$DotNet = 'dotnet',
    [string]$RestoreSource,
    [ValidateSet('SelfContained', 'FrameworkDependent')]
    [string]$Mode = 'SelfContained'
)

$ErrorActionPreference = 'Stop'
$fontRoot = (Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).ProviderPath
$project = Join-Path $fontRoot 'ArtFont.csproj'
$dist = Join-Path $fontRoot 'dist'
$buildRoot = Join-Path $fontRoot '.build'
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
    $null = New-Item -Path $work -ItemType Directory
    $restore = @()
    if ($RestoreSource) { $restore = @('--source', $RestoreSource) }
    $testsBin = Join-Path $work 'tests-bin'
    & $DotNet build $project -c Release --nologo --artifacts-path (Join-Path $work 'test-artifacts') `
        -o $testsBin -p:IncludeVerification=true @restore
    if ($LASTEXITCODE -ne 0) { throw "ArtFont tests failed to build (exit $LASTEXITCODE)." }
    $tests = @((Join-Path $testsBin 'ArtFont.dll'), (Join-Path $work 'tests-output'))
    & $DotNet @tests
    if ($LASTEXITCODE -ne 0) { throw "ArtFont tests failed (exit $LASTEXITCODE)." }

    $selfContained = ($Mode -eq 'SelfContained').ToString().ToLowerInvariant()
    $arguments = @('publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', $selfContained, '--nologo',
        '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true', "-p:EnableCompressionInSingleFile=$selfContained",
        '-p:PublishTrimmed=false', '-p:DebugType=none', '-p:DebugSymbols=false',
        '-o', $package) + $restore
    & $DotNet @arguments
    if ($LASTEXITCODE -ne 0) { throw "ArtFont publish failed (exit $LASTEXITCODE)." }

    if (-not (Test-Path -LiteralPath (Join-Path $package 'ArtFont.exe') -PathType Leaf)) {
        throw 'The staged release is missing ArtFont.exe.'
    }
    # Run an identical copy so Windows can release its image mapping without blocking the publish.
    Copy-Item -LiteralPath $package -Destination $verificationPackage -Recurse
    $verifiedExecutable = Join-Path $verificationPackage 'ArtFont.exe'
    $null = New-Item -Path $verification -ItemType Directory
    $run = Start-Process -FilePath $verifiedExecutable -ArgumentList ('--verify "{0}"' -f $verification) -WindowStyle Hidden -PassThru
    try {
        if (-not $run.WaitForExit(60000)) {
            $run.Kill()
            $run.WaitForExit()
            throw 'ArtFont verification timed out.'
        }
        if ($run.ExitCode -ne 0 -or
            -not (Test-Path -LiteralPath (Join-Path $verification 'artfont-verification-passed.txt') -PathType Leaf)) {
            $details = Join-Path $verification 'verification-error.txt'
            if (Test-Path -LiteralPath $details -PathType Leaf) {
                Get-Content -LiteralPath $details | Write-Host
            }
            throw "ArtFont verification failed (exit $($run.ExitCode))."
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
    Write-Output "Published $(Join-Path $dist 'ArtFont.exe')"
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
