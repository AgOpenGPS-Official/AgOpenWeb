#!/bin/bash
# AgOpenWeb
# Copyright (C) 2026 AgOpenWeb Contributors
# SPDX-License-Identifier: Apache-2.0
# Put a harness round's side in the workspace (Plans/PR_HARNESS_BUILD_PLAN.md).
#
#   round-checkout.sh <base sha> <side> [upstream owner/repo]
#
# Run after actions/checkout of the PR's head. With no base (the nightly, a manual run) it does
# nothing. Otherwise it fetches the base, upstream develop's tip when the round started, and checks
# out:
#   - side base*: the base itself;
#   - side fix*:  the head merged into the base. The merge is made with git merge-tree and a commit
#     with a fixed author and date, so every job of the round, and the round's resolve job, makes the
#     same commit, and the upstream check, which recomputes the merge, gets the same tree.
# A round's commits are never pushed: a workflow's token may not push commits that change workflow
# files, and develop's newer workflows are in the merge.
# Writes fix=<sha> and tree=<sha> to $GITHUB_OUTPUT when there is one.
set -euo pipefail
base="${1:-}"; side="${2:-}"; upstream="${3:-AgOpenGPS-Official/AgOpenWeb}"
[ -z "$base" ] && exit 0
[[ "$base" =~ ^[0-9a-f]{40}$ ]] || { echo "::error::round-checkout: base is not a commit id: $base"; exit 1; }
if [ "$(git rev-parse --is-shallow-repository)" = true ]; then git fetch -q --no-tags --unshallow origin; fi
git fetch -q --no-tags "https://github.com/$upstream.git" "$base"
head=$(git rev-parse HEAD)
case "$side" in
  base*)
    git checkout -q --force --detach "$base"
    ;;
  fix*)
    if ! merged=$(git merge-tree --write-tree "$base" "$head"); then
      echo "::error::This branch conflicts with develop ($base): merge or rebase onto develop first, then run the round again."
      exit 1
    fi
    tree=$(printf '%s\n' "$merged" | head -n 1)
    fix=$(GIT_AUTHOR_NAME="AgOpenWeb harness round" GIT_AUTHOR_EMAIL="harness-round@agopenweb.invalid" \
          GIT_COMMITTER_NAME="AgOpenWeb harness round" GIT_COMMITTER_EMAIL="harness-round@agopenweb.invalid" \
          GIT_AUTHOR_DATE="2000-01-01T00:00:00+0000" GIT_COMMITTER_DATE="2000-01-01T00:00:00+0000" \
          git commit-tree "$tree" -p "$base" -p "$head" -m "Harness round: $head merged into $base")
    git checkout -q --force --detach "$fix"
    [ -n "${GITHUB_OUTPUT:-}" ] && { echo "fix=$fix"; echo "tree=$tree"; } >> "$GITHUB_OUTPUT"
    ;;
  *)
    echo "::error::round-checkout: side must start with fix or base, not '$side'"; exit 1
    ;;
esac
echo "Harness round, $side side: testing $(git rev-parse HEAD) (head $head, base $base)." >> "${GITHUB_STEP_SUMMARY:-/dev/null}"
