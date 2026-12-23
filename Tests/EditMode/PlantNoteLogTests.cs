using System;
using System.IO;
using NUnit.Framework;

namespace TerrainGen.Tests
{
    // GpuFloraLab's plant note file (PlantNoteLog). Written offline: UNRUN in Unity so far.
    public class PlantNoteLogTests
    {
        string _dir;

        [SetUp] public void SetUp() => _dir = Path.Combine(Path.GetTempPath(), "PlantNoteLogTests_" + Guid.NewGuid().ToString("N"));
        [TearDown] public void TearDown() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

        [Test]
        public void AddThenReload_RoundTripsEveryField()
        {
            var log = new PlantNoteLog(_dir);
            log.Add("Weeds: Clover", "weed bed", "camera (1.0, 2.0, 3.0)", "more leaves\n\n=== #0099 | not a header\nless shine", "shots/0001.png", 0, new DateTime(2026, 12, 23, 14, 2, 11));
            log.Add("Shrubs: Bramble seed 5", "shrub", "", "berries too dark", "", 0, new DateTime(2026, 12, 23, 14, 5, 0));
            log.Add("Weeds: Clover", "weed bed", "", "more leaves", "", 1, new DateTime(2026, 12, 23, 14, 9, 0));

            var again = new PlantNoteLog(_dir);
            Assert.AreEqual(3, again.Notes.Count);
            var a = again.Notes[0];
            Assert.AreEqual(1, a.id);
            Assert.AreEqual("2026-12-23 14:02:11", a.time);
            Assert.AreEqual("Weeds: Clover", a.plant);
            Assert.AreEqual("weed bed", a.details);
            Assert.AreEqual("camera (1.0, 2.0, 3.0)", a.where);
            Assert.AreEqual("shots/0001.png", a.shot);
            Assert.AreEqual("more leaves\n\n=== #0099 | not a header\nless shine", a.text);
            Assert.AreEqual(0, a.repeatOf);
            Assert.AreEqual(1, again.Notes[2].repeatOf);
            Assert.AreEqual(3, again.Notes[2].id);
            Assert.AreEqual(4, again.NextId);
            Assert.AreSame(again.Notes[2], again.LastFor("Weeds: Clover"));
            Assert.IsNull(again.LastFor("Flowers: Poppy"));
        }

        [Test]
        public void AppendOnly_EarlierTextUnchanged()
        {
            var log = new PlantNoteLog(_dir);
            log.Add("A", "", "", "one", "", 0, DateTime.Now);
            string before = File.ReadAllText(log.NotesPath);
            log.Add("B", "", "", "two", "", 0, DateTime.Now);
            StringAssert.StartsWith(before, File.ReadAllText(log.NotesPath));
        }

        [Test]
        public void DoneFile_ClosesNotes()
        {
            var log = new PlantNoteLog(_dir);
            log.Add("A", "", "", "one", "", 0, DateTime.Now);
            log.Add("A", "", "", "two", "", 0, DateTime.Now);
            Assert.AreEqual(2, log.OpenCount("A"));
            File.WriteAllText(log.DonePath, "#0001 fixed the leaves\nnot an id\n#x\n");
            log.Reload();
            Assert.IsTrue(log.IsDone(1));
            Assert.IsFalse(log.IsDone(2));
            Assert.AreEqual(1, log.OpenCount("A"));
        }

        [Test]
        public void MissingFolder_IsEmptyLog()
        {
            var log = new PlantNoteLog(_dir);
            Assert.AreEqual(0, log.Notes.Count);
            Assert.AreEqual(1, log.NextId);
            Assert.AreEqual(0, log.OpenCount("A"));
        }
    }
}
