# Plans

Work being done or agreed, one file per plan. Each starts with a **Status** line.

| Plan | Status |
|---|---|
| [ADD_ON_CARDS_PLAN.md](ADD_ON_CARDS_PLAN.md) | Web cards and the card pane built (#503, #513); the drawer, one device run and the add-on author page left (#456) |
| [CONTRIBUTION_GATE_PLAN.md](CONTRIBUTION_GATE_PLAN.md) | Agreed, not started: after Release 1 every PR (the maintainer's too) is a complete package: the change and a signed, clean harness round on it, checked by a required `harness-report` check |
| [FIELD_SELECTION_AND_CUSTOMERS_PLAN.md](FIELD_SELECTION_AND_CUSTOMERS_PLAN.md) | Agreed, not started; Sprint 6: ISOXML customer/farm per field, then the Field Selection and Jobs screens |
| [GPS_RECEIVER_SENTENCES_PLAN.md](GPS_RECEIVER_SENTENCES_PLAN.md) | In progress: receivers straight to the app |
| [HARNESS_EVIDENCE_PLAN.md](HARNESS_EVIDENCE_PLAN.md) | In progress: harnesses overnight only, a fix proven by a unit test built from the finding's saved dump; evidence capture built for the job harnesses (#873), the other harnesses left |
| [HARNESS_SPEED_PLAN.md](HARNESS_SPEED_PLAN.md) | In progress: short runs, one job nightly, slow harnesses only when changed, Runner tooling, fix-vs-base comparison, port guard; memory threshold and a week's measurement left |
| [ISOBUS_VT_TRANSPORTS.md](ISOBUS_VT_TRANSPORTS.md) | In progress: how the VT reaches the implement bus |
| [JOB_FINISH_LOCK_IMPLEMENT_PLAN.md](JOB_FINISH_LOCK_IMPLEMENT_PLAN.md) | Agreed, not started: implement on the job, Finish locks it |
| [RTCM_FORWARDING_PLAN.md](RTCM_FORWARDING_PLAN.md) | Built; open bench checks |
| [SPRINTS_AFTER_R1_PLAN.md](SPRINTS_AFTER_R1_PLAN.md) | Proposed: the enhancements after Release 1 in six sprints, a release about every six weeks; on the project board |
| [UTURN_PLANNER_BUILD_PLAN.md](UTURN_PLANNER_BUILD_PLAN.md) | In progress (Phase 1, steps 1.1 to 1.9 built): the search planner built for production as a component of its own (Phase 1), then wired into the app in place of the present method (Phase 2) |
| [UTURN_WIDE_TURN_PLAN.md](UTURN_WIDE_TURN_PLAN.md) | In progress (step 1, the measurement, done 2026-12-29): a turn wider than twice the radius runs along the turn line, as AgOpenGPS (#1273); built as a candidate checked by the rules, no cost changed, with its regression runs and gates |
| [UTURN_PRESENT_TESTS.md](UTURN_PRESENT_TESTS.md) | Reference for the plan above: the present U-turn tests sorted (asked of the planner, waiting for Phase 2, removed with the present method) and what differs |
| [UTURN_PLANNER_PLAN.md](UTURN_PLANNER_PLAN.md) | Spike done, with its report: a search planner works 39 % more of the test fields than the present method; decided 2026-12-04 that it replaces it |

- **[Ideas/](Ideas/)**: written up but not started or on hold. Nothing there is agreed.
- **[Completed/](Completed/)**: done, decided, or overtaken (much of it from the Avalonia UI). Code
  comments still point there for the reasoning behind a design.
- Reference documents (architecture, threat model, performance, ISOBUS mapping) are in
  [Docs/](../Docs/).

When a plan is done, move it to `Completed/` with `git mv` and update the links to it.
