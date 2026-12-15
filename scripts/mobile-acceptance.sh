#!/usr/bin/env bash
# 0.20.0 移动端适配 · 最终验收（串行）
#
# ⚠️ **必须串行**：并发跑 vitest / vite 会互相干扰（.vite 缓存、端口、dist/），
# 曾经出现过「一个代理在 build、另一个在跑测试」导致双方都报错。
#
# 用法（在 Linux 侧）：
#   bash scripts/mobile-acceptance.sh            # 全量
#   bash scripts/mobile-acceptance.sh checks     # 只跑 lint / tsc / test
#   bash scripts/mobile-acceptance.sh build      # 只跑生产构建
#   bash scripts/mobile-acceptance.sh shots      # 只拍截图
set -uo pipefail

# ⚠️ 仓库根由脚本自身位置推导，不写死绝对路径：
#    写死会在 worktree 被回收后指向不存在的目录，且换机器就失效。
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
UI="$ROOT/src/Whalefleet.UI"
OUT="${OUT:-/tmp/wf-acceptance}"
DEV="${DEV:-http://127.0.0.1:30133}"
export PATH="$HOME/.nvm/versions/node/v26.13.1/bin:/usr/bin:/bin:$PATH"

mkdir -p "$OUT"
cd "$UI"

mode="${1:-all}"

# ── 0. 触控目标探针（批次 D3c）──────────────────────────────────────────────
#
# ⚠️ **口径在 `scripts/mobile-touch-rules.mjs` 里**（豁免名单 + 祖先规则），
# 探针从那里生成表达式 ⇒ 口径只有一处，
# 不会出现「这次按 A 尺子量、下次按 B 尺子量」。
PROBE=""
if [ -f "$ROOT/scripts/mobile-touch-probe.mjs" ]; then
  PROBE="$(node "$ROOT/scripts/mobile-touch-probe.mjs")"
fi

# ── 1. 静态检查 ────────────────────────────────────────────────────────────
if [ "$mode" = "all" ] || [ "$mode" = "checks" ]; then
  echo "=== lint ==="
  pnpm lint 2>&1 | tail -20
  echo "lint exit=$?"

  echo "=== vue-tsc（真实类型检查，注意 pnpm typecheck 是空跑）==="
  npx vue-tsc -p tsconfig.app.json --noEmit 2>&1 | grep -E "^src/" | sort > /tmp/tsc-final.txt
  # 基线：src 21 条既存错误（node_modules 另有 1 条，不计入 src）
  echo "src 类型错误数: $(wc -l < /tmp/tsc-final.txt)（基线 21）"
  cut -d'(' -f1 /tmp/tsc-final.txt | sort | uniq -c | sort -rn

  echo "=== vitest ==="
  pnpm test 2>&1 | tail -25
fi

# ── 2. 生产构建 ────────────────────────────────────────────────────────────
if [ "$mode" = "all" ] || [ "$mode" = "build" ]; then
  echo "=== pnpm build ==="
  pnpm build 2>&1 | tail -20
  echo "build exit=$?"
fi

# ── 3. 截图矩阵 ────────────────────────────────────────────────────────────
if [ "$mode" = "all" ] || [ "$mode" = "shots" ]; then
  cd "$ROOT"
  shoot() { # shoot <文件名> <路径> <宽度> <高度> [额外参数]
    local name="$1" path="$2" w="$3" h="$4"; shift 4
    # ⚠️ `--probe` 用落盘探针（口径见 scripts/mobile-touch-rules.mjs），
    # 不要再写临时表达式——每页的触控目标与溢出数字都出自同一把尺子。
    node scripts/mobile-shot.mjs "$DEV$path" "$OUT/$name.png" \
      --width "$w" --height "$h" --mock default --user admin --reset-storage "$@" \
      ${PROBE:+--probe "$PROBE"} \
      2>&1 | grep -E "^saved|^metrics|Error" | sed "s/^/[$name] /"
  }

  # 宽度矩阵：320 / 390 / 639 / 1023 / 1024 走手机布局（1023 与 1024 用粗指针）
  for w in 320 390 639; do
    shoot "containers-$w" "/hosts/local/containers" "$w" 844
  done
  shoot "containers-1023-coarse" "/hosts/local/containers" 1023 768 --coarse
  shoot "containers-1024-coarse" "/hosts/local/containers" 1024 768 --coarse
  shoot "containers-640-fine" "/hosts/local/containers" 640 900
  shoot "containers-768-fine" "/hosts/local/containers" 768 900 --desktop
  shoot "containers-1280" "/hosts/local/containers" 1280 800 --desktop

  # 1000 行（bulk 场景）：手机只渲染窗口与缓冲行，桌面分组走页长回落
  node scripts/mobile-shot.mjs "$DEV/hosts/local/containers" "$OUT/containers-bulk-390.png" \
    --width 390 --height 844 --mock bulk --user admin --reset-storage \
    2>&1 | grep -E "^saved|^metrics|Error" | sed "s/^/[containers-bulk-390] /"
  node scripts/mobile-shot.mjs "$DEV/hosts/local/containers" "$OUT/containers-bulk-1280.png" \
    --width 1280 --height 800 --desktop --mock bulk --user admin --reset-storage \
    2>&1 | grep -E "^saved|^metrics|Error" | sed "s/^/[containers-bulk-1280] /"

  # 容器详情四标签（概览 / 日志 / 终端 / 文件）
  CID="a1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6e7f8a9b0c1d2e3f4a5b6c7d8e9f0a1b2"
  for tab in inspect logs terminal files; do
    shoot "m390-container-$tab" "/hosts/local/containers/$CID/$tab" 390 844
  done

  # 其余页面（390 与 1280 两档）
  for path in "/overview" "/hosts" "/hosts/local/images" "/hosts/local/volumes" \
              "/hosts/local/networks" "/hosts/local/composes" "/manage" "/activity/logs"; do
    slug="$(echo "$path" | tr '/' '-' | sed 's/^-//;s/^$/overview/')"
    shoot "m390-$slug" "$path" 390 844
    shoot "d1280-$slug" "$path" 1280 800 --desktop
  done

  echo "截图目录: $OUT"
  ls -1 "$OUT" | wc -l
fi
