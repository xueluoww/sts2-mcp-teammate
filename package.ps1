param(
    [string]$GameDir = "D:\steam\steamapps\common\Slay the Spire 2",
    [switch]$SkipBuild
)

$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)

$Root = $PSScriptRoot
$ManifestPath = Join-Path $Root "Sts2McpTeammate.json"
$Manifest = Get-Content $ManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$Version = $Manifest.version

if (-not $SkipBuild) {
    Write-Host "[1/3] 编译 Sts2McpTeammate v$Version ..." -ForegroundColor Cyan
    & (Join-Path $Root "build.ps1") -GameDir $GameDir
}

$ReleaseRoot = Join-Path $Root "release"
$BundleName = "Sts2McpTeammate-v$Version"
$BundleDir = Join-Path $ReleaseRoot $BundleName
$ZipPath = Join-Path $ReleaseRoot "$BundleName.zip"

Write-Host "[2/3] 整理发布目录：$BundleDir" -ForegroundColor Cyan
if (Test-Path $BundleDir) { Remove-Item $BundleDir -Recurse -Force }
if (Test-Path $ZipPath) { Remove-Item $ZipPath -Force }

$ModOutDir = Join-Path $BundleDir "mods\Sts2McpTeammate"
$SkillOutDir = Join-Path $BundleDir "skill\sts2-coop-strategist"
New-Item -ItemType Directory -Force -Path $ModOutDir | Out-Null
New-Item -ItemType Directory -Force -Path $SkillOutDir | Out-Null

# Copy compiled mod files
Copy-Item (Join-Path $Root "dist\Sts2McpTeammate\Sts2McpTeammate.dll") $ModOutDir -Force
Copy-Item (Join-Path $Root "dist\Sts2McpTeammate\Sts2McpTeammate.json") $ModOutDir -Force
Copy-Item (Join-Path $Root "dist\Sts2McpTeammate\Sts2McpTeammate.pdb") $ModOutDir -Force

# Copy companion skill (prefer global skill if newer, fallback to repo copy)
$GlobalSkill = Join-Path $env:USERPROFILE ".gemini\config\skills\sts2-coop-strategist\SKILL.md"
$RepoSkill = Join-Path $Root "skill\sts2-coop-strategist\SKILL.md"
if (Test-Path $GlobalSkill) {
    Copy-Item $GlobalSkill $RepoSkill -Force
}
Copy-Item $RepoSkill (Join-Path $SkillOutDir "SKILL.md") -Force

# Copy installer / uninstaller scripts with UTF-8 BOM so Windows PowerShell 5.1 always parses Chinese strings cleanly
$utf8Bom = [System.Text.UTF8Encoding]::new($true)
$utf8NoBom = [System.Text.UTF8Encoding]::new($false)
foreach ($psName in @("install.ps1", "uninstall.ps1")) {
    $srcPs = Join-Path $Root "scripts\$psName"
    $psText = [System.IO.File]::ReadAllText($srcPs, [System.Text.Encoding]::UTF8)
    [System.IO.File]::WriteAllText($srcPs, $psText, $utf8Bom)
    [System.IO.File]::WriteAllText((Join-Path $BundleDir $psName), $psText, $utf8Bom)
}
Copy-Item (Join-Path $Root "README.md") (Join-Path $BundleDir "README.md") -Force
Copy-Item (Join-Path $Root "test_mcp.py") (Join-Path $BundleDir "test_mcp.py") -Force

# Write CRLF UTF-8 (no BOM) batch wrappers for clean Windows cmd.exe double-click
$installBat = "@echo off`r`nchcp 65001 >nul`r`ntitle Sts2McpTeammate v$Version Install`r`npowershell -NoProfile -ExecutionPolicy Bypass -File `"%~dp0install.ps1`" %*`r`necho.`r`npause`r`n"
$uninstallBat = "@echo off`r`nchcp 65001 >nul`r`ntitle Sts2McpTeammate v$Version Uninstall`r`npowershell -NoProfile -ExecutionPolicy Bypass -File `"%~dp0uninstall.ps1`" %*`r`necho.`r`npause`r`n"
[System.IO.File]::WriteAllText((Join-Path $BundleDir "一键安装.bat"), $installBat, $utf8NoBom)
[System.IO.File]::WriteAllText((Join-Path $BundleDir "一键卸载.bat"), $uninstallBat, $utf8NoBom)

# Write quick-start plain text note
$quickGuide = @"
============================================================
  Sts2McpTeammate v$Version — 《杀戮尖塔 2》原生 MCP AI 队友
============================================================

【方式一：一键自动安装（推荐）】
  直接双击运行：一键安装.bat
  脚本会自动完成：
    1. 自动识别 Steam《杀戮尖塔 2》安装目录并安装 Mod
    2. 安装配套协作打牌策略 Skill (sts2-coop-strategist)
    3. 自动备份并合并写入 Antigravity 的 mcp_config.json（零反代直连）

【方式二：纯手动安装】
  1. 将本包内的 mods\Sts2McpTeammate 整个文件夹复制到：
     <Slay the Spire 2 安装目录>\mods\Sts2McpTeammate\
  2. 将 skill\sts2-coop-strategist 文件夹复制到：
     %USERPROFILE%\.gemini\config\skills\sts2-coop-strategist\
  3. 在 %USERPROFILE%\.gemini\antigravity\mcp_config.json 中添加：
     {
       "mcpServers": {
         "sts2-teammate": {
           "url": "http://127.0.0.1:15529/mcp"
         }
       }
     }

【开始游玩】
  1. 重启或刷新 Antigravity，然后启动《杀戮尖塔 2》并允许加载 Mod
  2. 在游戏主菜单点击「AI 队友 (Antigravity)」->「启动并一键创建多人房」
  3. 在 Antigravity 对话中说：“连上杀戮尖塔 2 队友模式跟我一起打”
  4. 局内按 F8 随时展开/收起悬浮聊天窗（Shift+F8 隐藏，Esc 退出输入）
  5. 支持 2~3 名真人好友 + 1 个 Antigravity 联机（你当房主即可，好友免装 Mod）

【卸载】
  双击运行：一键卸载.bat
"@
[System.IO.File]::WriteAllText((Join-Path $BundleDir "安装说明.txt"), ($quickGuide -replace "`r?`n", "`r`n"), $utf8NoBom)

Write-Host "[3/3] 压缩发布包：$ZipPath" -ForegroundColor Cyan
Compress-Archive -Path $BundleDir -DestinationPath $ZipPath -Force

$zipSizeKB = [Math]::Round((Get-Item $ZipPath).Length / 1KB, 1)
Write-Host ""
Write-Host "打包完成！" -ForegroundColor Green
Write-Host "  发布目录：$BundleDir"
Write-Host "  压缩包：  $ZipPath ($zipSizeKB KB)"
