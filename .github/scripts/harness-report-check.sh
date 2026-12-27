#!/bin/bash
# AgOpenWeb
# Copyright (C) 2026 AgOpenWeb Contributors
# SPDX-License-Identifier: Apache-2.0
# The harness-report check: does a PR carry a clean, signed report of a harness round that tested
# it merged into develop? (Plans/PR_HARNESS_BUILD_PLAN.md, Phase 3.)
#
#   harness-report-check.sh <PR head sha> <head repository owner/repo> [develop ref]
#
# Run in a clone of develop that has the PR's commits fetched (harness-report.yml fetches
# pull/<n>/head). It runs no code of the PR: it reads the PR's commits as git objects, verifies the
# report's signature with gh (GH_TOKEN set), and leaves the rest to develop's
# Tools/harness-round/round.py verify, which names every reason it fails. Exit 1 when it fails.
set -uo pipefail
pr_head="$1"; head_repo="$2"; develop="${3:-HEAD}"
[[ "$pr_head" =~ ^[0-9a-f]{40}$ ]] || { echo "::error::not a commit id: $pr_head"; exit 2; }
[[ "$head_repo" =~ ^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$ ]] || { echo "::error::not a repository: $head_repo"; exit 2; }
tmp=$(mktemp -d)
parent=$(git rev-parse -q --verify "$pr_head^1" 2>/dev/null || true)
signed_at="-"
if [ -n "$parent" ] \
   && git show "$pr_head:HarnessReports/$parent/harness-report.json" > "$tmp/harness-report.json" 2>/dev/null \
   && git show "$pr_head:HarnessReports/$parent/harness-report.sigstore.json" > "$tmp/harness-report.sigstore.json" 2>/dev/null; then
  # Made by the head repository's own pr-harness.yml, run on GitHub's runners on the PR's code (the
  # commit before the report), and the report is the one signed. The time is Sigstore's log's.
  if gh attestation verify "$tmp/harness-report.json" --bundle "$tmp/harness-report.sigstore.json" \
       --repo "$head_repo" --signer-workflow "github.com/$head_repo/.github/workflows/pr-harness.yml" \
       --source-digest "$parent" --deny-self-hosted-runners --format json > "$tmp/verified.json" 2> "$tmp/verify-error.txt"; then
    signed_at=$(jq -r '[.[0].verificationResult.verifiedTimestamps[]?.timestamp] | min // "-"' "$tmp/verified.json")
  else
    echo "Signature check: $(tail -n 3 "$tmp/verify-error.txt")"
  fi
fi
out=$(python3 -B Tools/harness-round/round.py verify . "$pr_head" "$develop" "$signed_at"); rc=$?
echo "$out"
# Until the first sprint after Release 1 (the repository variable HARNESS_REPORT_REQUIRED, set then),
# a PR with no report passes with a note; a report that is there is checked all the same. A maintainer's PR
# (MAINTAINER=true, from develop's workflow) needs no report either: the maintainers fix what the nightly
# harnesses find in their own work (CONTRIBUTING.md).
if [ "$rc" != 0 ] && grep -q '^FAIL: no report' <<< "$out"; then
  if [ "${MAINTAINER:-}" = true ]; then
    echo "A maintainer's PR: no harness report required." | tee -a "${GITHUB_STEP_SUMMARY:-/dev/null}"
    exit 0
  fi
  if [ "${HARNESS_REPORT_REQUIRED:-}" != true ]; then
    echo "Not required yet: a harness report is required from the first sprint after Release 1." | tee -a "${GITHUB_STEP_SUMMARY:-/dev/null}"
    exit 0
  fi
fi
{
  echo "## Harness report"
  echo
  if [ "$rc" = 0 ]; then echo "Holds: a clean round of this PR merged into develop, signed $signed_at."; else echo "Does not hold:"; fi
  echo
  echo "$out" | sed 's/^FAIL: /- /; s/^Note: /- Note: /'
  if [ "$rc" != 0 ]; then
    echo
    echo "How to run a round: Plans/PR_HARNESS_BUILD_PLAN.md (the contributor guide is coming, Phase 5)."
  fi
} >> "${GITHUB_STEP_SUMMARY:-/dev/null}"
if [ "$rc" != 0 ]; then
  echo "$out" | sed -n 's/^FAIL: /::error::/p'
  exit 1
fi
