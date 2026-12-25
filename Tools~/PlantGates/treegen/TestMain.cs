using System; using System.Linq; using System.Reflection; using NUnit.Framework;
// runs Tests/EditMode/TreeGenTests.cs without the Editor (run_treegen.py --tests)
static class TestMain { static int Main() { int bad = 0, n = 0; var t = typeof(TreeGenTests);
  foreach (var m in t.GetMethods().Where(m => m.IsDefined(typeof(TestAttribute)) || m.IsDefined(typeof(TestCaseAttribute)))) {
    var cases = m.GetCustomAttributes<TestCaseAttribute>().Select(c => c.Arguments).DefaultIfEmpty(null);
    foreach (var args in cases) { n++; try { m.Invoke(Activator.CreateInstance(t), args); } catch (TargetInvocationException e) { bad++; Console.WriteLine("FAILED " + m.Name + " " + string.Join(",", args ?? new object[0]) + ": " + e.InnerException.Message); } } }
  Console.WriteLine($"{n - bad} of {n} tests passed"); return bad; } }
