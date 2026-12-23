# The present U-turn tests, sorted

Step 1.8 of [UTURN_PLANNER_BUILD_PLAN.md](UTURN_PLANNER_BUILD_PLAN.md), 2026-12-05. Every test that touches the
U-turn, sorted by what it asserts. The list per test is [uturn-present-tests.tsv](uturn-present-tests.tsv)
(file, test, cases, kind, what it asserts).

| Kind | What it asserts | What happens to it | Tests | Cases |
|---|---|---|---|---|
| P | What the operator gets from a turn or from the order, however it is made | Asked of the planner now (below). The present test goes with the present method | 148 | 291 |
| W | The trigger, following the path, completion, the arrow, buttons, notices, alarms, settings | Waits for Phase 2 and stays as it is until then | 218 | 389 |
| R | How the present code gets there: the shapes its builders make, their helpers | Removed with the present method (step 2.7) | 58 | 85 |
| N | Something else; a U-turn type only in its set-up | Stays | 91 | 170 |

515 tests, 935 cases. Scenario harness code is not in the list (it changes with Phase 2).
A test that mixes kinds is sorted by what it mostly asserts; its line in the list says so.

## What differs

Reading the present tests against the planner showed these. The first three were gaps and are closed; the rest are for the maintainer.

- **Closed: the other side.** With no pass that can be landed on the side the work goes (the hourglass of
  `LandingLengthTests`), the present method turns to the other side. The order of 1.7 offered only the passes too
  short to land on. Now every pass that can be landed on comes first, the other side's after this side's, and the
  stretches no turn may land on last. On the 47 fields of the test run: 546 moves by hand in place of 695.
- **Closed: the widening corner** (the maintainer, 2026-12-05). The present method lands on a pass with under
  20 m when the pass being driven is shorter still. The planner does now: a run shorter than the landing room
  may be landed on from a run shorter still, with half of it ahead of the landing (a turn cannot land at the
  very end of so short a run). Where the corner narrows there is no landing, as before.
- **Closed: a tool to one side, beside a tip of the fence** (the maintainer, 2026-12-05). The present method
  drives the pass past the tip the way the tractor is clear of it. The planner cut the pass there for both ways.
  With a tool to one side each way is now cut on its own: where the two ways have all but the same stretch
  (80 % of the longer shared) it is one stretch as before; where they do not, each way has its own
  (`Stretch.Only`), and ground worked on one is worked on those that lie over it. It follows that a pass at
  the field's edge that the tractor can drive one way only is in the table for that way (before, it had no
  stretch).
- **A manual turn with no field.** The present method makes one with no boundary (`ManualTurnRadiusTests`). The
  planner is made for a field. Phase 2 decides what answers there.
- **Where the planner turns and the present method does not.** A pass that ends before this end (issue 694's inner
  passes, -11 to -14); the stretch this side of a slit in the fence; a pass far across the field in snake mode
  (the present method ends the field there). These follow from "the field gets worked" and are tested as turns.
- **Shapes.** "Does not loop" at a pass just under twice the radius, the semicircle, the wide turn along the turn
  line: the planner's turn is the shortest that keeps the rules, and may be a keyhole (settled in 1.5).
- **The caller's.** Which passes are worked (the coverage map, half the length), the arrow, the nudge and the
  wording of a refusal reach the planner as inputs or leave it as a reason; their tests are W.
- **Very short stretches.** Beside a thin spike of fence the table holds stretches of a metre or less. No turn
  lands on them and the order puts them last; they are the operator's.

## By file

P tests are carried by the planner tests named; a file with no P has none.

| File | P | W | R | N | Carried by |
|---|---|---|---|---|---|
| `AbHeadingLogTests.cs` |  | 1 |  |  |  |
| `AbLineAcrossFieldTests.cs` | 1 |  | 1 |  | `TurnSearchTests`, and the judge on every turn of the corpus (`Every_turn_found_on_the_corpus_keeps_every_rule`, `PlannerWalkTests`) |
| `AgOpenGpsProfileImportTests.cs` |  |  |  | 1 |  |
| `AlternateSkipPatternTests.cs` | 2 |  |  |  | `PassOrderTests`, `PresentOutcomeTests.The_orders_the_present_tests_write_out` |
| `AsymmetricSectionTurnTests.cs` |  | 1 |  |  |  |
| `AutoSteerUTurnNUnitTests.cs` |  | 6 |  |  |  |
| `AutoTurnHardBoundaryTests.cs` | 2 |  |  |  | `TurnSearchTests`, and the judge on every turn of the corpus (`Every_turn_found_on_the_corpus_keeps_every_rule`, `PlannerWalkTests`) |
| `AutoTurnMatchesAgOpenGpsTests.cs` | 5 | 7 | 2 |  | `PresentOutcomeTests.A_turn_with_the_tool_to_one_side_lands_on_the_next_line`, `PassTableTests.With_a_tool_to_one_side…` |
| `BoundaryPassArmingTests.cs` | 2 |  |  |  | `TurnSearchTests`, and the judge on every turn of the corpus (`Every_turn_found_on_the_corpus_keeps_every_rule`, `PlannerWalkTests`) |
| `ClosedLoopEntryTests.cs` |  | 1 |  |  |  |
| `ClosedPassSeamPipelineTests.cs` |  |  |  | 1 |  |
| `ContourAndTurnSteeringMatchesAgOpenGpsTests.cs` |  | 2 |  | 3 |  |
| `CurveEndOfFieldTests.cs` | 1 |  |  |  | `PassOrderTests`, `PresentOutcomeTests.The_orders_the_present_tests_write_out` |
| `CurveEndOfTrackTests.cs` |  |  |  | 9 |  |
| `CurvePassCollapseTests.cs` | 1 |  |  | 7 | `PassTableTests.A_stretch_too_short_to_land_on_says_so`, `TurnSearchTests` (no room to land), `PresentOutcomeTests.With_no_room_to_land…` |
| `CurveTurnAlignmentTests.cs` | 6 | 1 |  |  | `TurnSearchTests`, and the judge on every turn of the corpus (`Every_turn_found_on_the_corpus_keeps_every_rule`, `PlannerWalkTests`) |
| `CurveTurnRobustnessTests.cs` | 1 |  |  |  | `TurnSearchTests`, and the judge on every turn of the corpus (`Every_turn_found_on_the_corpus_keeps_every_rule`, `PlannerWalkTests`) |
| `CycleTracksTests.cs` |  | 1 |  | 4 |  |
| `DirectionSwapTests.cs` | 15 | 11 | 1 |  | `PassOrderTests`, `PresentOutcomeTests.The_orders_the_present_tests_write_out` |
| `EdgePassTurnTests.cs` | 2 |  | 4 |  | `TurnSearchTests`, and the judge on every turn of the corpus (`Every_turn_found_on_the_corpus_keeps_every_rule`, `PlannerWalkTests`) |
| `EndOfFieldMessageTests.cs` | 2 |  |  |  | `PassOrderTests`, `PresentOutcomeTests.The_orders_the_present_tests_write_out` |
| `FailedEndRetryTests.cs` |  | 5 |  |  |  |
| `FallbackTurnAnchorTests.cs` |  |  | 4 |  |  |
| `FirstTurnSideTests.cs` | 2 |  |  |  | `PassOrderTests.The_first_turn_goes_to_the_side_with_ground_to_work`, `PresentOutcomeTests.A_pass_with_a_sliver…` |
| `GpsCycleCharacterizationTests.cs` |  | 1 |  |  |  |
| `GuidanceConfigTests.cs` |  | 2 |  | 1 |  |
| `GuidancePipelineIntegrationTests.cs` |  | 1 |  |  |  |
| `HeadlandToggleTests.cs` |  |  |  | 13 |  |
| `HeadlandTooNarrowTests.cs` |  | 3 |  |  |  |
| `KeyholeTurnDepthTests.cs` | 1 |  | 2 |  | `TurnSearchTests`, and the judge on every turn of the corpus (`Every_turn_found_on_the_corpus_keeps_every_rule`, `PlannerWalkTests`) |
| `LandingLengthTests.cs` | 7 |  |  |  | `PassTableTests.A_stretch_too_short_to_land_on_says_so`, `TurnSearchTests` (no room to land), `PresentOutcomeTests.With_no_room_to_land…` |
| `LandingOfAWideTurnTests.cs` | 1 |  | 1 |  | `PassTableTests.A_stretch_too_short_to_land_on_says_so`, `TurnSearchTests` (no room to land), `PresentOutcomeTests.With_no_room_to_land…` |
| `LateralMoveTests.cs` |  |  |  | 5 |  |
| `LookAheadSlitTests.cs` |  |  |  | 13 |  |
| `ManualTurnHardBoundaryTests.cs` | 4 |  |  |  | `TurnPlannerTests` (manual turn), `PresentOutcomeTests.A_manual_turn_with_the_tool_to_one_side…` |
| `ManualTurnNarrowPassCompletionTests.cs` |  | 1 |  |  |  |
| `ManualTurnRadiusTests.cs` | 6 |  | 1 |  | `TurnPlannerTests` (manual turn), `PresentOutcomeTests.A_manual_turn_with_the_tool_to_one_side…` |
| `ManualTurnSpeedTests.cs` |  | 1 |  |  |  |
| `ManualTurnTargetTests.cs` | 5 | 1 |  |  | `TurnPlannerTests` (manual turn), `PresentOutcomeTests.A_manual_turn_with_the_tool_to_one_side…` |
| `NoLandingMessageTests.cs` | 3 | 1 |  |  | `PassTableTests.A_stretch_too_short_to_land_on_says_so`, `TurnSearchTests` (no room to land), `PresentOutcomeTests.With_no_room_to_land…` |
| `OpenCurveEndTurnTests.cs` | 8 | 1 |  |  | `PassTableTests` (curves), `PresentOutcomeTests.On_a_curve_whose_ends_lie_in_the_field…` |
| `OutOfBoundsTests.cs` |  | 2 |  | 4 |  |
| `PassEndAtFenceTipPipelineTests.cs` | 3 |  |  |  | `PassTableTests`, `PresentOutcomeTests.Beside_a_hard_fence_the_pass_ends_before_a_tip…` |
| `PassEndRigFitsTests.cs` | 8 |  | 3 |  | `PassTableTests`, `PresentOutcomeTests.Beside_a_hard_fence_the_pass_ends_before_a_tip…` |
| `PassGeometryTests.cs` |  | 1 |  |  |  |
| `PassModelTests.cs` |  |  |  | 3 |  |
| `PipelineIntentsTests.cs` |  | 6 |  |  |  |
| `PlannedTargetExitLegTests.cs` | 3 |  |  |  | `TurnPlannerTests` (manual turn), `PresentOutcomeTests.A_manual_turn_with_the_tool_to_one_side…` |
| `ProfileJsonServiceV1Tests.cs` |  |  |  | 2 |  |
| `RecordedPathOnMapTests.cs` |  | 2 |  | 4 |  |
| `RigGeometryTests.cs` |  |  |  | 3 |  |
| `SagittaTurnGeometryTests.cs` |  |  | 17 |  |  |
| `SectionCutAtBoundaryInTurnTests.cs` |  |  |  | 1 |  |
| `SkipWorkedPassesTests.cs` | 8 | 1 |  |  | `PassOrderTests`, `PresentOutcomeTests.The_orders_the_present_tests_write_out` |
| `SnakeFenceLineTests.cs` | 3 |  |  |  | `PassOrderTests`, `PresentOutcomeTests.The_orders_the_present_tests_write_out` |
| `SnakeFieldStampTests.cs` |  |  | 3 |  |  |
| `SnakeOpenPassTests.cs` | 4 | 5 |  |  | `PassTableTests.A_stretch_too_short_to_land_on_says_so`, `TurnSearchTests` (no room to land), `PresentOutcomeTests.With_no_room_to_land…` |
| `SnakeRangeTests.cs` | 1 |  |  |  | `PassOrderTests`, `PresentOutcomeTests.The_orders_the_present_tests_write_out` |
| `SnakeSkipRowsTests.cs` | 9 |  |  |  | `PassOrderTests`, `PresentOutcomeTests.The_orders_the_present_tests_write_out` |
| `SwathOrderingTests.cs` | 6 |  | 4 |  | `PassOrderTests`, `PresentOutcomeTests.The_orders_the_present_tests_write_out` |
| `ToolProfileUTurnTramTests.cs` |  | 6 |  |  |  |
| `TractorPathTests.cs` |  |  |  | 12 |  |
| `TurnClearanceTests.cs` |  |  | 8 |  |  |
| `TurnReferenceAheadTests.cs` | 11 |  | 1 |  | `PassTableTests`, `PresentOutcomeTests.Beside_a_hard_fence_the_pass_ends_before_a_tip…` |
| `TurnSeatedBackBesideFenceTests.cs` | 2 |  | 3 |  | `TurnSearchTests`, and the judge on every turn of the corpus (`Every_turn_found_on_the_corpus_keeps_every_rule`, `PlannerWalkTests`) |
| `TurnSetbackStaysAtEndTests.cs` | 1 |  |  |  | `TurnSearchTests`, and the judge on every turn of the corpus (`Every_turn_found_on_the_corpus_keeps_every_rule`, `PlannerWalkTests`) |
| `UTurnSagittaDefaultTests.cs` | 1 |  | 1 |  | `TurnSearchTests`, and the judge on every turn of the corpus (`Every_turn_found_on_the_corpus_keeps_every_rule`, `PlannerWalkTests`) |
| `UTurnSkipModeTests.cs` |  | 3 |  |  |  |
| `WideTurnAcuteCornerTests.cs` | 1 |  |  |  | `TurnSearchTests`, and the judge on every turn of the corpus (`Every_turn_found_on_the_corpus_keeps_every_rule`, `PlannerWalkTests`) |
| `WideTurnFollowsTurnLineTests.cs` | 1 |  | 1 |  | `TurnSearchTests`, and the judge on every turn of the corpus (`Every_turn_found_on_the_corpus_keeps_every_rule`, `PlannerWalkTests`) |
| `WideTurnNextPassEndTests.cs` | 1 |  | 1 |  | `TurnSearchTests`, and the judge on every turn of the corpus (`Every_turn_found_on_the_corpus_keeps_every_rule`, `PlannerWalkTests`) |
| `WideTurnOnGraemesFieldTests.cs` | 1 |  |  |  | `TurnSearchTests`, and the judge on every turn of the corpus (`Every_turn_found_on_the_corpus_keeps_every_rule`, `PlannerWalkTests`) |
| `WideTurnRoundTipTests.cs` | 1 |  |  |  | `TurnSearchTests`, and the judge on every turn of the corpus (`Every_turn_found_on_the_corpus_keeps_every_rule`, `PlannerWalkTests`) |
| `YouTurnApproachAlarmTests.cs` |  | 2 |  |  |  |
| `YouTurnCycleTests.cs` | 1 | 9 |  |  | `TurnPlannerTests` (manual turn), `PresentOutcomeTests.A_manual_turn_with_the_tool_to_one_side…` |
| `YouTurnDirectionToggleTests.cs` |  | 11 |  |  |  |
| `YouTurnDisableClearTests.cs` |  | 4 |  |  |  |
| `YouTurnDisengageClearTests.cs` |  | 2 |  |  |  |
| `YouTurnDistanceToTriggerTests.cs` |  | 7 |  |  |  |
| `YouTurnEarlyCompletionTests.cs` |  | 6 |  |  |  |
| `YouTurnEndToEndSimulationTests.cs` |  | 6 |  |  |  |
| `YouTurnGuidanceServiceTests.cs` |  | 10 |  |  |  |
| `YouTurnGuidanceTests.cs` |  | 4 |  |  |  |
| `YouTurnHeadlandIntersectionTests.cs` | 4 |  |  |  | `PassTableTests`, `PresentOutcomeTests.Beside_a_hard_fence_the_pass_ends_before_a_tip…` |
| `YouTurnLookaheadSweepTests.cs` |  | 1 |  |  |  |
| `YouTurnNoticeCycleTests.cs` |  | 1 |  |  |  |
| `YouTurnNoticeTests.cs` |  | 1 |  |  |  |
| `YouTurnNudgeReplanTests.cs` |  | 8 |  |  |  |
| `YouTurnOmegaLookaheadWrapTests.cs` |  | 3 |  |  |  |
| `YouTurnOmegaPathFoldingTests.cs` |  | 4 |  |  |  |
| `YouTurnOperatorNoticeTests.cs` | 1 | 4 |  |  | `TurnPlannerTests` (manual turn), `PresentOutcomeTests.A_manual_turn_with_the_tool_to_one_side…` |
| `YouTurnPurePursuitLookaheadInvariantTests.cs` |  | 3 |  |  |  |
| `YouTurnRealPathDriveOverTests.cs` |  | 4 |  |  |  |
| `YouTurnShownPassTests.cs` |  | 5 |  |  |  |
| `YouTurnSkipConfigTests.cs` |  | 3 |  |  |  |
| `YouTurnSnapshotFreshnessTests.cs` |  | 16 |  |  |  |
| `YouTurnTests.cs` |  | 11 |  | 5 |  |
| `YouTurnTrackSwitchTests.cs` |  | 3 |  |  |  |
| `YouTurnTriggerOnPathTests.cs` |  | 12 |  |  |  |
| `YouTurnWorkingStateTests.cs` |  | 4 |  |  |  |

## For removal with the present method (R)

- `AbLineAcrossFieldTests.cs`
  - `The_line_is_laid_across_the_field_unchanged`: Internal helper YouTurnCreationService.AbLineAcrossField: a short AB line is extended past both fences on the same easting.
- `AutoTurnMatchesAgOpenGpsTests.cs`
  - `SameShape_PathsLieOnEachOther`: Wide turn and K-turn paths lie within 0.3 m of the AgOpenGPS oracle's path.
  - `Report`: Explicit: prints both apps' figures per rig; asserts nothing.
- `DirectionSwapTests.cs`
  - `Snake_NextPassOfTheOrderOutsideTheField_PlansTheOrderAgain`: A stored snake sequence naming pass 9 (outside) is rebuilt. Stored sequence is the present method's; P part: target inside -7..6.
- `EdgePassTurnTests.cs`
  - `Along_a_fence_with_2m_of_room_no_turn_fits_and_the_shortfall_is_told`: Olival pass -8: sagitta then omega fail, OutsideTurnLineBy 2-3 m, log "the omega turn instead". Outcome depends on the present shapes.
  - `Along_a_fence_with_5m_of_room_the_omega_turn_is_built_where_the_sagitta_cannot_be`: Omega chosen after sagitta fails (log line). P part: 5 m room beside a fence, a turn is found and stays inside x < 9.
  - `Along_a_fence_with_3m_of_room_no_turn_fits_and_the_shortfall_is_told`: Omega's bulb against 3 m of room: no path, OutsideTurnLineBy 0.5-2.5 m.
  - `The_message_says_by_how_much`: Static NoTurnFitsMessage text with the shortfall figure the present builders report.
- `FallbackTurnAnchorTests.cs`
  - `OntoPassLine_moves_the_anchor_sideways_onto_the_pass`: Internal helper OntoPassLine: position 2 m off pass -3 is moved onto it, northing unchanged.
  - `Fallback_turn_legs_sit_on_the_pass_lines_despite_cross_track_error`: SimpleFallback: legs on pass -3 and -2 with the tractor 2 m off the line.
  - `Fallback_turn_that_would_leave_the_field_is_not_made`: SimpleFallback with a 45 m step 4 m from the fence returns no path (LeavesField).
  - `Fallback_turn_with_room_in_the_field_is_still_made`: SimpleFallback with a 12 m step and room is made and LeavesField is false.
- `KeyholeTurnDepthTests.cs`
  - `Sagitta_keeps_its_one_sided_shape`: Sagitta leaves the pass at 76.5 m and rejoins the next at 91.3 m.
  - `Keyhole_leaves_later_and_rejoins_level`: Keyhole leaves later than 76.5 m and rejoins within 1 m of the same northing.
- `LandingOfAWideTurnTests.cs`
  - `A_U_turn_lands_abreast_of_the_end_on_the_sliver_and_is_refused`: Radius 6: the present U-turn lands abreast of the end, across the slit, under 20 m, refused. Follows from the present shape.
- `ManualTurnRadiusTests.cs`
  - `ManualTurn_ignores_a_target_pass_on_the_other_side`: CreateManualArcPath falls back to one offset over when the target given is on the other side: a contract of the present builder's arguments.
- `PassEndRigFitsTests.cs`
  - `No_fence_no_width_no_test`: PassEnds.RigFits returns null for no fence, zero/NaN/negative reach, empty outline: helper contract.
  - `How_far_the_rig_reaches_either_side_of_the_line`: PassEnds.RigSides: left/right reach of tool and wheels for widths, offsets, track, on tool line or tractor line. Helper; planner needs its own.
  - `Walked_the_other_way_the_sides_change_places`: RigReach.Mirrored with IsDrivenThrough walked against the driving direction: how the present walk tests sides.
- `SnakeFieldStampTests.cs`
  - `A_boundary_corner_moved_between_the_points_once_read_changes_the_stamp`: YouTurnStateMachine.SnakeFieldStamp changes when any boundary corner moves: the present cache key.
  - `A_headland_point_moved_between_the_points_once_read_changes_the_stamp`: SnakeFieldStamp changes when any headland point moves.
  - `The_same_field_gives_the_same_stamp`: SnakeFieldStamp is stable for the same field.
- `TurnReferenceAheadTests.cs`
  - `Without_the_fence_every_point_outside_the_turn_line_is_an_end`: PassEndAhead with no fence argument ends at the first exit: default of the present helper's optional argument.
- `TurnSeatedBackBesideFenceTests.cs`
  - `The_wall_stands_the_setback_before_the_end_of_the_pass`: PassSeatWall.At places the wall the setback before the pass end, either direction; none at or behind the tractor.
  - `On_the_stretch_from_the_tractor_s_point_the_wall_is_judged_by_where_the_tractor_is`: PassSeatWall.At on a sparse curve judges the wall by the tractor's position, not its nearest point.
  - `The_turn_area_is_cut_off_at_the_wall_and_keeps_its_sides`: PassSeatWall.Cut clips the turn area at the wall; HeadingsAlongWall.
- `UTurnSagittaDefaultTests.cs`
  - `DefaultUTurnStyle_IsSagitta`: The U-turn style setting defaults to Sagitta: a style of the present builders.
- `WideTurnFollowsTurnLineTests.cs`
  - `SquareHeadland_StillAWholeTurn`: Wide turn shape: tangent to the turn line and running along it between the two arcs, legs on the passes.
- `WideTurnNextPassEndTests.cs`
  - `AgOpenGPS_makes_the_same_turn_with_the_bulge_or_without`: AgOpenGPS oracle: its path is the same with or without the bulge, and ours reaches as far north as theirs.
- `SagittaTurnGeometryTests.cs`
  - `SagittaTurnGeometryTests.PlainSemicircle_NoSagitta_LandsTwoRadiiAcross`: SagittaTurnGeometry.BuildOffsetArc: plain semicircle ends 2R across, level with the start.
  - `SagittaTurnGeometryTests.PlainSemicircle_ReversesHeadingByPi`: BuildOffsetArc: semicircle end heading is reversed.
  - `SagittaTurnGeometryTests.Sagitta_LandsExactlyOnTargetRow`: BuildOffsetArc with a sagitta pullback ends on the target lateral offset, heading reversed. Mixed: lands-on-pass idea, but of the builder helper.
  - `SagittaTurnGeometryTests.Sagitta_AddsCounterArc_StartingTheOppositeWay`: Sagitta path begins with a counter-arc the opposite way.
  - `SagittaTurnGeometryTests.Sagitta_NoSagitta_HaveDifferentPaths`: Sagitta path has more points than the plain semicircle.
  - `SagittaTurnGeometryTests.LeftAndRight_AreMirrored`: BuildOffsetArc left and right end at -2R and +2R.
  - `SagittaTurnGeometryTests.Points_AreFinelySpaced_NoLargeGaps`: BuildOffsetArc point spacing under 0.15 R.
  - `SagittaTurnGeometryTests.ZeroRadius_DoesNotThrow_ReturnsStartOnly`: BuildOffsetArc with zero radius returns the start only.
  - `KeyholeTurnGeometryTests.FullWidth_IsAPlainSemicircle`: BuildKeyhole onto a pass 2R over is a plain semicircle of depth R.
  - `KeyholeTurnGeometryTests.LandsOnTheTargetPass_LevelWithTheStart_HeadingBack`: BuildKeyhole ends on the target lateral offset, level with the start, heading back.
  - `KeyholeTurnGeometryTests.IsSymmetric_AboutTheMidline`: Keyhole swings as far past the start pass as past the target (#418).
  - `KeyholeTurnGeometryTests.Report418_Rig_IsAbout20mDeep`: Keyhole for 6 m passes, 8 m radius is 19.62 m deep, spans -5 to 11 m; KeyholeDepth agrees.
  - `KeyholeTurnGeometryTests.StartsTheOppositeWay`: Keyhole right turn onto a near pass first bends left.
  - `KeyholeTurnGeometryTests.HeadingFollowsThePath`: Keyhole point headings follow the path.
  - `KeyholeTurnGeometryTests.LeftAndRight_AreMirrored`: Keyhole left and right are mirrored.
  - `KeyholeTurnGeometryTests.Points_AreFinelySpaced_NoLargeGaps`: Keyhole point spacing under 0.15 R.
  - `KeyholeTurnGeometryTests.ZeroRadius_DoesNotThrow_ReturnsStartOnly`: BuildKeyhole with zero radius returns the start only.
- `SwathOrderingTests.cs`
  - `Boustrophedon_ReturnsSequential`: SwathOrderingService.GenerateSequence helper: boustrophedon is 0..4 in order. Helper API not used by the app's turns (only SkipAndFillFrom is).
  - `Spiral_Size2_6Tracks`: GenerateSequence spiral (size 2) visits 6 tracks once. Spiral is not a mode of the planner or the app.
  - `Spiral_Size3_9Tracks`: GenerateSequence spiral (size 3) visits 9 tracks once.
  - `GeneratePathSequence_OffsetsCorrectly`: GeneratePathSequence helper maps a snake over passes -3..5 (9 entries, min -3, max 5).
- `TurnClearanceTests.cs`
  - `Inside_WellClear_IsClear`: TurnClearance.Evaluate helper (used only by YouTurnCreationService): a point well inside a 100 m square is clear.
  - `Inside_PointOutsideBoundary_IsNotClear`: TurnClearance helper: a point 1 m outside with margin 5 intrudes 6 m.
  - `Inside_WithinMarginOfEdge_IsNotClear`: TurnClearance helper: 2 m inside with margin 5 intrudes 3 m.
  - `Outside_ExclusionFarAway_IsClear`: TurnClearance helper: far from an exclusion is clear.
  - `Outside_PointInsideExclusion_IsNotClear`: TurnClearance helper: inside an exclusion is not clear.
  - `LargerMargin_ReducesClearance`: TurnClearance helper: 4 m inside is clear at margin 2, not at margin 6.
  - `SweptFootprint_RearCornerPokingOut_IsNotClear`: TurnClearance on ImplementSweptPath: a front tool reaching past the boundary is not clear. Mixed: the outcome (implement stays inside) is P.
  - `DegeneratePolygon_IsTreatedAsClear`: TurnClearance helper: a two-point polygon is treated as clear.

Also `AgOpenGpsYouTurnOracle.cs` (a helper of `AutoTurnMatchesAgOpenGpsTests` and `WideTurnNextPassEndTests`), and two of the
six cases of `RigGeometryTests.Places_the_tool_only_through_RigGeometry`, which name files of the present method.
`GpsCycleCharacterizationTests` holds the present paths in its golden files: they are made again at the switch.

