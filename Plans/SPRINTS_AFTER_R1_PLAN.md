# Sprints after Release 1

**Status:** proposed 2026-11-29. The items are on the project board
([AgOpenWeb, project 18](https://github.com/orgs/AgOpenGPS-Official/projects/18)), one column per sprint.

After Release 1 the enhancements on the backlog are delivered in sprints: a release about every
six weeks, each delivering one group of enhancements.

## How the items are grouped

- **One theme a sprint**, so a release has one story for the people testing it.
- **One part of the app a sprint**, so its testing has one focus: the job harnesses for the U-turn
  work, the bench with real modules for the machine link, the steer wizard for steering.
- **The built work early**: sprints whose PRs are already written come first.

## The sprints

### Sprint 1: Cab screen

Small and independent fixes, most of them from tester reports. Right after Release 1, most of what
comes back will be about the screen, and this sprint leaves room for it.

| Item | What |
|---|---|
| #598 | The on-screen keyboard hides the box being typed in |
| #950 | Pinch to zoom and rotate on a touch screen |
| #731 | Screen brightness |
| #581 | A lower map resolution for low-end hardware |
| #580 | Linux: a Flatpak for a GUI install (packaging, rides along) |
| PR #826 | Enter in the name box creates the field |
| PR #824 | Bug report: Take Screenshot without the panel |
| PR #823 | Bug report: the background image only when ticked |

### Sprint 2: Turns and coverage

The U-turn and the pass order: every job gets better. All of it is measured by the job harnesses,
and it settles the U-turn code before Sprint 3 works on it.

| Item | What |
|---|---|
| #869 | U-turn hand-back: the implement settled onto its pass |
| #864 | Boundary curve laps that do not nest at bends and notches |
| #815 | Snake order: a pass left short of this end is still to do there |
| #862 | Snake order: finish a part of the field before working into one cut off by a bay |
| #702 | U-turn planning without AutoSteer, as AgOpenGPS |
| PR #806 | The U-turn skip mode kept per field |

### Sprint 3: Obstacles

Fields with islands, gaps and obstacles. The largest group: the PRs are about 18,000 lines, written
before the MainViewModel refactor, and need reworking to its rules. If it does not fit in six weeks
it is split: #613, #620, #572 and #704 first, going around (#623, #624) in a later sprint.

| Item | What |
|---|---|
| PR #613 | U-turn at obstacles: the choice per obstacle, the turn before it, round obstacles |
| PR #623 | Going around an obstacle |
| PR #624 | "+ Polygon" draws an obstacle on the map |
| PR #620 | U-turn: drive on across a narrow headland gap |
| #572 | A headland and U-turn around an island, as AgOpenGPS |
| #704 | Warn when a boundary crosses itself |

### Sprint 4: Implement and jobs

The machine module, the sections, ISOBUS and the job. #802 changes what every module receives, so
this sprint needs a bench check with real modules, not only the harnesses.

| Item | What |
|---|---|
| #622 | Auto sections and a rate control app |
| #708 | Warn when the machine module or the task controller goes silent with sections on |
| #709 | ISOBUS: the real fix quality to the task controller; warn on a section count mismatch |
| #802 | PGN 254/239/229 sent on change with a keepalive, not every 10 ms |
| #542 | Average work rate on the work status panel |
| #1000 | The implement on the job, Finish on close, finished jobs locked ([plan](JOB_FINISH_LOCK_IMPLEMENT_PLAN.md)) |

### Sprint 5: Tractor and steering

Setting up the vehicle and the tool, tuning the steering, and the simulator. They share the
vehicle and tool pages and the steer wizard harness.

| Item | What |
|---|---|
| PR #765 | Steer Wizard: tune the wheels automatically |
| PR #805 | AutoSteer page: Tune on Line |
| PR #936 | The vehicle drawn in its maker's colour |
| PR #945 | The implement drawn on the map |
| #547 | 3-point-hitch tool placed rear axle → hitch → working point |
| #688 | Show the axles and pivots |
| #799 | A Bench button: the simulator moves the real steering |
| #726 | Simulator 10× speeds up time, not the tractor |
| #759 | The built-in simulator runs virtual modules over loopback UDP |

### Sprint 6: Add-ons

The features switched off today (VT cards, web cards, AgShare; `FeatureSwitches`) and the exchange
of data with other programs. Last because it depends on others outside the project and on plans
not yet approved; those plans are reviewed while Sprints 1 to 5 ship.

| Item | What |
|---|---|
| PR #540 | VT and web cards: finger-sized header buttons |
| PR #545 | Web cards: a card opened with ＋ comes on top |
| #519, PR #518 | AgShareLive as an add-on (plan for approval) |
| PR #520 | Field Selection screen and ISOXML customer and farm per field (plan for approval) |
| #774 | Add-on list: modules missed on an ordinary-port mDNS query |

The rest of the web cards (the drawer, a device run, the add-on author page) is in
[ADD_ON_CARDS_PLAN.md](ADD_ON_CARDS_PLAN.md).

## Not a sprint yet

In the board's Planning column: designs to agree before they become a sprint.

| Item | What |
|---|---|
| #954 | Individual row paths as finite tracks (the design for reworking #292) |
| #19 | Pre-computed route planning with Fields2Cover ([idea](Ideas/PRE_COMPUTED_ROUTE_PLANNING.md)) |
| #375 | External geoproviders |

## Rules for every sprint

- **A PR comes with a clean harness round**, run by its author
  ([CONTRIBUTION_GATE_PLAN.md](CONTRIBUTION_GATE_PLAN.md)); the gate is in place before Sprint 1
  takes PRs.
- **Bug fixes first.** Fixes go to develop at any time; a sprint's group fills what is left of its
  six weeks.
- **A sprint ends like the refactor did:** a harness round with the sprint's area in focus, a short
  freeze, the release.
- **A PR is rebased and reviewed again when its sprint starts**, not before. Its author knows from
  the board when that is.
- **A new feature does not add to MainViewModel** (CLAUDE.md): its state and logic go in a service,
  a field's state in the field session. This shapes Sprints 3 to 5 most.
- **When a sprint starts**, its items move to Todo on the board.

## Open

- Sprint 2 could go before Sprint 1, if the work in the field matters more than the screen.
- Sprint 3: split it at the start, or wait to see whether it fits.
