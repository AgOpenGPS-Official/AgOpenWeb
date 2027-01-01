// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Pipeline;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services;
using NSubstitute;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// A job's totals in its job.json (#1195): the way driven, the area worked and the U-turns. They were
/// only copied in and out of the file, and the job is never closed (closing the field suspends it),
/// so every job.json said 0, 0 and 0. They are counted while the job is open and written on every save
/// of job.json: the field closed, the app saving the open field at exit or going to the background,
/// and a resumed job goes on from them. On the real job service, through the members the app calls.
/// </summary>
[TestFixture]
public class JobTotalsTests
{
    private const string FieldName = "North";
    private string _root = null!;
    private string _fieldDir = null!;
    private MainViewModelBuilder _b = null!;
    private JobService _jobs = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), "aow-jobtotals-" + Guid.NewGuid().ToString("N"));
        _fieldDir = Path.Combine(_root, FieldName);
        Directory.CreateDirectory(_fieldDir);
        _jobs = new JobService(() => _root);
        _b = new MainViewModelBuilder { JobService = _jobs };
    }

    [TearDown]
    public void TearDown() { try { Directory.Delete(_root, true); } catch { } }

    private MainViewModel OpenFieldWithJob()
    {
        var vm = _b.Build();
        vm.ActiveField = new Field { Name = FieldName, DirectoryPath = _fieldDir };
        vm.IsFieldOpen = true;
        _jobs.CreateJob(FieldName, "Spraying", "");
        return vm;
    }

    /// <summary>Fixes 1 m apart along the easting, from <paramref name="from"/> to <paramref name="to"/>.</summary>
    private static void Drive(MainViewModel vm, int from, int to)
    {
        for (int e = from; e <= to; e++)
            vm.ApplyGpsCycleResult(new GpsCycleResult { GpsValid = true, Easting = e, Northing = 0 });
    }

    private static void CompleteUTurn(MainViewModel vm, int at) =>
        vm.ApplyGpsCycleResult(new GpsCycleResult
        {
            GpsValid = true, Easting = at, Northing = 0, YouTurn = new YouTurnSnapshot { JustCompleted = true },
        });

    private Models.Job.Job Saved(string taskName) => _jobs.GetJob(FieldName, taskName)!;

    [Test]
    public async Task Closing_the_field_writes_the_jobs_totals()
    {
        var vm = OpenFieldWithJob();
        var task = _jobs.ActiveJob!.TaskName;
        Drive(vm, 0, 100);                   // 100 m
        CompleteUTurn(vm, 100);
        CompleteUTurn(vm, 100);
        _b.CoverageMapService.TotalWorkedArea.Returns(15_400.0);

        await vm.CloseFieldAsync();

        var job = Saved(task);
        Assert.Multiple(() =>
        {
            Assert.That(job.DistanceTraveledMeters, Is.EqualTo(100).Within(1e-6));
            Assert.That(job.UTurnCount, Is.EqualTo(2));
            Assert.That(job.AreaWorkedHectares, Is.EqualTo(1.54).Within(1e-9));
        });
    }

    [Test]
    public void Saving_the_open_field_at_exit_writes_the_jobs_totals_and_keeps_it_open()
    {
        var vm = OpenFieldWithJob();
        var task = _jobs.ActiveJob!.TaskName;
        Drive(vm, 0, 40);
        CompleteUTurn(vm, 40);
        _b.CoverageMapService.TotalWorkedArea.Returns(2_000.0);

        Assert.That(vm.SaveOpenFieldForExit(TimeSpan.FromSeconds(5)), Is.True);

        var job = Saved(task);
        Assert.Multiple(() =>
        {
            Assert.That(_jobs.ActiveJob?.TaskName, Is.EqualTo(task), "the field stays open: the app may only go to the background");
            Assert.That(job.DistanceTraveledMeters, Is.EqualTo(40).Within(1e-6));
            Assert.That(job.UTurnCount, Is.EqualTo(1));
            Assert.That(job.AreaWorkedHectares, Is.EqualTo(0.2).Within(1e-9));
        });
    }

    [Test]
    public void A_jump_is_not_driven()
    {
        var vm = OpenFieldWithJob();
        Drive(vm, 0, 10);                    // 10 m
        Drive(vm, 900, 910);                 // a jump of 890 m, then 10 m

        Assert.That(_jobs.ActiveJob!.DistanceTraveledMeters, Is.EqualTo(20).Within(1e-6),
            "the same steps as the field data card's trip distance");
        Assert.That(vm.TripDistanceMeters, Is.EqualTo(20).Within(1e-6));
    }

    [Test]
    public async Task A_resumed_job_goes_on_from_its_totals()
    {
        var vm = OpenFieldWithJob();
        var task = _jobs.ActiveJob!.TaskName;
        Drive(vm, 0, 100);
        CompleteUTurn(vm, 100);
        _b.CoverageMapService.TotalWorkedArea.Returns(5_000.0);
        await vm.CloseFieldAsync();

        // The next day: the same field and job again. The job's coverage is loaded with its area.
        vm.ActiveField = new Field { Name = FieldName, DirectoryPath = _fieldDir };
        vm.IsFieldOpen = true;
        _jobs.ResumeJob(FieldName, task);
        Drive(vm, 500, 550);                 // the first fix of the day starts the count: 50 m
        CompleteUTurn(vm, 550);
        CompleteUTurn(vm, 550);
        _b.CoverageMapService.TotalWorkedArea.Returns(8_000.0);
        await vm.CloseFieldAsync();

        var job = Saved(task);
        Assert.Multiple(() =>
        {
            Assert.That(job.DistanceTraveledMeters, Is.EqualTo(150).Within(1e-6));
            Assert.That(job.UTurnCount, Is.EqualTo(3));
            Assert.That(job.AreaWorkedHectares, Is.EqualTo(0.8).Within(1e-9));
        });
    }

    [Test]
    public void Nothing_is_counted_with_the_field_open_and_no_job()
    {
        var vm = _b.Build();
        vm.ActiveField = new Field { Name = FieldName, DirectoryPath = _fieldDir };
        vm.IsFieldOpen = true;
        Drive(vm, 0, 30);
        CompleteUTurn(vm, 30);

        var job = _jobs.CreateJob(FieldName, "Spraying", "");

        Assert.That(job.DistanceTraveledMeters, Is.Zero);
        Assert.That(job.UTurnCount, Is.Zero);
    }
}
