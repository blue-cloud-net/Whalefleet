#!/bin/sh
# ============================================================================
# 宿主机指标采集预检（0.19.0）
#
# ## 用法
#   · 由 `make docker-up-metrics` **source**（不是独立执行）：
#     它把解析后的 HOST_METRICS_* 变量 export 出去，供**同一条 recipe**里的
#     `docker compose` 使用。compose 的插值优先级是
#     **进程环境 > --env-file > 文件内默认值**——所以 export 出来的值
#     一定压得住 deployments/.env 里的同名项。
#   · 也可以独立执行做一次干跑（不启动任何容器）：
#         sh scripts/host-metrics-preflight.sh
#     只打印将要使用的配置。
#
# ## 为什么需要预检
#   · **探针目录必须已存在**：compose 里的 bind mount 刻意用了
#     `create_host_path: false`——源路径不存在时 docker 直接报错，
#     而报错只有一行 mount 信息，看不出是哪一步配错了。
#   · **探针目录必须与 Docker 数据根目录同一文件系统**：磁盘使用率走 statvfs，
#     取的是**该路径所在文件系统**的容量口径。跨文件系统时，界面上的百分比
#     是另一个盘的数字——看起来正常，实际上答非所问。
#     ⚠️ 这项检查**平台侧做不了**：容器里看不到宿主的目录树，
#        只能在部署时用 stat 的设备号比对（同一文件系统 ⇒ 同一 st_dev）。
#   · **Docker 根目录要与引擎自报的一致**：平台侧拿配置的根目录和
#     `/info` 自报的 DockerRootDir 比对，不一致就把磁盘项标成 path-mismatch。
#
# ## 输入（环境变量；缺省时依次回退到 .env → 自动推导）
#   HOST_METRICS_DISK_PROBE   磁盘探针目录（宿主路径）
#   HOST_METRICS_DOCKER_ROOT  Docker 数据根目录（宿主路径）
#   HOST_METRICS_HOST_NAME    采集目标主机名（默认 local）
#   HOST_METRICS_SOCKET       期望端点（默认 /var/run/docker.sock）
#   HOST_METRICS_NIC          参与统计的网卡名（留空按默认规则聚合）
#
#   WHALEFLEET_ENV_FILE       .env 路径（回退来源；默认 deployments/.env）
#   WHALEFLEET_DATA_DIR       仓库数据目录（探针候选之一）
# ============================================================================

ENV_FILE="${WHALEFLEET_ENV_FILE:-}"
DATA_DIR="${WHALEFLEET_DATA_DIR:-}"

# 独立执行时（不经 make）也要知道 .env 在哪：按脚本自身位置推。
if [ -z "$ENV_FILE" ]; then
	ENV_FILE="$(CDPATH= cd -- "$(dirname -- "$0")/../deployments" 2>/dev/null && pwd)/.env"
fi
if [ -z "$DATA_DIR" ]; then
	DATA_DIR="$(CDPATH= cd -- "$(dirname -- "$0")/.." 2>/dev/null && pwd)/data"
fi

# ---------- 从 .env 读一个键 ----------
# ⚠️ 只在环境变量**没给**时回退：环境变量（含 make 传下来的）优先。
read_env_file() {
	[ -n "$ENV_FILE" ] || return 0
	[ -f "$ENV_FILE" ] || return 0

	sed -n "s/^$1=//p" "$ENV_FILE" 2>/dev/null | head -n 1 | tr -d "\"' "
}

resolve() {
	# $1 = 变量名；环境变量优先，其次 .env
	eval "current=\${$1:-}"
	if [ -z "$current" ]; then
		current="$(read_env_file "$1")"
	fi
	printf '%s' "$current"
}

HOST_METRICS_DISK_PROBE="$(resolve HOST_METRICS_DISK_PROBE)"
HOST_METRICS_DOCKER_ROOT="$(resolve HOST_METRICS_DOCKER_ROOT)"
HOST_METRICS_HOST_NAME="$(resolve HOST_METRICS_HOST_NAME)"
HOST_METRICS_SOCKET="$(resolve HOST_METRICS_SOCKET)"
HOST_METRICS_NIC="$(resolve HOST_METRICS_NIC)"

# ---------- 引擎自报的 Docker 数据根目录 ----------
# ⚠️ 平台侧比对的是**引擎自报值**（容器内 `/info` 的 DockerRootDir），
#    不是我们猜的值——这里取的是同一个来源，因此两者天然一致
#    （除非部署者手动改了 HOST_METRICS_DOCKER_ROOT）。
engine_root="$(docker info --format '{{.DockerRootDir}}' 2>/dev/null || true)"

if [ -z "$engine_root" ]; then
	echo "❌ 读不到 Docker 数据根目录（docker info 失败或 docker 不可用）" >&2
	exit 1
fi

engine_dev="$(stat -c %d "$engine_root" 2>/dev/null || true)"

# ---------- 配置的 Docker 数据根目录 ----------
if [ -z "$HOST_METRICS_DOCKER_ROOT" ]; then
	HOST_METRICS_DOCKER_ROOT="$engine_root"
elif [ "$HOST_METRICS_DOCKER_ROOT" != "$engine_root" ]; then
	echo "⚠️ HOST_METRICS_DOCKER_ROOT=$HOST_METRICS_DOCKER_ROOT 与引擎自报的 $engine_root 不一致" >&2
	echo "   平台侧会据此把磁盘项标为 path-mismatch（磁盘使用率显示为缺值）" >&2
fi

# ---------- 磁盘探针目录 ----------
probe="$HOST_METRICS_DISK_PROBE"

if [ -z "$probe" ]; then
	# 自动推导：候选按「仓库数据目录 → /var/tmp → /var/lib」排列，
	# 逐个筛掉「父目录不可写」与「不在同一文件系统」的。
	for candidate in \
		"${DATA_DIR:+$DATA_DIR/host-metrics/disk-probe}" \
		"/var/tmp/whalefleet-disk-probe" \
		"/var/lib/whalefleet-disk-probe"
	do
		[ -n "$candidate" ] || continue

		parent="$(dirname "$candidate")"
		[ -d "$parent" ] || continue
		[ -w "$parent" ] || continue

		mkdir -p "$candidate" 2>/dev/null || continue

		[ "$(stat -c %d "$candidate" 2>/dev/null)" = "$engine_dev" ] || {
			rmdir "$candidate" 2>/dev/null
			continue
		}

		probe="$candidate"
		break
	done

	if [ -z "$probe" ]; then
		echo "❌ 未指定 HOST_METRICS_DISK_PROBE，且没找到可自动推导的候选目录" >&2
		echo "   请在 deployments/.env 里设置 HOST_METRICS_DISK_PROBE=<宿主上一个已存在的目录>" >&2
		echo "   该目录必须与 Docker 数据根目录（$engine_root）位于**同一文件系统**：" >&2
		echo "     findmnt -T $engine_root" >&2
		exit 1
	fi

	echo "ℹ️ 已自动推导磁盘探针目录：$probe" >&2
fi

# ---------- 校验探针目录 ----------
if [ ! -d "$probe" ]; then
	echo "❌ 磁盘探针目录不存在：$probe" >&2
	echo "   它必须是**宿主上已存在**的目录（compose 用 create_host_path: false，" >&2
	echo "   源路径缺失时 docker 会直接报错而不是悄悄建一个同名空目录挂进去）。" >&2
	exit 1
fi

probe_dev="$(stat -c %d "$probe" 2>/dev/null || true)"

if [ -z "$engine_dev" ] || [ "$probe_dev" != "$engine_dev" ]; then
	echo "❌ 磁盘探针目录与 Docker 数据根目录不在同一文件系统" >&2
	echo "   探针：$probe（dev=$probe_dev）" >&2
	echo "   根目录：$engine_root（dev=$engine_dev）" >&2
	echo "   磁盘使用率量的是探针所在文件系统——跨文件系统时界面给的是别的盘的数字。" >&2
	echo "   换一个同一文件系统的目录：" >&2
	echo "     findmnt -T $engine_root" >&2
	exit 1
fi

# ---------- 其余采集参数 ----------
HOST_METRICS_HOST_NAME="${HOST_METRICS_HOST_NAME:-local}"
HOST_METRICS_SOCKET="${HOST_METRICS_SOCKET:-/var/run/docker.sock}"

export HOST_METRICS_DISK_PROBE="$probe"
export HOST_METRICS_DOCKER_ROOT
export HOST_METRICS_HOST_NAME
export HOST_METRICS_SOCKET
export HOST_METRICS_NIC

# ---------- 汇总 ----------
echo "ℹ️ 宿主机采集配置：" >&2
echo "   探针目录   : $probe" >&2
echo "   数据根目录 : $HOST_METRICS_DOCKER_ROOT" >&2
echo "   目标主机   : $HOST_METRICS_HOST_NAME" >&2
echo "   期望端点   : $HOST_METRICS_SOCKET" >&2
if [ -n "$HOST_METRICS_NIC" ]; then
	echo "   网卡       : $HOST_METRICS_NIC（点名）" >&2
else
	echo "   网卡       : 未点名（按默认规则聚合：排除回环与虚拟网卡）" >&2
	default_nic="$(ip route show default 2>/dev/null | sed -n 's/.* dev \([^ ]*\).*/\1/p' | head -n 1)"
	if [ -n "$default_nic" ]; then
		echo "               默认路由网卡是 $default_nic —— 若是 bond/桥接环境，" >&2
		echo "               建议在 .env 里设 HOST_METRICS_NIC 点名，避免重复统计。" >&2
	fi
fi
