#requires -Version 7.0
<#
.SYNOPSIS
    Fails when tracked or candidate files violate the repository hygiene rules.

.DESCRIPTION
    Repository-owned guard used by CI (.github/workflows/ci.yml) and runnable
    locally before committing. It checks file NAMES and small TEXT contents of:

      - staged files when -Staged is given (pre-commit use), otherwise
      - tracked working files (default) and optionally non-ignored untracked files.

    Forbidden names/classes: secrets, env files, private keys, certificates,
    device credentials, Synergy/Symless bundles, backup/working copies, build
    output, dependency folders and log/state files.

    Content scan (text files only, first 256 KiB per file) looks for:
      - private key blocks
      - common token formats (GitHub, AWS, Slack, Google API keys)
      Review screenshots, machine identifiers and licence values manually.

    Exit code 0 = clean, 1 = violations found. No files are modified.
    This script is a safety net, not a guarantee.

.PARAMETER Staged
    Inspect the staged index (git diff --cached --name-only) instead of HEAD.

.PARAMETER IncludeUntracked
    Include non-ignored untracked paths when reviewing the working tree.

.PARAMETER MaxBytes
    Maximum bytes of each text file to read for the content scan.
#>
[CmdletBinding(DefaultParameterSetName='Working')]
param(
    [Parameter(ParameterSetName='Index')][switch]$Staged,
    [Parameter(ParameterSetName='Working')][switch]$IncludeUntracked,
    [int]$MaxBytes = 262144
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Test-InGitWorkTree {
    if (-not (Get-Command git -ErrorAction SilentlyContinue)) { return $false }
    $prefix = & git @('rev-parse', '--show-prefix') 2>$null
    # A source export inside another repository must not scan its parent index.
    return ($LASTEXITCODE -eq 0 -and [string]::IsNullOrEmpty($prefix))
}

function Get-RepoFileList {
    param([switch]$StagedIndex)
    if ($StagedIndex) {
        # Works before the first commit as well (compares the index to HEAD).
        $out = & git @('diff', '--cached', '--name-only', '--diff-filter=ACMR') 2>$null
    }
    else {
        $selection = @('ls-files', '--cached')
        if ($IncludeUntracked) { $selection += @('--others', '--exclude-standard') }
        $out = & git @selection 2>$null
    }
    if ($LASTEXITCODE -ne 0) { throw "Cannot enumerate Git paths" }
    return @($out | Where-Object { $_ -and $_.Trim() -ne '' } | ForEach-Object { $_.Trim() })
}

function Get-WorkTreeFileList {
    $roots = @('app', 'native', 'desktop', 'spikes', '.thoughts', 'tools', 'scripts', 'tests', 'config', 'docs', '.github',
        'AGENTS.md', 'OPERATIONS.md', 'INTENT.md', 'POLICY.md', 'TESTING.md', 'CHANGELOG.md',
        'README.md', 'LICENSE', 'CONTRIBUTING.md', 'SECURITY.md', 'THIRD_PARTY_NOTICES.md',
        '.gitignore', '.gitattributes', '.editorconfig', '.githooks')
    $skipDirs = @('node_modules', 'dist', 'coverage', '.svelte-kit', '.vite', 'captures', 'secrets')
    $list = [System.Collections.Generic.List[string]]::new()
    foreach ($root in $roots) {
        if (-not (Test-Path -LiteralPath $root)) { continue }
        $item = Get-Item -LiteralPath $root -Force
        if (-not $item.PSIsContainer) { $list.Add($root); continue }
        foreach ($file in Get-ChildItem -LiteralPath $root -Recurse -File -Force -ErrorAction SilentlyContinue) {
            $rel = [System.IO.Path]::GetRelativePath((Get-Location).Path, $file.FullName).Replace('\', '/')
            $segments = $rel -split '/'
            if (@($segments | Where-Object { $skipDirs -contains $_ }).Count -gt 0) { continue }
            $list.Add($rel)
        }
    }
    return @($list | Sort-Object)
}

function Get-FileBlob {
    param([string]$Path, [switch]$StagedIndex)
    if ($StagedIndex) {
        # Read the index blob as raw bytes via the git object id.
        $blobId = (& git @('rev-parse', ":$Path") 2>$null | Select-Object -First 1)
        if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($blobId)) { return $null }
        $psi = [System.Diagnostics.ProcessStartInfo]::new('git')
        $psi.ArgumentList.Add('cat-file')
        $psi.ArgumentList.Add('blob')
        $psi.ArgumentList.Add($blobId.Trim())
        $psi.RedirectStandardOutput = $true
        $psi.UseShellExecute = $false
        $process = [System.Diagnostics.Process]::Start($psi)
        $memory = New-Object System.IO.MemoryStream
        $process.StandardOutput.BaseStream.CopyTo($memory)
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) { return $null }
        return $memory.ToArray()
    }
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return $null }
    return [System.IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Path).Path)
}

$nameRules = @(
    @{ Pattern = '(?i)^desktop/dragon-tray/(?:.*/)?(?:settings\.json$|(?:bin|obj)/)'; Reason = 'tray settings or .NET outputs' },
    @{ Pattern = '(?i)^native/dragon-peer/(?:(?:synergy-)?dragon-peer(?:\.exe)?|[^/]+\.test)$'; Reason = 'Go build output' },
    @{ Pattern = '(?i)\.(?:msi|exe)$'; Reason = 'installer or executable' },
    @{ Pattern = '(?i)(^|/)(\.env|\.env\..*)$'; Reason = 'environment/secret file' },
    @{ Pattern = '(?i)\.(pem|key|p12|pfx|jks|keystore|ppk)$'; Reason = 'private key or certificate store' },
    @{ Pattern = '(?i)(^|/)id_(rsa|dsa|ecdsa|ed25519)(\.pub)?$'; Reason = 'SSH key material' },
    @{ Pattern = '(?i)(^|/)(license|licence)(\.[a-z0-9]+)?$'; Reason = 'license key file' },
    @{ Pattern = '(?i)(\.lic|\.license)$'; Reason = 'license key file' },
    @{ Pattern = '(?i)\.(bak|orig|rej|old|save|sav)$|~$'; Reason = 'backup/working copy' },
    @{ Pattern = '(?i)(^|/)backups/'; Reason = 'backup directory' },
    # Case-sensitive: the repo's own tools/synergy/ folder must stay allowed.
    @{ Pattern = '(?i)(^|/)synergy\.conf$'; Reason = 'Synergy config snapshot' },
    @{ Pattern = '(?-i)(^|/)Synergy/|(?i)\.synergy(\.conf)?$'; Reason = 'Synergy config/bundle' },
    @{ Pattern = '(?i)(^|/)synergy-core'; Reason = 'proprietary Synergy core binary' },
    @{ Pattern = '(?i)(^|/)(db|local)\.json$'; Reason = 'Synergy database snapshot' },
    @{ Pattern = '(?i)\.asar$'; Reason = 'proprietary Electron bundle' },
    @{ Pattern = '(?i)(^|/)node_modules/'; Reason = 'dependency folder' },
    @{ Pattern = '(?i)\.ipk$'; Reason = 'built package (releases live in dist/release or releases/)' },
    @{ Pattern = '(?i)(^|/)(/?dist|app/build|native/build|out|coverage|\.svelte-kit|\.vite)/'; Reason = 'build output' },
    @{ Pattern = '(?i)\.(log|pid)$|(^|/)logs/'; Reason = 'log/state file' },
    @{ Pattern = '(?i)(^|/)\.webos/'; Reason = 'webOS CLI device credentials' },
    @{ Pattern = '(?i)(^|/)(secrets|credentials)/'; Reason = 'secret storage' },
    @{ Pattern = '(?i)\.htpasswd$'; Reason = 'credential file' }
)

$contentRules = @(
    @{ Pattern = '-----BEGIN (RSA |EC |OPENSSH |DSA |PGP )?PRIVATE KEY-----'; Reason = 'private key block' },
    @{ Pattern = 'gh[pousr]_[A-Za-z0-9]{36,}'; Reason = 'GitHub token' },
    @{ Pattern = 'github_pat_[A-Za-z0-9_]{20,}'; Reason = 'GitHub fine-grained token' },
    @{ Pattern = 'AKIA[0-9A-Z]{16}'; Reason = 'AWS access key id' },
    @{ Pattern = 'xox[baprs]-[A-Za-z0-9-]{10,}'; Reason = 'Slack token' },
    @{ Pattern = 'AIza[0-9A-Za-z\-_]{35}'; Reason = 'Google API key' }
)

$binaryExtensions = @('.png', '.jpg', '.jpeg', '.gif', '.webp', '.ico', '.ipk', '.zip', '.wgt', '.woff', '.woff2', '.ttf', '.otf', '.mp4', '.webm')

$violations = [System.Collections.Generic.List[string]]::new()
Push-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
try {
    if (Test-InGitWorkTree) {
        $files = Get-RepoFileList -StagedIndex:$Staged
        $mode = if ($Staged) { 'staged index' } elseif ($IncludeUntracked) { 'tracked and non-ignored untracked files' } else { 'tracked files' }
    }
    else {
        # No git metadata (e.g. a plain source export): scan the work tree instead.
        if ($Staged) { throw 'The staged check requires the repository index.' }
        $files = Get-WorkTreeFileList
        $mode = 'work tree (no git)'
    }
    $checked = 0

    foreach ($file in $files) {
        # Project licence, notice and README badge files are not licence keys.
        $isLegalDoc = $file -match '(?i)(^|/)(licen[cs]e|copying|notice)(\.(md|txt))?$' -or
            $file -match '(?i)^docs/media/badges/[^/]+\.svg$'
        foreach ($rule in $nameRules) {
            if (-not $isLegalDoc -and $file -match $rule.Pattern) { $violations.Add("NAME  $file  -> $($rule.Reason)") ; break }
        }

        $ext = [System.IO.Path]::GetExtension($file).ToLowerInvariant()
        if ($binaryExtensions -contains $ext) { continue }

        $bytes = Get-FileBlob -Path $file -StagedIndex:$Staged
        if ($null -eq $bytes -or $bytes.Length -eq 0) { continue }
        $slice = if ($bytes.Length -gt $MaxBytes) { $bytes[0..($MaxBytes - 1)] } else { $bytes }
        # Skip obvious binary content (NUL byte in the first KiB).
        if ($slice[0..([Math]::Min(1023, $slice.Length - 1))] -contains 0) { continue }
        $text = [System.Text.Encoding]::UTF8.GetString($slice)
        $checked++
        foreach ($rule in $contentRules) {
            if ($text -match $rule.Pattern) { $violations.Add("CONTENT  $file  -> $($rule.Reason)") }
        }
    }

    $count = $violations.Count
}
finally {
    Pop-Location
}
Write-Host "repo-guards: $mode; scanned $(@($files).Count) path(s), $checked text file(s); $count violation(s)."
if ($count -gt 0) {
    $violations | ForEach-Object { Write-Host "  $_" }
    Write-Host 'Remove the files from the change; do not commit secrets, backups or proprietary bundles.' -ForegroundColor Red
    exit 1
}
Write-Host 'repo-guards: PASS' -ForegroundColor Green
exit 0
