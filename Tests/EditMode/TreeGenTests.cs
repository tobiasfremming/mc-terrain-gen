using System.Collections.Generic;
using LSystems;
using NUnit.Framework;
using UnityEngine;

public class TreeGenTests
{
    static float Param(string source)
    {
        Assert.IsTrue(LSystemParser.TryParse(source, out var g, out var errors), string.Join("; ", errors));
        return new LSystemRewriter().Rewrite(g, 1, 1u, 0u).GetParam(0, 0);
    }

    [TestCase("c(0)", 1f)] [TestCase("c(0.25)", 0f)] [TestCase("c(1)", 3f)] [TestCase("c(9)", 3f)] [TestCase("c(1, 0.5)", 6f)] [TestCase("c(7, 0)", 5f)]
    public void Curve_ReadsRowsAndClamps(string call, float expected)
    {
        Assert.AreEqual(expected, Param("#curve c 1 -1 3 | 5 7\n#axiom: A\nA -> F(" + call + ")"), 1e-5f);
    }

    [Test]
    public void Curve_BadTextIsAnError()
    {
        foreach (string bad in new[] { "#curve c", "#curve c 1 | ", "#curve c 1 x", "#curve sin 1 2" })
            Assert.IsFalse(LSystemParser.TryParse(bad + "\n#axiom: F(1)", out _, out _), bad);
    }

    [Test]
    public void Upright_ShareOfTheWay()
    {
        LSystemParser.TryParse("#axiom: &(60) ~(0.5) F(1) ~ F(1)", out var g, out _);
        LSkeleton s = TurtleInterpreter.Build(new LSystemRewriter().Rewrite(g, 0, 1u, 0u), ShrubBuild.Turtle);
        Vector3 a = s.Nodes[1].Position - s.Nodes[0].Position, b = s.Nodes[2].Position - s.Nodes[1].Position;
        Assert.AreEqual(30f, Vector3.Angle(a, Vector3.up), 0.05f);
        Assert.AreEqual(0f, Vector3.Angle(b, Vector3.up), 0.05f);
    }

    // every part with every other: parses, finishes, leaves no unfinished module
    [Test]
    public void EveryMixOfPartsGrows()
    {
        foreach (TreeTrunk trunk in System.Enum.GetValues(typeof(TreeTrunk)))
        foreach (TreeLayout layout in System.Enum.GetValues(typeof(TreeLayout)))
        foreach (TreeTwigs twigs in System.Enum.GetValues(typeof(TreeTwigs)))
        foreach (float extreme in new[] { 0f, 1f })
        {
            string at = trunk + " " + layout + " " + twigs + " " + extreme;
            var r = new TreeRecipe { trunk = trunk, layout = layout, twigs = twigs, wildness = extreme, irregularity = extreme, age = 0.2f + 1.8f * extreme };
            Assert.IsTrue(LSystemParser.TryParse(TreeGrammar.Compose(r), out var g, out var errors), at + ": " + string.Join("; ", errors));
            var rw = new LSystemRewriter();
            LModuleString w = rw.Rewrite(g, g.DefaultIterations, 7u, 0u);
            int foliage = 0;
            for (int i = 0; i < w.Count; i++)
            {
                char c = w[i].Symbol;
                if (c == 'V') foliage++;
                else if (char.IsLetter(c)) Assert.AreEqual('F', c, at);
                for (int k = 0; k < w[i].ParamCount; k++) Assert.IsFalse(float.IsNaN(w.GetParam(i, k)) || float.IsInfinity(w.GetParam(i, k)), at);
            }
            Assert.IsFalse(rw.Truncated, at);
            Assert.Greater(foliage, 10, at);
        }
    }

    [Test]
    public void SameRecipeSameText_AndTheRecipeIsNotChanged()
    {
        var r = TreePresets.Get("Willow");
        r.age = 1.5f;
        Assert.AreEqual(TreeGrammar.Compose(r), TreeGrammar.Compose(r));
        Assert.AreEqual(1.5f, r.age);
        Assert.AreEqual(11f, r.height);
    }
}
