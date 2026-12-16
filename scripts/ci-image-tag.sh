#!/usr/bin/env bash
set -euo pipefail

case "$1" in
  probe)
    if result=$(docker buildx imagetools inspect "$2" 2>&1); then
      echo 'exists=true'
    elif [[ "$result" == *'not found' || "$result" == *'manifest unknown'* ]]; then
      echo 'exists=false'
    else
      printf '%s\n' "$result" >&2
      exit 1
    fi
    ;;
  promote)
    head_ref=$(git ls-remote --exit-code origin "$GITHUB_REF")
    read -r head_sha _ <<< "$head_ref"
    if [[ "$head_sha" != "$GITHUB_SHA" ]]; then
      echo "::notice::分支已更新，跳过滚动标签"
      exit 0
    fi
    docker buildx imagetools create --prefer-index=false --tag "$3" "$2"
    ;;
esac
