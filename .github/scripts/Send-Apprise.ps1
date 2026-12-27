$ErrorActionPreference = 'Stop'

function Get-PublicChanges {
    $internal = '/actions/runs/|^\s*(?:##\[|::|\[)?(?:debug|trace|调试日志|审批链接)\b'
    if ($env:CHANNEL -in 'release', 'canary') {
        $path = if ($env:CHANNEL -eq 'release') { 'CHANGELOG_RELEASE.md' } else { 'CHANGELOG.md' }
        $lines = @(Get-Content -LiteralPath $path -Encoding utf8)
        $text = ($lines -notmatch $internal) -join "`n"
        $text = $text -replace '(?m)^#{1,6} +', '' -replace '(?m)^[-*] +', '• '
        return ($text -replace '(?m)^---\s*', '').Trim()
    }

    # Keep user-facing changes only. Never forward the release body with its run URL.
    $items = foreach ($subject in (ConvertFrom-Json -InputObject $env:CHANGES)) {
        if ($subject -match '^\w+\((ci|build|actions)\)') { continue }
        if ($subject -match '^(feat|fix|perf|revert|ui)(\([^)]+\))?!?[:：]\s*(.+)$') {
            $change = $Matches[3]
            if ($change -notmatch $internal) { "• $change" }
        }
    }
    if (!$items) { return '本次为例行测试版更新，欢迎体验并反馈问题。' }
    return ($items | Select-Object -First 5) -join "`n"
}

try {
    if (!$env:APPRISE_PASSWORD) {
        Write-Host '::warning::未配置 APPRISE_PASSWORD，跳过 QQ 通知。'
        return
    }
    $channel = switch ($env:CHANNEL) {
        'release'        { '正式版' }
        'canary'         { 'Canary 测试版' }
        'nightly-signed' { 'Nightly 签名版' }
        'nightly'        { 'Nightly 未签名版' }
        default          { throw 'Unknown channel' }
    }
    $repo = "$env:GITHUB_SERVER_URL/$env:GITHUB_REPOSITORY"
    $project = ($env:GITHUB_REPOSITORY -split '/')[-1]
    $heading = "$project $channel $env:VERSION"
    if ($env:TAG -eq 'dev') {
        $title = '🔔 新版本等待发布审批'
        $author = git log -1 --format=%an
        if (!$author) { $author = $env:GITHUB_ACTOR }
        $body = @(
            $heading
            '请在 SignPath 同意 x64 和 arm64 的签名请求。'
            "提交者　$author"
            "提交　$($env:GITHUB_SHA.Substring(0, 8))"
            "审批链接　$repo/actions/runs/$env:GITHUB_RUN_ID"
        )
    } elseif ($env:TAG -eq 'public') {
        $title = if ($env:CHANNEL -eq 'release') { '🎉 新版本正式发布' } else { "📦 $channel 已更新" }
        $url = switch ($env:CHANNEL) {
            'nightly'        { "$repo/releases/tag/actions-build" }
            'nightly-signed' { "$repo/releases/tag/actions-build-signed" }
            default          { 'https://hyplayer.raspberrykan.dev' }
        }
        $body = @(
            $heading
            if ($env:CHANNEL -ne 'release') { '测试版本可能不稳定，建议日常使用正式版。' }
            ''
            '📝 本次更新'
            Get-PublicChanges
            ''
            "📥 下载地址　$url"
        )
    } else {
        throw 'Unknown notification target'
    }

    $payload = @{ tag = $env:TAG; title = $title; body = $body -join "`n" } | ConvertTo-Json -Compress
    $password = ConvertTo-SecureString $env:APPRISE_PASSWORD -AsPlainText -Force
    $request = @{
        Uri = 'https://apprise.kengwang.com.cn/notify/github-actions'
        Method = 'POST'
        Authentication = 'Basic'
        Credential = [pscredential]::new('github', $password)
        ContentType = 'application/json'
        Body = [Text.Encoding]::UTF8.GetBytes($payload)
        ConnectionTimeoutSeconds = 10
        OperationTimeoutSeconds = 15
        MaximumRedirection = 0
        SkipHttpErrorCheck = $true
    }
    $response = Invoke-WebRequest @request
    if ($response.StatusCode -lt 200 -or $response.StatusCode -ge 300) {
        Write-Host "::warning::Apprise 通知失败，HTTP $([int]$response.StatusCode)。"
        return
    }
    # Only successful sends leave a marker for actions/cache.
    Set-Content -LiteralPath .apprise-sent -Value 'sent'
} catch {
    # Exception text and response bodies can contain request details.
    Write-Host '::warning::Apprise 通知未完成，请检查服务连接和通知配置。'
}
