<#
.SYNOPSIS
  在 feature/paid-options 分支上啟動後端，保證不會連到正式資料庫。

.DESCRIPTION
  為什麼一定要用這支：正式資料庫的連線字串存在開發機的 .NET User Secrets 裡，
  同一個 repo 開出來的每個 worktree 都讀得到。直接 dotnet run 或在 VS 按啟動，
  不管付費功能開不開，都會連到正式 Supabase。

  這支在啟動指令上帶 --ConnectionStrings:DefaultConnection= （空值），
  只對這一次啟動有效：不寫任何檔案、不改 User Secrets、不改系統或使用者環境變數。
  同樣的方式也清空會連到外部服務的金鑰（開發機的 User Secrets 裡都是真的值）：
  Media:ServiceKey（正式 Supabase Storage）、Smtp:Password 與 Brevo:ApiKey（寄信）、
  Ai:ApiKey（OpenAI）、Push:FirebaseServiceAccountJsonBase64（推播）。
  付費功能開著時，後端的 PaidOptionsSafety 會再檢查一次，漏了任何一把就拒絕啟動。

  檔案模式的資料寫在 backend\Data.paid-local（不進版控），不會改到 backend\Data。
  命令列在 .NET 設定裡優先順序最高，蓋得過 User Secrets；連線字串是空的，
  後端就改用檔案模式，寫進上面說的 backend\Data.paid-local。

  為什麼不用環境變數：Windows 上把環境變數設成空字串等於刪掉它，蓋不過 User Secrets。

  品管驗收與截圖一律用這支啟動。

.PARAMETER PaidOff
  付費功能關閉。用來驗證「關閉時跟 main 完全一樣」。不加就是開啟＋假金流。

.PARAMETER Port
  預設 5100，不跟 main 平常用的 5000 衝突。

.EXAMPLE
  .\scripts\paid-local.ps1
  .\scripts\paid-local.ps1 -PaidOff
#>
param(
    [switch]$PaidOff,
    [int]$Port = 5100
)

$ErrorActionPreference = 'Stop'

$worktree = Split-Path -Parent $PSScriptRoot
$project = Join-Path $worktree 'backend\backend.csproj'
if (-not (Test-Path $project)) {
    throw "找不到 $project，請從 worktree 裡執行這支腳本"
}

$branch = (git -C $worktree rev-parse --abbrev-ref HEAD).Trim()
if ($branch -ne 'feature/paid-options') {
    throw "目前分支是 $branch，這支只給 feature/paid-options 用"
}

$paid = if ($PaidOff) { 'false' } else { 'true' }

# 開賣日設成今天：開賣 90 天內開始訂閱的人鎖價，本機要能測到「有鎖價」的畫面
$launchedAt = (Get-Date).Date.ToString('yyyy-MM-dd')

# 檔案模式的資料放在不受 git 追蹤的 Data.paid-local（見 .gitignore）。
# 第一次用的時候從 backend\Data 複製一份當起點，之後的假購買、測試帳號都只寫在這裡，
# 不會改到 backend\Data 底下有進版控的檔案。
$dataDir = Join-Path $worktree 'backend\Data.paid-local'
if (-not (Test-Path $dataDir)) {
    New-Item -ItemType Directory -Path $dataDir | Out-Null
    Copy-Item (Join-Path $worktree 'backend\Data\*.json') $dataDir
    Write-Host "已建立 $dataDir（從 backend\Data 複製）"
    # backend\Data 的 users.json 是舊格式，後端讀不到 id、牌堆會是空的；順便補上配對卡要顯示的欄位。
    # 之後要讓牌堆重新發，手動再跑一次：node scripts/paid-local-reset-matches.mjs
    node (Join-Path $worktree 'scripts\paid-local-reset-matches.mjs')
}

Write-Host "分支：$branch"
Write-Host "資料：JSON 檔案（$dataDir），不連任何資料庫，不改版控裡的檔案"
Write-Host "付費功能：$(if ($PaidOff) { '關閉（應與 main 完全相同）' } else { '開啟，假金流' })"
Write-Host "網址：http://localhost:$Port"
Write-Host "外部服務：圖片存本機、不寄信、不送 OpenAI、不發推播"
Write-Host ''

# --no-launch-profile：不吃 launchSettings.json，所有設定都在這一行看得到
dotnet run --project $project --no-launch-profile -- `
    --environment Development `
    --urls "http://localhost:$Port" `
    --ConnectionStrings:DefaultConnection= `
    --PaidOptions:Enabled=$paid `
    --PaidOptions:Provider=Fake `
    --PaidOptions:LaunchedAt=$launchedAt `
    --Storage:JsonDataPath=Data.paid-local `
    --Media:ServiceKey= `
    --Smtp:Password= `
    --Brevo:ApiKey= `
    --Ai:ApiKey= `
    --Push:FirebaseServiceAccountJsonBase64=
