# AgOpenWeb3 Architecture

This document describes the current architecture of AgOpenWeb3, including service communication patterns, state management, domain models, and data flow.

**Last Updated:** December 2025

---

## Table of Contents

1. [Overview](#overview)
2. [Project Structure](#project-structure)
3. [Domain Models](#domain-models)
4. [Configuration System](#configuration-system)
5. [State Management](#state-management)
6. [Service Architecture](#service-architecture)
7. [Guidance Algorithms](#guidance-algorithms)
8. [UDP Protocol & PGN Format](#udp-protocol--pgn-format)
9. [View Layer](#view-layer)
10. [Data Flow Diagrams](#data-flow-diagrams)
11. [Performance Characteristics](#performance-characteristics)
12. [Coupling Analysis](#coupling-analysis)

---

## Overview

AgOpenWeb3 is a cross-platform agricultural GPS guidance application built with:
- **Avalonia UI 11.3** - Cross-platform UI framework
- **ReactiveUI 20.1** - MVVM with reactive extensions
- **.NET 10.0** - Target framework
- **Microsoft.Extensions.DependencyInjection** - Dependency injection

The architecture achieves **91.7% shared code** across platforms (Windows, macOS, Linux, iOS, Android).

### Design Principles

1. **Unified Track Model** - "An AB line is just a curve with 2 points" (Brian, AgOpenGPS creator)
2. **Zero-Copy Hot Path** - GPS→Guidance→PGN pipeline has ~0.1ms latency
3. **Reactive State** - All state objects use ReactiveUI for automatic UI binding
4. **Cross-Platform Parity** - All code MUST go in `Shared/` unless it requires platform-specific APIs

### Cross-Platform Code Rule

This is a hard architectural requirement. Putting code in a single platform folder breaks feature parity for all other platforms.

**`Shared/` (mandatory for):** All UI controls, panels, dialogs, view models, services, models, converters, styles, icons, localization, utilities.

**`Platforms/` (only for):** Application entry point (`App.axaml.cs`, `Program.cs`), DI container setup, `MainWindow`/`MainView` layout shell with platform-specific drag handlers, `MapService` (map control registration), platform APIs (file pickers, immersive mode, etc.).

When adding a new feature, verify it works on all platforms. If a UI element appears in one platform's AXAML, it must be a shared control referenced by all three.

See issues #187-192 for examples of violations that were fixed: status bars, localization, flag banners, compass buttons, and screenshot utilities were moved from Desktop-only to Shared.

---

## Project Structure

```
AgOpenWeb3/
├── Shared/                              # 91.7% - Platform-agnostic code
│   ├── AgOpenWeb.Models/            # Data models, geometry, state, configuration
│   │   ├── Base/                       # Core types: Vec2, Vec3, GeometryMath
│   │   ├── Configuration/              # Config models: VehicleConfig, ToolConfig, etc.
│   │   ├── State/                      # Runtime state: VehicleState, GuidanceState
│   │   ├── Track/                      # Unified Track model, guidance I/O
│   │   ├── YouTurn/                    # U-turn path models
│   │   ├── Field/                      # Field, boundaries, flags
│   │   └── Communication/              # UDP/PGN message models
│   │
│   ├── AgOpenWeb.Services/          # Business logic
│   │   ├── AutoSteer/                  # AutoSteerService, PgnBuilder
│   │   ├── Track/                      # TrackGuidanceService
│   │   ├── YouTurn/                    # YouTurnCreationService, YouTurnGuidanceService
│   │   ├── Geometry/                   # PolygonOffset, FenceArea, WorkedArea
│   │   ├── Headland/                   # HeadlandBuilderService
│   │   ├── AgShare/                    # Cloud sync services
│   │   ├── IsoXml/                     # ISOBUS XML import/export
│   │   └── Interfaces/                 # Service interfaces
│   │
│   ├── AgOpenWeb.ViewModels/        # MVVM ViewModels
│   │   ├── MainViewModel.cs            # Main orchestrator (26+ dependencies)
│   │   └── ConfigurationViewModel.cs   # Configuration dialog logic
│   │
│   └── AgOpenWeb.Views/             # Shared UI
│       ├── Controls/
│       │   ├── DrawingContextMapControl.cs  # Map rendering (30 FPS)
│       │   ├── Panels/                 # Navigation, simulator, section controls
│       │   └── Dialogs/                # Configuration, field selection, etc.
│       ├── Converters/                 # Value converters for XAML
│       └── Assets/                     # Icons, images
│
├── Platforms/                           # 8.3% - Platform-specific code
│   ├── AgOpenWeb.Desktop/           # Windows/macOS/Linux
│   │   ├── Views/MainWindow.axaml      # Desktop window with drag handlers
│   │   ├── Services/                   # DialogService, MapService
│   │   └── DependencyInjection/        # DI registration
│   │
│   ├── AgOpenWeb.iOS/               # iOS/iPadOS
│   │   ├── Views/MainView.axaml        # iOS view with drag handlers
│   │   ├── Services/                   # Platform services
│   │   └── DependencyInjection/        # DI registration
│   │
│   └── AgOpenWeb.Android/           # Android
│
├── TestRunner/                          # Test harness for guidance algorithms
├── Reference/                           # PGN specs, protocol documentation
└── Plans/                               # Architecture and implementation plans
```

---

## Domain Models

### Core Geometry Types

Located in `Shared/AgOpenWeb.Models/Base/`:

#### Vec2 - 2D Point
```csharp
public struct Vec2
{
    public double Easting { get; set; }   // X coordinate (meters)
    public double Northing { get; set; }  // Y coordinate (meters)
}
```

#### Vec3 - 2D Point with Heading
```csharp
public struct Vec3
{
    public double Easting { get; set; }   // X coordinate (meters)
    public double Northing { get; set; }  // Y coordinate (meters)
    public double Heading { get; set; }   // Heading in radians

    public Vec2 ToVec2() => new Vec2(Easting, Northing);
    public double GetLength() => Math.Sqrt(Easting * Easting + Northing * Northing);
}
```

#### GeometryMath - Utility Functions
```csharp
public static class GeometryMath
{
    // Unit conversion constants
    public const double m2ft = 3.28084;
    public const double ft2m = 0.3048;
    public const double ha2ac = 2.47105;
    public const double twoPI = 6.28318530717958647692;
    public const double PIBy2 = 1.57079632679489661923;

    // Angle conversions
    public static double ToDegrees(double radians);
    public static double ToRadians(double degrees);
    public static double AngleDiff(double angle1, double angle2);  // Range 0–π

    // Distance calculations
    public static double Distance(Vec2 first, Vec2 second);
    public static double Distance(Vec3 first, Vec3 second);
    public static double DistanceSquared(Vec3 first, Vec3 second);  // Faster for comparisons

    // Polygon operations
    public static bool IsPointInPolygon(IReadOnlyList<Vec3> polygon, Vec3 testPoint);
    public static Vec2? RaycastToPolygon(Vec3 origin, IReadOnlyList<Vec3> polygon);

    // Splines
    public static Vec3 Catmull(double t, Vec3 p0, Vec3 p1, Vec3 p2, Vec3 p3);
}
```

### Unified Track Model

The key architectural insight: **"An AB line is just a curve with 2 points."**

Located in `Shared/AgOpenWeb.Models/Track/Track.cs`:

```csharp
public enum TrackType
{
    ABLine = 2,         // 2 points, infinite extension
    Curve = 4,          // N points, finite
    BoundaryOuter = 8,  // Boundary offset outward
    BoundaryInner = 16, // Boundary offset inward
    BoundaryCurve = 32, // Boundary curve
    WaterPivot = 64     // Circular, closed loop
}

public class Track
{
    public string Name { get; set; }
    public List<Vec3> Points { get; set; }    // AB lines have 2, curves have N
    public TrackType Type { get; set; }
    public bool IsClosed { get; set; }        // Water pivot, boundary tracks
    public bool IsActive { get; set; }
    public bool IsVisible { get; set; }
    public double NudgeDistance { get; set; } // Accumulated offset (+ = right)

    // Computed properties
    public bool IsABLine => Points.Count == 2 && Type == TrackType.ABLine;
    public bool IsCurve => Points.Count > 2 || Type == TrackType.Curve;
    public double Heading => Math.Atan2(Points[1].Easting - Points[0].Easting,
                                         Points[1].Northing - Points[0].Northing);

    // Factory methods
    public static Track FromABLine(string name, Vec3 pointA, Vec3 pointB);
    public static Track FromCurve(string name, List<Vec3> points, bool isClosed = false);
    public static Track FromABLine(ABLine legacy);  // Migration helper
    public ABLine ToABLine();                       // File compatibility
}
```

**Benefits of unified track:**
- Single `TrackGuidanceService` handles all track types
- Same Pure Pursuit/Stanley algorithms work for AB lines and curves
- Reduced ~2,100 lines of duplicated guidance code
- Simplified file I/O and state management

---

## Configuration System

### ConfigurationStore (Static Singleton)

Central repository for all user-configurable settings. Located in `Shared/AgOpenWeb.Models/Configuration/ConfigurationStore.cs`:

```csharp
public class ConfigurationStore : ReactiveObject
{
    public static ConfigurationStore Instance { get; }

    public VehicleConfig Vehicle { get; }      // Physical dimensions, steering limits
    public ToolConfig Tool { get; }            // Implement width, sections, hitch
    public GuidanceConfig Guidance { get; }    // U-turn params, tram lines, algorithms
    public DisplayConfig Display { get; }      // Grid, day/night, camera settings
    public ConnectionConfig Connection { get; } // NTRIP, GPS quality, UDP ports
    public MachineConfig Machine { get; }      // Hydraulics, pin assignments
    public AhrsConfig Ahrs { get; }            // IMU settings, roll compensation
    public SimulatorConfig Simulator { get; }  // Simulation parameters

    public event EventHandler? ProfileLoaded;
    public event EventHandler? ProfileSaved;
}
```

### Configuration Sub-Models

All inherit from `ReactiveObject` for automatic UI binding:

#### VehicleConfig
```csharp
public class VehicleConfig : ReactiveObject
{
    public string Name { get; set; }
    public VehicleType Type { get; set; }        // Tractor, Harvester, FourWD
    public double Wheelbase { get; set; }        // meters
    public double TrackWidth { get; set; }       // meters
    public double AntennaHeight { get; set; }    // meters
    public double AntennaPivot { get; set; }     // meters (fore/aft offset)
    public double AntennaOffset { get; set; }    // meters (lateral offset)
    public double MaxSteerAngle { get; set; }    // degrees
    public double MaxAngularVelocity { get; set; }

    // Computed
    public double MinTurningRadius => Wheelbase / Math.Tan(MaxSteerAngle * π/180);
}
```

#### ToolConfig
```csharp
public class ToolConfig : ReactiveObject
{
    public double Width { get; set; }            // meters
    public double Overlap { get; set; }          // meters
    public double Offset { get; set; }           // lateral offset
    public double HitchLength { get; set; }      // meters to hitch point
    public double TrailingHitchLength { get; set; }
    public double LookAheadOnSetting { get; set; }
    public double LookAheadOffSetting { get; set; }
    public double TurnOffDelay { get; set; }
    public int NumSections { get; set; }
    public double[] SectionWidths { get; set; }
    public bool IsToolTrailing { get; set; }
    public bool IsWorkSwitchEnabled { get; set; }
    public bool IsWorkSwitchActiveLow { get; set; }
}
```

#### GuidanceConfig
```csharp
public class GuidanceConfig : ReactiveObject
{
    // Pure Pursuit
    public double GoalPointDistance { get; set; }
    public double PurePursuitIntegralGain { get; set; }

    // Stanley
    public double StanleyHeadingErrorGain { get; set; }
    public double StanleyDistanceErrorGain { get; set; }
    public double StanleyIntegralGain { get; set; }

    // U-Turn
    public double UTurnRadius { get; set; }
    public double UTurnExtension { get; set; }
    public double UTurnDistanceFromBoundary { get; set; }
    public double UTurnSmoothing { get; set; }
    public double MaxTurnLength { get; set; }   // the search planner's longest turn (planner switch)

    // Tram Lines
    public bool TramLinesEnabled { get; set; }
    public int TramPasses { get; set; }
}
```

#### ConnectionConfig
```csharp
public class ConnectionConfig : ReactiveObject
{
    // NTRIP
    public string NtripCasterHost { get; set; }
    public int NtripCasterPort { get; set; }
    public string NtripMountPoint { get; set; }
    public string NtripUsername { get; set; }
    public string NtripPassword { get; set; }
    public bool NtripAutoConnect { get; set; }

    // GPS Quality
    public int MinFixQuality { get; set; }       // 0=None, 1=GPS, 2=DGPS, 4=RTK Fix
    public double MaxHdop { get; set; }
    public double MaxDifferentialAge { get; set; }

    // Dual GPS
    public bool IsDualGps { get; set; }
    public double DualHeadingOffset { get; set; }
    public double DualSwitchSpeed { get; set; }

    // Heading
    public double HeadingFusionWeight { get; set; }  // GPS vs IMU blend
}
```

### Configuration Data Flow

```
User Input (UI) → ConfigurationViewModel → ConfigurationStore.Instance
                                                    ↓
                                           RaiseAndSetIfChanged()
                                                    ↓
                              ┌─────────────────────┴─────────────────────┐
                              ↓                                           ↓
                    UI Binding Updates                          Services Read On Use
                    (automatic via ReactiveUI)          (ConfigurationStore.Instance.X.Y)
```

---

## State Management

### ApplicationState (Static Singleton)

Runtime state that is **not** persisted. Located in `Shared/AgOpenWeb.Models/State/ApplicationState.cs`:

```csharp
public class ApplicationState : ReactiveObject
{
    public static ApplicationState Instance { get; }

    public VehicleState Vehicle { get; }       // Position, heading, speed, GPS quality
    public GuidanceState Guidance { get; }     // Active track, XTE, steer angle
    public SectionState Sections { get; }      // Section on/off states
    public ConnectionState Connections { get; } // Module connection status
    public FieldState Field { get; }           // Active field, boundaries
    public YouTurnState YouTurn { get; }       // U-turn path, state
    public BoundaryRecState BoundaryRec { get; } // Recording state
    public SimulatorState Simulator { get; }   // Simulator mode state
    public UIState UI { get; }                 // Dialog visibility, panel states

    public event EventHandler? StateReset;
}
```

### State Sub-Models

#### VehicleState
```csharp
public class VehicleState : ReactiveObject
{
    // Position
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public double Altitude { get; set; }
    public double Easting { get; set; }
    public double Northing { get; set; }
    public double Heading { get; set; }        // radians
    public double Speed { get; set; }          // m/s

    // GPS Quality
    public int FixQuality { get; set; }
    public int Satellites { get; set; }
    public double Hdop { get; set; }
    public double DifferentialAge { get; set; }

    // IMU
    public double Roll { get; set; }
    public double Pitch { get; set; }
    public double YawRate { get; set; }
}
```

#### GuidanceState
```csharp
public class GuidanceState : ReactiveObject
{
    public Track? ActiveTrack { get; set; }
    public double CrossTrackError { get; set; }    // meters
    public double SteerAngle { get; set; }         // degrees
    public double HeadingError { get; set; }       // degrees
    public bool IsOnTrack { get; set; }
    public int CurrentTrackIndex { get; set; }
    public double DistanceToTurn { get; set; }
}
```

### ReactiveUI Property Change Pattern

All state objects use consistent pattern:

```csharp
public class ExampleState : ReactiveObject
{
    private double _value;
    public double Value
    {
        get => _value;
        set => this.RaiseAndSetIfChanged(ref _value, value);
    }
}
```

This enables:
- Automatic UI binding updates via Avalonia
- Observable sequences via `WhenAnyValue()`
- Computed property dependencies via `RaisePropertyChanged()`

---

## Service Architecture

### Dependency Injection Setup

The services are registered once, in `Shared/AgOpenWeb.RemoteWiring/BackendServices.cs`, which all
three heads call; a head adds only what is its own (5 to 9 registrations: the battery, the device
info, the network watcher and network info, the VT service). Every service is a singleton, the `MainViewModel` too
(one per backend).

`WebBackend` owns the services' lifetimes, so the view model holds none:

1. **Build.** The container is built; `WebBackend.WireCrossServices` joins the services that need
   each other (UDP to AutoSteer for the zero-copy path, the control tick to the 100 Hz loop, the
   tram, tool-position and Smart WAS services to AutoSteer).
2. **Subscribe.** The view model is made on the host loop; its constructor only subscribes to the
   events it shows. It starts nothing.
3. **Start.** `WebBackend.StartServices` starts them in a stated order: battery, AutoSteer, the GPS
   pipeline, the 100 Hz control loop, chart data, `RenderPose`, then the view model's own start
   once the UDP port is open. A service started before the view model subscribed would send its
   first events to nobody.
4. **Stop.** `WebBackend.StopServices`, when the web server stops: the reverse order.

A new service takes its configuration and state by injection, not through
`ConfigurationStore.Instance` or `ApplicationState.Instance` (pattern 3 below is the older code).

### Service Communication Patterns

#### Pattern 1: Event-Based Communication

| Service | Events |
|---------|--------|
| `UdpCommunicationService` | `DataReceived`, `ModuleConnectionChanged` |
| `GpsService` | `GpsDataUpdated` |
| `AutoSteerService` | `StateUpdated` |
| `NtripClientService` | `ConnectionStatusChanged`, `RtcmDataReceived` |
| `BoundaryRecordingService` | `StateChanged`, `PointAdded` |
| `ModuleCommunicationService` | `AutoSteerToggleRequested`, `SectionMasterToggleRequested` |
| `ConfigurationService` | `ProfileLoaded`, `ProfileSaved` |
| `FieldService` | `ActiveFieldChanged` |

#### Pattern 2: Direct Service Calls (Hot Path)

For latency-critical operations:

```csharp
// UdpCommunicationService.cs
if (_receiveBuffer[0] == (byte)'$' && _autoSteerService != null)
{
    // Direct call - no event, no copy, ~0.1ms total
    _autoSteerService.ProcessGpsBuffer(_receiveBuffer, bytesReceived);
}
```

#### Pattern 3: Static Singleton Access

Services read configuration directly:

```csharp
// Any service
var wheelbase = ConfigurationStore.Instance.Vehicle.Wheelbase;
var minFix = ConfigurationStore.Instance.Connection.MinFixQuality;
```

### Service Inventory

#### Core Services

| Service | Purpose |
|---------|---------|
| `UdpCommunicationService` | UDP send/receive on port 9999, module broadcast on 8888 |
| `AutoSteerService` | Zero-copy GPS→Guidance→PGN pipeline |
| `GpsService` | GPS data processing, event firing |
| `NtripClientService` | NTRIP RTK corrections via HTTP/1.1 |

#### Guidance Services

| Service | Purpose |
|---------|---------|
| `TrackGuidanceService` | Pure Pursuit + Stanley algorithms for all track types |
| `YouTurnGuidanceService` | U-turn path following |
| `YouTurnCreationService` | Generate U-turn paths from boundaries |
| `TramlineService` | Tramline calculations |

#### Field Services

| Service | Purpose |
|---------|---------|
| `FieldService` | Field loading/saving/management |
| `BoundaryRecordingService` | Record field boundaries from GPS |
| `HeadlandBuilderService` | Generate headland zones |
| `HeadlandDetectionService` | Detect when entering/exiting headland |

#### Geometry Services

| Service | Purpose |
|---------|---------|
| `PolygonOffsetService` | Offset boundaries inward/outward |
| `WorkedAreaService` | Track coverage area |
| `FenceAreaService` | Calculate enclosed areas |
| `FenceLineService` | Fence/boundary line operations |

---

## Guidance Algorithms

### TrackGuidanceService

Located in `Shared/AgOpenWeb.Services/Track/TrackGuidanceService.cs`.

Handles both **Pure Pursuit** and **Stanley** algorithms for all track types (AB lines and curves).

#### Input/Output Models

```csharp
public class TrackGuidanceInput
{
    public Track Track { get; set; }
    public Vec3 PivotPosition { get; set; }      // Vehicle pivot point
    public Vec3 SteerPosition { get; set; }      // Front axle position
    public double FixHeading { get; set; }       // Current heading (radians)
    public double Wheelbase { get; set; }
    public double MaxSteerAngle { get; set; }
    public double GoalPointDistance { get; set; } // Pure Pursuit lookahead
    public double AvgSpeed { get; set; }         // km/h
    public double ImuRoll { get; set; }          // Roll angle for sidehill comp
    public double SideHillCompFactor { get; set; }
    public bool UseStanley { get; set; }
    public bool IsReverse { get; set; }
    public bool IsHeadingSameWay { get; set; }
    public bool IsAutoSteerOn { get; set; }
    public TrackGuidanceState? PreviousState { get; set; }

    // Stanley-specific
    public double StanleyHeadingErrorGain { get; set; }
    public double StanleyDistanceErrorGain { get; set; }
    public double StanleyIntegralGain { get; set; }

    // Pure Pursuit-specific
    public double PurePursuitIntegralGain { get; set; }
}

public class TrackGuidanceOutput
{
    public double SteerAngle { get; set; }          // degrees
    public double CrossTrackError { get; set; }     // meters
    public double DistanceFromLinePivot { get; set; }
    public double HeadingErrorDegrees { get; set; }
    public Vec2 GoalPoint { get; set; }             // Pure Pursuit target
    public Vec2 ClosestPointPivot { get; set; }
    public double PurePursuitRadius { get; set; }
    public short GuidanceLineDistanceOff { get; set; }  // For PGN (mm)
    public short GuidanceLineSteerAngle { get; set; }   // For PGN (degrees*100)
    public bool IsAtEndOfTrack { get; set; }
    public TrackGuidanceState State { get; set; }
}
```

#### Pure Pursuit Algorithm

```
1. Find nearest segment on track (indexA, indexB)
2. Calculate cross-track error (perpendicular distance to line)
3. Find closest point on segment
4. Project goal point ahead by GoalPointDistance:
   - AB Line: project along infinite line
   - Curve: walk along curve points
5. Calculate lateral offset to goal point
6. Apply Pure Pursuit formula:
   SteerAngle = atan(2 * lateralOffset * wheelbase / goalPointDistSq)
7. Apply integral correction for steady-state error
8. Apply sidehill compensation (if IMU roll available)
9. Clamp to MaxSteerAngle
```

#### Stanley Algorithm

```
1. Find nearest segment on track (indexA, indexB)
2. Calculate cross-track error at steer axle position
3. Apply integral offset to create virtual offset line
4. Calculate heading error (vehicle heading vs track heading)
5. Apply Stanley formula:
   headingComponent = headingError * headingGain
   xteComponent = atan(distanceGain * XTE / speed)
   SteerAngle = -(headingComponent + xteComponent)
6. Apply sidehill compensation
7. Clamp to MaxSteerAngle
```

#### Key Formulas

**Cross-Track Error (signed perpendicular distance):**
```
XTE = ((dz * point.Easting) - (dx * point.Northing)
       + (B.Easting * A.Northing) - (B.Northing * A.Easting))
      / sqrt(dz² + dx²)
```

**Pure Pursuit Radius:**
```
radius = goalPointDistSq / (2 * lateralOffset)
```

**Pure Pursuit Steer Angle:**
```
steerAngle = atan(2 * wheelbase * sin(α) / lookAheadDistance)
           = atan(2 * lateralOffset * wheelbase / goalPointDistSq)
```

---

## UDP Protocol & PGN Format

### Network Configuration

| Port | Direction | Purpose |
|------|-----------|---------|
| 9999 | Receive | GPS/PANDA sentences from AiO board |
| 8888 | Send | PGN messages to modules (broadcast 192.168.5.255) |

### PGN Message Format

All messages follow AgOpenGPS standard:

```
[0x80, 0x81, Source, PGN, Length, Data..., CRC]
```

| Byte | Value | Description |
|------|-------|-------------|
| 0 | 0x80 | Header 1 |
| 1 | 0x81 | Header 2 |
| 2 | 0x7F | Source (AgIO/AgOpenGPS) |
| 3 | PGN | Message type |
| 4 | Length | Data bytes count |
| 5-N | Data | Payload |
| N+1 | CRC | Sum of bytes 2 through N |

### PGN 254 (0xFE) - AutoSteer Data

Sent at 10Hz (every GPS update):

```
Byte 5-6:  Speed (high/low, km/h × 10)
Byte 7:    Status
           Bit 0: Steer switch active
           Bit 1: Work switch active
           Bit 2: AutoSteer engaged
           Bit 3: GPS valid
           Bit 4: Guidance valid
Byte 8-9:  SteerAngle × 100 (high/low, signed)
Byte 10:   XTE (cross-track error, cm, signed byte)
Byte 11:   SC1to8 (sections 1-8 bitmask)
Byte 12:   SC9to16 (sections 9-16 bitmask)
Byte 13:   CRC
```

### PGN 239 (0xEF) - Machine Data

```
Byte 5:  U-turn state
Byte 6:  Speed × 10 (single byte)
Byte 7:  Hydraulic lift state
Byte 8:  Tramline state
Byte 9:  Geo Stop: 1 while the pivot is outside the field (outside the outer
         boundary or inside an inner one), else 0. Autosteer stays on (#494).
Byte 10: Reserved
Byte 11: SC1to8
Byte 12: SC9to16
Byte 13: CRC
```

### PgnBuilder (Zero-Allocation)

Located in `Shared/AgOpenWeb.Services/AutoSteer/PgnBuilder.cs`:

```csharp
public static class PgnBuilder
{
    // Thread-local buffers for zero allocation
    [ThreadStatic]
    private static byte[]? _autoSteerBuffer;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte[] BuildAutoSteerPgn(ref VehicleState state)
    {
        _autoSteerBuffer ??= new byte[14];
        var buf = _autoSteerBuffer;

        // Build packet directly into reused buffer
        buf[0] = 0x80; buf[1] = 0x81; buf[2] = 0x7F;
        buf[3] = 0xFE; buf[4] = 8;
        // ... populate data ...
        buf[13] = CalculateCrc(buf, 2, 11);

        return buf;
    }
}
```

---

## View Layer

### View Hierarchy

```
Platform MainWindow/MainView
├── DrawingContextMapControl          # Map rendering (30 FPS)
├── LeftNavigationPanel               # Main navigation sidebar
│   ├── FileMenuPanel
│   ├── JobMenuPanel
│   ├── FieldToolsPanel
│   ├── SimulatorPanel
│   └── ViewSettingsPanel
├── RightNavigationPanel              # Section and status controls
│   └── SectionControlPanel
├── BottomNavigationPanel             # Bottom toolbar
├── DialogOverlayHost                 # Modal dialog container
│   ├── FieldSelectionDialogPanel
│   ├── ConfigurationDialog
│   │   ├── VehicleConfigTab
│   │   ├── ToolConfigTab (with sub-tabs)
│   │   ├── UTurnConfigTab
│   │   ├── MachineControlConfigTab
│   │   ├── TramConfigTab
│   │   ├── SourcesConfigTab (GPS, NTRIP, Roll sub-tabs)
│   │   ├── DisplayConfigTab
│   │   └── AdditionalOptionsConfigTab
│   ├── TracksDialogPanel
│   ├── HeadlandBuilderDialogPanel
│   ├── NewFieldDialogPanel
│   ├── DrawABDialogPanel
│   ├── NumericInputDialogPanel
│   └── ... (20+ dialogs)
└── BoundaryRecordingPanel            # Floating panel
```

### Map Rendering

`DrawingContextMapControl` uses Avalonia's `DrawingContext` (not OpenGL):

```csharp
public class DrawingContextMapControl : Control
{
    private readonly DispatcherTimer _renderTimer;

    public DrawingContextMapControl()
    {
        _renderTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(33)  // 30 FPS
        };
        _renderTimer.Tick += (s, e) => InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        // Draw field boundaries
        // Draw tracks
        // Draw vehicle
        // Draw coverage
        // Draw U-turn path
        // etc.
    }
}
```

### Dialog Pattern

Dialogs are overlay panels controlled by ViewModel visibility:

```xml
<!-- In MainWindow.axaml -->
<dialogs:ConfigurationDialog IsVisible="{Binding IsConfigurationDialogVisible}"/>
<dialogs:FieldSelectionDialogPanel IsVisible="{Binding IsFieldSelectionDialogVisible}"/>
```

```csharp
// In MainViewModel
public bool IsConfigurationDialogVisible
{
    get => _isConfigurationDialogVisible;
    set => this.RaiseAndSetIfChanged(ref _isConfigurationDialogVisible, value);
}

public void ShowConfigurationDialog() => IsConfigurationDialogVisible = true;
public void HideConfigurationDialog() => IsConfigurationDialogVisible = false;
```

### Draggable Panels

Panels use `DraggableRotatablePanel` base class or Canvas positioning:

```csharp
// In platform MainWindow.axaml.cs or MainView.axaml.cs
private void OnPanelPointerPressed(object sender, PointerPressedEventArgs e)
{
    _isDragging = true;
    _dragStart = e.GetPosition(MainCanvas);
    _panelStart = new Point(Canvas.GetLeft(panel), Canvas.GetTop(panel));
}

private void OnPanelPointerMoved(object sender, PointerEventArgs e)
{
    if (_isDragging)
    {
        var current = e.GetPosition(MainCanvas);
        Canvas.SetLeft(panel, _panelStart.X + current.X - _dragStart.X);
        Canvas.SetTop(panel, _panelStart.Y + current.Y - _dragStart.Y);
    }
}
```

---

## Data Flow Diagrams

### GPS Data Flow (Hot Path)

```
UDP Port 9999 (GPS/PANDA from AiO)
         │
         ▼
┌─────────────────────────────────────────────────────────────────┐
│              UdpCommunicationService.ReceiveCallback()          │
│                                                                 │
│  if (buffer[0] == '$')  // NMEA/PANDA sentence                 │
│      _autoSteerService.ProcessGpsBuffer(buffer, length)        │
└─────────────────────────────────────────────────────────────────┘
         │ Direct call (zero-copy)
         ▼
┌─────────────────────────────────────────────────────────────────┐
│                   AutoSteerService.ProcessGpsBuffer()           │
│                                                                 │
│  1. NmeaParserServiceFast.ParseIntoState() → VehicleState      │
│     - Span<byte> parsing, no string allocation                 │
│     - 0.024µs per parse (13x faster than string-based)         │
│                                                                 │
│  2. Update local coordinates (Easting/Northing)                │
│     - WGS84 → local plane projection                           │
│                                                                 │
│  3. TrackGuidanceService.CalculateGuidance()                   │
│     - Pure Pursuit or Stanley algorithm                        │
│     - Returns SteerAngle, XTE                                  │
│                                                                 │
│  4. PgnBuilder.BuildAutoSteerPgn(ref state)                    │
│     - Thread-local buffer, zero allocation                     │
│                                                                 │
│  5. UdpCommunicationService.SendToModules(pgn)                 │
│     - Async UDP send to 192.168.5.255:8888                     │
│                                                                 │
│  Total latency: ~0.1ms                                         │
└─────────────────────────────────────────────────────────────────┘
         │
         ▼
UDP Port 8888 (PGN 254 to AutoSteer module)
```

### Passive implement guidance

The `passive` feature switch controls registration of `PassiveGuidanceService` and
`DrillMotionSource`. With the switch off, the host leaves UDP 9990 closed and the
GPS pipeline supplies zero passive correction. With it on, the T wheel controls
engagement independently of receiver monitoring.

| Owner | Responsibility |
|---|---|
| Implement UDP receiver | Assemble complete fixes and flag interruptions between tractor fixes. Supply arrival, rate, time and sentence sensors to the shared data-quality monitor for status, logs and dumps. |
| GPS worker | In `RunCycle`, call `PassiveGuidanceService.Update` before `GuidanceStep.Run`. Project the antenna to the working center and compute a bounded offset on the current fix. Saved curves use `GuidanceStep.NominalCurvePass`. |
| Guidance | Display the nominal implement pass. For tractor steering, subtract the direction-adjusted physical tool shift and add the signed passive correction. AutoSteer calculates the steering command. |
| Host loop | Dispatch drill commands through `PassiveHost`. Apply `GpsCycleResult.PassiveChange` on the host and persist completed calibration through `PassiveCalibrationStore`. |

A bad implement signal suppresses correction immediately. The worker latches the
interruption for that engagement, so recovered fixes cannot restart correction while
the host is busy. The host compares engagement and preview identities before applying
a delayed result. A stale result cannot cancel a new engagement or overwrite a replacement
calibration. Data-quality warnings alone do not steer the tractor.

In simulation, `DrillMotionSource` owns the drift model for one session. The tool
position writer samples the displacement once. Rendering and simulated GPS use that
sample. Ending the session invalidates the sample. The GPS worker reads the selected
[calibration](PASSIVE_GUIDANCE_README.md#calibration-storage) from memory.

This branch still calls the passive service inline. A separate cycle step and the
boundary for preparing the nominal pass remain open design work.

### Module Communication Flow

```
UDP Port 9999 (Module responses)
         │
         ▼
┌─────────────────────────────────────────────────────────────────┐
│              UdpCommunicationService.ReceiveCallback()          │
│                                                                 │
│  Check PGN header (0x80, 0x81)                                 │
│  Parse source, PGN number, length                              │
│  Fire DataReceived event                                        │
│  Update module connection timestamps                            │
└─────────────────────────────────────────────────────────────────┘
         │ Event
         ▼
┌─────────────────────────────────────────────────────────────────┐
│                  MainViewModel.OnUdpDataReceived()              │
│                                                                 │
│  Route to ModuleCommunicationService.CheckSwitches()           │
│  Update ApplicationState.Connections                            │
└─────────────────────────────────────────────────────────────────┘
         │
         ▼
┌─────────────────────────────────────────────────────────────────┐
│              ModuleCommunicationService.CheckSwitches()         │
│                                                                 │
│  Parse work switch, steer switch states from PGN              │
│  Compare with previous state                                   │
│  Fire AutoSteerToggleRequested if steer switch changed         │
│  Fire SectionMasterToggleRequested if work switch changed      │
└─────────────────────────────────────────────────────────────────┘
         │ Event
         ▼
┌─────────────────────────────────────────────────────────────────┐
│            MainViewModel.OnAutoSteerToggleRequested()           │
│                                                                 │
│  Toggle AutoSteer engaged state                                │
│  Update ApplicationState.Guidance                               │
│  Update UI                                                      │
└─────────────────────────────────────────────────────────────────┘
```

### NTRIP Data Flow

```
┌─────────────────────────────────────────────────────────────────┐
│                  NtripSession (Services/Ntrip)                  │
│                                                                 │
│  HTTP/1.1 GET /mountpoint, Ntrip-Version: Ntrip/2.0             │
│  (NTRIP 1.0 once, for a caster that does not understand 2.0)    │
│  Classifies the reply, retries with a backoff, keeps            │
│  NtripSessionStatus                                             │
└─────────────────────────────────────────────────────────────────┘
         │ TCP stream (bytes)
         ▼
┌─────────────────────────────────────────────────────────────────┐
│                      NtripClientService                         │
│                                                                 │
│  ChunkedDecoder → RtcmFramer → RtcmQueue (paced datagrams)      │
│  Fire RtcmDataReceived, ConnectionStatusChanged                 │
└─────────────────────────────────────────────────────────────────┘
         │ UDP 2233: the GPS module's address, else the subnet broadcast
         ▼
┌─────────────────────────────────────────────────────────────────┐
│                  AiO board → GPS receiver                       │
└─────────────────────────────────────────────────────────────────┘
```

---

## Performance Characteristics

### Zero-Copy GPS Pipeline

| Stage | Typical | Max | Allocations |
|-------|---------|-----|-------------|
| UDP Receive | <1ms | 2ms | 0 (reused buffer) |
| NMEA Parse | 0.024µs | 0.1µs | 0 (Span-based) |
| Guidance Calc | ~50µs | 200µs | 0 (stack) |
| PGN Build | <1µs | 2µs | 0 (ThreadStatic) |
| UDP Send | <1ms | 2ms | 0 (async) |
| **Total** | **~0.1ms** | **~5ms** | **0 bytes** |

### Compared to Original Target

- **Target:** <20ms GPS-to-PGN latency
- **Achieved:** ~0.1ms (100x better)
- **Method:** Zero-copy path, no events, no dispatcher

### UI Performance

| Metric | Value |
|--------|-------|
| Map render rate | 30 FPS (configurable) |
| State updates | Async via `Dispatcher.UIThread.Post()` |
| UI binding | ReactiveUI property change notifications |

### Memory Profile

| Component | Lifetime | Pattern |
|-----------|----------|---------|
| Singleton services | Application | ~20 instances |
| State objects | Application | Mutable, in-place updates |
| PGN buffers | Thread | ThreadStatic, reused |
| Guidance state | Per-calculation | Stack allocated |

---

## Coupling Analysis

### Tight Coupling Points

| Coupling | Location | Reason |
|----------|----------|--------|
| ConfigurationStore static | Older services | Historical; new services take it by injection |
| ApplicationState static | Older services | Historical; new services take it by injection |
| RemoteServerWiring → MainViewModel | Every web command | The VM forwards commands to the services while they move (the surface is held by `MainViewModelSurfaceTests`) |
| UDP↔AutoSteer | `WebBackend.WireCrossServices` | Required for zero-copy performance |
| Tram, tool position, Smart WAS → AutoSteer | `WebBackend.WireCrossServices` | Joined through casts to `AutoSteerService`, not its interface |

### Loose Coupling Points

| Pattern | Used For |
|---------|----------|
| Event-based | Non-critical service communication |
| Interface-based DI | All service dependencies |
| Intents in, snapshot out | The host loop and the GPS cycle (`PipelineIntents`, the cycle's snapshot) |

### MainViewModel: a consumer of the application

The refactor of November 2026 (`Plans/Completed/MAINVIEWMODEL_REFACTOR_PLAN.md`) took startup,
the field's state, the control path and the GPS cycle out of the view model. What it still does:

1. **Command routing**: the web commands reach it through `RemoteServerWiring` and it hands each
   to the service that owns it.
2. **Event aggregation**: it subscribes to the services' events and mirrors what the page shows
   into `ApplicationState`, the page's read projection.
3. **The field session** (`MainViewModel.FieldSession.cs`): opening and closing a field, each one
   declared list of steps, each domain's open beside its close (`MainViewModel.FieldSteps.cs`).
   What a field owns (flags, headland segments, boundary list, tracks) is in `FieldSessionData`,
   made new on every open and close, so nothing outlives its field by a forgotten reset.

Its threads are stated in `MainViewModel.Threads.cs`: its state is the host loop's, and every
handler raised on another thread crosses by a post or a single value.

**The threads of the control path:**

| Work | Where | Thread |
|---|---|---|
| The GPS cycle, once per fix | `GpsPipelineService.RunCycle`, its steps in `Services/Pipeline/Cycle/` (`PoseStep`, `UTurnStep`, `GuidanceStep`, `ContourStep`, `HeadlandStep`, `AutoSteerRules`) | The pipeline's worker; the host loop's changes taken at its start, the snapshot the one way out |
| The 100 Hz control tick | `ControlTick` (tool, sections, PGN 254 and 239) | The control loop's timer, one tick at a time |
| The 30 Hz render pull | `RenderPose` (the map's pose between fixes) | The host loop, on its timer |
| Commands, events shown, the field session | `MainViewModel` | The host loop (`HostLoopDispatcher`) |

Each service states in its header the thread that owns its state and how a change crosses;
writes are checked (`OwnerThread`, `IUiDispatcher.CheckAccess`) in debug and test builds.

---

## Future Architecture Considerations

The next steps toward "the app runs without a MainViewModel" are listed in the plan's Phase 3:
the web commands moved from the view model to the domain services a group at a time (control
authority kept), and the statics left.

**Key Constraint:** Preserve the **~0.1ms zero-copy hot path** for real-time steering control. This path should remain direct method calls, not go through a message bus.

---

## File Reference

| Area | Key Files |
|------|-----------|
| **DI Setup** | `Shared/AgOpenWeb.RemoteWiring/BackendServices.cs` (shared), `Platforms/*/DependencyInjection/ServiceCollectionExtensions.cs` (each head's own) |
| **Lifetimes** | `Shared/AgOpenWeb.RemoteWiring/WebBackend.cs` |
| **Field session** | `Shared/AgOpenWeb.ViewModels/MainViewModel.FieldSession.cs`, `FieldSteps.cs`, `FieldSessionData.cs` |
| **GPS cycle** | `Shared/AgOpenWeb.Services/Pipeline/GpsPipelineService.cs`, `Pipeline/Cycle/` |
| **Control tick** | `Shared/AgOpenWeb.Services/Pipeline/ControlTick.cs` |
| **State** | `Shared/AgOpenWeb.Models/State/ApplicationState.cs` |
| **Config** | `Shared/AgOpenWeb.Models/Configuration/ConfigurationStore.cs` |
| **MainViewModel** | `Shared/AgOpenWeb.ViewModels/MainViewModel.cs` |
| **AutoSteer** | `Shared/AgOpenWeb.Services/AutoSteer/AutoSteerService.cs` |
| **PGN Builder** | `Shared/AgOpenWeb.Services/AutoSteer/PgnBuilder.cs` |
| **UDP** | `Shared/AgOpenWeb.Services/UdpCommunicationService.cs` |
| **Guidance** | `Shared/AgOpenWeb.Services/Track/TrackGuidanceService.cs` |
| **Track Model** | `Shared/AgOpenWeb.Models/Track/Track.cs` |
| **Geometry** | `Shared/AgOpenWeb.Models/Base/GeometryMath.cs` |
| **Vec Types** | `Shared/AgOpenWeb.Models/Base/Vec2.cs`, `Vec3.cs` |
| **Map Render** | `Shared/AgOpenWeb.Views/Controls/DrawingContextMapControl.cs` |
| **Desktop Main** | `Platforms/AgOpenWeb.Desktop/Views/MainWindow.axaml` |
| **iOS Main** | `Platforms/AgOpenWeb.iOS/Views/MainView.axaml` |
