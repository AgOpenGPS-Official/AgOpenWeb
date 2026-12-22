<!-- Read the rules first: CONTRIBUTING.md, "Before you open a pull request". -->

## What changed

<!-- Brief description of the changes -->

## Related issue

<!-- The accepted issue this delivers: Closes #123. A PR without an accepted issue is not reviewed. -->

## Pre-submit checklist

- [ ] An issue the maintainers accepted, and this PR delivers all of it
- [ ] `dotnet build` succeeds with no errors
- [ ] `dotnet test` passes
- [ ] A fix: a unit test that fails on `develop` and passes with the fix. A feature: unit tests and a harness scenario that drives it
- [ ] No budget in `TestData/ArchitectureBudgets.txt` or the hot-path tests raised to pass
- [ ] After Release 1: the signed report of a clean harness round is the last commit ([how](https://github.com/AgOpenGPS-Official/AgOpenWeb/blob/develop/Docs/HARNESS_ROUND.md))
- [ ] Tested on: <!-- platform(s) -->

## Screenshots

<!-- For UI changes, before/after screenshots -->
