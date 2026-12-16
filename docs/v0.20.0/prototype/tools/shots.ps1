# 渲染原型页面为截图（Edge 无头）。
#
# 用法（在工作树根目录，PowerShell 7）：
#   pwsh docs/v0.20.0/prototype/tools/shots.ps1                # 全部已登记的页面
#   pwsh docs/v0.20.0/prototype/tools/shots.ps1 01-shell 02-containers
#
# 设计要点：
#   · 每张图用**独立的 profile 目录**：同一 profile 连开两个无头实例时，第二个会静默失败
#     （profile 锁），表现为「图没生成但命令退出码是 0」。
#   · 高度给够，再按背景色**裁掉底部空白**：页面高度靠猜必然要么截断要么留大片空白。
#   · 2 倍像素密度：手机壳层在聊天里被缩小显示时仍然看得清文字。

param([string[]]$Pages)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$shots = Join-Path $root 'shots'
$edge = 'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe'

if (-not (Test-Path $edge)) {
  throw "找不到 Edge：$edge"
}

# 页面登记表：宽度按「一行 3 个 390px 壳层 + 间距 + 画布内边距」算；高度给够，由裁剪收尾。
# 01、02、11 组含横屏示例（844 宽），因此画布加宽到 1800。
$registry = @(
  @{ page = '01-shell'; width = 1800; height = 4600 }
  @{ page = '02-containers'; width = 1800; height = 4300 }
  @{ page = '03-container-detail'; width = 1290; height = 4000 }
  @{ page = '04-hosts'; width = 1290; height = 2600 }
  @{ page = '05-images'; width = 1290; height = 2600 }
  @{ page = '06-volumes'; width = 1290; height = 2600 }
  @{ page = '07-networks'; width = 1290; height = 2800 }
  @{ page = '08-compose'; width = 1290; height = 2600 }
  @{ page = '09-feedback'; width = 1290; height = 4300 }
  @{ page = '10-operations'; width = 1290; height = 4300 }
  @{ page = '11-troubleshooting'; width = 1800; height = 4300 }
)

if (-not $Pages -or $Pages.Count -eq 0) {
  $Pages = $registry | ForEach-Object { $_.page }
}

New-Item -ItemType Directory -Force -Path $shots | Out-Null
Add-Type -AssemblyName System.Drawing

function Get-TrimmedBitmap {
  param([string]$Path, [int]$Pad = 80)

  $src = [System.Drawing.Bitmap]::FromFile($Path)
  $w = $src.Width
  $h = $src.Height
  $bg = $src.GetPixel(0, 0)

  # 自下而上找第一行「不是纯背景」的内容行（每 4 像素采样一次即可）
  $last = 0
  for ($y = $h - 1; $y -ge 0; $y--) {
    $rowHasContent = $false
    for ($x = 0; $x -lt $w; $x += 4) {
      $c = $src.GetPixel($x, $y)
      if ([Math]::Abs($c.R - $bg.R) -gt 3 -or [Math]::Abs($c.G - $bg.G) -gt 3 -or [Math]::Abs($c.B - $bg.B) -gt 3) {
        $rowHasContent = $true
        break
      }
    }
    if ($rowHasContent) { $last = $y; break }
  }

  $newH = [Math]::Min($h, $last + 1 + $Pad)
  $dst = New-Object System.Drawing.Bitmap($w, $newH)
  $g = [System.Drawing.Graphics]::FromImage($dst)
  $g.Clear($bg)
  $g.DrawImage(
    $src,
    (New-Object System.Drawing.Rectangle(0, 0, $w, $newH)),
    (New-Object System.Drawing.Rectangle(0, 0, $w, $newH)),
    [System.Drawing.GraphicsUnit]::Pixel
  )
  $g.Dispose()
  $src.Dispose()
  return $dst
}

foreach ($page in $Pages) {
  $entry = $registry | Where-Object { $_.page -eq $page } | Select-Object -First 1
  if (-not $entry) { throw "未登记的页面：$page（请在 shots.ps1 的 registry 里加一行）" }

  $html = Join-Path $root "$page.html"
  if (-not (Test-Path $html)) { throw "找不到页面：$html" }

  $out = Join-Path $shots "$page.png"
  $profile = Join-Path $env:TEMP ("edge-shot-{0}-{1}" -f $page, [guid]::NewGuid().ToString('N'))
  $url = 'file:///' + ($html -replace '\\', '/')

  & $edge `
    --headless=new `
    --disable-gpu `
    --hide-scrollbars `
    --force-device-scale-factor=2 `
    "--window-size=$($entry.width),$($entry.height)" `
    "--user-data-dir=$profile" `
    --virtual-time-budget=3000 `
    "--screenshot=$out" `
    $url | Out-Null

  if (-not (Test-Path $out)) { throw "截图失败（Edge 未产出文件）：$page" }

  $trimmed = Get-TrimmedBitmap -Path $out
  $trimmed.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)
  $w = $trimmed.Width
  $h = $trimmed.Height
  $trimmed.Dispose()

  $info = Get-Item $out
  "{0,-22} {1,9:N0} bytes  {2}x{3}" -f $page, $info.Length, $w, $h
}
