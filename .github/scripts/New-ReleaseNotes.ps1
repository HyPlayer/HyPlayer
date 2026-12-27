$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = "$env:GITHUB_SERVER_URL/$env:GITHUB_REPOSITORY"
$head = git rev-parse HEAD
$intro = $env:INTRO
if ($env:CHANGELOG) {
    $intro = Get-Content -LiteralPath $env:CHANGELOG -Raw -Encoding utf8
}

# Read the old nightly tag before it moves. Compare immutable SHAs in the notes.
$base = $null
if ($env:NIGHTLY -eq 'true' -and (git tag --list $env:TAG)) {
    $previous = git rev-parse "refs/tags/$env:TAG^{commit}"
    $common = git merge-base $previous $head
    if ($common -eq $head -and $head -ne $previous) {
        Write-Host 'A newer commit has already been published to this channel.'
        'skip=true' >> $env:GITHUB_OUTPUT
        return
    }
    if ($common -eq $previous) {
        $base = $previous
    }
}

# Versioned builds, new channels and branch changes start at a reachable version tag.
if (!$base) {
    $version = git describe --tags --match '[0-9]*.[0-9]*.[0-9]*' --exclude $env:TAG --abbrev=0 --always HEAD
    if ($version -match '^\d+\.') {
        $base = $version
    }
}

$range = if ($base) { "$base..$head" } else { $head }
$history = if ($base) { "$repo/compare/$base...$head" } else { "$repo/commits/$head" }
$limit = 50
$commits = @(git log -n ($limit + 1) --format='%H%x09%s' $range --)
$subjects = [System.Collections.Generic.List[string]]::new()
$notes = @(
    $intro.TrimEnd()
    ''
    '## 提交记录'
    ''
    "[构建 #$env:GITHUB_RUN_NUMBER]($repo/actions/runs/$env:GITHUB_RUN_ID) · [完整提交记录]($history)"
    ''
    if (!$commits.Count) {
        '本次构建没有新增提交。'
    } elseif ($commits.Count -gt $limit) {
        "仅显示最近 $limit 条提交。"
        ''
    }
    foreach ($commit in ($commits | Select-Object -First $limit)) {
        $sha, $subject = $commit -split "`t", 2
        if ($subject.Length -gt 240) {
            $subject = $subject.Substring(0, 240) + '…'
        }
        $subjects.Add($subject)
        $subject = $subject -replace '([\\`*_{}\[\]<>~|])', '\$1'
        "- [$($sha.Substring(0, 8))]($repo/commit/$sha) $subject"
    }
)
$notes | Set-Content -LiteralPath release-notes.md -Encoding utf8

# Capture the same range before the nightly tag moves, without build links or SHAs.
if ($env:NIGHTLY -eq 'true') {
    "nightly_changes=$(ConvertTo-Json -InputObject $subjects -Compress)" >> $env:GITHUB_OUTPUT
}
