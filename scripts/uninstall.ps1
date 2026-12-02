param(
    [string]$GameDir = "",
    [switch]$KeepSkill,
    [switch]$KeepMcpConfig,
    [switch]$DryRun
)

$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)

function Find-Sts2GameDir {
    param([string]$Preferred)
    if ($Preferred -and (Test-Path (Join-Path $Preferred "data_sts2_windows_x86_64\sts2.dll"))) {
        return $Preferred
    }

    $candidates = @(
        "D:\steam\steamapps\common\Slay the Spire 2",
        "C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2",
        "C:\Program Files\Steam\steamapps\common\Slay the Spire 2",
        "D:\SteamLibrary\steamapps\common\Slay the Spire 2",
        "E:\SteamLibrary\steamapps\common\Slay the Spire 2"
    )
    foreach ($c in $candidates) {
        if (Test-Path (Join-Path $c "data_sts2_windows_x86_64\sts2.dll")) { return $c }
    }
    return $null
}

Write-Host "=====================================================" -ForegroundColor Yellow
Write-Host "  Sts2McpTeammate 一键卸载工具" -ForegroundColor Yellow
Write-Host "=====================================================" -ForegroundColor Yellow
if ($DryRun) {
    Write-Host "[DryRun 模式] 仅预览将移除的路径，不会删除任何文件。" -ForegroundColor Cyan
}

# 1. Remove Mod from Game Dir
$ResolvedGameDir = Find-Sts2GameDir -Preferred $GameDir
if ($ResolvedGameDir) {
    $ModDir = Join-Path $ResolvedGameDir "mods\Sts2McpTeammate"
    if (Test-Path $ModDir) {
        Write-Host "[1/3] 移除 Mod 目录：$ModDir" -ForegroundColor Green
        if (-not $DryRun) { Remove-Item $ModDir -Recurse -Force }
    } else {
        Write-Host "[1/3] 游戏目录中未发现已安装的 Sts2McpTeammate。" -ForegroundColor DarkGray
    }
} else {
    Write-Host "[1/3] 未自动找到游戏目录（可使用 -GameDir 手动指定）。" -ForegroundColor DarkGray
}

# 2. Remove Skill
if (-not $KeepSkill) {
    $SkillDir = Join-Path $env:USERPROFILE ".gemini\config\skills\sts2-coop-strategist"
    if (Test-Path $SkillDir) {
        Write-Host "[2/3] 移除配套 Skill：$SkillDir" -ForegroundColor Green
        if (-not $DryRun) { Remove-Item $SkillDir -Recurse -Force }
    } else {
        Write-Host "[2/3] 未发现 sts2-coop-strategist Skill。" -ForegroundColor DarkGray
    }
}

# 3. Remove sts2-teammate from mcp_config.json
if (-not $KeepMcpConfig) {
    $McpPaths = @(
        (Join-Path $env:USERPROFILE ".gemini\antigravity\mcp_config.json"),
        (Join-Path $env:USERPROFILE ".gemini\config\mcp_config.json")
    )
    foreach ($McpConfigPath in $McpPaths) {
        if (Test-Path $McpConfigPath) {
            $raw = Get-Content $McpConfigPath -Raw -Encoding UTF8
            if (-not [string]::IsNullOrWhiteSpace($raw)) {
                $rootObj = $raw | ConvertFrom-Json
                if ($rootObj.mcpServers -and ($rootObj.mcpServers.PSObject.Properties.Name -contains "sts2-teammate")) {
                    Write-Host "[3/3] 从 $McpConfigPath 移除 sts2-teammate 条目" -ForegroundColor Green
                    if (-not $DryRun) {
                        Copy-Item $McpConfigPath "$McpConfigPath.uninstall.bak" -Force
                        $rootObj.mcpServers.PSObject.Properties.Remove("sts2-teammate")
                        $jsonOut = $rootObj | ConvertTo-Json -Depth 10
                        [System.IO.File]::WriteAllText($McpConfigPath, $jsonOut, [System.Text.UTF8Encoding]::new($false))
                    }
                } else {
                    Write-Host "[3/3] $McpConfigPath 中不含 sts2-teammate 条目。" -ForegroundColor DarkGray
                }
            }
        }
    }
}

Write-Host ""
Write-Host "卸载清理完成。" -ForegroundColor Green
