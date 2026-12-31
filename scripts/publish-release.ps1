<#
.SYNOPSIS
    Waits for the GitHub Actions "Release" workflow of a version tag and publishes its draft release.

.DESCRIPTION
    1. Waits until the Release workflow run for -Tag has completed on GitHub.
    2. Fails when the run did not succeed (prints the run URL).
    3. Verifies the release created by the workflow has the four expected assets
       (LaptopedWM.exe, LaptopedWMSetup.exe, LaptopedWM-v<ver>-win-x64.zip, SHA256SUMS.txt)
       and publishes it (draft -> published) through the GitHub API.
    4. Prints the published release URL.

    Authentication uses the git credential store for github.com (`git credential fill`), so no
    token is passed as a parameter, printed or written to disk.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$Tag,
    [int]$TimeoutMinutes = 30
)

$ErrorActionPreference = 'Stop'
$repo = 'snassyyyVLR/LaptopedWM'

function Get-GitHubToken {
    $out = "protocol=https`nhost=github.com`n`n" | git credential fill 2>$null
    $tok = ($out | Where-Object { $_ -like 'password=*' }) -replace '^password=', ''
    if ([string]::IsNullOrWhiteSpace($tok)) { throw 'No GitHub credential in the git credential store.' }
    return $tok
}

$headers = @{
    'User-Agent'    = 'LaptopedWM-release'
    'Accept'        = 'application/vnd.github+json'
    'Authorization' = 'Bearer ' + (Get-GitHubToken)
}

$deadline = (Get-Date).AddMinutes($TimeoutMinutes)
$run = $null
while ((Get-Date) -lt $deadline) {
    $runs = Invoke-RestMethod -Uri "https://api.github.com/repos/$repo/actions/workflows/release.yml/runs?event=push&per_page=20" -Headers $headers
    $run = $runs.workflow_runs | Where-Object { $_.head_branch -eq $Tag } | Select-Object -First 1
    if ($run -and $run.status -eq 'completed') { break }
    Start-Sleep -Seconds 15
}
if (-not $run) { throw "No Release workflow run found for tag $Tag within $TimeoutMinutes minutes." }
if ($run.status -ne 'completed') { throw "Release workflow for $Tag did not complete within $TimeoutMinutes minutes ($($run.html_url))." }
if ($run.conclusion -ne 'success') { throw "Release workflow for $Tag concluded '$($run.conclusion)': $($run.html_url)" }

$rel = $null
$all = Invoke-RestMethod -Uri "https://api.github.com/repos/$repo/releases?per_page=50" -Headers $headers
$rel = $all | Where-Object { $_.tag_name -eq $Tag -and $_.draft } | Select-Object -First 1
if (-not $rel) { $rel = $all | Where-Object { $_.tag_name -eq $Tag } | Select-Object -First 1 }
if (-not $rel) { throw "No GitHub release found for tag $Tag." }
$expected = @('LaptopedWM.exe', 'LaptopedWMSetup.exe', ("LaptopedWM-v$($Tag.TrimStart('v'))-win-x64.zip"), 'SHA256SUMS.txt')
$names = @($rel.assets | ForEach-Object { $_.name })
foreach ($name in $expected) {
    if ($names -notcontains $name) { throw "Release $Tag is missing asset '$name' (has: $($names -join ', '))." }
}
if ($rel.draft) {
    $body = @{ draft = $false } | ConvertTo-Json
    $rel = Invoke-RestMethod -Method Patch -Uri "https://api.github.com/repos/$repo/releases/$($rel.id)" -Headers $headers -Body $body -ContentType 'application/json'
}
"published: $($rel.tag_name) draft=$($rel.draft) url=$($rel.html_url)"
$rel.assets | ForEach-Object { "  $($_.name) $([math]::Round($_.size / 1MB, 2)) MB" }
