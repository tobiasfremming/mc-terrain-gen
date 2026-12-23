using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Edits in the Ground Lab cannot be lost (Editor/Ground/GroundEdits.cs)
    public class GroundEditsTests
    {
        string _dir; GroundType _g; GroundEdits _e; DateTime _now;
        readonly List<ScriptableObject> _dirty = new List<ScriptableObject>();
        static void Write(ScriptableObject o, string path) => File.WriteAllText(path, ((GroundType)o).hardness.ToString(System.Globalization.CultureInfo.InvariantCulture));
        string FileOf(ScriptableObject o) => Path.Combine(_dir, "a.asset");

        [SetUp] public void Begin()
        {
            _dir = Path.Combine(Path.GetTempPath(), "ground-edits-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(_dir); _g = ScriptableObject.CreateInstance<GroundType>(); _g.hardness = 0.2f; _now = new DateTime(2026, 12, 24, 10, 0, 0);
            File.WriteAllText(FileOf(_g), "0.2"); _e = new GroundEdits(Path.Combine(_dir, "History~"), FileOf, o => Write(o, FileOf(o)), Write, o => _dirty.Add(o), () => _now);
        }
        [TearDown] public void End() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }
        string[] Copies() { var h = Path.Combine(_dir, "History~"); return Directory.Exists(h) ? Directory.GetDirectories(h).OrderBy(d => d).ToArray() : new string[0]; }

        [Test] public void UndoAndRedo()
        {
            _e.Set(_g, "hardness", 0.5f); _e.Set(_g, "footprint", 0.7f); _e.Undo(); Assert.AreEqual(-1f, _g.footprint); _e.Undo(); Assert.AreEqual(0.2f, _g.hardness); Assert.IsFalse(_e.CanUndo);
            _e.Redo(); _e.Redo(); Assert.AreEqual(0.5f, _g.hardness); Assert.AreEqual(0.7f, _g.footprint); Assert.IsFalse(_e.CanRedo); _e.Undo(); _e.Set(_g, "hardness", 0.9f); Assert.IsFalse(_e.CanRedo, "a new change ends what could be redone");
        }
        [Test] public void ADragIsOneStep() { _e.Set(_g, "hardness", 0.3f); _e.Set(_g, "hardness", 0.4f, true); _e.Set(_g, "hardness", 0.5f, true); _e.Undo(); Assert.AreEqual(0.2f, _g.hardness); _e.Redo(); Assert.AreEqual(0.5f, _g.hardness); }
        [Test] public void BackToOpenedCanBeUndone() { _e.Set(_g, "hardness", 0.5f); _e.Set(_g, "footprint", 0.7f); _e.BackToOpened(_g); Assert.AreEqual(0.2f, _g.hardness); Assert.AreEqual(-1f, _g.footprint); _e.Undo(); Assert.AreEqual(0.5f, _g.hardness); Assert.AreEqual(0.7f, _g.footprint); }
        [Test] public void ResetTouchesOneValue() { _e.Set(_g, "hardness", 0.5f); _e.Set(_g, "footprint", 0.7f); Assert.IsTrue(_e.Changed(_g, "hardness")); _e.ResetValue(_g, "hardness"); Assert.AreEqual(0.2f, _g.hardness); Assert.AreEqual(0.7f, _g.footprint); Assert.IsFalse(_e.Changed(_g, "hardness")); _e.Undo(); Assert.AreEqual(0.5f, _g.hardness); }
        [Test] public void NothingIsWrittenBeforeSave() { _e.Set(_g, "hardness", 0.5f); Assert.AreEqual("0.2", File.ReadAllText(FileOf(_g))); Assert.IsTrue(_e.Unsaved); _e.Save(); Assert.AreEqual("0.5", File.ReadAllText(FileOf(_g))); Assert.IsFalse(_e.Unsaved); _e.Undo(); Assert.IsTrue(_e.Unsaved, "undone after the save: differs from the file"); }
        [Test] public void EverySaveKeepsACopy()
        {
            _e.Set(_g, "hardness", 0.5f); _e.Save(); _e.Set(_g, "hardness", 0.6f); _e.Save(); var c = Copies(); Assert.AreEqual(2, c.Length, "two saves in one second"); Assert.AreEqual("0.2", File.ReadAllText(Path.Combine(c[0], "a.asset")), "what the save replaced"); Assert.AreEqual("0.5", File.ReadAllText(Path.Combine(c[1], "a.asset")));
        }
        [Test] public void OnlyTheNewestFiftyStay_AndNamedOnesAlways()
        {
            Directory.CreateDirectory(Path.Combine(_dir, "History~", "my good one")); for (int i = 0; i < 55; i++) { _now = _now.AddSeconds(1); _e.Set(_g, "hardness", 0.3f + 0.01f * i); _e.Save(); } Assert.AreEqual(51, Copies().Length); Assert.IsTrue(Directory.Exists(Path.Combine(_dir, "History~", "my good one")));
        }
        [Test] public void GoingBackToTheFileKeepsWhatWasThrownAway() { _e.Set(_g, "hardness", 0.5f); _e.Save(); _e.Set(_g, "hardness", 0.8f); _e.BackToSaved(); Assert.AreEqual(0.5f, _g.hardness); Assert.IsFalse(_e.Unsaved); Assert.AreEqual("0.5", File.ReadAllText(FileOf(_g))); Assert.IsTrue(Copies().Any(c => File.ReadAllText(Path.Combine(c, "a.asset")) == "0.8"), "the unsaved version is in the history"); }
        [Test] public void AFailedSaveSaysSoAndStaysUnsaved()
        {
            var e = new GroundEdits(Path.Combine(_dir, "History~"), FileOf, o => throw new IOException("disk full"), Write, o => { }, () => _now); e.Set(_g, "hardness", 0.5f); Assert.Throws<IOException>(() => e.Save()); Assert.IsTrue(e.Unsaved); Assert.AreEqual("0.2", File.ReadAllText(FileOf(_g)));
        }
        [Test] public void AValueInsideAnother() { var f = ScriptableObject.CreateInstance<ErodedHeightField>(); float was = (float)GroundEditing.Get(f, "erosion.strength"); _e.Set(f, "erosion.strength", was + 0.1f); Assert.AreEqual(was + 0.1f, (float)GroundEditing.Get(f, "erosion.strength")); _e.Undo(); Assert.AreEqual(was, (float)GroundEditing.Get(f, "erosion.strength")); }

        // ---- from the review -------------------------------------------------------------------------------

        [Test] public void GoingBackNeverTouchesTheFile_EvenWhenTheCopyFails()
        {
            var e = new GroundEdits(Path.Combine(_dir, "History~"), FileOf, o => Assert.Fail("wrote the file"), (o, p) => throw new IOException("disk full"), o => _dirty.Add(o), () => _now);
            e.Set(_g, "hardness", 0.8f); UnityEngine.TestTools.LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("disk full")); e.BackToSaved(); Assert.AreEqual(0.2f, _g.hardness); Assert.AreEqual("0.2", File.ReadAllText(FileOf(_g))); Assert.IsFalse(e.Unsaved);
        }
        [Test] public void GoingBackLeavesWhatTheInspectorChanged() { _dirty.Clear(); _e.Set(_g, "hardness", 0.8f); _g.mapColour = Color.red; _e.BackToSaved(); Assert.AreEqual(Color.red, _g.mapColour); CollectionAssert.Contains(_dirty, _g, "the file may hold the lab's value by now: Unity has to write it again"); }
        [Test] public void AnOldCopyThatCannotGoDoesNotStopASave()
        {
            string h = Path.Combine(_dir, "History~"), stuck = Path.Combine(h, "2020-01-01 00-00-00"); Directory.CreateDirectory(stuck); File.WriteAllText(Path.Combine(stuck, "a.asset"), "old"); for (int i = 0; i < 50; i++) Directory.CreateDirectory(Path.Combine(h, $"2021-01-01 00-00-{i:00}"));
            using (new FileStream(Path.Combine(stuck, "a.asset"), FileMode.Open, FileAccess.Read, FileShare.None)) { _e.Set(_g, "hardness", 0.5f); Assert.DoesNotThrow(() => _e.Save()); } Assert.AreEqual("0.5", File.ReadAllText(FileOf(_g))); Assert.IsFalse(_e.Unsaved);
        }
        [Test] public void EditsSurviveACompileDuringPlay()
        {
            _e.Set(_g, "hardness", 0.5f); _e.Save(); _e.Set(_g, "hardness", 0.8f); _e.Set(_g, "footprint", 0.3f); string kept = _e.Remember();
            var e = new GroundEdits(Path.Combine(_dir, "History~"), FileOf, o => Write(o, FileOf(o)), Write, o => { }, () => _now); e.Recall(kept, p => p == FileOf(_g) ? _g : null); Assert.IsTrue(e.Unsaved); Assert.IsTrue(e.Changed(_g, "hardness"));
            e.ResetValue(_g, "hardness"); Assert.AreEqual(0.2f, _g.hardness, "as it was when Play began"); e.Undo(); e.BackToSaved(); Assert.AreEqual(0.5f, _g.hardness); Assert.AreEqual(-1f, _g.footprint); Assert.DoesNotThrow(() => e.Recall("", p => null)); Assert.DoesNotThrow(() => e.Recall(kept, p => null), "an asset that is gone");
        }
    }
}
