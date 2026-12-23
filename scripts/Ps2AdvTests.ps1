#Requires -Version 5.1
[CmdletBinding()]
param(
    [switch] $SkipAppBuild
)

$ErrorActionPreference = 'Stop'

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$ProjectRoot = (Resolve-Path -LiteralPath (Join-Path $ScriptDir '..')).Path
$Solution = Join-Path $ProjectRoot 'HakamiqChdTool.App.sln'
$AppProject = Join-Path $ProjectRoot 'HakamiqChdTool.App.csproj'
$TestProject = Join-Path $ProjectRoot 'HakamiqChdTool.App.Tests\HakamiqChdTool.App.Tests.csproj'
$AppAssembly = Join-Path $ProjectRoot 'bin\Debug\net10.0-windows10.0.17763.0\HakamiqChdTool.dll'
$TestAssembly = Join-Path $ProjectRoot 'HakamiqChdTool.App.Tests\bin\Debug\net10.0-windows10.0.17763.0\HakamiqChdTool.App.Tests.dll'

function Assert-CommandExists {
    param(
        [Parameter(Mandatory = $true)]
        [string] $CommandName
    )

    if ($null -eq (Get-Command $CommandName -ErrorAction SilentlyContinue)) {
        throw "Required command is not available: $CommandName"
    }
}

function Assert-FileExists {
    param(
        [Parameter(Mandatory = $true)]
        [string] $Path,

        [Parameter(Mandatory = $true)]
        [string] $Message
    )

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "$Message $Path"
    }
}

function Invoke-NativeCommand {
    param(
        [Parameter(Mandatory = $true)]
        [string] $FilePath,

        [Parameter(Mandatory = $true)]
        [string[]] $Arguments
    )

    Write-Host "[INFO] $FilePath $($Arguments -join ' ')" -ForegroundColor Cyan

    $global:LASTEXITCODE = 0
    & $FilePath @Arguments

    if ($LASTEXITCODE -ne 0) {
        throw "Command failed with exit code ${LASTEXITCODE}: $FilePath"
    }
}

Push-Location $ProjectRoot
try {
    Assert-CommandExists 'dotnet'
    Assert-FileExists -Path $Solution -Message 'Solution file was not found:'
    Assert-FileExists -Path $AppProject -Message 'App project was not found:'
    Assert-FileExists -Path $TestProject -Message 'PS2 advisory test project was not found:'

    if (-not $SkipAppBuild) {
        Write-Host 'Restore locked solution dependencies ...' -ForegroundColor Cyan
        Invoke-NativeCommand -FilePath 'dotnet' -Arguments @(
            'restore',
            $Solution,
            '--locked-mode'
        )

        Write-Host 'Build app Debug for PS2 advisory tests ...' -ForegroundColor Cyan
        Invoke-NativeCommand -FilePath 'dotnet' -Arguments @(
            'build',
            $AppProject,
            '-c',
            'Debug',
            '--no-restore',
            '--nologo'
        )
    }

    Assert-FileExists -Path $AppAssembly -Message 'App assembly was not found. Build Debug first:'

    Write-Host 'Build PS2 advisory validation tests ...' -ForegroundColor Cyan
    Invoke-NativeCommand -FilePath 'dotnet' -Arguments @(
        'build',
        $TestProject,
        '-c',
        'Debug',
        '--no-restore',
        '--nologo'
    )
    Assert-FileExists -Path $TestAssembly -Message 'Test assembly was not found:'

    # The tests write logs and a catalog database. A throwaway profile keeps them out of the user's data.
    $TestProfile = Join-Path ([System.IO.Path]::GetTempPath()) ('hakamiq-chd-tests-' + [System.Guid]::NewGuid().ToString('N'))
    $ProfileValues = [ordered]@{
        HAKAMIQ_CHD_TEST_PROFILE = $TestProfile
        USERPROFILE = $TestProfile
        LOCALAPPDATA = Join-Path $TestProfile 'AppData\Local'
        APPDATA = Join-Path $TestProfile 'AppData\Roaming'
        TEMP = Join-Path $TestProfile 'AppData\Local\Temp'
        TMP = Join-Path $TestProfile 'AppData\Local\Temp'
    }
    $SavedValues = @{}
    foreach ($name in $ProfileValues.Keys) {
        $SavedValues[$name] = [System.Environment]::GetEnvironmentVariable($name)
    }

    Write-Host 'Run PS2 advisory validation tests ...' -ForegroundColor Cyan
    try {
        foreach ($name in $ProfileValues.Keys) {
            New-Item -ItemType Directory -Path $ProfileValues[$name] -Force | Out-Null
            [System.Environment]::SetEnvironmentVariable($name, $ProfileValues[$name])
        }

        Invoke-NativeCommand -FilePath 'dotnet' -Arguments @($TestAssembly, '--app-assembly', $AppAssembly)
    }
    finally {
        foreach ($name in $SavedValues.Keys) {
            [System.Environment]::SetEnvironmentVariable($name, $SavedValues[$name])
        }

        Remove-Item -LiteralPath $TestProfile -Recurse -Force -ErrorAction SilentlyContinue
    }

    Write-Host '[PASS] PS2 advisory validation tests completed.' -ForegroundColor Green
}
finally {
    Pop-Location
}
