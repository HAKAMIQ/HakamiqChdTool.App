#Requires -Version 5.1
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$failures = New-Object System.Collections.Generic.List[string]

$script:ExcludedRepositoryDirectories = @(
    '.git',
    '.vs',
    '.vscode',
    '.idea',
    'bin',
    'obj',
    'packages',
    'publish',
    'Release',
    'artifacts',
    'node_modules'
)

function Add-Failure([string]$message) {
    $script:failures.Add($message)
}

function Get-RepositoryRelativePath([string]$fullPath) {
    $normalizedRoot = [System.IO.Path]::GetFullPath($root).TrimEnd(
        [System.IO.Path]::DirectorySeparatorChar,
        [System.IO.Path]::AltDirectorySeparatorChar)

    $normalizedPath = [System.IO.Path]::GetFullPath($fullPath)

    if ($normalizedPath.Length -le $normalizedRoot.Length) {
        return ''
    }

    return $normalizedPath.Substring($normalizedRoot.Length).TrimStart(
        [System.IO.Path]::DirectorySeparatorChar,
        [System.IO.Path]::AltDirectorySeparatorChar)
}

function Test-IsExcludedRepositoryPath([string]$fullPath) {
    $relativePath = Get-RepositoryRelativePath $fullPath

    if ([string]::IsNullOrWhiteSpace($relativePath)) {
        return $false
    }

    foreach ($segment in ($relativePath -split '[\\/]')) {
        if ($script:ExcludedRepositoryDirectories -contains $segment) {
            return $true
        }
    }

    return $false
}

function Get-RepositoryFiles {
    Get-ChildItem -Path $root -Recurse -File -ErrorAction SilentlyContinue | Where-Object {
        -not (Test-IsExcludedRepositoryPath $_.FullName)
    }
}

function Get-FileLines([string]$path) {
    Get-Content -LiteralPath $path -Encoding UTF8
}

function Get-AllFiles([string[]]$patterns) {
    Get-RepositoryFiles | Where-Object {
        $matched = $false

        foreach ($pattern in $patterns) {
            if ($_.Name -like $pattern) {
                $matched = $true
                break
            }
        }

        $matched
    }
}

function Get-XamlResourceKeys {
    $keys = [System.Collections.Generic.HashSet[string]]::new(
        [System.StringComparer]::OrdinalIgnoreCase)

    Get-AllFiles @('*.xaml') | ForEach-Object {
        $content = Get-Content -LiteralPath $_.FullName -Raw -Encoding UTF8

        foreach ($match in [regex]::Matches(
            $content,
            'x:Key\s*=\s*"([^"]+)"')) {
            [void]$keys.Add($match.Groups[1].Value)
        }
    }

    return ,$keys
}

function Test-NoAppTextAlignmentReferencesOutsideAppXaml {
    Get-AllFiles @('*.xaml') | Where-Object {
        $_.Name -ne 'App.xaml'
    } | ForEach-Object {
        $content = Get-Content -LiteralPath $_.FullName -Raw -Encoding UTF8

        if ($content -match 'App\.TextAlignment') {
            Add-Failure "App.TextAlignment reference is not allowed outside App.xaml: $($_.FullName)"
        }
    }
}

function Test-NoApplyFixScripts {
    Get-RepositoryFiles | Where-Object {
        $_.Name -like 'Apply-Fix*.ps1'
    } | ForEach-Object {
        Add-Failure "Patch-style Apply-Fix script is not allowed: $($_.FullName)"
    }
}

function Test-PublishPackagingPolicy {
    $publishConfigurationFiles = Get-RepositoryFiles | Where-Object {
        $_.Extension -in @('.csproj', '.props', '.targets', '.pubxml')
    }

    foreach ($file in $publishConfigurationFiles) {
        $text = Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8

        if ($text -match '<PublishSingleFile>\s*true\s*</PublishSingleFile>') {
            Add-Failure "PublishSingleFile=true is not allowed for the approved portable .NET publish policy: $($file.FullName)"
        }

        if ($text -match '<SelfContained>\s*true\s*</SelfContained>') {
            Add-Failure "SelfContained=true is not allowed for the approved portable .NET publish policy: $($file.FullName)"
        }

        if ($text -match '<IncludeNativeLibrariesForSelfExtract>\s*true\s*</IncludeNativeLibrariesForSelfExtract>') {
            Add-Failure "IncludeNativeLibrariesForSelfExtract is not allowed for the approved portable .NET publish policy: $($file.FullName)"
        }
    }

    $publishScripts = Get-RepositoryFiles | Where-Object {
        $_.Extension -eq '.ps1' -and
        $_.Name -ne 'VerifyRepo.ps1' -and
        ($_.Name -like '*Publish*' -or $_.Name -like '*Release*')
    }

    foreach ($file in $publishScripts) {
        $text = Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8

        if ($text -match 'PublishSingleFile\s*=\s*true') {
            Add-Failure "PublishSingleFile=true is not allowed in publish/release scripts: $($file.FullName)"
        }

        if ($text -match 'SelfContained\s*=\s*true') {
            Add-Failure "SelfContained=true is not allowed in publish/release scripts: $($file.FullName)"
        }

        if ($text -match 'IncludeNativeLibrariesForSelfExtract') {
            Add-Failure "IncludeNativeLibrariesForSelfExtract is not allowed in publish/release scripts: $($file.FullName)"
        }
    }

    $releasePath = Join-Path $root 'Release'

    if (-not (Test-Path -LiteralPath $releasePath -PathType Container)) {
        return
    }

    Get-ChildItem -LiteralPath $releasePath -Recurse -File -ErrorAction SilentlyContinue |
        ForEach-Object {
            $relative = $_.FullName.Substring($releasePath.Length).TrimStart(
                [System.IO.Path]::DirectorySeparatorChar,
                [System.IO.Path]::AltDirectorySeparatorChar)

            if ($_.Extension -in @(
                '.cs',
                '.xaml',
                '.csproj',
                '.sln',
                '.ps1')) {
                Add-Failure "Source/build script file is not allowed inside Release output: $($_.FullName)"
            }

            $segments = $relative -split '[\\/]'

            if ($segments.Count -eq 1 -and
                $segments[0] -in @(
                    'LEGAL.md',
                    '3P_NOTICE.txt',
                    'CHDMAN_NOTICE.md',
                    '7ZIP.md',
                    'MAME_COPYING.txt',
                    'MAME_GPL-2.0.txt')) {
                Add-Failure "Legal document is not allowed in Release root; it must remain under docs/legal: $($_.FullName)"
            }
        }
}

function Test-RefactoredFileSizeThresholds {
    $limits = @{
        'Views\RedDetails.xaml.cs' = 120
        'Views\OptionsWindow.xaml.cs' = 180
        'Services\Conversion\ChdConvSvc.cs' = 700
        'Core\Workflow\Paths\FlowPathUtil.cs' = 180
        'Core\Queue\QueueManager.cs' = 180
        'Resources\Style\QItemTpl.xaml' = 80
    }

    foreach ($entry in $limits.GetEnumerator()) {
        $path = Join-Path $root $entry.Key

        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            Add-Failure "Expected refactored file is missing: $path"
            continue
        }

        $lineCount = (Get-FileLines $path).Count

        if ($lineCount -gt $entry.Value) {
            Add-Failure "Refactored file exceeds limit ($($entry.Value)): $path => $lineCount lines"
        }
    }
}

function Test-DuplicateXamlResourceKeys {
    Get-AllFiles @('*.xaml') | ForEach-Object {
        $file = $_
        $lines = Get-Content -LiteralPath $file.FullName -Encoding UTF8
        $seen = [System.Collections.Generic.Dictionary[string, int]]::new(
            [System.StringComparer]::Ordinal)

        for ($i = 0; $i -lt $lines.Count; $i++) {
            foreach ($match in [regex]::Matches(
                $lines[$i],
                'x:Key\s*=\s*"([^"]+)"')) {
                $key = $match.Groups[1].Value
                $lineNumber = $i + 1

                if ($seen.ContainsKey($key)) {
                    Add-Failure "Duplicate XAML resource key: '$key' in $($file.FullName) first declared near line $($seen[$key]), duplicated near line $lineNumber"
                    continue
                }

                $seen[$key] = $lineNumber
            }
        }
    }
}

function Test-MissingResourceKeys {
    $xamlFiles = Get-AllFiles @('*.xaml')
    $declared = Get-XamlResourceKeys
    $used = New-Object System.Collections.Generic.List[object]

    foreach ($file in $xamlFiles) {
        $content = Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8

        foreach ($pattern in @(
            '\{DynamicResource\s+([^\}\s,]+)',
            '\{StaticResource\s+([^\}\s,]+)')) {
            foreach ($match in [regex]::Matches($content, $pattern)) {
                $key = $match.Groups[1].Value.Trim()

                if (-not $key) { continue }
                if ($key.StartsWith('x:')) { continue }
                if ($key.StartsWith('{x:Type')) { continue }
                if ($key.StartsWith('System')) { continue }

                $used.Add([pscustomobject]@{
                    File = $file.FullName
                    Key = $key
                })
            }
        }
    }

    foreach ($entry in $used) {
        if (-not $declared.Contains($entry.Key)) {
            Add-Failure "Resource key not declared: '$($entry.Key)' used in $($entry.File)"
        }
    }
}

function Test-MissingCSharpLocalizationKeys {
    $declared = Get-XamlResourceKeys
    $codeFiles = Get-AllFiles @('*.cs')

    $localizationKeyPattern =
        '(?<![A-Za-z0-9_])Loc[A-Za-z0-9]*_[A-Za-z0-9_]+(?![A-Za-z0-9_])'

    foreach ($file in $codeFiles) {
        $content = Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8

        foreach ($match in [regex]::Matches(
            $content,
            $localizationKeyPattern)) {
            $key = $match.Value

            if (-not $declared.Contains($key)) {
                Add-Failure "Localization key not declared in XAML resources: '$key' used in $($file.FullName)"
            }
        }
    }
}

function Test-UnreferencedHandlers {
    $xamlFiles = Get-AllFiles @('*.xaml', '*.axaml')

    $xamlText = (
        $xamlFiles |
            ForEach-Object {
                Get-Content -LiteralPath $_.FullName -Raw -Encoding UTF8
            }) -join "`n"

    $codeFiles = Get-AllFiles @(
        '*.xaml.cs',
        '*.axaml.cs',
        'MainWindow*.cs')

    $allCodeText = (
        $codeFiles |
            ForEach-Object {
                Get-Content -LiteralPath $_.FullName -Raw -Encoding UTF8
            }) -join "`n"

    $eventSignature =
        'void\s+([A-Za-z_][A-Za-z0-9_]*)\s*\(\s*object\??\s+[A-Za-z_][A-Za-z0-9_]*\s*,\s*[^\)]*\)'

    foreach ($file in $codeFiles) {
        $content = Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8

        foreach ($match in [regex]::Matches(
            $content,
            $eventSignature)) {
            $name = $match.Groups[1].Value

            if ($name -in @(
                'OnPropertyChanged',
                'OnErrorsChanged')) {
                continue
            }

            $escaped = [regex]::Escape($name)

            $referencedInXaml =
                $xamlText -match ('"' + $escaped + '"')

            $referencedAsHandler =
                $allCodeText -match ('\+=\s*' + $escaped + '\b')

            $declarationPattern =
                'void\s+' + $escaped + '\s*\('

            $references =
                [regex]::Matches(
                    $allCodeText,
                    '\b' + $escaped + '\b')

            $nonDeclarationReference = $false

            foreach ($reference in $references) {
                $start =
                    [Math]::Max(
                        0,
                        $reference.Index - 6)

                $window =
                    $allCodeText.Substring(
                        $start,
                        [Math]::Min(
                            40,
                            $allCodeText.Length - $start))

                if ($window -match $declarationPattern) {
                    continue
                }

                $nonDeclarationReference = $true
                break
            }

            if (-not $referencedInXaml -and
                -not $referencedAsHandler -and
                -not $nonDeclarationReference) {
                Add-Failure "Handler without reference: $name in $($file.FullName)"
            }
        }
    }
}

function Test-LocalStylesWithoutGlobalEquivalent {
    $globalKeys =
        [System.Collections.Generic.HashSet[string]]::new(
            [System.StringComparer]::OrdinalIgnoreCase)

    $viewsPath = Join-Path $root 'Views'
    $mainWindowPath =
        Join-Path $root 'Views\MainWindow\MainWindow.xaml'

    $globalFiles =
        Get-AllFiles @('*.xaml') |
            Where-Object {
                $fullName = $_.FullName

                $isView =
                    (Test-Path $viewsPath) -and
                    $fullName.StartsWith(
                        $viewsPath,
                        [System.StringComparison]::OrdinalIgnoreCase)

                $isMainWindow =
                    $fullName.Equals(
                        $mainWindowPath,
                        [System.StringComparison]::OrdinalIgnoreCase)

                -not $isView -and -not $isMainWindow
            }

    foreach ($file in $globalFiles) {
        $content =
            Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8

        foreach ($match in [regex]::Matches(
            $content,
            '<Style\s+x:Key\s*=\s*"([^"]+)"')) {
            [void]$globalKeys.Add($match.Groups[1].Value)
        }
    }

    $viewFiles =
        New-Object System.Collections.Generic.List[System.IO.FileInfo]

    if (Test-Path $viewsPath) {
        Get-ChildItem -Path $viewsPath -Recurse -File -Filter *.xaml |
            Where-Object {
                -not (Test-IsExcludedRepositoryPath $_.FullName)
            } |
            ForEach-Object {
                [void]$viewFiles.Add($_)
            }
    }

    if (Test-Path $mainWindowPath) {
        [void]$viewFiles.Add(
            (Get-Item $mainWindowPath))
    }

    foreach ($file in $viewFiles) {
        $content =
            Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8

        foreach ($match in [regex]::Matches(
            $content,
            '<Style\s+x:Key\s*=\s*"([^"]+)"')) {
            $key = $match.Groups[1].Value

            if ($globalKeys.Contains($key)) {
                Add-Failure "Local style duplicates global style '$key' in $($file.FullName)"
            }
        }
    }
}

function Test-NoServiceConstructionInWindows {
    $windowFiles =
        Get-AllFiles @(
            '*.xaml.cs',
            'MainWindow*.cs') |
            Where-Object {
                $relativePath =
                    Get-RepositoryRelativePath $_.FullName

                (($_.Name -like 'MainWindow*') -and
                    $_.Name -ne 'MainBoot.cs') -or
                ($relativePath -match '(^|[\\/])Views[\\/]')
            }

    $allowed =
        [System.Collections.Generic.HashSet[string]]::new(
            [System.StringComparer]::Ordinal)

    [void]$allowed.Add('QueueViewportService')

    foreach ($file in $windowFiles) {
        $content =
            Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8

        foreach ($match in [regex]::Matches(
            $content,
            'new\s+([A-Za-z_][A-Za-z0-9_]*)Service\s*\(')) {
            $typeName =
                $match.Groups[1].Value + 'Service'

            if ($allowed.Contains($typeName)) {
                continue
            }

            Add-Failure "Window code-behind constructs service directly: $typeName in $($file.FullName)"
        }
    }
}

function Test-CodeBehindManualUiThreshold {
    $xamlFiles =
        Get-AllFiles @('*.xaml') |
            Where-Object {
                $relativePath =
                    Get-RepositoryRelativePath $_.FullName

                $_.Name -eq 'MainWindow.xaml' -or
                $relativePath -match '(^|[\\/])Views[\\/]'
            }

    foreach ($xaml in $xamlFiles) {
        $codeBehind =
            [System.IO.Path]::ChangeExtension(
                $xaml.FullName,
                '.xaml.cs')

        if (-not (Test-Path $codeBehind)) {
            continue
        }

        $names =
            [regex]::Matches(
                (Get-Content -LiteralPath $xaml.FullName -Raw -Encoding UTF8),
                'x:Name\s*=\s*"([^"]+)"') |
                ForEach-Object {
                    $_.Groups[1].Value
                } |
                Select-Object -Unique

        $lines =
            Get-Content -LiteralPath $codeBehind -Encoding UTF8

        $maxHitsInMethod = 0
        $methodStartLine = 0

        for ($i = 0; $i -lt $lines.Count; $i++) {
            if ($lines[$i] -match
                '^\s*(private|internal|protected|public)\s+(async\s+)?void\s+[A-Za-z_][A-Za-z0-9_]*\s*\(') {
                $start = $i
                $braceDepth = 0
                $opened = $false
                $j = $i

                $methodLines =
                    New-Object System.Collections.Generic.List[string]

                for (; $j -lt $lines.Count; $j++) {
                    $line = $lines[$j]
                    [void]$methodLines.Add($line)

                    $openCount =
                        ([regex]::Matches(
                            $line,
                            '\{')).Count

                    $closeCount =
                        ([regex]::Matches(
                            $line,
                            '\}')).Count

                    if ($openCount -gt 0) {
                        $opened = $true
                    }

                    $braceDepth += $openCount
                    $braceDepth -= $closeCount

                    if ($opened -and $braceDepth -le 0) {
                        break
                    }
                }

                $methodText =
                    $methodLines -join "`n"

                $methodHits = 0

                foreach ($name in $names) {
                    if ($methodText -match (
                        '\b' +
                        [regex]::Escape($name) +
                        '\.(Text|IsChecked|IsEnabled|Visibility|Value|SelectedItem|SelectedIndex|ItemsSource|ToolTip|Content|DataContext)\b')) {
                        $methodHits++
                    }
                }

                if ($methodHits -gt $maxHitsInMethod) {
                    $maxHitsInMethod = $methodHits
                    $methodStartLine = $start + 1
                }

                $i = $j
            }
        }

        if ($maxHitsInMethod -ge 10) {
            Add-Failure "Code-behind manually touches $maxHitsInMethod named UI elements in a single method in $codeBehind (starting near line $methodStartLine)"
        }
    }
}

function Test-FileLengthThresholds {
    $viewModelLimit = 1000
    $orchestratorLimit = 250
    $viewModelsPath = Join-Path $root 'ViewModels'

    if (Test-Path $viewModelsPath) {
        Get-ChildItem -Path $viewModelsPath -Filter *.cs -File |
            Where-Object {
                -not (Test-IsExcludedRepositoryPath $_.FullName)
            } |
            ForEach-Object {
                $lineCount =
                    (Get-FileLines $_.FullName).Count

                if ($_.Name -like '*ViewModel*.cs' -and
                    $lineCount -gt $viewModelLimit) {
                    Add-Failure "ViewModel exceeds limit ($viewModelLimit): $($_.FullName) => $lineCount lines"
                }
            }
    }

    $workflowPath = Join-Path $root 'Core\Workflow'

    if (Test-Path $workflowPath) {
        Get-ChildItem -Path $workflowPath -Filter *Orchestrator*.cs -File |
            Where-Object {
                -not (Test-IsExcludedRepositoryPath $_.FullName)
            } |
            ForEach-Object {
                $lineCount =
                    (Get-FileLines $_.FullName).Count

                if ($lineCount -gt $orchestratorLimit) {
                    Add-Failure "Orchestrator exceeds limit ($orchestratorLimit): $($_.FullName) => $lineCount lines"
                }
            }
    }
}

function Test-NoTemporaryRepositoryFiles {
    $blocked =
        Get-RepositoryFiles |
            Where-Object {
                $_.Name -like '*.tmp' -or
                $_.Name -like '*.bak' -or
                $_.Name -like '*.backup' -or
                $_.Name -like '*.orig' -or
                $_.Name -like '*.user' -or
                $_.Name -like 'testwrite*' -or
                $_.Name -eq 'testroot.tmp'
            }

    foreach ($file in $blocked) {
        Add-Failure "Temporary/scratch file committed: $($file.FullName)"
    }
}

function Test-NoForbiddenUserMediaArtifacts {
    $blockedExtensions =
        [System.Collections.Generic.HashSet[string]]::new(
            [System.StringComparer]::OrdinalIgnoreCase)

    foreach ($extension in @(
        '.iso',
        '.cue',
        '.gdi',
        '.chd',
        '.cso',
        '.pbp',
        '.rvz',
        '.wua',
        '.bin',
        '.img',
        '.mdf',
        '.nrg',
        '.raw',
        '.rom',
        '.sbi',
        '.lsd',
        '.dat',
        '.key',
        '.dkey',
        '.keys',
        '.sqlite',
        '.sqlite-shm',
        '.sqlite-wal')) {
        [void]$blockedExtensions.Add($extension)
    }

    Get-RepositoryFiles |
        Where-Object {
            $blockedExtensions.Contains($_.Extension)
        } |
        ForEach-Object {
            Add-Failure "Forbidden user-media or verification artifact committed: $($_.FullName)"
        }
}

function Test-NoDropShadowEffectInXaml {
    Get-AllFiles @('*.xaml') |
        ForEach-Object {
            $content =
                Get-Content -LiteralPath $_.FullName -Raw -Encoding UTF8

            if ($content -match '<\s*DropShadowEffect\b|\bDropShadowEffect\b') {
                Add-Failure "DropShadowEffect is not allowed in production XAML: $($_.FullName)"
            }
        }
}

function Test-ThemeResourceParity {
    $themeFiles = @(
        Join-Path $root 'Resources\Themes\Light.xaml'
        Join-Path $root 'Resources\Themes\Dark.xaml'
    )

    foreach ($themeFile in $themeFiles) {
        if (-not (Test-Path -LiteralPath $themeFile -PathType Leaf)) {
            Add-Failure "Theme resource file is missing: $themeFile"
        }
    }

    $existingThemeFiles =
        @(
            $themeFiles |
                Where-Object {
                    Test-Path -LiteralPath $_ -PathType Leaf
                })

    if ($existingThemeFiles.Count -ne $themeFiles.Count) {
        return
    }

    Test-KeySetParity -Files $themeFiles -Label 'Theme'
}

function Test-LocalizationResourceParity {
    $arabicStrings =
        Join-Path $root 'Resources\ArabicStrings.xaml'

    $englishStrings =
        Join-Path $root 'Resources\EnglishStrings.xaml'

    if (-not (Test-Path -LiteralPath $arabicStrings -PathType Leaf)) {
        Add-Failure "Arabic localization resource file is missing: $arabicStrings"
        return
    }

    if (-not (Test-Path -LiteralPath $englishStrings -PathType Leaf)) {
        Add-Failure "English localization resource file is missing: $englishStrings"
        return
    }

    Test-KeySetParity `
        -Files @($arabicStrings, $englishStrings) `
        -Label 'Localization'
}

function Test-NoDeadThemeTokenPalettes {
    $deadPaletteFiles = @(
        Join-Path $root 'Resources\Tokens\Light.xaml'
        Join-Path $root 'Resources\Tokens\Dark.xaml'
        Join-Path $root 'Resources\Tokens\Hakamiq.xaml'
    )

    foreach ($file in $deadPaletteFiles) {
        if (Test-Path $file) {
            Add-Failure "Dead theme token palette dictionary is not allowed: $file. Use Resources/Themes/Light.xaml and Resources/Themes/Dark.xaml as the live swappable theme palettes."
        }
    }
}

function Test-KeySetParity(
    [string[]]$Files,
    [string]$Label) {

    if ($Files.Count -lt 2) {
        return
    }

    $keySets = @{}

    foreach ($file in $Files) {
        $content =
            Get-Content -LiteralPath $file -Raw -Encoding UTF8

        $keys =
            [System.Collections.Generic.HashSet[string]]::new(
                [System.StringComparer]::OrdinalIgnoreCase)

        foreach ($match in [regex]::Matches(
            $content,
            'x:Key\s*=\s*"([^"]+)"')) {
            [void]$keys.Add($match.Groups[1].Value)
        }

        $keySets[$file] = $keys
    }

    $baselineFile = $Files[0]
    $baseline = $keySets[$baselineFile]

    foreach ($file in $Files | Select-Object -Skip 1) {
        $keys = $keySets[$file]

        foreach ($key in $baseline) {
            if (-not $keys.Contains($key)) {
                Add-Failure "$Label resource key missing from ${file}: $key"
            }
        }

        foreach ($key in $keys) {
            if (-not $baseline.Contains($key)) {
                Add-Failure "$Label resource key missing from ${baselineFile} but present in ${file}: $key"
            }
        }
    }
}

function Test-FluentTokenEnforcementInViews {
    $viewFiles =
        Get-AllFiles @('*.xaml') |
            Where-Object {
                $relativePath =
                    Get-RepositoryRelativePath $_.FullName

                $_.Name -eq 'MainWindow.xaml' -or
                $relativePath -match '(^|[\\/])Views[\\/]'
            }

    $blockedPatterns = @(
        @{
            Name = 'Hardcoded color'
            Pattern = '#[0-9A-Fa-f]{6,8}'
        },
        @{
            Name = 'Inline DropShadowEffect'
            Pattern = 'DropShadowEffect'
        },
        @{
            Name = 'Hardcoded Margin'
            Pattern = '\bMargin="[0-9]'
        },
        @{
            Name = 'Hardcoded Padding'
            Pattern = '\bPadding="[0-9]'
        },
        @{
            Name = 'Hardcoded CornerRadius'
            Pattern = '\bCornerRadius="[0-9]'
        },
        @{
            Name = 'Hardcoded FontSize'
            Pattern = '\bFontSize="[0-9]'
        }
    )

    foreach ($file in $viewFiles) {
        $content =
            Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8

        foreach ($entry in $blockedPatterns) {
            if ($content -match $entry.Pattern) {
                Add-Failure "$($entry.Name) is not allowed in view XAML: $($file.FullName)"
            }
        }
    }
}

$script:UiResourceFolderNames = @(
    'Themes',
    'Tokens',
    'Views',
    'ViewModels',
    'Style',
    'Resources'
)

function Test-IsUnderUiResourceFolder([string]$fullPath) {
    $relativePath =
        Get-RepositoryRelativePath $fullPath

    if ([string]::IsNullOrWhiteSpace($relativePath)) {
        return $false
    }

    $segments =
        $relativePath -split '[\\/]'

    return $segments.Count -gt 0 -and
        $script:UiResourceFolderNames -contains $segments[0]
}

function Test-ReleaseScriptConventions {
    $productionReleaseMatches =
        Get-RepositoryFiles |
            Where-Object {
                $_.Name -like '*ProductionRelease*'
            }

    foreach ($match in $productionReleaseMatches) {
        Add-Failure "Legacy production release script is not allowed: $($match.FullName)"
    }

    $toolsPublishScript =
        Join-Path $root 'Tools\publish-release.ps1'

    if (Test-Path -LiteralPath $toolsPublishScript -PathType Leaf) {
        Add-Failure "publish-release.ps1 must live under scripts, not Tools: $toolsPublishScript"
    }

    $projectFile =
        Join-Path $root 'HakamiqChdTool.App.csproj'

    if (Test-Path -LiteralPath $projectFile -PathType Leaf) {
        $projectText =
            Get-Content -LiteralPath $projectFile -Raw -Encoding UTF8

        if ($projectText -match 'Content\s+Include="Tools\\7zip\\\*\*\\\*"') {
            Add-Failure "7-Zip publish content must be an explicit allowlist, not Tools\7zip\**\*."
        }

        if ($projectText -match 'EmbeddedResource\s+Include="Tools\\chdman\.exe"') {
            Add-Failure "chdman.exe must not be embedded as a runtime resource in the project file."
        }

        if ($projectText -notmatch 'Content\s+Include="Tools\\chdman\.exe"') {
            Add-Failure "chdman.exe must be shipped as visible Tools\chdman.exe content."
        }

        if ($projectText -notmatch '(?s)Content\s+Include="Tools\\chdman\.exe".*?CopyToOutputDirectory>PreserveNewest' -or
            $projectText -notmatch '(?s)Content\s+Include="Tools\\chdman\.exe".*?CopyToPublishDirectory>PreserveNewest') {
            Add-Failure "chdman.exe content must copy to both build output and publish output."
        }
    }

    $releaseManifestScript =
        Join-Path $root 'scripts\GenManifest.ps1'

    if (-not (Test-Path -LiteralPath $releaseManifestScript -PathType Leaf)) {
        Add-Failure "GenManifest.ps1 is required for end-user release hardening."
    }

    $endUserGate =
        Join-Path $root 'scripts\VerifyRelease.ps1'

    if (-not (Test-Path -LiteralPath $endUserGate -PathType Leaf)) {
        Add-Failure "VerifyRelease.ps1 is required for end-user release hardening."
    }
    else {
        $gateText =
            Get-Content -LiteralPath $endUserGate -Raw -Encoding UTF8

        if ($gateText -notmatch '"Tools\\chdman\.exe"') {
            Add-Failure "End-user release gate must require visible Tools\chdman.exe."
        }

        if ($gateText -notmatch 'Assert-BundledChdmanContract') {
            Add-Failure "End-user release gate must validate the bundled chdman path and SHA-256 digest."
        }

        if ($gateText -notmatch 'Assert-ReleaseManifest') {
            Add-Failure "End-user release gate must validate release-manifest.json for final package integrity."
        }

        foreach ($required in @(
            'SignatureStatus\]::Valid',
            'SignerCertificate',
            'TimeStamperCertificate',
            'RSACertificateExtensions\]::GetRSAPublicKey',
            'ExpectedSignerThumbprint',
            'Assert-AuthenticodeReport')) {

            if ($gateText -notmatch $required) {
                Add-Failure "VerifyRelease.ps1 is missing an Authenticode verification control: $required"
            }
        }
    }

    $signingScript =
        Join-Path $root 'scripts\SignRelease.ps1'

    if (-not (Test-Path -LiteralPath $signingScript -PathType Leaf)) {
        Add-Failure "SignRelease.ps1 is required for owned Hakamiq release binaries."
    }
    else {
        $signingText =
            Get-Content -LiteralPath $signingScript -Raw -Encoding UTF8

        foreach ($required in @(
            'RSACertificateExtensions\]::GetRSAPublicKey',
            '"/fd", "SHA256"',
            '"/tr", \$TimestampUrl',
            '"/td", "SHA256"',
            'HakamiqChdTool\.exe',
            'HakamiqChdTool\.dll')) {

            if ($signingText -notmatch $required) {
                Add-Failure "SignRelease.ps1 is missing a required RSA/SHA256/RFC3161 signing control: $required"
            }
        }

        foreach ($forbiddenTarget in @(
            'Tools\\chdman\.exe',
            'Tools\\7zip\\7z\.exe',
            'Tools\\7zip\\7z\.dll',
            'Tools\\hakamiq-cso')) {

            if ($signingText -match $forbiddenTarget) {
                Add-Failure "SignRelease.ps1 must not sign bundled third-party or independently released tools: $forbiddenTarget"
            }
        }
    }

    $currentPublishScript =
        Join-Path $root 'scripts\PublishRel.ps1'

    if (-not (Test-Path -LiteralPath $currentPublishScript -PathType Leaf)) {
        Add-Failure "PublishRel.ps1 is required as the canonical end-user release script."
    }
    else {
        $publishText =
            Get-Content -LiteralPath $currentPublishScript -Raw -Encoding UTF8

        if ($publishText -notmatch 'GenManifest\.ps1') {
            Add-Failure "PublishRel.ps1 must generate release-manifest.json before the end-user release gate."
        }

        if ($publishText -notmatch 'VerifyRelease\.ps1') {
            Add-Failure "PublishRel.ps1 must run VerifyRelease.ps1 after publish."
        }

        if ($publishText -match '\$LASTEXITCODE:') {
            Add-Failure "PublishRel.ps1 must use `${LASTEXITCODE}` before ':' inside interpolated strings."
        }

        if ($publishText -notmatch '"Tools\\chdman\.exe"') {
            Add-Failure "PublishRel.ps1 must require the source Tools\chdman.exe used in end-user Release output."
        }

        foreach ($required in @(
            'ValidateSet\("runtime-required",\s*"self-contained"\)',
            '\$DeploymentMode\s*=\s*"runtime-required"',
            '"--self-contained",\s*\r?\n\s*\$SelfContainedValue',
            '"-p:PublishSingleFile=false"',
            '"-p:PublishTrimmed=false"',
            '"-p:PublishReadyToRun=false"')) {

            if ($publishText -notmatch $required) {
                Add-Failure "PublishRel.ps1 is missing a dual-package policy control: $required"
            }
        }
    }

    $legacyPublishScript =
        Join-Path $root 'scripts\publish-release.ps1'

    if (Test-Path -LiteralPath $legacyPublishScript -PathType Leaf) {
        Add-Failure "Legacy scripts\publish-release.ps1 is not allowed. Use scripts\PublishRel.ps1."
    }

    $packageScript =
        Join-Path $root 'scripts\PackRel.ps1'

    if (-not (Test-Path -LiteralPath $packageScript -PathType Leaf)) {
        Add-Failure "PackRel.ps1 is required so uploaded release ZIP files are generated and verified before upload."
    }
    else {
        $packageText =
            Get-Content -LiteralPath $packageScript -Raw -Encoding UTF8

        foreach ($required in @(
            'ZipArchive',
            'Expand-Archive',
            'VerifyRelease.ps1',
            'Get-FileHash',
            '.sha256',
            'Assert-Sha256FileMatchesZip',
            'Assert-PackageDirectoryClean')) {

            if ($packageText -notmatch [regex]::Escape($required)) {
                Add-Failure "PackRel.ps1 must keep required package verification marker: $required"
            }
        }
    }
}

function Test-ValidationPipelineWiring {
    $solutionFile =
        Join-Path $root 'HakamiqChdTool.App.sln'

    if (-not (Test-Path -LiteralPath $solutionFile -PathType Leaf)) {
        Add-Failure 'Solution file is required so app and validation projects share one build entrypoint.'
    }
    else {
        $solutionText =
            Get-Content -LiteralPath $solutionFile -Raw -Encoding UTF8

        if ($solutionText -notmatch
            'HakamiqChdTool\.App\.Tests\\HakamiqChdTool\.App\.Tests\.csproj') {
            Add-Failure 'Solution file must include HakamiqChdTool.App.Tests so validation code stays wired into normal builds.'
        }
    }

    $testProject =
        Join-Path $root 'HakamiqChdTool.App.Tests\HakamiqChdTool.App.Tests.csproj'

    if (-not (Test-Path -LiteralPath $testProject -PathType Leaf)) {
        Add-Failure 'HakamiqChdTool.App.Tests project is required for P0 workflow validation.'
    }

    $testProgram =
        Join-Path $root 'HakamiqChdTool.App.Tests\Program.cs'

    if (-not (Test-Path -LiteralPath $testProgram -PathType Leaf)) {
        Add-Failure 'HakamiqChdTool.App.Tests\Program.cs is required for P0 workflow validation.'
    }
    else {
        $testText =
            Get-Content -LiteralPath $testProgram -Raw -Encoding UTF8

        foreach ($required in @(
            'Media input classifier covers P0 descriptors',
            'Media input pipeline makes P0 decisions',
            'TestWorkflowPlannerCueCreatesCd',
            'TestWorkflowPlannerCsoCreatesDvd',
            'TestPendingOutputPathIsolatedUnderWorkspaceRoot',
            'TryNormalizeCuePrimaryBinReference')) {

            if ($testText -notmatch [regex]::Escape($required)) {
                Add-Failure "Validation test project is missing required P0/workflow coverage marker: $required"
            }
        }
    }

    $mediaInputPipeline =
        Join-Path $root 'Core\Input\MediaPipe.cs'

    if (-not (Test-Path -LiteralPath $mediaInputPipeline -PathType Leaf)) {
        Add-Failure 'MediaInputPipeline is required for the unified P0 intake decision layer.'
    }
    else {
        $pipelineText =
            Get-Content -LiteralPath $mediaInputPipeline -Raw -Encoding UTF8

        foreach ($required in @(
            'DecideAsync',
            'MediaInputPipelineDecision',
            'RequiresStandaloneBinPolicy',
            'DetectedOnly',
            'AcceptArchiveContainer')) {

            if ($pipelineText -notmatch [regex]::Escape($required)) {
                Add-Failure "MediaInputPipeline missing required P0 decision marker: $required"
            }
        }
    }

    $mediaInputPipelineDecision =
        Join-Path $root 'Core\Input\MediaPipeDecision.cs'

    if (-not (Test-Path -LiteralPath $mediaInputPipelineDecision -PathType Leaf)) {
        Add-Failure 'MediaPipeDecision.cs is required so P0 intake exposes a first-class decision.'
    }

    $mediaInputRoles =
        Join-Path $root 'Core\Input\MediaInputRoles.cs'

    if (-not (Test-Path -LiteralPath $mediaInputRoles -PathType Leaf)) {
        Add-Failure 'MediaInputRoles.cs is required so queue role mapping has one source of truth.'
    }
    else {
        $rolesText =
            Get-Content -LiteralPath $mediaInputRoles -Raw -Encoding UTF8

        foreach ($required in @(
            'ResolveQueueRole',
            'ResolveExtensionRole',
            'QueueInputRole.ArchiveContainer',
            'QueueInputRole.BinCueRescueCandidate')) {

            if ($rolesText -notmatch [regex]::Escape($required)) {
                Add-Failure "MediaInputRoles missing required mapping marker: $required"
            }
        }
    }

    $queueInputClassifier =
        Join-Path $root 'Core\Input\QueueInClass.cs'

    if (Test-Path -LiteralPath $queueInputClassifier -PathType Leaf) {
        $queueClassifierText =
            Get-Content -LiteralPath $queueInputClassifier -Raw -Encoding UTF8

        if ($queueClassifierText -notmatch 'MediaInputPipeline\.Decide') {
            Add-Failure 'QueueInputClassifier must derive file decisions from MediaInputPipeline.Decide to avoid P0 mapping drift.'
        }

        if ($queueClassifierText -match 'ResolveLegacyRole') {
            Add-Failure 'QueueInputClassifier must not keep a duplicate ResolveLegacyRole mapping.'
        }

        if ($queueClassifierText -notmatch 'MediaInputRoles\.ResolveExtensionRole') {
            Add-Failure 'QueueInputClassifier.IsSupportedExtension must use MediaInputRoles.ResolveExtensionRole.'
        }
    }

    $localGate =
        Join-Path $root 'scripts\Verify-Local.ps1'

    if (-not (Test-Path -LiteralPath $localGate -PathType Leaf)) {
        Add-Failure 'Verify-Local.ps1 is required as the canonical local verification gate.'
    }
    else {
        $localGateText =
            Get-Content -LiteralPath $localGate -Raw -Encoding UTF8

        foreach ($required in @(
            'VerifyRepo.ps1',
            'PkgCleanGate.ps1',
            'Ps2AdvTests.ps1',
            'RelOutGate.ps1',
            'PackRel.ps1',
            '-SkipAppBuild')) {

            if ($localGateText -notmatch [regex]::Escape($required)) {
                Add-Failure "Verify-Local.ps1 must keep required validation step wired: $required"
            }
        }
    }

    $ciWorkflow =
        Join-Path $root '.github\workflows\ci.yml'

    if (-not (Test-Path -LiteralPath $ciWorkflow -PathType Leaf)) {
        Add-Failure 'CI workflow is required for build and release validation.'
    }
    else {
        $ciText =
            Get-Content -LiteralPath $ciWorkflow -Raw -Encoding UTF8

        foreach ($required in @(
            'VerifyRepo.ps1',
            'PkgCleanGate.ps1',
            'Ps2AdvTests.ps1',
            '-SkipAppBuild',
            'HakamiqChdTool.App.sln',
            'RelOutGate.ps1',
            'PackRel.ps1',
            'Release/packages/')) {

            if ($ciText -notmatch [regex]::Escape($required)) {
                Add-Failure "CI workflow must keep required validation step wired: $required"
            }
        }
    }
}

function Test-RefactorCompositionCompletion {
    $queueWorkspace =
        Join-Path $root 'Views\Main\QueueView.xaml'

    if (Test-Path -LiteralPath $queueWorkspace -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $queueWorkspace -Raw -Encoding UTF8

        foreach ($viewName in @(
            'QueueToolbarView',
            'QueueEmptyStateView',
            'QueueListView')) {

            if ($content -notmatch (
                'main:' +
                [regex]::Escape($viewName) +
                '\b')) {
                Add-Failure "QueueView.xaml does not compose required subview: $viewName"
            }
        }
    }

    $queueItemTemplate =
        Join-Path $root 'Resources\Style\Queue\QItemTpl.xaml'

    if (Test-Path -LiteralPath $queueItemTemplate -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $queueItemTemplate -Raw -Encoding UTF8

        foreach ($templateKey in @(
            'QueueItemHeaderFieldsTemplate',
            'QueueItemStatusFieldsTemplate',
            'QueueItemProgressFieldsTemplate',
            'QueueItemActionsFieldsTemplate',
            'QueueItemRedumpFieldsTemplate')) {

            if ($content -notmatch [regex]::Escape($templateKey)) {
                Add-Failure "QItemTpl.xaml does not compose required subtemplate: $templateKey"
            }
        }
    }

    foreach ($subTemplate in @(
        'Resources\Style\Queue\QIHeaderTpl.xaml',
        'Resources\Style\Queue\QIStatusTpl.xaml',
        'Resources\Style\Queue\QIProgTpl.xaml',
        'Resources\Style\Queue\QIActionsTpl.xaml',
        'Resources\Style\Queue\QIRedTpl.xaml')) {

        $templatePath =
            Join-Path $root $subTemplate

        if (Test-Path -LiteralPath $templatePath -PathType Leaf) {
            $templateContent =
                Get-Content -LiteralPath $templatePath -Raw -Encoding UTF8

            if ($templateContent -notmatch 'QItemBase\.xaml') {
                Add-Failure "$subTemplate must merge QItemBase.xaml so subtemplate StaticResource lookups are self-contained."
            }

            if ($templateContent -notmatch 'QWShared\.xaml') {
                Add-Failure "$subTemplate must merge QWShared.xaml so subtemplate StaticResource lookups are self-contained."
            }
        }
    }
}

function Test-NoPartialRefactorSlicing {
    $blockedPatterns = @(
        'partial\s+class\s+QueueManager',
        'partial\s+class\s+ChdConversionService',
        'static\s+partial\s+class\s+WorkflowPathUtilities',
        'partial\s+class\s+WorkflowPathUtilities'
    )

    Get-AllFiles @('*.cs') |
        ForEach-Object {
            $content =
                Get-Content -LiteralPath $_.FullName -Raw -Encoding UTF8

            foreach ($pattern in $blockedPatterns) {
                if ($content -match $pattern) {
                    Add-Failure "Partial-slicing refactor pattern is not allowed in $($_.FullName): $pattern"
                }
            }
        }
}

function Test-OptionsCoordinatorPlacement {
    $applicationLayerCoordinator =
        Join-Path $root 'Application\Options\HqOptionsShell.cs'

    if (Test-Path -LiteralPath $applicationLayerCoordinator -PathType Leaf) {
        Add-Failure "HqOptionsShell is WPF-heavy and must not live under Application: $applicationLayerCoordinator"
    }

    Get-AllFiles @('*.cs') |
        ForEach-Object {
            $content =
                Get-Content -LiteralPath $_.FullName -Raw -Encoding UTF8

            if ($content -match 'ApplicationLayer\.Options') {
                Add-Failure "Stale Options ApplicationLayer namespace reference: $($_.FullName)"
            }
        }
}

function Test-NoWpfShellUnderServices {
    $servicesWpfShell =
        Join-Path $root 'Services\WpfShell'

    if (Test-Path -LiteralPath $servicesWpfShell) {
        Add-Failure "WPF shell files must live under Ui\Shell, not Services\WpfShell."
    }

    Get-AllFiles @('*.cs') |
        Where-Object {
            $_.FullName -like (Join-Path $root 'Services\*')
        } |
        ForEach-Object {
            $content =
                Get-Content -LiteralPath $_.FullName -Raw -Encoding UTF8

            if ($content -match 'HakamiqChdTool\.App\.Views' -or
                $content -match 'HakamiqChdTool\.App\.ViewModels') {
                Add-Failure "Services layer must not reference Views/ViewModels directly: $($_.FullName)"
            }
        }

    Get-AllFiles @('*.cs') |
        ForEach-Object {
            $content =
                Get-Content -LiteralPath $_.FullName -Raw -Encoding UTF8

            if ($content -match 'HakamiqChdTool\.App\.Services\.WpfShell') {
                Add-Failure "Stale Services.WpfShell namespace reference: $($_.FullName)"
            }
        }
}

function Test-LayerDependencyDirection {
    $rules = @(
        @{
            RelativeRoot = 'Models'
            Pattern = 'HakamiqChdTool\.App\.(Views|ViewModels|Ui|Services|QueueRun|Startup)(\.|;)'
            Message = 'Models must remain independent of UI, application workflow, and infrastructure layers'
        },
        @{
            RelativeRoot = 'Core'
            Pattern = 'HakamiqChdTool\.App\.(Views|ViewModels|Ui|QueueRun|Startup)(\.|;)'
            Message = 'Core must not depend on UI or application shell layers'
        },
        @{
            RelativeRoot = 'Services'
            Pattern = 'HakamiqChdTool\.App\.(Views|ViewModels|Ui|QueueRun|Startup)(\.|;)'
            Message = 'Services must not depend on UI or application shell layers'
        },
        @{
            RelativeRoot = 'ViewModels'
            Pattern = 'HakamiqChdTool\.App\.Views(\.|;)'
            Message = 'ViewModels must not depend directly on Views'
        }
    )

    foreach ($rule in $rules) {
        $layerRoot =
            Join-Path $root $rule.RelativeRoot

        if (-not (Test-Path -LiteralPath $layerRoot -PathType Container)) {
            continue
        }

        Get-ChildItem -LiteralPath $layerRoot -Recurse -File -Filter '*.cs' |
            Select-String -Pattern $rule.Pattern |
            ForEach-Object {
                $relativePath =
                    $_.Path.Substring($root.Length).TrimStart('\')

                Add-Failure "$($rule.Message): ${relativePath}:$($_.LineNumber)"
            }
    }
}

function Test-PathSafetyDuplicationBudget {
    $helperPattern =
        '^\s*(private|internal|public)\s+static\s+bool\s+(HasReparsePointInExistingPath|HasReparsePointInExistingPathFromVolumeRoot|IsSamePathOrChild)\s*\('

    $definitions = @()

    foreach ($relativeRoot in @('Core', 'Services')) {
        $layerRoot =
            Join-Path $root $relativeRoot

        if (Test-Path -LiteralPath $layerRoot -PathType Container) {
            $definitions += @(
                Get-ChildItem -LiteralPath $layerRoot -Recurse -File -Filter '*.cs' |
                    Select-String -Pattern $helperPattern
            )
        }
    }

    if ($definitions.Count -gt 80) {
        Add-Failure "Duplicated path/reparse safety helper count grew beyond the reviewed maintenance budget: $($definitions.Count). Consolidate behind Services\Safety\SafePath.cs instead of adding another local copy."
    }
}

function Test-BundledRuntimeToolIntegrityPolicy {
    $runtimeToolService =
        Join-Path $root 'Services\RunToolSvc.cs'

    if (-not (Test-Path -LiteralPath $runtimeToolService -PathType Leaf)) {
        Add-Failure 'RunToolSvc.cs is required for the bundled runtime-tool security boundary.'
        return
    }

    $content =
        Get-Content -LiteralPath $runtimeToolService -Raw -Encoding UTF8

    foreach ($required in @(
        'SHA256\.HashData',
        'CryptographicOperations\.FixedTimeEquals',
        'BundledChdmanSha256Hex',
        'ValidateBundledChdman\(_chdmanPath\)')) {

        if ($content -notmatch $required) {
            Add-Failure "RuntimeToolService must verify bundled chdman integrity with pinned SHA-256 before use: $required"
        }
    }

    foreach ($forbidden in @(
        'GetManifestResourceStream',
        'ExtractEmbeddedTool',
        'ShouldExtractEmbeddedChdman',
        'owner\.pid',
        'FileAttributes\.Hidden',
        'FileAttributes\.Temporary')) {

        if ($content -match $forbidden) {
            Add-Failure "RuntimeToolService must not extract or hide chdman at runtime: $forbidden"
        }
    }
}

function Test-ProductionUpdateTrustPolicy {
    $updateService =
        Join-Path $root 'Ui\Shell\UpdateService.cs'

    if (-not (Test-Path -LiteralPath $updateService -PathType Leaf)) {
        Add-Failure 'UpdateService.cs is required for the production update trust boundary.'
        return
    }

    $content =
        Get-Content -LiteralPath $updateService -Raw -Encoding UTF8

    if ($content -notmatch 'OfficialGitHubRepositoryUrl\s*=\s*"https://github\.com/HAKAMIQ/HakamiqChdTool\.App"') {
        Add-Failure 'Release updater must pin the official HAKAMIQ/HakamiqChdTool.App GitHub repository.'
    }

    if ($content -notmatch 'new UpdateManager\(new GithubSource\(OfficialGitHubRepositoryUrl, string\.Empty, false\)\)') {
        Add-Failure 'Release updater must construct Velopack GithubSource only from the pinned official repository.'
    }

    $releaseView = [System.Text.RegularExpressions.Regex]::Replace(
        $content,
        '(?ms)^[ \t]*#if DEBUG[ \t]*\r?\n.*?^[ \t]*#endif[ \t]*\r?$',
        '')

    foreach ($forbidden in @(
        'ConfiguredUpdateSource',
        'HAKAMIQ_UPDATE_FEED',
        'HAKAMIQ_GITHUB_REPO',
        'Environment\.GetEnvironmentVariable',
        'TryNormalizeUpdateSource',
        'TryNormalizeLocalFeedDirectory',
        'TryBuildGitHubSource')) {

        if ($releaseView -match $forbidden) {
            Add-Failure "Release updater contains a development-only mutable source path: $forbidden"
        }
    }
}

function Test-ReleaseTrustGates {
    $publishScript = Join-Path $root 'scripts\PublishRel.ps1'
    $localVerificationScript = Join-Path $root 'scripts\Verify-Local.ps1'
    $advisoryTestsScript = Join-Path $root 'scripts\Ps2AdvTests.ps1'
    $releaseVerificationScript = Join-Path $root 'scripts\VerifyRelease.ps1'
    $defenderScript = Join-Path $root 'scripts\ScanReleaseDefender.ps1'
    $workflow = Join-Path $root '.github\workflows\secure-release.yml'

    foreach ($scriptPath in @($publishScript, $localVerificationScript)) {
        if (-not (Test-Path -LiteralPath $scriptPath -PathType Leaf)) {
            Add-Failure "Locked restore gate script is missing: $scriptPath"
            continue
        }

        $scriptText = Get-Content -LiteralPath $scriptPath -Raw -Encoding UTF8
        if ($scriptText -notmatch "--locked-mode") {
            Add-Failure "Every release/local restore path must use --locked-mode: $scriptPath"
        }
    }

    if (-not (Test-Path -LiteralPath $advisoryTestsScript -PathType Leaf)) {
        Add-Failure 'Ps2AdvTests.ps1 is required for locked advisory-test execution.'
    }
    else {
        $advisoryText = Get-Content -LiteralPath $advisoryTestsScript -Raw -Encoding UTF8
        foreach ($required in @('--locked-mode', '--no-restore')) {
            if ($advisoryText -notmatch $required) {
                Add-Failure "Ps2AdvTests.ps1 is missing dependency-integrity control: $required"
            }
        }
    }

    if (-not (Test-Path -LiteralPath $releaseVerificationScript -PathType Leaf)) {
        Add-Failure 'VerifyRelease.ps1 is required for release package integrity.'
    }
    else {
        $releaseText = Get-Content -LiteralPath $releaseVerificationScript -Raw -Encoding UTF8
        foreach ($required in @(
            'Assert-BundledToolHashes',
            'Assert-OnlyDeclaredRuntimeBinaries',
            'owner\.pid',
            '"\.runtime"',
            '"\.bak"')) {

            if ($releaseText -notmatch $required) {
                Add-Failure "VerifyRelease.ps1 is missing a package integrity control: $required"
            }
        }
    }

    if (-not (Test-Path -LiteralPath $defenderScript -PathType Leaf)) {
        Add-Failure 'ScanReleaseDefender.ps1 is required for final release malware scanning.'
    }
    else {
        $defenderText = Get-Content -LiteralPath $defenderScript -Raw -Encoding UTF8
        foreach ($required in @(
            'Get-MpComputerStatus',
            'AMServiceEnabled',
            'AntivirusEnabled',
            'RealTimeProtectionEnabled',
            "'-ScanType'",
            "'3'",
            "'-File'",
            "'-DisableRemediation'",
            '\$scanExitCode -ne 0')) {

            if ($defenderText -notmatch $required) {
                Add-Failure "ScanReleaseDefender.ps1 is missing a fail-closed Defender control: $required"
            }
        }

        if ($defenderText -match 'Set-MpPreference|Add-MpPreference|ExclusionPath|ExclusionProcess|DisableRealtimeMonitoring') {
            Add-Failure 'ScanReleaseDefender.ps1 must not change Defender preferences, exclusions, or real-time protection.'
        }
    }

    if (-not (Test-Path -LiteralPath $workflow -PathType Leaf)) {
        Add-Failure 'secure-release.yml is required for the signed release trust pipeline.'
        return
    }

    $workflowText = Get-Content -LiteralPath $workflow -Raw -Encoding UTF8
    if ($workflowText -notmatch 'runs-on:\s*windows-2022') {
        Add-Failure 'Secure release workflow must run the Defender gate on Windows.'
    }

    foreach ($required in @(
        'REQUESTED_REF:\s*\$\{\{ inputs\.ref \}\}',
        '\$allowedRefs\s*=\s*@\(\$tag,\s*"refs/tags/\$tag"\)',
        '\$allowedRefs\s*-notcontains\s*\$env:REQUESTED_REF',
        'git rev-parse "\$tag\^\{commit\}"',
        'GenerateSbom\.ps1',
        'git diff --exit-code -- \.\\docs\\sbom\.cdx\.json',
        'authenticode_policy:',
        'options:\s*\r?\n\s*- required\s*\r?\n\s*- not-used\s*\r?\n\s*default: required',
        'AUTHENTICODE_POLICY:\s*\$\{\{ inputs\.authenticode_policy \}\}',
        '\$env:AUTHENTICODE_POLICY -eq ''required''',
        '\$arguments \+= ''-RequireAuthenticode''',
        'Get-WindowsFeature -Name Windows-Defender',
        'Get-Service -Name WinDefend',
        'Set-MpPreference\s*`\s*\r?\n\s*-DisableRealtimeMonitoring \$false\s*`\s*\r?\n\s*-DisableArchiveScanning \$false',
        '\$status\.AMServiceEnabled -eq \$true',
        '\$status\.AntivirusEnabled -eq \$true',
        '\$status\.RealTimeProtectionEnabled -eq \$true',
        '\$preferences\.DisableRealtimeMonitoring -eq \$false',
        '\$preferences\.DisableArchiveScanning -eq \$false',
        '-DeploymentMode runtime-required',
        '-DeploymentMode self-contained',
        'HakamiqChdTool-v\$\{env:RELEASE_VERSION\}-win-x64-runtime-required\.zip',
        'HakamiqChdTool-v\$\{env:RELEASE_VERSION\}-win-x64-self-contained\.zip',
        'PreserveExistingPackages',
        'scripts\\FetchIgir\.ps1',
        'scripts\\FetchIgirSource\.ps1')) {

        if ($workflowText -notmatch $required) {
            Add-Failure "Secure release workflow is missing a ref/SBOM integrity control: $required"
        }
    }

    if ([regex]::Matches($workflowText, "if: inputs\.authenticode_policy == 'required'").Count -lt 3) {
        Add-Failure 'Secure release workflow must condition signing-secret materialization and Authenticode signing on the explicit required policy.'
    }

    if ($workflowText -match 'signed-candidate') {
        Add-Failure 'Secure release workflow must not label an unsigned-capable artifact or directory as signed-candidate.'
    }

    if ([regex]::Matches($workflowText, 'GetReleaseNotes\.ps1 -Version \$env:RELEASE_VERSION').Count -lt 2) {
        Add-Failure 'Secure release workflow must validate and publish the changelog section for the release version.'
    }

    $releaseCreate = [regex]::Match($workflowText, '(?s)gh release create .*?--notes-file')
    if (-not $releaseCreate.Success) {
        Add-Failure 'Secure release workflow must publish the release with gh release create.'
    }
    elseif ($releaseCreate.Value -match '\.sha256') {
        Add-Failure 'Secure release workflow must not upload .sha256 files to the release; GitHub shows each asset SHA-256.'
    }
    elseif ($releaseCreate.Value -notmatch '\$igirSourcePackage#') {
        Add-Failure 'Secure release workflow must upload the igir Corresponding Source next to the ZIPs (GPL-3.0).'
    }

    foreach ($fixedSection in @('## Highlights', '## Download options', '## Verification', '## Changes')) {
        if ($workflowText -match [regex]::Escape($fixedSection)) {
            Add-Failure "Secure release workflow must keep release notes short; remove the fixed '$fixedSection' section."
        }
    }

    $orderedSteps = @(
        'Checkout requested source',
        'Validate release inputs and tag binding',
        'Enable Microsoft Defender release protection',
        'Setup .NET',
        'Require signing secrets',
        'Set deterministic source epoch',
        'Fetch pinned igir',
        'Restore locked dependencies',
        'Verify SBOM matches locked release inputs',
        'Build and test',
        'Verify same-runner reproducibility for both packages',
        'Publish deterministic candidates',
        'Materialize signing certificate',
        'Authenticode sign and RFC 3161 timestamp',
        'Verify release policy for both candidates',
        'Microsoft Defender scan candidate directories',
        'Create deterministic packages',
        'Microsoft Defender scan final ZIPs',
        'Attest runtime-required build provenance',
        'Attest self-contained build provenance',
        'Verify generated attestation',
        'Upload release candidate',
        'Publish GitHub Release'
    )

    $previousIndex = -1
    foreach ($stepName in $orderedSteps) {
        $currentIndex = $workflowText.IndexOf("- name: $stepName", [System.StringComparison]::Ordinal)
        if ($currentIndex -lt 0) {
            Add-Failure "Secure release workflow step is missing: $stepName"
            continue
        }

        if ($currentIndex -le $previousIndex) {
            Add-Failure "Secure release workflow step is out of trust-gate order: $stepName"
        }

        $previousIndex = $currentIndex
    }
}

function Test-ReleaseNotesSource {
    $notesScript = Join-Path $root 'scripts\GetReleaseNotes.ps1'
    if (-not (Test-Path -LiteralPath $notesScript -PathType Leaf)) {
        Add-Failure 'GetReleaseNotes.ps1 is required to publish the changelog section as release notes.'
        return
    }

    [xml] $project = Get-Content -LiteralPath (Join-Path $root 'HakamiqChdTool.App.csproj') -Raw -Encoding UTF8
    $projectVersion = $project.SelectSingleNode('/Project/PropertyGroup/Version').InnerText.Trim()

    try {
        $notes = & $notesScript -Version $projectVersion
        if ($notes -match '(?m)^#{1,3} ') {
            Add-Failure "Release notes for v$projectVersion include another changelog section or subsection."
        }
    }
    catch {
        Add-Failure "Changelog has no usable release notes for project version v${projectVersion}: $($_.Exception.Message)"
    }

    $fixtureRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('HakamiqReleaseNotes-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $fixtureRoot | Out-Null
    try {
        $fixture = Join-Path $fixtureRoot 'CHANGELOG.md'
        Set-Content -LiteralPath $fixture -Encoding UTF8 -Value @(
            '# Changelog', '', '## v9.0.1 - 2000-01-02', '', 'Intro.', '',
            '### Release notes', '', '- Current change.', '',
            '### Details', '', '- Detailed record.', '',
            '## v9.0.0 - 2000-01-01', '', '### Release notes', '', '- Previous change.', '',
            '## v8.5.0', '', '- Change without release notes.', '',
            '## v8.0.0', '', '### Release notes', '', '### Details', '', '- Detail only.', '')

        $current = & $notesScript -Version '9.0.1' -ChangelogPath $fixture
        if ($current -ne '- Current change.') {
            Add-Failure "GetReleaseNotes.ps1 must return only the release notes of the requested section. Actual: $current"
        }

        $cases = @(
            @{ Name = 'missing section'; Version = '9.9.9'; Lines = $null },
            @{ Name = 'section without release notes'; Version = '8.5.0'; Lines = $null },
            @{ Name = 'empty release notes'; Version = '8.0.0'; Lines = $null },
            @{ Name = 'duplicated section'; Version = '9.0.1'; Lines = @('## v9.0.1', '### Release notes', '- A.', '## v9.0.1', '### Release notes', '- B.') },
            @{ Name = 'duplicated release notes'; Version = '9.0.1'; Lines = @('## v9.0.1', '### Release notes', '- A.', '### Release notes', '- B.') })

        foreach ($case in $cases) {
            $path = $fixture
            if ($null -ne $case.Lines) {
                $path = Join-Path $fixtureRoot 'duplicate.md'
                Set-Content -LiteralPath $path -Encoding UTF8 -Value $case.Lines
            }

            $rejected = $false
            try {
                $null = & $notesScript -Version $case.Version -ChangelogPath $path
            }
            catch {
                $rejected = $true
            }

            if (-not $rejected) {
                Add-Failure "GetReleaseNotes.ps1 must fail on a $($case.Name)."
            }
        }
    }
    finally {
        Remove-Item -LiteralPath $fixtureRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function Test-BundledToolIntegrityManifest {
    $expectedDigests = @{
        'Tools\chdman.exe' =
            '8A74468E3B0879698835B57C3B58E88E5A51E4DE73BEE6EF755C28530B5B040F'

        'Tools\7zip\7z.exe' =
            'DC0493429FE28136FCB177A0E77C9875CBB3B0BFF5F2F8EEBA4DF302E98CEF76'

        'Tools\7zip\7z.dll' =
            '500DB9EB17F3C21B729BA41DD02ECFE1823DA05028C7E4BA129084CC74CC364E'

        'Tools\hakamiq-cso\win-x64\csokit.exe' =
            'AE8404614FC44B4917F0662FB7FABEC603351086F4BB2FF89FD4B53E589A0F36'

        'Tools\hakamiq-cso\win-x64\CsoKit.Native.dll' =
            'F37AED7918AA1CFFE68BEDF04128292EFF6607F0E4E0386801C700707F2F388E'

        'Tools\xdvdfs\win-x64\xdvdfs.exe' =
            'DF5F19954EF706C130C256546BF67CF7725611BDB30D1815577187007A6F907A'

        'Tools\iso2god\win-x64\iso2god.exe' =
            '1459FCF8FF5A89E039B02C68C06B006B7A036F3B1CA237C2D7E03D61BD211D47'

        'Tools\zarchive\win-x64\zarchive.exe' =
            'F9BBA11DF7EE120186E013214C14C210690F72AB2940ECC158FC40BF36E78B6C'
    }

    # The shipped notices must name the chdman that is really bundled.
    foreach ($notice in @('docs\legal\3P_NOTICE.txt', 'docs\legal\CHDMAN_NOTICE.md')) {
        $noticeText = Get-Content -LiteralPath (Join-Path $root $notice) -Raw -Encoding UTF8
        if ($noticeText -notmatch $expectedDigests['Tools\chdman.exe']) {
            Add-Failure "Legal notice does not name the bundled chdman digest: $notice"
        }
    }

    foreach ($relativePath in $expectedDigests.Keys) {
        $toolPath =
            Join-Path $root $relativePath

        if (-not (Test-Path -LiteralPath $toolPath -PathType Leaf)) {
            Add-Failure "Pinned bundled tool is missing: $relativePath"
            continue
        }

        $actualDigest =
            (Get-FileHash -LiteralPath $toolPath -Algorithm SHA256).Hash

        if (-not [string]::Equals(
            $actualDigest,
            $expectedDigests[$relativePath],
            [StringComparison]::OrdinalIgnoreCase)) {

            Add-Failure "Bundled tool SHA-256 does not match the reviewed manifest: $relativePath"
        }
    }

    $sevenZipService =
        Join-Path $root 'Services\SevenZipSvc.cs'

    if (Test-Path -LiteralPath $sevenZipService -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $sevenZipService -Raw -Encoding UTF8

        foreach ($required in @(
            'BundledSevenZipExeSha256',
            'BundledSevenZipDllSha256',
            'CryptographicOperations\.FixedTimeEquals')) {

            if ($content -notmatch $required) {
                Add-Failure "SevenZipToolService must pin bundled executable and DLL integrity: $required"
            }
        }
    }

    $sevenZipRunner =
        Join-Path $root 'Services\SevenZipRun.cs'

    if (Test-Path -LiteralPath $sevenZipRunner -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $sevenZipRunner -Raw -Encoding UTF8

        if ($content -notmatch 'SevenZipToolService\.IsValidSevenZipExecutable') {
            Add-Failure 'SevenZipProcessRunner must use the centralized SevenZipToolService integrity policy.'
        }
    }

    $csoToolLocator =
        Join-Path $root 'Services\ExternalTools\CsoToolLocator.cs'

    if (Test-Path -LiteralPath $csoToolLocator -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $csoToolLocator -Raw -Encoding UTF8

        foreach ($required in @(
            'BundledToolSha256',
            'BundledNativeDllSha256',
            'HasExpectedBundledRuntime',
            'CryptographicOperations\.FixedTimeEquals')) {

            if ($content -notmatch $required) {
                Add-Failure "CsoToolLocator must pin bundled CsoKit integrity: $required"
            }
        }
    }

    $externalToolRunner =
        Join-Path $root 'Services\ExternalTools\ToolProcRun.cs'

    if (Test-Path -LiteralPath $externalToolRunner -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $externalToolRunner -Raw -Encoding UTF8

        if ($content -notmatch 'CsoToolLocator\.TryValidateCandidate') {
            Add-Failure 'ExternalToolProcessRunner must revalidate CsoKit immediately before process start.'
        }

        if ($content -notmatch 'validateBeforeStart\(executablePath\)') {
            Add-Failure 'ExternalToolProcessRunner must run the pinned-tool check immediately before process start.'
        }
    }

    $xboxToolLocator =
        Join-Path $root 'Services\Xbox\XboxToolLocator.cs'

    if (-not (Test-Path -LiteralPath $xboxToolLocator -PathType Leaf)) {
        Add-Failure 'XboxToolLocator must pin the bundled Xbox tools.'
    }
    else {
        $content =
            Get-Content -LiteralPath $xboxToolLocator -Raw -Encoding UTF8

        foreach ($required in @(
            'DF5F19954EF706C130C256546BF67CF7725611BDB30D1815577187007A6F907A',
            '1459FCF8FF5A89E039B02C68C06B006B7A036F3B1CA237C2D7E03D61BD211D47',
            'F9BBA11DF7EE120186E013214C14C210690F72AB2940ECC158FC40BF36E78B6C',
            'CryptographicOperations\.FixedTimeEquals')) {

            if ($content -notmatch $required) {
                Add-Failure "XboxToolLocator must pin bundled Xbox tool integrity: $required"
            }
        }
    }
}

function Test-RedumpDetailsViewModelPurity {
    $viewModel =
        Join-Path $root 'ViewModels\Dialogs\RedDlgVM.cs'

    if (-not (Test-Path -LiteralPath $viewModel -PathType Leaf)) {
        return
    }

    $content =
        Get-Content -LiteralPath $viewModel -Raw -Encoding UTF8

    foreach ($pattern in @(
        'Clipboard',
        'DispatcherTimer',
        'Application\.Current',
        '\bBrush\b',
        '\bVisibility\b',
        'System\.Windows')) {

        if ($content -match $pattern) {
            Add-Failure "RedumpDetailsDialogViewModel must not depend on WPF primitives: $pattern"
        }
    }
}

function Test-ChdProgressParserImplementation {
    $parser =
        Join-Path $root 'Services\Conversion\ChdProgParse.cs'

    if (-not (Test-Path -LiteralPath $parser -PathType Leaf)) {
        Add-Failure "ChdProgParse.cs is missing."
        return
    }

    $content =
        Get-Content -LiteralPath $parser -Raw -Encoding UTF8

    foreach ($method in @(
        'ParseSnapshot',
        'TryParseLastPercent',
        'TryParseActiveProgressSnapshot',
        'StripPercentTokensForNarrative',
        'ToCleanLogLine')) {

        if ($content -notmatch "\b$method\s*\(") {
            Add-Failure "ChdProgressParser must implement $method."
        }
    }

    if ($content -match 'placeholder' -or
        $content -match 'delegated to ChdmanCliRunner') {
        Add-Failure "ChdProgressParser must not be a placeholder."
    }

    $runner =
        Join-Path $root 'Services\ChdProcRun.cs'

    if (Test-Path -LiteralPath $runner -PathType Leaf) {
        $runnerContent =
            Get-Content -LiteralPath $runner -Raw -Encoding UTF8

        if ($runnerContent -notmatch 'IChdProgressParser') {
            Add-Failure "ChdmanProcessRunner must use IChdProgressParser."
        }
    }
}

function Test-ConversionRuntimeReliabilityPolicy {
    $progressPolicy =
        Join-Path $root 'Services\Conversion\ChdProgPolicy.cs'

    if (-not (Test-Path -LiteralPath $progressPolicy -PathType Leaf)) {
        Add-Failure 'ChdProgPolicy.cs is required to prevent unreliable extractcd raw percent from driving UI progress.'
    }
    else {
        $content =
            Get-Content -LiteralPath $progressPolicy -Raw -Encoding UTF8

        if ($content -notmatch 'StartsWith\("extract"' -or
            $content -notmatch 'return\s+!command\.StartsWith') {
            Add-Failure 'ChdProgressPolicy must reject raw chdman percent parsing for extractcd/extractdvd commands.'
        }
    }

    $conversionService =
        Join-Path $root 'Services\Conversion\ChdConvSvc.cs'

    if (Test-Path -LiteralPath $conversionService -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $conversionService -Raw -Encoding UTF8

        if ($content -notmatch 'ChdProgressPolicy\.ShouldParseRawPercent\(arguments\)') {
            Add-Failure 'ChdConversionService must route chdman raw progress through ChdProgressPolicy.'
        }

        if ($content -notmatch 'extractCdBinOutputPathForArgument' -or
            $content -notmatch 'monitoredOutputPath:\s*monitoredOutputPath') {
            Add-Failure 'extractcd performance monitoring must track the produced BIN/ISO payload output, not the tiny CUE file.'
        }

        if ($content -notmatch 'ConversionMetricsResolver\.TryParseLogicalSizeBytes') {
            Add-Failure 'ChdConversionService must parse chdman Logical size for reliable conversion metrics.'
        }
    }

    $metricsResolver =
        Join-Path $root 'Services\Conversion\ConvMetrics.cs'

    if (-not (Test-Path -LiteralPath $metricsResolver -PathType Leaf)) {
        Add-Failure 'ConvMetrics.cs is required for logical media-size based conversion reports.'
    }

    $resultModel =
        Join-Path $root 'Models\Chd\ChdConvResult.cs'

    if (Test-Path -LiteralPath $resultModel -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $resultModel -Raw -Encoding UTF8

        if ($content -notmatch 'LogicalInputBytes') {
            Add-Failure 'ChdConversionResult must carry LogicalInputBytes so reports do not use descriptor text file size.'
        }
    }

    $conversionStage =
        Join-Path $root 'Core\Workflow\FlowConv.cs'

    if (Test-Path -LiteralPath $conversionStage -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $conversionStage -Raw -Encoding UTF8

        if ($content -notmatch 'ResolveConversionInputBytes' -or
            $content -notmatch 'conversionResult\.LogicalInputBytes') {
            Add-Failure 'WorkflowConversionStage must prefer logical input bytes over descriptor file size for performance reports.'
        }
    }

    $extractionStage =
        Join-Path $root 'Core\Workflow\FlowExtract.cs'

    if (Test-Path -LiteralPath $extractionStage -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $extractionStage -Raw -Encoding UTF8

        if ($content -notmatch 'ReportReliableExtractionPercent' -or
            $content -notmatch 'sample\.OutputBytes \* 100d / logicalBytes') {
            Add-Failure 'WorkflowExtractionStage must derive extract progress from output growth and logical bytes.'
        }
    }

    $safePathValidator =
        Join-Path $root 'Core\Workflow\Paths\SafePathValid.cs'

    if (Test-Path -LiteralPath $safePathValidator -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $safePathValidator -Raw -Encoding UTF8

        if ($content -notmatch 'Path\.ChangeExtension\(finalCueFullPath, "\.bin"\)' -or
            $content -notmatch 'RelativeReference\s*=\s*finalBinName') {
            Add-Failure 'Extracted single-bin CUE output must be renamed to the final game stem, not left as output.bin.'
        }
    }
}

function Test-CompressionPresetTruthLayer {
    $commandPreparation =
        Join-Path $root 'Services\Conversion\ChdCmdPrep.cs'

    if (Test-Path -LiteralPath $commandPreparation -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $commandPreparation -Raw -Encoding UTF8

        foreach ($required in @(
            'ResolveCompressionSettingWithTruth',
            'MameCreateCdDefaultCompression',
            'EffectiveCompression',
            'SameAsMameDefault')) {

            if ($content -notmatch $required) {
                Add-Failure "Compression preset truth layer missing command-preparation marker: $required"
            }
        }
    }
    else {
        Add-Failure 'ChdCommandPreparationService is required for compression preset truth resolution.'
    }

    $resolutionModel =
        Join-Path $root 'Models\Chd\ChdCompRes.cs'

    if (-not (Test-Path -LiteralPath $resolutionModel -PathType Leaf)) {
        Add-Failure 'ChdCompressionResolution model is required to report requested/resolved/effective compression truth.'
    }

    $resultModel =
        Join-Path $root 'Models\Chd\ChdConvResult.cs'

    if (Test-Path -LiteralPath $resultModel -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $resultModel -Raw -Encoding UTF8

        foreach ($required in @(
            'RequestedCompressionPreset',
            'ResolvedCompressionCodecs',
            'EffectiveCompressionCodecs',
            'EffectiveCompressionSameAsMameDefault')) {

            if ($content -notmatch $required) {
                Add-Failure "ChdConversionResult missing compression truth field: $required"
            }
        }
    }

    $conversionService =
        Join-Path $root 'Services\Conversion\ChdConvSvc.cs'

    if (Test-Path -LiteralPath $conversionService -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $conversionService -Raw -Encoding UTF8

        foreach ($required in @(
            'RequestedPreset:',
            'ResolvedCompression:',
            'SameAsMameDefault:',
            'CHD compression preset resolved')) {

            if ($content -notmatch [Regex]::Escape($required)) {
                Add-Failure "Conversion log must include compression truth marker: $required"
            }
        }
    }

    $performanceReport =
        Join-Path $root 'Models\Chd\ConvPerfRep.cs'

    if (Test-Path -LiteralPath $performanceReport -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $performanceReport -Raw -Encoding UTF8

        foreach ($required in @(
            'RequestedCompressionPreset',
            'ResolvedCompressionCodecs',
            'EffectiveCompressionCodecs',
            'EffectiveCompressionSameAsMameDefault')) {

            if ($content -notmatch $required) {
                Add-Failure "ConversionPerformanceReport missing compression truth field: $required"
            }
        }
    }

    $arabic =
        Join-Path $root 'Resources\ArabicStrings.xaml'

    $english =
        Join-Path $root 'Resources\EnglishStrings.xaml'

    foreach ($resourceFile in @($arabic, $english)) {
        if (Test-Path -LiteralPath $resourceFile -PathType Leaf) {
            $content =
                Get-Content -LiteralPath $resourceFile -Raw -Encoding UTF8

            if ($content -match 'أعلى ضغط — LZMA' -or
                $content -match 'Maximum compression') {
                Add-Failure "Compression preset UI must not imply LZMA always produces the smallest file: $resourceFile"
            }

            if ($content -notmatch 'cdlz,cdzl,cdfl') {
                Add-Failure "Compression preset UI must disclose the actual CD max/default codec set: $resourceFile"
            }
        }
    }
}

function Test-CoreServicesDependencyReduction {
    $coreRoot =
        Join-Path $root 'Core'

    if (-not (Test-Path -LiteralPath $coreRoot)) {
        return
    }

    $coreServiceReferences =
        @(
            Get-ChildItem -LiteralPath $coreRoot -Recurse -File -Filter '*.cs' |
                Select-String -Pattern 'using HakamiqChdTool\.App\.Services'
        )

    if ($coreServiceReferences.Count -gt 30) {
        Add-Failure "Core -> Services dependency count is too high after dependency-reduction refactor: $($coreServiceReferences.Count)."
    }

    foreach ($relativePath in @(
        'Services\ChdInfoResult.cs',
        'Services\ChdVResult.cs',
        'Services\ChdConvResult.cs',
        'Services\PlatformResult.cs',
        'Services\ChdExtKind.cs')) {

        $candidate =
            Join-Path $root $relativePath

        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            Add-Failure "Neutral DTO/model must not remain under Services: $relativePath"
        }
    }

    foreach ($requiredPath in @(
        'Models\Chd\ChdInfoResult.cs',
        'Models\Chd\ChdVResult.cs',
        'Models\Chd\ChdConvResult.cs',
        'Models\PlatformResult.cs',
        'Models\Chd\PerfSample.cs',
        'Models\Chd\ConvPerfRep.cs',
        'Models\Chd\ChdExtKind.cs')) {

        $candidate =
            Join-Path $root $requiredPath

        if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) {
            Add-Failure "Expected dependency-reduction refactor file is missing: $requiredPath"
        }
    }
}

function Test-OptionsWindowEarlyEventSafety {
    $windowCodeBehind =
        Join-Path $root 'Views\OptionsWindow.xaml.cs'

    if (-not (Test-Path -LiteralPath $windowCodeBehind -PathType Leaf)) {
        return
    }

    $content =
        Get-Content -LiteralPath $windowCodeBehind -Raw -Encoding UTF8

    if ($content -match
        'private\s+void\s+OnTabButtonChecked\s*\([^)]*\)\s*=>\s*_coordinator\.OnTabButtonChecked') {
        Add-Failure "OptionsWindow.OnTabButtonChecked must be null-safe because XAML Checked can fire during InitializeComponent."
    }

    if ($content -notmatch '_coordinator\?\.OnTabButtonChecked') {
        Add-Failure "OptionsWindow.OnTabButtonChecked must guard coordinator access during InitializeComponent."
    }

    if ($content -match 'AddHandler\s*\(') {
        Add-Failure "OptionsWindow code-behind must not attach tooltip handlers directly; use HqOptionsShell.Attach()."
    }

    if ($content -notmatch '_coordinator\.Attach\s*\(\s*\)') {
        Add-Failure "OptionsWindow must call HqOptionsShell.Attach() after creating the coordinator."
    }

    $coordinatorPath =
        Join-Path $root 'Ui\Shell\HqOptionsShell.cs'

    if (Test-Path -LiteralPath $coordinatorPath -PathType Leaf) {
        $coordinator =
            Get-Content -LiteralPath $coordinatorPath -Raw -Encoding UTF8

        if ($coordinator -notmatch
            'private\s+readonly\s+ToolTipEventHandler\s+_toolTipOpeningHandler') {
            Add-Failure "HqOptionsShell must keep a typed ToolTipEventHandler delegate for Attach/Dispose symmetry."
        }

        if ($coordinator -notmatch
            'public\s+void\s+Attach\s*\(\s*\)' -or
            $coordinator -notmatch
            'AddHandler\s*\(\s*ToolTipService\.ToolTipOpeningEvent\s*,\s*_toolTipOpeningHandler') {
            Add-Failure "HqOptionsShell.Attach() must attach ToolTipOpening with the typed delegate."
        }

        if ($coordinator -notmatch
            'RemoveHandler\s*\(\s*ToolTipService\.ToolTipOpeningEvent\s*,\s*_toolTipOpeningHandler\s*\)') {
            Add-Failure "HqOptionsShell.Dispose() must remove ToolTipOpening with the same typed delegate."
        }
    }
}

function Test-RedumpAutoSyncStartupPolicy {
    $settingsPath =
        Join-Path $root 'Models\Configuration\AppSettings.cs'

    $startupPath =
        Join-Path $root 'Startup\MainStartup.cs'

    $autoSyncPath =
        Join-Path $root 'Services\RedAutoSync.cs'

    if (Test-Path -LiteralPath $settingsPath -PathType Leaf) {
        $settings =
            Get-Content -LiteralPath $settingsPath -Raw -Encoding UTF8

        if ($settings -notmatch
            'EnableRedumpAutoSync\s*\{\s*get;\s*set;\s*\}\s*=\s*false\s*;') {
            Add-Failure 'EnableRedumpAutoSync must remain false by default.'
        }

        if ($settings -notmatch 'RedumpAutoSyncBackoffUntilUtc') {
            Add-Failure 'AppSettings must persist Redump auto-sync failure backoff.'
        }
    }

    if (Test-Path -LiteralPath $startupPath -PathType Leaf) {
        $startup =
            Get-Content -LiteralPath $startupPath -Raw -Encoding UTF8

        if ($startup -match
            'Task\s+redumpAutoSyncTask\s*=\s*StartRedumpAutoSyncIfConfiguredAsync\(cancellationToken\)\s*;\s*ObserveDeferredTask\(redumpAutoSyncTask,\s*"Redump startup auto-sync"\)\s*;\s*return\s+RunStartupUpdateCheckAsync') {
            Add-Failure 'Redump auto-sync must not start directly in the MainWindow startup path; queue it after MainWindow is rendered.'
        }

        if ($startup -notmatch 'QueueRedumpAutoSyncAfterMainWindowShown') {
            Add-Failure 'MainWindow startup must queue Redump auto-sync after the MainWindow is shown.'
        }

        if ($startup -notmatch 'ContentRendered') {
            Add-Failure 'Redump auto-sync must be gated by MainWindow ContentRendered before it starts.'
        }

        if ($startup -notmatch 'UiPriority\.ApplicationIdle') {
            Add-Failure 'Redump auto-sync must be dispatched at ApplicationIdle so it does not delay startup UI.'
        }

        if ($startup -notmatch
            'ObserveDeferredTask\(redumpAutoSyncTask,\s*"Redump startup auto-sync"\)') {
            Add-Failure 'Redump auto-sync background task must remain observed.'
        }
    }

    if (Test-Path -LiteralPath $autoSyncPath -PathType Leaf) {
        $autoSync =
            Get-Content -LiteralPath $autoSyncPath -Raw -Encoding UTF8

        if ($autoSync -notmatch 'StartupSyncTimeout') {
            Add-Failure 'Redump auto-sync must use a short startup timeout.'
        }

        if ($autoSync -notmatch 'CancelAfter\(StartupSyncTimeout\)') {
            Add-Failure 'Redump auto-sync must cancel using the short startup timeout.'
        }

        if ($autoSync -notmatch
            'RedumpGitHubSyncManager\s+syncManager\s*=\s*new\(StartupSyncTimeout\)') {
            Add-Failure 'Redump auto-sync manager must receive the short startup timeout.'
        }

        if ($autoSync -notmatch 'FailureBackoffHours' -or
            $autoSync -notmatch 'BackoffUntilUtc') {
            Add-Failure 'Redump auto-sync must apply a failure backoff after startup sync failures.'
        }

        if ($autoSync -notmatch 'RedumpAutoSyncBackoffUntilUtc') {
            Add-Failure 'Redump auto-sync ShouldRun must honor persisted failure backoff.'
        }
    }
}

function Test-DispatcherUnhandledExceptionPolicy {
    $app =
        Join-Path $root 'App.xaml.cs'

    if (-not (Test-Path -LiteralPath $app -PathType Leaf)) {
        Add-Failure 'App.xaml.cs is missing.'
        return
    }

    $content =
        Get-Content -LiteralPath $app -Raw -Encoding UTF8

    $methodMatch =
        [regex]::Match(
            $content,
            'private\s+static\s+void\s+OnDispatcherUnhandledException\s*\([^)]*\)\s*\{([\s\S]*?)\n\s*\}\s*\n\s*private\s+static\s+void\s+RequestFatalShutdown',
            [System.Text.RegularExpressions.RegexOptions]::Singleline)

    if (-not $methodMatch.Success) {
        Add-Failure 'DispatcherUnhandledException policy method could not be inspected.'
        return
    }

    $method =
        $methodMatch.Groups[1].Value

    $expectedIndex =
        $method.IndexOf(
            'DiagnosticLogPolicy.IsExpectedCancellation(ex)',
            [System.StringComparison]::Ordinal)

    $firstHandledTrueIndex =
        $method.IndexOf(
            'e.Handled = true',
            [System.StringComparison]::Ordinal)

    if ($expectedIndex -lt 0) {
        Add-Failure 'DispatcherUnhandledException must classify expected cancellation before handling.'
    }

    if ($firstHandledTrueIndex -lt 0) {
        Add-Failure 'Expected dispatcher cancellation should be marked handled.'
    }
    elseif ($expectedIndex -lt 0 -or
        $firstHandledTrueIndex -lt $expectedIndex) {
        Add-Failure 'DispatcherUnhandledException must not mark exceptions handled before expected-cancellation classification.'
    }

    if ($method -notmatch 'IsUiConstructionFault') {
        Add-Failure 'DispatcherUnhandledException must classify UI construction/XAML faults for fatal logging.'
    }

    if ($method -notmatch 'RequestFatalShutdown\s*\(\s*\)') {
        Add-Failure 'Unexpected dispatcher faults must request a clean fatal shutdown.'
    }

    if ($content -notmatch
        'private\s+static\s+void\s+RequestFatalShutdown\s*\(' -or
        $content -notmatch 'Shutdown\s*\(\s*1\s*\)') {
        Add-Failure 'Fatal dispatcher faults must shut down the application with a non-zero exit code.'
    }

    if ($method -match 'BuildCrashDialogMessage\(ex\)' -or
        $method -match
        'ShowApplicationNotice\([\s\S]*RuntimeDiagnosticFormatter\.BuildCrashDialogMessage') {
        Add-Failure 'DispatcherUnhandledException must not try to show a UI crash dialog for fatal UI faults.'
    }
}

function Test-SingleInstanceGuard {
    $app =
        Join-Path $root 'App.xaml.cs'

    if (-not (Test-Path -LiteralPath $app -PathType Leaf)) {
        return
    }

    $content =
        Get-Content -LiteralPath $app -Raw -Encoding UTF8

    $gate =
        Join-Path $root 'App\SingleInstanceGate.cs'

    if ($content -notmatch 'SingleInstanceGate\.TryAcquire\s*\(') {
        Add-Failure 'App startup must use the shared single-instance gate.'
    }

    if (-not (Test-Path -LiteralPath $gate -PathType Leaf)) {
        Add-Failure 'The single-instance gate implementation must exist.'
        return
    }

    $gateContent = Get-Content -LiteralPath $gate -Raw -Encoding UTF8

    if ($gateContent -notmatch 'Local\\HakamiqChdTool\.App\.SingleInstance') {
        Add-Failure 'The application mutex must coordinate processes within the current Windows session.'
    }

    if ($gateContent -notmatch
        'new\s+Mutex\s*\(\s*initiallyOwned:\s*true\s*,\s*name:\s*(?:MutexName|name)\s*,\s*createdNew:\s*out\s+bool\s+createdNew') {
        Add-Failure 'App must create a named Mutex with createdNew for single-instance guarding.'
    }

    if ($gateContent -notmatch '!createdNew') {
        Add-Failure 'Duplicate app instances must be detected through createdNew.'
    }

    if ($content -notmatch 'if\s*\(error\s+is\s+not\s+null\)[\s\S]*?return\s+true\s*;') {
        Add-Failure 'App startup must continue when single-instance mutex creation fails.'
    }

    if ($content -notmatch 'return\s+false\s*;') {
        Add-Failure 'App startup must still stop when another instance owns the mutex.'
    }

    if ($content -notmatch 'Shutdown\s*\(\s*0\s*\)') {
        Add-Failure 'Duplicate app instances must exit immediately with Shutdown(0).'
    }

    if ($content -notmatch 'ReleaseMutex\s*\(\s*\)') {
        Add-Failure 'Single-instance mutex must be released on application exit.'
    }
}

function Test-OptionsConstructorGuard {
    $modals =
        Join-Path $root 'Views\MainWindow\MW.Modals.cs'

    if (-not (Test-Path -LiteralPath $modals -PathType Leaf)) {
        return
    }

    $content =
        Get-Content -LiteralPath $modals -Raw -Encoding UTF8

    if ($content -notmatch 'try[\s\S]*new\s+OptionsWindow') {
        Add-Failure 'OpenOptionsDialog must wrap OptionsWindow construction in try/catch.'
    }

    if ($content -notmatch
        'catch\s*\(\s*Exception\s+ex\s*\)[\s\S]*Options window construction failed') {
        Add-Failure 'OpenOptionsDialog must log constructor failures safely.'
    }

    if ($content -notmatch 'ShowNoticeDialog') {
        Add-Failure 'OpenOptionsDialog must show a safe user-facing error if construction fails.'
    }
}

function Test-ShutdownBackgroundTimeouts {
    $lifecycle =
        Join-Path $root 'Views\MainWindow\MW.Life.cs'

    if (-not (Test-Path -LiteralPath $lifecycle -PathType Leaf)) {
        return
    }

    $content =
        Get-Content -LiteralPath $lifecycle -Raw -Encoding UTF8

    foreach ($name in @(
        'StartupUpdateCheckShutdownTimeout',
        'QueueDisposeShutdownTimeout',
        'PendingWorkspaceCleanupShutdownTimeout')) {

        if ($content -notmatch $name) {
            Add-Failure "Shutdown timeout is missing: $name"
        }
    }

    if ($content -notmatch 'WaitAsync\s*\(\s*timeout\.Value\s*\)' -or
        $content -notmatch 'TimeoutException') {
        Add-Failure 'Background shutdown steps must enforce timeout using WaitAsync and handle TimeoutException.'
    }
}

function Test-ShowRedumpDetailsReturnsTask {
    $commands =
        Join-Path $root 'Views\MainWindow\MW.Cmds.cs'

    $session =
        Join-Path $root 'Views\MainWindow\MW.Session.cs'

    $sessionInterface =
        Join-Path $root 'ViewModels\IMainSession.cs'

    $mainVm =
        Join-Path $root 'ViewModels\MainVM.cs'

    if (Test-Path -LiteralPath $commands -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $commands -Raw -Encoding UTF8

        if ($content -match 'public\s+async\s+void\s+ShowRedumpDetails') {
            Add-Failure 'ShowRedumpDetails must not be public async void.'
        }

        if ($content -notmatch 'public\s+async\s+Task\s+ShowRedumpDetails') {
            Add-Failure 'ShowRedumpDetails must return Task.'
        }
    }

    if (Test-Path -LiteralPath $sessionInterface -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $sessionInterface -Raw -Encoding UTF8

        if ($content -notmatch 'Task\s+ShowRedumpDetails\s*\(') {
            Add-Failure 'IMainWindowSession.ShowRedumpDetails must return Task.'
        }
    }

    if (Test-Path -LiteralPath $session -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $session -Raw -Encoding UTF8

        if ($content -notmatch 'public\s+Task\s+ShowRedumpDetails\s*\(') {
            Add-Failure 'MainWindow.Session ShowRedumpDetails adapter must return Task.'
        }
    }

    if (Test-Path -LiteralPath $mainVm -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $mainVm -Raw -Encoding UTF8

        if ($content -notmatch
            'new\s+AsyncRelayCommand<TaskQueueItemViewModel\?>\s*\([\s\S]*ShowRedumpDetails') {
            Add-Failure 'ShowRedumpDetailsCommand must use AsyncRelayCommand.'
        }
    }
}

function Test-BinCueConsoleIdentityArchitecture {
    $serviceRoot =
        Join-Path $root 'Services\ConsoleMedia'

    $requiredFiles = @(
        'DiscIdResult.cs',
        'DiscScanCtx.cs',
        'IDiscIdProbe.cs',
        'DiscIdSvc.cs'
    )

    foreach ($file in $requiredFiles) {
        $path =
            Join-Path $serviceRoot $file

        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            Add-Failure "BIN/CUE console identity layer file is missing: Services\ConsoleMedia\$file"
        }
    }

    $identityService =
        Join-Path $serviceRoot 'DiscIdSvc.cs'

    if (Test-Path -LiteralPath $identityService -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $identityService -Raw -Encoding UTF8

        foreach ($probe in @(
            'PlayStationConsoleDiscProbe',
            'SegaSaturnConsoleDiscProbe',
            'SegaMegaCdConsoleDiscProbe',
            'DreamcastConsoleDiscProbe',
            'NeoGeoCdConsoleDiscProbe',
            'ThreeDoConsoleDiscProbe',
            'PcEngineCdConsoleDiscProbe')) {

            if ($content -notmatch $probe) {
                Add-Failure "BIN/CUE console identity probe is missing: $probe"
            }
        }
    }

    $platformDetection =
        Join-Path $root 'Services\PlatformSvc.cs'

    if (Test-Path -LiteralPath $platformDetection -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $platformDetection -Raw -Encoding UTF8

        if ($content -notmatch 'ConsoleDiscIdentityService\.Shared\.Detect') {
            Add-Failure 'PlatformDetectionService must use ConsoleDiscIdentityService for standalone BIN platform detection.'
        }
    }

    $assembler =
        Join-Path $root 'Services\BinCueRescue\MultiBinAsm.cs'

    if (-not (Test-Path -LiteralPath $assembler -PathType Leaf)) {
        Add-Failure 'MultiBinDiscAssembler is required for standalone BIN sector/layout analysis.'
    }
    else {
        $content =
            Get-Content -LiteralPath $assembler -Raw -Encoding UTF8

        foreach ($required in @(
            'BinSectorProbe\.Probe',
            'BinCueRescueDecision\.UseAdjacentCue',
            'BinCueRescueDecision\.GenerateTempCue',
            'BinCueRescueDecision\.Refuse')) {

            if ($content -notmatch $required) {
                Add-Failure "MultiBinDiscAssembler missing required BIN/CUE layout marker: $required"
            }
        }

        if ($content -match 'ConsoleDiscIdentityService\.Shared\.Detect') {
            Add-Failure 'MultiBinDiscAssembler must not perform console identity detection; identity policy belongs to DiscLayout/MediaInputPolicy.'
        }

        if ($content -match
            'BinCueRescueRefusalReason\.(UnsupportedPlatform|PathHintOnly)') {
            Add-Failure 'MultiBinDiscAssembler must not encode console identity policy as sector/layout refusal reasons.'
        }
    }

    $discLayout =
        Join-Path $root 'Services\DiscLayout\DiscLayout.cs'

    if (-not (Test-Path -LiteralPath $discLayout -PathType Leaf)) {
        Add-Failure 'DiscLayout is required to combine BIN layout evidence with console identity evidence.'
    }
    else {
        $content =
            Get-Content -LiteralPath $discLayout -Raw -Encoding UTF8

        foreach ($required in @(
            'ConsoleDiscIdentityResult',
            '!identity\.IsIdentified',
            'identity\.IsPathHintOnly',
            'LocIntake_BinWithoutCueUnknownPlatform',
            'LocIntake_BinWithoutCueUnsafeSectorLayout',
            'GenerateTemporaryCue')) {

            if ($content -notmatch $required) {
                Add-Failure "DiscLayout missing required standalone BIN identity-policy marker: $required"
            }
        }
    }

    $mediaPolicy =
        Join-Path $root 'Services\MediaInputPolicy\MediaPolicy.cs'

    if (-not (Test-Path -LiteralPath $mediaPolicy -PathType Leaf)) {
        Add-Failure 'MediaInputPolicy is required to centralize standalone BIN/CUE intake decisions.'
    }
    else {
        $content =
            Get-Content -LiteralPath $mediaPolicy -Raw -Encoding UTF8

        foreach ($required in @(
            'MultiBinDiscAssembler\.AssembleForBin',
            'rescuePlan\.CanUseAdjacentCue',
            'rescuePlan\.AdjacentCuePath',
            'GetConsoleIdentityProbePath',
            'ConsoleDiscIdentityService\.Shared\.Detect',
            'DiscLayoutDecision\.FromStandaloneBinPlan',
            'AcceptTemporaryCue',
            'Block')) {

            if ($content -notmatch $required) {
                Add-Failure "MediaInputPolicy missing required standalone BIN policy marker: $required"
            }
        }
    }

    $workflowAdapter =
        Join-Path $root 'Services\BinCueRescue\CueFlowAdapt.cs'

    if (-not (Test-Path -LiteralPath $workflowAdapter -PathType Leaf)) {
        Add-Failure 'CueRescueWorkflowAdapter is required for runtime temporary-CUE preparation.'
    }
    else {
        $content =
            Get-Content -LiteralPath $workflowAdapter -Raw -Encoding UTF8

        foreach ($required in @(
            'MultiBinDiscAssembler\.AssembleForBin',
            'GetConsoleIdentityProbePath',
            'ConsoleDiscIdentityService\.Shared\.Detect',
            'DiscLayoutDecision\.FromStandaloneBinPlan',
            'CueRescueWriter\.Write')) {

            if ($content -notmatch $required) {
                Add-Failure "CueRescueWorkflowAdapter missing required runtime BIN/CUE marker: $required"
            }
        }

        if ($content -match 'plan\.IsAmbiguous') {
            Add-Failure 'CueRescueWorkflowAdapter contains stale BinCueRescuePlan.IsAmbiguous usage.'
        }
    }

    $planner =
        Join-Path $root 'Services\ChdProfPlan.cs'

    if (Test-Path -LiteralPath $planner -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $planner -Raw -Encoding UTF8

        if ($content -match '"\.bin"\s*=>\s*ChdWorkflowProfilePlan\.Unsupported') {
            Add-Failure 'ChdWorkflowProfilePlanner must not hard-block .bin before MediaInputPolicy/CueRescue can evaluate it.'
        }

        if ($content -notmatch 'PlanStandaloneBinCreate' -or
            $content -notmatch 'MediaInputPolicy\.Evaluate') {
            Add-Failure 'ChdWorkflowProfilePlanner must route .bin through MediaInputPolicy.'
        }
    }

    $queueIntake =
        Join-Path $root 'ViewModels\MainVM.Queue.cs'

    if (-not (Test-Path -LiteralPath $queueIntake -PathType Leaf)) {
        Add-Failure 'Queue intake implementation is missing: ViewModels\MainVM.Queue.cs'
    }
    else {
        $content =
            Get-Content -LiteralPath $queueIntake -Raw -Encoding UTF8

        foreach ($required in @(
            'EnumerateInputDecisionsAsync',
            'MediaInputPolicy(?:\.MediaInputPolicy)?\.Evaluate',
            'mediaDecision\.EffectivePath',
            'MediaInputPipelineStatic[\s\S]*?\.DecideAsync',
            'QueueInputClassifier\.FromDecision\(effectiveDecision\)')) {

            if ($content -notmatch $required) {
                Add-Failure "Queue intake missing unified BIN->CUE pipeline marker: $required"
            }
        }
    }

    $intakeHelpers =
        Join-Path $root 'ViewModels\MainVM.Intake.cs'

    if (-not (Test-Path -LiteralPath $intakeHelpers -PathType Leaf)) {
        Add-Failure 'Unified intake helper implementation is missing: ViewModels\MainVM.Intake.cs'
    }
    else {
        $content =
            Get-Content -LiteralPath $intakeHelpers -Raw -Encoding UTF8

        foreach ($required in @(
            'EnumerateInputDecisionsAsync',
            'MediaInputPipelineStatic[\s\S]*?\.DecideAsync',
            'PrepareQueueBatch\s*\(\s*MediaInputPipelineDecision\s+decision',
            'QueueInputClassifier\.FromDecision\(decision\)')) {

            if ($content -notmatch $required) {
                Add-Failure "Unified intake helper missing pipeline-decision marker: $required"
            }
        }

        if ($content -match
            'PrepareQueueBatch\s*\(\s*IReadOnlyList<string>\s+paths') {
            Add-Failure 'Legacy path-based PrepareQueueBatch overload must not be restored.'
        }

        if ($content -match 'EnumerateInputPathsAsync') {
            Add-Failure 'Legacy path-only intake enumeration must not be restored.'
        }
    }

    $capability =
        Join-Path $root 'Services\QOpCapsSvc.cs'

    if (Test-Path -LiteralPath $capability -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $capability -Raw -Encoding UTF8

        if ($content -notmatch 'MediaInputPolicy\.Evaluate') {
            Add-Failure 'QueueOperationCapabilityService must use MediaInputPolicy before exposing BIN conversion operations.'
        }
    }
}

function Test-ChdmanCapabilityPolicyGates {
    $capabilityService =
        Join-Path $root 'Services\Conversion\ChdCapsSvc.cs'

    if (-not (Test-Path -LiteralPath $capabilityService -PathType Leaf)) {
        Add-Failure 'ChdmanCapabilityService is required to inspect the actual chdman binary before CHD execution.'
    }
    else {
        $content =
            Get-Content -LiteralPath $capabilityService -Raw -Encoding UTF8

        foreach ($required in @(
            'Version',
            'supportsCreateDvd',
            'supportsExtractDvd',
            'supportsZstd',
            'SupportsRequestedCompression',
            'SupportsRequestedHunkSize',
            'WaitForExitAsync')) {

            if ($content -notmatch $required) {
                Add-Failure "ChdmanCapabilityService missing required capability marker: $required"
            }
        }
    }

    $capabilitySnapshot =
        Join-Path $root 'Models\Chd\ChdCapsSnap.cs'

    if (-not (Test-Path -LiteralPath $capabilitySnapshot -PathType Leaf)) {
        Add-Failure 'ChdmanCapabilitySnapshot model is required for centralized CHD capability decisions.'
    }
    else {
        $content =
            Get-Content -LiteralPath $capabilitySnapshot -Raw -Encoding UTF8

        foreach ($required in @(
            'SupportsCreateDvd',
            'SupportsExtractDvd',
            'SupportsZstd',
            'SupportsRequestedCompression',
            'SupportsRequestedHunkSize')) {

            if ($content -notmatch $required) {
                Add-Failure "ChdmanCapabilitySnapshot missing required marker: $required"
            }
        }
    }

    $policyGate =
        Join-Path $root 'Services\Conversion\ChdOpGate.cs'

    if (-not (Test-Path -LiteralPath $policyGate -PathType Leaf)) {
        Add-Failure 'ChdOperationPolicyGate is required to centralize CHD command decisions.'
    }
    else {
        $content =
            Get-Content -LiteralPath $policyGate -Raw -Encoding UTF8

        foreach ($required in @(
            'PspIsoCreateCdBlocked',
            'Ps2DvdIsoCreateCdBlocked',
            'CreateDvdUnsupported',
            'ExtractDvdUnsupported',
            'ExtractionMetadataRequired',
            'SupportsRequestedCompression',
            'SupportsRequestedHunkSize',
            'UnknownIsoMediaKindRequired')) {

            if ($content -notmatch $required) {
                Add-Failure "ChdOperationPolicyGate missing required safety marker: $required"
            }
        }
    }

    $profilePolicy =
        Join-Path $root 'Services\Conversion\PlatformChd.cs'

    if (-not (Test-Path -LiteralPath $profilePolicy -PathType Leaf)) {
        Add-Failure 'PlatformAwareChdProfilePolicy is required to centralize platform-aware CHD profile selection.'
    }
    else {
        $content =
            Get-Content -LiteralPath $profilePolicy -Raw -Encoding UTF8

        foreach ($required in @(
            'PlatformAwareChdProfileRequest',
            'PlatformAwareChdProfileDecision',
            'ChdProfileMediaKind',
            'TargetEmulatorProfile',
            'ChdProfileUserGoal',
            'PspPpssppIsoCreatedvd2048',
            'Ps2DvdIsoCreatedvd',
            'UnknownIsoMediaKindRequired',
            'ResolveCdProfileSettings',
            'ResolveDvdProfileSettings',
            'ChdDiscHunkIntent')) {

            if ($content -notmatch $required) {
                Add-Failure "PlatformAwareChdProfilePolicy missing required marker: $required"
            }
        }

        if ($content -match 'PreserveRequestedCdHunk' -or
            $content -match 'PreserveRequestedAdvancedDvdHunk') {
            Add-Failure 'PlatformAwareChdProfilePolicy must use separate CD/DVD profile policies instead of generic hunk preservation helpers.'
        }

        if ($content -match 'Gdi[\s\S]{0,500}2048' -or
            $content -match 'Cue[\s\S]{0,500}2048') {
            Add-Failure 'PlatformAwareChdProfilePolicy must not apply 2048-byte hunk policy to CD/GDI/BIN+CUE paths.'
        }
    }

    $mediaSpecificPolicy =
        Join-Path $root 'Services\Conversion\ChdMediaPol.cs'

    if (-not (Test-Path -LiteralPath $mediaSpecificPolicy -PathType Leaf)) {
        Add-Failure 'ChdMediaSpecificProfilePolicies is required to separate CHD CD/DVD compression and hunk decisions internally.'
    }
    else {
        $content =
            Get-Content -LiteralPath $mediaSpecificPolicy -Raw -Encoding UTF8

        foreach ($required in @(
            'ChdCdCompressionPolicy',
            'ChdDvdCompressionPolicy',
            'ChdCdHunkPolicy',
            'ChdDvdHunkPolicy',
            'CHD CD compression policy',
            'CHD DVD compression policy',
            'CHD CD hunk policy',
            'CHD DVD hunk policy',
            'PspPpssppDvd',
            'Ps2Dvd',
            'requestedHunkSizeBytes == 2048')) {

            if ($content -notmatch [regex]::Escape($required)) {
                Add-Failure "ChdMediaSpecificProfilePolicies missing required marker: $required"
            }
        }

        if ($content -match
            'ChdDiscHunkIntent\.Gdi[\s\S]{0,500}PspPpssppCompatibilityHunkSizeBytes' -or
            $content -match
            'ChdDiscHunkIntent\.CdDescriptor[\s\S]{0,500}PspPpssppCompatibilityHunkSizeBytes' -or
            $content -match
            'ChdDiscHunkIntent\.IsoCd[\s\S]{0,500}PspPpssppCompatibilityHunkSizeBytes') {
            Add-Failure 'DVD hunk policy must not leak PSP/2048 DVD hunk settings into CD/GDI/BIN+CUE paths.'
        }
    }

    $conversion =
        Join-Path $root 'Services\Conversion\ChdConvSvc.cs'

    if (Test-Path -LiteralPath $conversion -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $conversion -Raw -Encoding UTF8

        foreach ($required in @(
            '_operationPolicyGate',
            'ChdOperationPolicyRequest',
            'extractionMetadataDecisionConfirmed',
            'policyDecision\.IsAllowed',
            '_profilePolicy',
            'PlatformAwareChdProfileRequest')) {

            if ($content -notmatch $required) {
                Add-Failure "ChdConversionService missing centralized CHD policy gate marker: $required"
            }
        }
    }

    $extractionStage =
        Join-Path $root 'Core\Workflow\FlowExtract.cs'

    if (Test-Path -LiteralPath $extractionStage -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $extractionStage -Raw -Encoding UTF8

        foreach ($required in @(
            'MetadataAwareChdExtractionPolicy',
            'RestoreTargetPolicy',
            'extractionMetadataDecisionConfirmed:\s*true',
            'extractCdCueOutputPath:\s*restoreTarget\.ExtractCdCueOutputPath',
            'verifyExtractCdCueBinContract:\s*restoreTarget\.VerifyExtractCdCueBinContract')) {

            if ($content -notmatch $required) {
                Add-Failure "CHD extraction metadata/restore policy missing workflow marker: $required"
            }
        }
    }

    $metadataExtractionPolicy =
        Join-Path $root 'Services\Conversion\MetaExtract.cs'

    if (-not (Test-Path -LiteralPath $metadataExtractionPolicy -PathType Leaf)) {
        Add-Failure 'MetadataAwareChdExtractionPolicy is required for metadata-based CHD extraction routing.'
    }
    else {
        $content =
            Get-Content -LiteralPath $metadataExtractionPolicy -Raw -Encoding UTF8

        foreach ($required in @(
            'DvdMetadataExtractDvd',
            'CdMetadataExtractCd',
            'HdMetadataExtractHd',
            'UnknownMetadataBlocked',
            'LegacyCdMetadataToIsoRestore',
            'Wrong-profile / Legacy CHD',
            'ChdRestoreTargetMode\.LegacyCdProfileToIso')) {

            if ($content -notmatch $required) {
                Add-Failure "MetadataAwareChdExtractionPolicy missing required marker: $required"
            }
        }
    }

    $restoreTargetPolicy =
        Join-Path $root 'Services\Conversion\RestorePolicy.cs'

    if (-not (Test-Path -LiteralPath $restoreTargetPolicy -PathType Leaf)) {
        Add-Failure 'RestoreTargetPolicy is required for Legacy CD-profile CHD restore targets.'
    }
    else {
        $content =
            Get-Content -LiteralPath $restoreTargetPolicy -Raw -Encoding UTF8

        foreach ($required in @(
            'LegacyCdProfileToIso',
            'ExtractCdCueOutputPath',
            'ExtractCdBinOutputPath',
            'VerifyExtractCdCueBinContract: false',
            'FinalizationKind: ChdmanExtractionKind.ExtractDvd')) {

            if ($content -notmatch $required) {
                Add-Failure "RestoreTargetPolicy missing required marker: $required"
            }
        }
    }

    $cleanupStage =
        Join-Path $root 'Core\Workflow\FlowCleanup.cs'

    if (Test-Path -LiteralPath $cleanupStage -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $cleanupStage -Raw -Encoding UTF8

        foreach ($required in @(
            'sourceDeletionWasVerified',
            'QueueItemTerminalOutcome\.Healthy',
            'QueueItemTerminalOutcome\.Extracted')) {

            if ($content -notmatch $required) {
                Add-Failure "Source cleanup must remain gated by verified success marker: $required"
            }
        }
    }

    $cleanupPipeline =
        Join-Path $root 'Core\Workflow\FlowSrcClean.cs'

    if (Test-Path -LiteralPath $cleanupPipeline -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $cleanupPipeline -Raw -Encoding UTF8

        foreach ($required in @(
            '!request\.IsEnabled\s*\|\|\s*!request\.IsVerified',
            'IsVerifiedOutputReadyForCleanup',
            'File\.Delete')) {

            if ($content -notmatch $required) {
                Add-Failure "Source cleanup pipeline must not delete originals before verified success marker: $required"
            }
        }
    }
}

function Test-ChdConversionSafetyPolicy {


    $conversion =
        Join-Path $root 'Services\Conversion\ChdConvSvc.cs'

    if (Test-Path -LiteralPath $conversion -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $conversion -Raw -Encoding UTF8

        foreach ($required in @(
            'Direct CHD to CHD recompression was blocked',
            'DirectChdRecompressBlockedMessageKey')) {

            if ($content -notmatch [Regex]::Escape($required)) {
                Add-Failure "ChdConversionService must block direct CHD-to-CHD recompression marker: $required"
            }
        }
    }

    $resultModel =
        Join-Path $root 'Models\Chd\ChdConvResult.cs'

    if (Test-Path -LiteralPath $resultModel -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $resultModel -Raw -Encoding UTF8

        foreach ($required in @(
            'RequestedProfile',
            'ResolvedCommand',
            'ResolvedCompression',
            'ResolvedHunkSize',
            'EffectiveCompression',
            'EffectiveHunkSize',
            'SameAsMameDefault',
            'CompatibilityNotes',
            'ChdmanVersion')) {

            if ($content -notmatch $required) {
                Add-Failure "ChdConversionResult missing phase 5 final report field: $required"
            }
        }
    }

    $reportModel =
        Join-Path $root 'Models\Chd\ConvPerfRep.cs'

    if (Test-Path -LiteralPath $reportModel -PathType Leaf) {
        $content =
            Get-Content -LiteralPath $reportModel -Raw -Encoding UTF8

        foreach ($required in @(
            'RequestedProfile',
            'ResolvedCommand',
            'ResolvedCompression',
            'ResolvedHunkSize',
            'EffectiveCompression',
            'EffectiveHunkSize',
            'SameAsMameDefault',
            'CompatibilityNotes',
            'ChdmanVersion')) {

            if ($content -notmatch $required) {
                Add-Failure "ConversionPerformanceReport missing phase 5 final report field: $required"
            }
        }
    }
}

function Test-NoVisualBasicSources {
    Get-RepositoryFiles |
        Where-Object {
            $_.Extension -eq '.vb'
        } |
        ForEach-Object {
            Add-Failure "Visual Basic source is not allowed in this C# WPF project: $($_.FullName)"
        }
}

function Test-NoEmptyExtensionlessUiResourceFiles {
    Get-RepositoryFiles |
        Where-Object {
            ($_.Extension -eq '' -or
                $null -eq $_.Extension) -and
            $_.Length -eq 0 -and
            (Test-IsUnderUiResourceFolder $_.FullName)
        } |
        ForEach-Object {
            Add-Failure "Empty extensionless stray file under UI/resource folder: $($_.FullName)"
        }
}

function Test-NoSedScratchUnderUiResources {
    Get-RepositoryFiles |
        Where-Object {
            $_.Name -like 'sed*' -and
            (Test-IsUnderUiResourceFolder $_.FullName)
        } |
        ForEach-Object {
            Add-Failure "sed* scratch file under UI/resource folder: $($_.FullName)"
        }
}

function Test-SecurityHardeningRegressionGates {
    foreach ($requiredFile in @(
        'packages.lock.json',
        'HakamiqChdTool.App.Tests\packages.lock.json',
        'docs\sbom.cdx.json',
        'scripts\GenerateSbom.ps1',
        'scripts\PackSource.ps1',
        'Core\Input\MediaInputProbeStatus.cs',
        'Services\ArchiveResourcePolicy.cs')) {

        if (-not (Test-Path -LiteralPath (
            Join-Path $root $requiredFile) -PathType Leaf)) {

            Add-Failure "Security hardening artifact is required: $requiredFile"
        }
    }

    $project =
        Get-Content -LiteralPath (
            Join-Path $root 'HakamiqChdTool.App.csproj') `
            -Raw `
            -Encoding UTF8

    if ($project -notmatch
        '<RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>') {
        Add-Failure 'The application project must generate and consume a NuGet lock file.'
    }

    $ci =
        Get-Content -LiteralPath (
            Join-Path $root '.github\workflows\ci.yml') `
            -Raw `
            -Encoding UTF8

    foreach ($required in @(
        '--locked-mode',
        'GenerateSbom\.ps1',
        'docs\\sbom\.cdx\.json')) {

        if ($ci -notmatch $required) {
            Add-Failure "CI security/supply-chain gate is missing: $required"
        }
    }

    # igir.exe is git-ignored (over GitHub's 100 MiB file limit); CI must fetch it before publishing.
    $ciFetchIgir = $ci.IndexOf('.\scripts\FetchIgir.ps1', [System.StringComparison]::Ordinal)
    $ciFetchIgirSource = $ci.IndexOf('.\scripts\FetchIgirSource.ps1', [System.StringComparison]::Ordinal)
    $ciPublish = $ci.IndexOf('RelOutGate.ps1', [System.StringComparison]::Ordinal)
    if ($ciFetchIgir -lt 0 -or $ciFetchIgirSource -lt 0 -or $ciPublish -lt 0 -or
        $ciFetchIgir -gt $ciPublish -or $ciFetchIgirSource -gt $ciPublish) {
        Add-Failure 'CI must run FetchIgir.ps1 and FetchIgirSource.ps1 before RelOutGate.ps1 so the release output bundles igir.'
    }

    $sbomPath =
        Join-Path $root 'docs\sbom.cdx.json'

    if (Test-Path -LiteralPath $sbomPath -PathType Leaf) {
        try {
            $sbom =
                Get-Content -LiteralPath $sbomPath -Raw -Encoding UTF8 |
                    ConvertFrom-Json

            if ($sbom.bomFormat -ne 'CycloneDX' -or
                $sbom.specVersion -ne '1.7') {
                Add-Failure 'SBOM must use the current CycloneDX 1.7 format.'
            }

            $igirComponent = @($sbom.components | Where-Object { [string] $_.name -eq 'igir' })
            if ($igirComponent.Count -ne 1 -or
                [string] $igirComponent[0].version -ne '5.8.1' -or
                @($igirComponent[0].licenses | Where-Object { [string] $_.license.id -eq 'GPL-3.0-or-later' }).Count -ne 1 -or
                @($igirComponent[0].externalReferences | Where-Object { [string] $_.type -eq 'source-distribution' }).Count -ne 1) {
                Add-Failure 'SBOM must list igir 5.8.1 with its GPL-3.0-or-later license and source distribution.'
            }

            $verifyReleaseText = Get-Content -LiteralPath (Join-Path $root 'scripts\VerifyRelease.ps1') -Raw -Encoding UTF8
            if ($verifyReleaseText -notmatch '(?m)^Assert-IgirReleaseCompliance\s*$') {
                Add-Failure 'VerifyRelease.ps1 must reject packages that bundle igir without a complete SBOM and GPL-3.0 notices.'
            }

            # Every release bundles igir; a missing igir.exe must fail, not be skipped.
            if ($verifyReleaseText -notmatch 'throw "Release must bundle igir') {
                Add-Failure 'VerifyRelease.ps1 must fail when the release output does not bundle igir.exe.'
            }

            $publishText = Get-Content -LiteralPath (Join-Path $root 'scripts\PublishRel.ps1') -Raw -Encoding UTF8
            if ($publishText -notmatch 'throw "igir\.exe is missing' -or
                $publishText -match 'if \(Test-Path -LiteralPath \$igirSource') {
                Add-Failure 'PublishRel.ps1 must fail when igir.exe is missing instead of publishing without it.'
            }

            $packText = Get-Content -LiteralPath (Join-Path $root 'scripts\PackRel.ps1') -Raw -Encoding UTF8
            if ($packText -notmatch 'throw "Release output does not bundle igir') {
                Add-Failure 'PackRel.ps1 must refuse to package a release output without igir.exe.'
            }
        }
        catch {
            Add-Failure "SBOM is not valid JSON: $($_.Exception.Message)"
        }
    }

    $mediaClassifier =
        Get-Content -LiteralPath (
            Join-Path $root 'Core\Input\MediaClass.cs') `
            -Raw `
            -Encoding UTF8

    foreach ($required in @(
        'ChdMaxHeaderSize\s*=\s*124',
        'BinaryPrimitives\.ReadUInt32BigEndian',
        'UnsupportedVersion',
        'InvalidHeaderLength',
        'HeaderEnvelopeValid',
        'while\s*\(totalRead\s*<\s*buffer\.Length\)')) {

        if ($mediaClassifier -notmatch $required) {
            Add-Failure "Typed CHD evidence gate is missing: $required"
        }
    }

    $mediaPipeline =
        Get-Content -LiteralPath (
            Join-Path $root 'Core\Input\MediaPipe.cs') `
            -Raw `
            -Encoding UTF8

    if ($mediaPipeline -notmatch
        'ProbeStatus\s*!=\s*MediaInputProbeStatus\.HeaderEnvelopeValid') {
        Add-Failure 'The intake pipeline must fail closed when CHD header evidence is not valid.'
    }

    $sevenZipRunner =
        Get-Content -LiteralPath (
            Join-Path $root 'Services\SevenZipRun.cs') `
            -Raw `
            -Encoding UTF8

    foreach ($required in @(
        'FullCaptureMaxChars',
        'OutputLimitExceeded',
        'output capture limit exceeded',
        'ResourceLimitExitCode')) {

        if ($sevenZipRunner -notmatch [Regex]::Escape($required)) {
            Add-Failure "7-Zip output resource gate is missing: $required"
        }
    }

    $archivePolicy =
        Get-Content -LiteralPath (
            Join-Path $root 'Services\ArchiveResourcePolicy.cs') `
            -Raw `
            -Encoding UTF8

    foreach ($required in @(
        'MaxArchiveEntries',
        'MaxExpandedBytes',
        'MinimumFreeSpaceReserveBytes',
        'ArchiveExtractionBudget')) {

        if ($archivePolicy -notmatch $required) {
            Add-Failure "Archive resource policy marker is missing: $required"
        }
    }

    $zipExtraction =
        Get-Content -LiteralPath (
            Join-Path $root 'Services\ZipExtract.cs') `
            -Raw `
            -Encoding UTF8

    if ($zipExtraction -notmatch
        'resource monitor could not sample[\s\S]{0,240}return false;') {
        Add-Failure '7-Zip extraction-root measurement errors must fail closed.'
    }

    $archiveService =
        Get-Content -LiteralPath (
            Join-Path $root 'Services\ArchiveSvc.cs') `
            -Raw `
            -Encoding UTF8

    if ($archiveService -match 'return\s+ExtractAsync\(') {
        Add-Failure 'SharpCompress extraction fallback must remain disabled until it has equivalent reparse-point protection.'
    }

    if ($archiveService -notmatch 'CreateSevenZipUnavailableResult') {
        Add-Failure 'Archive extraction must fail closed when the pinned 7-Zip runtime is unavailable.'
    }

    $redumpSync =
        Get-Content -LiteralPath (
            Join-Path $root 'Services\RedumpSync.cs') `
            -Raw `
            -Encoding UTF8

    foreach ($required in @(
        'MaxRedumpDownloadBytes',
        'CleanRebuildFromDatFilesAsync',
        'codeload\.github\.com',
        'AllowAutoRedirect\s*=\s*false',
        'MaxRedirectHops\s*=\s*5',
        'SendWithValidatedRedirectsAsync',
        'visited\.Contains')) {

        if ($redumpSync -notmatch $required) {
            Add-Failure "Redump bounded/atomic activation gate is missing: $required"
        }
    }

    if ($redumpSync -match
        'response\.RequestMessage\?\.RequestUri') {
        Add-Failure 'Redump redirect validation must happen before each request, not after automatic redirects.'
    }

    $securityTests =
        Get-Content -LiteralPath (
            Join-Path $root 'HakamiqChdTool.App.Tests\Program.cs') `
            -Raw `
            -Encoding UTF8

    foreach ($required in @(
        'TestArchiveResourceMonitorFailsClosed',
        'TestSevenZipOutputFloodTerminatesProcess',
        'TestRedumpRedirectValidation',
        'TestRedumpRollback',
        'TestShutdownTimeout',
        'TestBundledCsoKitRoundTrip',
        'TestXboxToolLocatorRejectsMissingAndTampered',
        'TestBundledXboxToolsMatchPinnedDigests')) {

        if ($securityTests -notmatch $required) {
            Add-Failure "Runtime security regression test is missing: $required"
        }
    }

    $runtimeTools =
        Get-Content -LiteralPath (
            Join-Path $root 'Services\RunToolSvc.cs') `
            -Raw `
            -Encoding UTF8

    foreach ($required in @(
        'IsX8664V2Supported',
        'X86Base\.CpuId',
        'chdman 0\.289')) {

        if ($runtimeTools -notmatch $required) {
            Add-Failure "MAME 0.289 runtime compatibility gate is missing: $required"
        }
    }

    $shutdown =
        Get-Content -LiteralPath (
            Join-Path $root 'Views\MainWindow\MW.Life.cs') `
            -Raw `
            -Encoding UTF8

    foreach ($required in @(
        'ShutdownStepResult',
        'queueQuiesced',
        'ObserveLateShutdownTask')) {

        if ($shutdown -notmatch $required) {
            Add-Failure "Deterministic shutdown result gate is missing: $required"
        }
    }
}

Test-NoAppTextAlignmentReferencesOutsideAppXaml
Test-NoApplyFixScripts
Test-PublishPackagingPolicy
Test-RefactoredFileSizeThresholds
Test-DuplicateXamlResourceKeys
Test-MissingResourceKeys
Test-MissingCSharpLocalizationKeys
Test-UnreferencedHandlers
Test-LocalStylesWithoutGlobalEquivalent
Test-NoServiceConstructionInWindows
Test-CodeBehindManualUiThreshold
Test-FileLengthThresholds
Test-NoTemporaryRepositoryFiles
Test-NoForbiddenUserMediaArtifacts
Test-NoDropShadowEffectInXaml
Test-ThemeResourceParity
Test-LocalizationResourceParity
Test-NoDeadThemeTokenPalettes
Test-FluentTokenEnforcementInViews
Test-ReleaseScriptConventions
Test-ValidationPipelineWiring
Test-DispatcherUnhandledExceptionPolicy
Test-SingleInstanceGuard
Test-OptionsConstructorGuard
Test-ShutdownBackgroundTimeouts
Test-ShowRedumpDetailsReturnsTask
Test-BinCueConsoleIdentityArchitecture
Test-ChdmanCapabilityPolicyGates
Test-ChdConversionSafetyPolicy
Test-NoVisualBasicSources
Test-NoEmptyExtensionlessUiResourceFiles
Test-NoSedScratchUnderUiResources
Test-RefactorCompositionCompletion
Test-NoPartialRefactorSlicing
Test-OptionsCoordinatorPlacement
Test-NoWpfShellUnderServices
Test-LayerDependencyDirection
Test-PathSafetyDuplicationBudget
Test-BundledRuntimeToolIntegrityPolicy
Test-ProductionUpdateTrustPolicy
Test-ReleaseTrustGates
Test-ReleaseNotesSource
Test-BundledToolIntegrityManifest
Test-RedumpDetailsViewModelPurity
Test-ChdProgressParserImplementation
Test-ConversionRuntimeReliabilityPolicy
Test-CompressionPresetTruthLayer
Test-CoreServicesDependencyReduction
Test-OptionsWindowEarlyEventSafety
Test-RedumpAutoSyncStartupPolicy
Test-SecurityHardeningRegressionGates

if ($failures.Count -gt 0) {
    Write-Host 'Repository convention verification failed:' -ForegroundColor Red

    $failures |
        Sort-Object -Unique |
        ForEach-Object {
            Write-Host " - $_" -ForegroundColor Red
        }

    exit 1
}

Write-Host 'Repository convention verification passed.' -ForegroundColor Green
exit 0
