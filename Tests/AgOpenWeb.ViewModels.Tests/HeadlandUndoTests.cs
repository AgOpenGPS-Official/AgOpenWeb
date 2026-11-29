// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Headland;
using AgOpenWeb.Services;
using AgOpenWeb.Services.GeoJson;
using AgOpenWeb.Services.Headland;
using NSubstitute;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// The Field Builder's headland undo (#978): each edit to the segment list can be undone, back
/// to the segments, the built headland and the saved file as they were before it. An edit that
/// is refused leaves nothing to undo; a change of the outer boundary and a new field session
/// drop what was kept.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton
public class HeadlandUndoTests
{
    private string _root = null!;
    private string _dir = null!;
    private MainViewModel _vm = null!;

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        _root = Path.Combine(Path.GetTempPath(), "aow-hlundo-" + Guid.NewGuid().ToString("N"));
        _dir = Path.Combine(_root, "F");
        Directory.CreateDirectory(_dir);
        var field = new Field { Name = "F", DirectoryPath = _dir, Origin = new Position { Latitude = 52, Longitude = 5 } };
        GeoJsonFieldService.Save(field, tracks: null);

        var b = new MainViewModelBuilder { FieldService = new FieldService() };
        b.SettingsService.Settings.Returns(new AppSettings { FieldsDirectory = _root });
        _vm = b.Build();
        _vm.ActiveField = field;
        _vm.IsFieldOpen = true;
        Square(0, 200);
        Assume.That(_vm.CanUndoHeadland, Is.False, "nothing to undo before the first edit");
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(_root, true); } catch { }
        ConfigurationStore.SetInstance(new ConfigurationStore());
    }

    private void Square(double lo, double hi) =>
        _vm.RemoteCreateBoundaryFromMapPoints(new[] { (lo, lo), (hi, lo), (hi, hi), (lo, hi) });

    /// <summary>The segments, the built headland and the saved file, as text to compare.</summary>
    private string Shown()
    {
        static string Seg(HeadlandSegment s) =>
            $"{s.Name}|{s.Type}|{s.Offset:F2}|{s.BoundaryStartIndex}-{s.BoundaryEndIndex}|" +
            string.Join(";", s.OffsetPoints.Select(p => $"{p.Easting:F2},{p.Northing:F2}"));
        var line = _vm.State.Field.HeadlandLine;
        return "segments: " + string.Join(" / ", _vm.HeadlandSegments.Select(Seg)) +
               "\nheadland: " + (line == null ? "none" : string.Join(";", line.Select(p => $"{p.Easting:F2},{p.Northing:F2}"))) +
               $"\nhas headland: {_vm.HasHeadland}" +
               "\nfile: " + string.Join(" / ", HeadlandSegmentFileService.Load(_dir).Select(Seg));
    }

    /// <summary>A field with a whole-boundary headland and a line along the south edge.</summary>
    private void TwoSegments()
    {
        _vm.RemoteCreateHeadlandWholeBoundary(20);
        _vm.RemoteCreateHeadlandFromMapPoints(false, 30, 0, 0, 200, 0);
        Assume.That(_vm.HeadlandSegments, Has.Count.EqualTo(2));
    }

    private static IEnumerable<TestCaseData> Edits()
    {
        yield return new TestCaseData((Action<MainViewModel>)(vm => vm.RemoteCreateHeadlandFromMapPoints(true, 25, 200, 0, 200, 200))).SetName("Add a curve");
        yield return new TestCaseData((Action<MainViewModel>)(vm => vm.RemoteCreateHeadlandWholeBoundary(10))).SetName("Add a whole boundary");
        yield return new TestCaseData((Action<MainViewModel>)(vm => vm.RemoteSetHeadlandOffsetAt(0, 35))).SetName("Change a whole boundary's offset");
        yield return new TestCaseData((Action<MainViewModel>)(vm => vm.RemoteSetHeadlandOffsetAt(1, 12))).SetName("Change a line's offset");
        yield return new TestCaseData((Action<MainViewModel>)(vm => vm.RemoteSaveHeadlandEdit(1, 0, 200, 200, 200))).SetName("Move a line's endpoints");
        yield return new TestCaseData((Action<MainViewModel>)(vm => vm.RemoteRenameHeadlandAt(1, "South"))).SetName("Rename");
        yield return new TestCaseData((Action<MainViewModel>)(vm => vm.RemoteDeleteHeadlandAt(0))).SetName("Delete one");
        yield return new TestCaseData((Action<MainViewModel>)(vm => vm.RemoteDeleteAllHeadland())).SetName("Delete all");
    }

    [TestCaseSource(nameof(Edits))]
    public void Undo_puts_back_the_segments_the_headland_and_the_file_as_they_were(Action<MainViewModel> edit)
    {
        TwoSegments();
        var before = Shown();

        edit(_vm);
        Assume.That(Shown(), Is.Not.EqualTo(before), "the edit changed something");
        Assert.That(_vm.CanUndoHeadland, Is.True);

        _vm.RemoteUndoHeadland();

        Assert.That(Shown(), Is.EqualTo(before));
        Assert.That(_vm.SelectedHeadlandSegment, Is.Null, "no segment of the old list stays selected");
    }

    [Test]
    public void Undo_goes_back_one_edit_at_a_time_to_no_headland()
    {
        var none = Shown();
        _vm.RemoteCreateHeadlandWholeBoundary(20);
        var one = Shown();
        _vm.RemoteCreateHeadlandFromMapPoints(false, 30, 0, 0, 200, 0);
        var two = Shown();
        _vm.RemoteSetHeadlandOffsetAt(1, 40);

        _vm.RemoteUndoHeadland();
        Assert.That(Shown(), Is.EqualTo(two));
        _vm.RemoteUndoHeadland();
        Assert.That(Shown(), Is.EqualTo(one));
        _vm.RemoteUndoHeadland();
        Assert.That(Shown(), Is.EqualTo(none));
        Assert.That(_vm.HasHeadland, Is.False, "undone to no segments: no headland, as Delete All leaves it");
        Assert.That(_vm.CanUndoHeadland, Is.False);

        _vm.RemoteUndoHeadland(); // nothing left: changes nothing
        Assert.That(Shown(), Is.EqualTo(none));
    }

    [Test]
    public void An_edit_after_an_undo_is_kept_on_top_of_it()
    {
        TwoSegments();
        _vm.RemoteRenameHeadlandAt(1, "South");
        _vm.RemoteUndoHeadland();
        var afterUndo = Shown();
        _vm.RemoteSetHeadlandOffsetAt(1, 12);

        _vm.RemoteUndoHeadland();

        Assert.That(Shown(), Is.EqualTo(afterUndo));
    }

    [Test]
    public void Undo_does_not_change_the_list_it_kept_when_the_restored_list_is_edited_again()
    {
        TwoSegments();
        var before = Shown();
        _vm.RemoteSetHeadlandOffsetAt(0, 35);
        _vm.RemoteRenameHeadlandAt(0, "Edge");
        _vm.RemoteUndoHeadland(); // back to offset 35, name as it was
        _vm.RemoteSetHeadlandOffsetAt(0, 50); // edits the restored segment in place

        _vm.RemoteUndoHeadland();
        _vm.RemoteUndoHeadland();

        Assert.That(Shown(), Is.EqualTo(before));
    }

    private static IEnumerable<TestCaseData> RefusedEdits()
    {
        yield return new TestCaseData((Action<MainViewModel>)(vm => vm.RemoteCreateHeadlandWholeBoundary(5000))).SetName("A whole boundary that leaves nothing");
        yield return new TestCaseData((Action<MainViewModel>)(vm => vm.RemoteCreateHeadlandWholeBoundary(double.NaN))).SetName("A distance that is not a number");
        yield return new TestCaseData((Action<MainViewModel>)(vm => vm.RemoteSetHeadlandOffsetAt(0, 5000))).SetName("An offset that leaves nothing");
        yield return new TestCaseData((Action<MainViewModel>)(vm => vm.RemoteSetHeadlandOffsetAt(0, 0))).SetName("An offset of 0");
        yield return new TestCaseData((Action<MainViewModel>)(vm => vm.RemoteSetHeadlandOffsetAt(5, 10))).SetName("An offset of a segment not there");
        yield return new TestCaseData((Action<MainViewModel>)(vm => vm.RemoteCreateHeadlandFromMapPoints(false, 20, 0, 0, 1, 1))).SetName("A line on one boundary point");
        yield return new TestCaseData((Action<MainViewModel>)(vm => vm.RemoteSaveHeadlandEdit(0, 0, 0, 200, 0))).SetName("Endpoints of a whole boundary");
        yield return new TestCaseData((Action<MainViewModel>)(vm => vm.RemoteRenameHeadlandAt(0, "  "))).SetName("A blank name");
        yield return new TestCaseData((Action<MainViewModel>)(vm => vm.RemoteRenameHeadlandAt(1, vm.HeadlandSegments[1].Name))).SetName("The same name");
        yield return new TestCaseData((Action<MainViewModel>)(vm => vm.RemoteDeleteHeadlandAt(7))).SetName("Delete a segment not there");
    }

    [TestCaseSource(nameof(RefusedEdits))]
    public void An_edit_that_changes_nothing_leaves_nothing_to_undo(Action<MainViewModel> edit)
    {
        TwoSegments();
        _vm.RemoteRenameHeadlandAt(0, "Edge");
        var before = Shown();

        edit(_vm);
        Assume.That(Shown(), Is.EqualTo(before), "the edit was refused");
        _vm.RemoteUndoHeadland();

        Assert.That(_vm.HeadlandSegments[0].Name, Is.Not.EqualTo("Edge"),
            "the undo took back the rename before it, not a refused edit");
    }

    [Test]
    public void Changing_the_outer_boundary_forgets_the_edits()
    {
        TwoSegments();

        Square(50, 150);

        Assert.That(_vm.CanUndoHeadland, Is.False, "the kept lists name points of the old boundary");
        var after = Shown();
        _vm.RemoteUndoHeadland();
        Assert.That(Shown(), Is.EqualTo(after));
    }

    [Test]
    public void Only_the_last_edits_up_to_the_depth_are_kept()
    {
        _vm.RemoteCreateHeadlandWholeBoundary(20);
        var first = Shown();
        for (int i = 0; i < FieldHeadland.UndoDepth; i++)
            _vm.RemoteRenameHeadlandAt(0, "Edge " + i);

        for (int i = 0; i < FieldHeadland.UndoDepth; i++)
            _vm.RemoteUndoHeadland();

        Assert.That(Shown(), Is.EqualTo(first), "the renames undone, the add before them no longer kept");
        Assert.That(_vm.CanUndoHeadland, Is.False);
    }
}
