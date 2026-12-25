#requires -Version 5.1
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$scriptDir = if ($PSScriptRoot) { $PSScriptRoot } else { (Get-Location).Path }
$root = [System.IO.Path]::GetFullPath((Join-Path $scriptDir '..'))
$failures = [System.Collections.Generic.List[string]]::new()
$linkPattern = [regex]'(?<!!)\[[^\]]*\]\(([^)]+)\)'

$docs = Get-ChildItem -LiteralPath $root -Filter '*.md' -File -Recurse | Where-Object {
    $rel = $_.FullName.Substring($root.Length).TrimStart('\', '/')
    -not ($rel -split '[/\\]' -contains '.git')
}

foreach ($doc in $docs) {
    $content = [System.IO.File]::ReadAllText($doc.FullName, [System.Text.Encoding]::UTF8)
    foreach ($match in $linkPattern.Matches($content)) {
        $rawTarget = $match.Groups[1].Value
        $targetNoAnchor = ($rawTarget -split '#', 2)[0].Trim()
        if ([string]::IsNullOrWhiteSpace($targetNoAnchor)) {
            continue
        }

        $target = [System.Uri]::UnescapeDataString($targetNoAnchor)
        if ($target -match '^[a-z][a-z0-9+.-]*:') {
            continue
        }

        $resolved = [System.IO.Path]::GetFullPath((Join-Path $doc.DirectoryName $target))
        if (-not (Test-Path -LiteralPath $resolved)) {
            $relDoc = $doc.FullName.Substring($root.Length).TrimStart('\', '/') -replace '\\', '/'
            $failures.Add("${relDoc}: ${rawTarget}")
        }
    }
}

if ($failures.Count -gt 0) {
    [Console]::Error.WriteLine("Broken local Markdown links:`n" + ($failures -join "`n"))
    exit 1
}

Write-Output 'All local Markdown links resolve.'
