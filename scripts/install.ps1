param(
    [string]$GameDir = "",
    [int]$Port = 15529,
    [switch]$SkipMcpConfig,
    [switch]$SkipSkill,
    [switch]$DryRun
)

$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)

function Find-Sts2GameDir {
    param([string]$Preferred)
    if ($Preferred -and (Test-Path (Join-Path $Preferred "data_sts2_windows_x86_64\sts2.dll"))) {
        return $Preferred
    }

    $candidates = New-Object System.Collections.Generic.List[string]
    $candidates.Add("D:\steam\steamapps\common\Slay the Spire 2")
    $candidates.Add("C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2")
    $candidates.Add("C:\Program Files\Steam\steamapps\common\Slay the Spire 2")
    $candidates.Add("D:\SteamLibrary\steamapps\common\Slay the Spire 2")
    $candidates.Add("E:\SteamLibrary\steamapps\common\Slay the Spire 2")
    $candidates.Add("F:\SteamLibrary\steamapps\common\Slay the Spire 2")

    try {
        $steamPath = (Get-ItemProperty -Path "HKCU:\Software\Valve\Steam" -Name "SteamPath" -ErrorAction SilentlyContinue).SteamPath
        if ($steamPath) {
            $steamPath = $steamPath -replace "/", "\"
            $candidates.Add((Join-Path $steamPath "steamapps\common\Slay the Spire 2"))

            $vdf = Join-Path $steamPath "steamapps\libraryfolders.vdf"
            if (Test-Path $vdf) {
                $content = Get-Content $vdf -Raw -ErrorAction SilentlyContinue
                foreach ($m in [regex]::Matches($content, '"path"\s+"([^"]+)"')) {
                    $lib = $m.Groups[1].Value -replace '\\\\', '\'
                    $candidates.Add((Join-Path $lib "steamapps\common\Slay the Spire 2"))
                }
            }
        }
    } catch { }

    foreach ($c in ($candidates | Select-Object -Unique)) {
        if ($c -and (Test-Path (Join-Path $c "data_sts2_windows_x86_64\sts2.dll"))) {
            return $c
        }
    }
    return $null
}

$ScriptDir = $PSScriptRoot

# Locate packaged Mod files (works both in release zip and in source repo)
$ModSourceCandidates = @(
    (Join-Path $ScriptDir "mods\Sts2McpTeammate"),
    (Join-Path (Split-Path -Parent $ScriptDir) "dist\Sts2McpTeammate"),
    (Join-Path $ScriptDir "dist\Sts2McpTeammate")
)
$ModSourceDir = $ModSourceCandidates | Where-Object { Test-Path (Join-Path $_ "Sts2McpTeammate.dll") } | Select-Object -First 1
if (-not $ModSourceDir) {
    throw "未找到 Sts2McpTeammate.dll。请先运行 build.ps1 或使用完整发布包。"
}

# Locate packaged Skill file
$SkillSourceCandidates = @(
    (Join-Path $ScriptDir "skill\sts2-coop-strategist\SKILL.md"),
    (Join-Path (Split-Path -Parent $ScriptDir) "skill\sts2-coop-strategist\SKILL.md")
)
$SkillSourceFile = $SkillSourceCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1

Write-Host "=====================================================" -ForegroundColor Cyan
Write-Host "  Sts2McpTeammate 一键安装向导 (《杀戮尖塔 2》AI 队友)" -ForegroundColor Cyan
Write-Host "=====================================================" -ForegroundColor Cyan
if ($DryRun) {
    Write-Host "[DryRun 模式] 仅预览将执行的操作，不会写入任何文件。" -ForegroundColor Yellow
}

# 1. Detect Game Directory
$ResolvedGameDir = Find-Sts2GameDir -Preferred $GameDir
if (-not $ResolvedGameDir) {
    Write-Host "未自动检测到《杀戮尖塔 2》安装目录。" -ForegroundColor Yellow
    if ($DryRun) {
        throw "DryRun 模式下需传入 -GameDir 参数或确保游戏已安装。"
    }
    $ResolvedGameDir = Read-Host "请输入 Slay the Spire 2 根目录（包含 data_sts2_windows_x86_64）"
    if (-not (Test-Path (Join-Path $ResolvedGameDir "data_sts2_windows_x86_64\sts2.dll"))) {
        throw "目录无效，未找到 data_sts2_windows_x86_64\sts2.dll：$ResolvedGameDir"
    }
}

Write-Host ""
Write-Host "[1/3] 游戏目录：$ResolvedGameDir" -ForegroundColor Green
$ModTargetDir = Join-Path $ResolvedGameDir "mods\Sts2McpTeammate"
Write-Host "      安装 Mod 到：$ModTargetDir"
if (-not $DryRun) {
    New-Item -ItemType Directory -Force -Path $ModTargetDir | Out-Null
    Copy-Item (Join-Path $ModSourceDir "*") $ModTargetDir -Force
}

# 2. Install Companion Skill
if (-not $SkipSkill -and $SkillSourceFile) {
    $SkillTargetDir = Join-Path $env:USERPROFILE ".gemini\config\skills\sts2-coop-strategist"
    Write-Host ""
    Write-Host "[2/3] 安装配套战术 Skill (sts2-coop-strategist)" -ForegroundColor Green
    Write-Host "      目标路径：$SkillTargetDir\SKILL.md"
    if (-not $DryRun) {
        New-Item -ItemType Directory -Force -Path $SkillTargetDir | Out-Null
        Copy-Item $SkillSourceFile (Join-Path $SkillTargetDir "SKILL.md") -Force
    }
} else {
    Write-Host ""
    Write-Host "[2/3] 跳过配套 Skill 安装。" -ForegroundColor DarkGray
}

# 3. Merge Antigravity mcp_config.json safely
if (-not $SkipMcpConfig) {
    $Endpoint = "http://127.0.0.1:$Port/mcp"
    $McpPaths = @(
        (Join-Path $env:USERPROFILE ".gemini\antigravity\mcp_config.json")
    )
    $AltMcpPath = Join-Path $env:USERPROFILE ".gemini\config\mcp_config.json"
    if (Test-Path $AltMcpPath) {
        $McpPaths += $AltMcpPath
    }

    Write-Host ""
    Write-Host "[3/3] 配置 Antigravity 原生 MCP 直连（零反代）" -ForegroundColor Green
    Write-Host "      直连地址：$Endpoint"

    foreach ($McpConfigPath in $McpPaths) {
        Write-Host "      配置文件：$McpConfigPath"
        if (-not $DryRun) {
            $McpDir = Split-Path -Parent $McpConfigPath
            New-Item -ItemType Directory -Force -Path $McpDir | Out-Null

            $rootObj = $null
            if (Test-Path $McpConfigPath) {
                Copy-Item $McpConfigPath "$McpConfigPath.bak" -Force
                $raw = Get-Content $McpConfigPath -Raw -Encoding UTF8
                if (-not [string]::IsNullOrWhiteSpace($raw)) {
                    $rootObj = $raw | ConvertFrom-Json
                }
            }
            if ($null -eq $rootObj) {
                $rootObj = [PSCustomObject]@{}
            }
            if (-not ($rootObj.PSObject.Properties.Name -contains "mcpServers") -or $null -eq $rootObj.mcpServers) {
                $rootObj | Add-Member -NotePropertyName "mcpServers" -NotePropertyValue ([PSCustomObject]@{}) -Force
            }

            $entry = [PSCustomObject]@{ url = $Endpoint }
            $rootObj.mcpServers | Add-Member -NotePropertyName "sts2-teammate" -NotePropertyValue $entry -Force

            $jsonOut = $rootObj | ConvertTo-Json -Depth 10
            [System.IO.File]::WriteAllText($McpConfigPath, $jsonOut, [System.Text.UTF8Encoding]::new($false))
            Write-Host "      已安全写入（原文件已备份至 $McpConfigPath.bak）。" -ForegroundColor DarkGreen
        }
    }
} else {
    Write-Host ""
    Write-Host "[3/3] 跳过 mcp_config.json 写入。" -ForegroundColor DarkGray
}

Write-Host ""
Write-Host "=====================================================" -ForegroundColor Cyan
Write-Host "  安装完成！游玩步骤：" -ForegroundColor Green
Write-Host "  1. 重启或刷新 Antigravity 使 MCP 配置生效"
Write-Host "  2. 启动《杀戮尖塔 2》并允许加载 Mod"
Write-Host "  3. 在主菜单点击「AI 队友 (Antigravity)」-> 启动并一键创建多人房"
Write-Host "  4. 在 Antigravity 对话中说：「连上杀戮尖塔 2 队友模式跟我一起打」"
Write-Host "  5. 局内按 F8 随时呼出/收起悬浮聊天窗，无需切出游戏！"
Write-Host "=====================================================" -ForegroundColor Cyan
