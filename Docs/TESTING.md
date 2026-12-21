# Testing Guide

Comprehensive guide to the AgOpenWeb test suite: what exists, how to run it, how to write new tests, and when tests are required.

**Original test inventory:** April 2026. See [Passive guidance checks](#passive-guidance-checks) for the fork-specific test round.

---

## Quick Reference

```bash
# Run all tests
dotnet test Tests/AgOpenWeb.Models.Tests/
dotnet test Tests/AgOpenWeb.Services.Tests/
dotnet test Tests/AgOpenWeb.UI.Tests/

# Run with coverage
dotnet test Tests/AgOpenWeb.Services.Tests/ --collect:"XPlat Code Coverage"

# Run specific test class
dotnet test Tests/AgOpenWeb.Services.Tests/ --filter "TrackGuidanceServiceTests"

# Run single test
dotnet test Tests/AgOpenWeb.Services.Tests/ --filter "PurePursuit_VehicleLeftOfLine_SteersRight"
```

**April 2026 counts:** 72 model + 150 service + 95 UI = 317 tests
**April 2026 coverage:** ~6% models, ~20% services (critical paths covered, large gaps elsewhere)

---

## Passive guidance checks

Run these from the repository root with .NET 10. Use Debug for the service suite
because it includes a Debug-only host-thread assertion. Run the Release work budgets
separately. Avoid running concurrent builds during the steering loop timing test.

```bash
dotnet test Tests/AgOpenWeb.Services.Tests --filter 'TestCategory!=HotPath&TestCategory!=Corpus'
dotnet test Tests/AgOpenWeb.Models.Tests
dotnet test Tests/AgOpenWeb.ViewModels.Tests
dotnet test Tests/AgOpenWeb.RemoteServer.Tests
dotnet test Tests/AgOpenWeb.Services.Tests -c Release --filter 'TestCategory=HotPath'
dotnet run --project Tools/settings-readers -- --check
```

| Question | Tests to inspect |
|---|---|
| Does the master switch isolate saved Passive settings? | `DisabledPassiveTests` compares two drives on the same build with the feature disabled. |
| Does antenna placement change the calculated working center? | `PassiveOffsetTests` covers AB lines, arcs, both directions and left or right drift. |
| Can a receiver fault re-arm correction? | `ImplementGpsUdpReceiverTests`, `PassiveHostTests` and `DataQualityTests` cover interruption, delayed results and receiver warnings. |
| Can one tractor overwrite another's calibration? | `CalibrationProfileTests` covers pair selection, migration, recovery, rename and deletion. |

### Local comparison at [2fd29d44](https://github.com/D-T25/AgOpenWeb/commit/2fd29d44)

The local round recorded 1,055 model, 3,242 service, 1,284 ViewModel, 134 remote
server and 29 GPS/control budget passes. Eight service tests were skipped. The
steering loop rate fell below the minimum during concurrent jobs and passed three
isolated reruns. No performance budget was raised.

A separate one-off comparison ran the same synchronous GPS drive against
[official develop at 14593ffe](https://github.com/AgOpenGPS-Official/AgOpenWeb/commit/14593ffe31d11862e852fff6d33f8d8108f63c8f)
and this fork with Passive disabled. All 3,000 guided fixes matched byte for byte
for the recorded fields. Six northbound runs covered AB and curved tracks with a
trailing tool offset 6 inches left, centered or 6 inches right. The comparison recorded
tractor and implement pose, section states, steering, engagement, pass selection,
cross-track error, goal points and displayed track coordinates. The checked-in test
compares retained settings against clean settings within one checkout.

The [vehicle and tool course](../Tests/AgOpenWeb.VehicleToolScenarios.Tests/README.md#passive-guidance-course)
and host-loop budgets require the harness host. The local round did not run them
because UDP 9999 was occupied. A full [contribution gate round](../Plans/CONTRIBUTION_GATE_PLAN.md)
still requires all harnesses and a comparison against the current upstream base.

## Test Projects

### AgOpenWeb.Models.Tests

Pure unit tests for geometry, coordinate conversion, and math utilities. No mocking needed - these test pure functions.

| File | Tests | What it covers |
|------|-------|---------------|
| `GeometryMathTests.cs` | 37 | Angle conversion, distance, point-in-polygon, ray intersection, Catmull-Rom splines, unit constants |
| `GeoConversionTests.cs` | 21 | WGS84 to/from local coordinates, heading calculation, area computation |
| `BoundaryUtilsTests.cs` | 2 | Boundary polygon utilities |
| `CurveUtilsTests.cs` | 2 | Curve spline utilities |
| `GeoCalculationsTests.cs` | 3 | Geographic distance and area calculations |

**When to add tests here:** Any new method in `GeometryMath`, coordinate conversion, or pure data model logic.

### AgOpenWeb.Services.Tests

Service-level tests that verify business logic. Some use mocks (NSubstitute), some are integration tests with real service instances.

| File | Tests | What it covers |
|------|-------|---------------|
| `TrackGuidanceServiceTests.cs` | 20 | Pure Pursuit and Stanley algorithms, heading scenarios, multi-frame state, edge cases |
| `NmeaParserServiceTests.cs` | 16 | NMEA sentence parsing, checksum, lat/lon, fix quality, speed conversion |
| `FileIOTests.cs` | 16 | Track/boundary/settings file round-trips, heading accuracy |
| `GeoJsonFieldServiceTests.cs` | 13 | GeoJSON field format round-trips, boundary/track preservation |
| `SectionControlServiceTests.cs` | 12 | Section on/off logic, speed cutoff, master state, bitmask generation |
| `SwathOrderingTests.cs` | 11 | Boustrophedon, snake, spiral swath patterns |
| `YouTurnGuidanceServiceTests.cs` | 11 | U-turn path following, steer angle clamping, completion detection |
| `ChartDataServiceTests.cs` | 19 | Chart data lifecycle, time windows, series management |
| `ProfileJsonServiceTests.cs` | 11 | Vehicle profile JSON serialization for all config types |
| `DisplayTogglePersistenceTests.cs` | 8 | AppSettings JSON round-trip, backward compat, reactive properties |
| `GpsServiceTests.cs` | 7 | GPS connection state, timeout detection, recovery |
| `FieldSaveLoadVerificationTests.cs` | 6 | End-to-end field I/O, legacy format support |
| `GuidancePipelineIntegrationTests.cs` | 5 | Closed-loop guidance: NMEA -> guidance -> steer angle convergence |

**When to add tests here:** Any new service, algorithm, file format, or configuration persistence change.

### AgOpenWeb.ViewModels.Tests

ViewModel / control-brain logic: commands, settings persistence, dialog-less flows. Uses
`MainViewModelBuilder` for a fully mocked `MainViewModel`.

**When to add tests here:** Any new command or ViewModel flow.

---

## Test Infrastructure

### MainViewModelBuilder

Builder pattern for creating a fully-mocked `MainViewModel` for testing:

```csharp
var vm = new MainViewModelBuilder().Build();

// Access mocked services for verification
var builder = new MainViewModelBuilder();
var vm = builder.Build();
builder.SettingsService.Received(1).Save();
```

All services are mocked via NSubstitute with sensible defaults (temp paths, empty collections).

### TestSettingsService (Integration Tests)

Isolated settings service for integration tests that redirects all I/O to a temp directory:

```csharp
var settings = new TestSettingsService();
// All reads/writes go to temp dir, never touches user's Documents
```

### Integration Test Harness

`Tests/AgOpenWeb.IntegrationTests/Program.cs` provides 14+ multi-step scenarios (app startup, field loading, simulator driving, coverage painting, etc.) that can run with a real window or headless.

---

## When to Write Tests

### Required (must have tests)

- **New algorithm or calculation** - Guidance, geometry, coordinate conversion
  - Test in `AgOpenWeb.Models.Tests` or `AgOpenWeb.Services.Tests`
  - Cover: normal case, edge cases, boundary values

- **New file format or I/O** - Any new file read/write
  - Test round-trip: write -> read -> assert equal
  - Test backward compatibility: can read old format files
  - Test missing/corrupt data handling

- **New AppSettings property** - Any persisted setting
  - Test JSON round-trip serialization
  - Test default value
  - Test backward compat (old settings file missing the property)
  - See `DisplayTogglePersistenceTests.cs` as template

- **Bug fix** - Reproduce the bug in a test first, then fix
  - Prevents regression

### Recommended (should have tests)

- **New ViewModel command** - Test execution and state changes
  - Use `MainViewModelBuilder` to create isolated ViewModel
  - Assert state transitions and service calls

- **New dialog** - Test visibility state
  - Test `ShowDialog()` / `CloseDialog()` via `UIState`
  - See `UIStateDialogTests.cs` as template

- **New service** - Test public API
  - Mock dependencies via NSubstitute
  - Test state lifecycle (start, process, stop)
  - See `SectionControlServiceTests.cs` as template

### Optional (nice to have)

- **Web client checks** - Run the Desktop head `--headless` and drive the page with Playwright
  (`transport.send(...)`, read `tick` / `scene` / `statusBar`); see `CLAUDE.md`

- **Integration scenarios** - Multi-step workflows
  - Add to `IntegrationTests/Program.cs`
  - Good for verifying end-to-end data flow

---

## Writing a New Test

### Model Test (pure function)

```csharp
[TestFixture]
public class MyMathTests
{
    [Test]
    public void MyFunction_GivenInput_ReturnsExpected()
    {
        var result = GeometryMath.MyFunction(input);
        Assert.That(result, Is.EqualTo(expected).Within(0.001));
    }
}
```

### Service Test (with mocks)

```csharp
[TestFixture]
public class MyServiceTests
{
    private MyService _service;
    private IDependency _dependency;

    [SetUp]
    public void SetUp()
    {
        _dependency = Substitute.For<IDependency>();
        _service = new MyService(_dependency);
    }

    [Test]
    public void Process_WhenCondition_DoesExpectedThing()
    {
        _dependency.GetValue().Returns(42);

        _service.Process();

        Assert.That(_service.Result, Is.EqualTo(42));
        _dependency.Received(1).GetValue();
    }
}
```

### ViewModel Test

```csharp
[TestFixture]
public class MyCommandTests
{
    [Test]
    public void MyCommand_WhenExecuted_UpdatesState()
    {
        var vm = new MainViewModelBuilder().Build();

        vm.MyCommand!.Execute(null);

        Assert.That(vm.State.SomeProperty, Is.EqualTo(expected));
    }
}
```

### AppSettings Persistence Test

```csharp
[Test]
public void AppSettings_MyProperty_SurvivesJsonRoundTrip()
{
    var options = new JsonSerializerOptions
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };
    var original = new AppSettings { MyProperty = true };

    var json = JsonSerializer.Serialize(original, options);
    var deserialized = JsonSerializer.Deserialize<AppSettings>(json, options);

    Assert.That(deserialized!.MyProperty, Is.True);
}
```

## Coverage

Coverage collection is set up via `coverlet.collector` in all test projects.

```bash
# Collect coverage
dotnet test Tests/AgOpenWeb.Services.Tests/ --collect:"XPlat Code Coverage"

# Output: TestResults/{guid}/coverage.cobertura.xml
```

**Current coverage (April 2026):**
- Models: ~6% line coverage
- Services: ~20% line coverage

Coverage is low overall but focused on critical paths:
- Guidance algorithms (Pure Pursuit, Stanley)
- NMEA parsing
- Section control logic
- File I/O round-trips
- Coordinate conversion

### Coverage Gaps (known)

- `DrawingContextMapControl` - No rendering tests (visual-only)
- `UdpCommunicationService` - Network I/O, tested via integration harness
- `NtripClientService` - Network I/O
- `ConfigurationViewModel` - Large, partially tested via UI tests
- `MainViewModel` partial files - Most commands tested, some gaps in GPS handling and section control orchestration
- Coverage painting pipeline - Tested in integration harness, not unit tests

---

## Conventions

- **Framework:** NUnit 4.3 with `Assert.That()` syntax
- **Mocking:** NSubstitute
- **Naming:** `MethodName_Condition_ExpectedResult` or descriptive sentence
- **Parallelism:** Tests run in parallel by default. Use `[NonParallelizable]` for tests that modify `ConfigurationStore.Instance` or other static state
- **Tolerances:** Use `Is.EqualTo(x).Within(tolerance)` for floating-point comparisons
