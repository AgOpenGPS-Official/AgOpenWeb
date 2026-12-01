# Plans

Work being done or agreed, one file per plan. Each starts with a **Status** line.

| Plan | Status |
|---|---|
| [ADD_ON_CARDS_PLAN.md](ADD_ON_CARDS_PLAN.md) | Web cards and the card pane built (#503, #513); the drawer, one device run and the add-on author page left (#456) |
| [ASL_MASTERPLAN.md](ASL_MASTERPLAN.md) | Proposed, awaiting maintainer approval: AgShareLive as an add-on; spike first, then standalone AOW PRs (protocol version, N watching, reference coverage, job inbox and staging; optional: other vehicles and shared coverage, see ASL_PEER_LAYER_PLAN.md) |
| [ASL_PEER_LAYER_PLAN.md](ASL_PEER_LAYER_PLAN.md) | Proposed, awaiting maintainer approval: other vehicles on the map (PR E) and optional use of other machines' coverage by section control (PR F); belongs with the ASL plan |
| [GPS_RECEIVER_SENTENCES_PLAN.md](GPS_RECEIVER_SENTENCES_PLAN.md) | In progress: receivers straight to the app |
| [HARNESS_EVIDENCE_PLAN.md](HARNESS_EVIDENCE_PLAN.md) | In progress: harnesses overnight only, a fix proven by a unit test built from the finding's saved dump; evidence capture built for the job harnesses (#873), the other harnesses left |
| [HARNESS_SPEED_PLAN.md](HARNESS_SPEED_PLAN.md) | In progress: short runs, one job nightly, slow harnesses only when changed, Runner tooling, fix-vs-base comparison, port guard; memory threshold and a week's measurement left |
| [ISOBUS_VT_TRANSPORTS.md](ISOBUS_VT_TRANSPORTS.md) | In progress: how the VT reaches the implement bus |
| [JOB_FINISH_LOCK_IMPLEMENT_PLAN.md](JOB_FINISH_LOCK_IMPLEMENT_PLAN.md) | Agreed, not started: implement on the job, Finish locks it |
| [RTCM_FORWARDING_PLAN.md](RTCM_FORWARDING_PLAN.md) | Built; open bench checks |
| [SPRINTS_AFTER_R1_PLAN.md](SPRINTS_AFTER_R1_PLAN.md) | Proposed: the enhancements after Release 1 in six sprints, a release about every six weeks; on the project board |

- **[Ideas/](Ideas/)**: written up but not started or on hold. Nothing there is agreed.
- **[Completed/](Completed/)**: done, decided, or overtaken (much of it from the Avalonia UI). Code
  comments still point there for the reasoning behind a design.
- Reference documents (architecture, threat model, performance, ISOBUS mapping) are in
  [Docs/](../Docs/).

When a plan is done, move it to `Completed/` with `git mv` and update the links to it.
