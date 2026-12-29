# CI and releases


GitHub Actions workflows, split by purpose:

- **`build-and-release.yml`** ("CI") — on every push / PR to `main` or `develop`: runs the test suite plus a
  compile-check of the Desktop and Android heads (iOS is checked once a day, below). No packaging, no releases. It also checks
  the settings reader map (`Tools/settings-readers`): every `config.set` key and the code that reads it,
  found by the compiler; it fails when the map is out of date or a setting is read by nothing
  (`dotnet run --project Tools/settings-readers -- --write` updates it).
  A docs-only change (every file a `.md`, or under `Docs/` or `Plans/`) runs only the quick checks (licence
  headers, `en.json`, the harness round tool, `claude-md`); the builds, tests and hot-path budgets are skipped,
  and a skipped required check counts as passed. If the job that decides this fails, everything runs.
- **`build-deploy-bundles.yml`** — the single packaging + release publisher. Runs the
  `deploy/{linux,windows,macos}/package.sh` scripts + builds the signed Android APK on clean runners:
  - on a **`v*` tag** (or manual dispatch with a tag) → publishes one complete Release, marked
    prerelease so it never shows as "Latest" (the beta is the build users run), with every
    artifact: the Linux tarballs (x64/arm64: the launcher, or the service by `install.sh --service`),
    the HAT tarball (arm64, headless only, `package.sh --hat`), Windows zip
    (launcher + service installer), macOS `.dmg`, and the Android APK; its notes end with every
    PR merged since the previous version tag (GitHub's generated notes, `.github/release.yml`);
  - on a **daily schedule** → refreshes a rolling `beta` prerelease with the same artifacts, only
    when `develop` has moved on since the beta was built (otherwise the run builds nothing);
  - on a manual dispatch, by its `publish` input: `beta` (default) refreshes the rolling
    beta from `develop` right away (title carries build time + commit); `release` publishes
    the Release named by `release_tag`; `none` builds + uploads artifacts only (dry run).
  - **macOS on Blacksmith.** The macOS `.dmg` and the iOS head's compile check (`macos`, `ios`) run on a
    Blacksmith macOS runner (`blacksmith-6vcpu-macos-27`, Xcode 27), in this workflow only: GitHub's macOS
    runners queued for up to 15 minutes and held up PR checks and releases. Blacksmith gives each
    organization 3,000 minutes a month on its smallest Linux runner, and a macOS minute counts as 20 of
    them: about 150 macOS minutes a month are free, then $0.08 a minute. Once a day the two jobs take some
    3 to 6 minutes (the `.dmg` about 1, the iOS check 2 to 5 with its workload installed), so a month of
    betas stays about at the free minutes; on every push and PR (about 420 runs a month) it would be some
    900 minutes. Both continue on error: a failure never holds up the beta or a release, and the release
    run warns when the `.dmg` is missing. Needs the Blacksmith GitHub app on the repository.

- **Scenario harnesses, nightly** — eleven workflows, each running its harness on `develop` (when it has a
  commit from the last 25 hours) or by hand, keeping its findings report as an artifact and in the run's
  summary; PR CI only builds them. GitHub's own schedule started them 5–8 hours late every day, so the bug
  report Worker starts them (`Tools/bugreport-worker`, `NIGHTLY_CRON` 05:07 UTC, 23:07 US Central, `NIGHTLY_WORKFLOWS`
  in its `wrangler.toml`: a change there needs `wrangler deploy`) as a `workflow_dispatch` with `nightly=true`, which keeps the 25-hour check;
  side by side, each on its own runner: `field-scenarios.yml`, `steer-wizard-scenarios.yml` (also fails when its safety watch saw the
  wheels move when they shouldn't), `vehicle-tool-scenarios.yml`, `machine-module-scenarios.yml`,
  `gps-ntrip-scenarios.yml`, `job-scenarios.yml` (the five job harnesses, up to about 80 min, one combined report), `isobus-scenarios.yml`,
  `web-client-scenarios.yml`, `update-scenarios.yml`, `working-day-scenarios.yml`, `dump-replay-scenarios.yml`.
  The slow ones that rarely change (the Vehicle & Tool settings sweep, working day, update, dump replay) run only when a
  commit of the last 25 hours touched what they cover, and every Sunday whatever changed (`.github/scripts/nightly-fresh.sh`,
  the paths in each workflow; add a path there when a harness starts covering more). Each harness's `README.md` says what it covers.
  With the repository variable `NIGHTLY_ALWAYS` set to `true` (Settings → Secrets and variables → Actions → Variables,
  or `gh variable set NIGHTLY_ALWAYS --body true`), every harness runs every night whether or not anything changed: for a
  freeze, when `develop` has no commits and the nightly must keep running on it. Delete it afterwards
  (`gh variable delete NIGHTLY_ALWAYS`); it needs no commit either way.
- **The harness round, for a PR** — `pr-harness.yml`, run by a PR's author from their fork's Actions tab on
  the PR's branch: the eleven harness workflows called on two sides, `develop`'s tip and the branch merged into it
  (each harness workflow takes `workflow_call` with `ref`, `side` and `base`; the side starts its artifact names and
  its concurrency group), the jobs with a new finding run again twice per side, and a clean report signed and pushed
  as the branch's last commit. `harness-report.yml` (`pull_request_target`, develop's own copy) verifies it on
  every PR; until the repository variable `HARNESS_REPORT_REQUIRED` is `true` (Sprint 1) a PR with no report passes
  with a note. For contributors: `Docs/HARNESS_ROUND.md`.
- **The U-turn planner's corpus, nightly** — `corpus-nightly.yml`: the whole-corpus sweeps of the Services tests
  (`Category("Corpus")`: the corpus's fields walked, a sample of its turns and manual turns judged, every stretch checked,
  and the tests that build a planner on a whole field of the corpus and drive or fill it; about 20 minutes on GitHub,
  four fifths of the Services tests' time). PR CI leaves them out (`TestCategory!=Corpus`): a PR that
  changes the planner runs them before it is merged, and the nightly run holds what was merged. Started by the Worker with
  the harnesses, the same 25-hour check.

To cut a release (about weekly, so each one stays small): bump `sys/version.h` and the three heads' display versions, then push a tag — `git tag v26.7.x && git push origin v26.7.x`. A summary on top of the generated list goes in with `gh release edit`.
