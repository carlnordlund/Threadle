using Threadle.Core.Analysis;
using Threadle.Core.Model;
using Threadle.Core.Model.Enums;
using Threadle.Core.Utilities;

namespace Threadle.Tests;

/// <summary>
/// getrandomalter() (and so each rwfpt step) picks among a node's alters as follows: unweighted, a 2-mode layer
/// gives each distinct co-member once, however many hyperedges it shares with ego; weighted, a 2-mode layer gives
/// one tie per distinct co-member valued by the number of shared hyperedges. Pooled (balanced=false) keeps ties
/// from different layers separately; balanced picks a layer first, then an alter in it. Checked by frequency on
/// unpacked and packed layers, including the single-2-mode-layer fast path.
/// </summary>
public class RandomAlterDistributionTests
{
    // Ego 0 shares hyperedges a and b with 1 and hyperedge c with 2; layer v has 0-1 with value 3
    private static Network Make(bool packed)
    {
        var ns = new Nodeset("ns");
        for (uint i = 0; i < 3; i++) ns.AddNode(i);
        var net = new Network("n", ns);
        net.AddLayerTwoMode("h");
        net.AddHyperedge("h", "a", [0, 1]);
        net.AddHyperedge("h", "b", [0, 1]);
        net.AddHyperedge("h", "c", [0, 2]);
        net.AddLayerOneMode("v", EdgeDirectionality.Undirected, EdgeType.Valued, false);
        net.AddEdge("v", 0, 1, 3f);
        if (packed) Assert.True(net.Pack(null).Success);
        return net;
    }

    private static double Share(Network net, uint ego, uint alter, string[] layers, bool balanced, bool weighted, int n = 40000)
    {
        Misc.SetRandomSeed(1);
        int hits = 0;
        for (int k = 0; k < n; k++)
        {
            var r = Analyses.GetRandomAlter(net, ego, layers, EdgeTraversal.Both, balanced, weighted);
            Assert.True(r.Success, r.Message);
            if (r.Value == alter) hits++;
        }
        return hits / (double)n;
    }

    public static IEnumerable<object[]> Cases() =>
        from packed in new[] { false, true }
        from c in new (string[] Layers, bool Balanced, bool Weighted, double Expected)[]
        {
            (["h"], false, false, 0.5),            // distinct co-members 1 and 2
            (["h"], false, true, 2.0 / 3),         // 1 weighs 2 (shared hyperedges), 2 weighs 1
            (["h", "v"], false, false, 2.0 / 3),   // pooled: 1 (h), 2 (h), 1 (v)
            (["h", "v"], false, true, 5.0 / 6),    // pooled: 1 (2), 2 (1), 1 (3)
            (["h", "v"], true, false, 0.75),       // h: 1/2, v: 1
            (["h", "v"], true, true, 5.0 / 6),     // h: 2/3, v: 1
        }
        select new object[] { packed, c.Layers, c.Balanced, c.Weighted, c.Expected };

    [Theory]
    [MemberData(nameof(Cases))]
    public void PickFrequencies_MatchSemantics(bool packed, string[] layers, bool balanced, bool weighted, double expected)
    {
        Assert.Equal(expected, Share(Make(packed), 0, 1, layers, balanced, weighted), 0.02);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SingleTwoModeLayer_Unweighted_IsUniformOverDistinctCoMembers(bool packed)
    {
        // Ego 0 shares three hyperedges with 1 and one with 2 (and a larger one with 2, 3, 4)
        var ns = new Nodeset("ns");
        for (uint i = 0; i < 5; i++) ns.AddNode(i);
        var net = new Network("n", ns);
        net.AddLayerTwoMode("h");
        net.AddHyperedge("h", "a", [0, 1]);
        net.AddHyperedge("h", "b", [0, 1]);
        net.AddHyperedge("h", "c", [0, 1]);
        net.AddHyperedge("h", "d", [0, 2, 3, 4]);
        if (packed) Assert.True(net.Pack(null).Success);
        foreach (uint alter in new uint[] { 1, 2, 3, 4 })
            Assert.Equal(0.25, Share(net, 0, alter, ["h"], false, false), 0.02);
        Assert.Equal(3.0 / 6, Share(net, 0, 1, ["h"], false, true), 0.02); // weighted: 3 of 3+1+1+1
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TwoTwoModeLayers_DeduplicatePerLayer_KeepOneTiePerLayer(bool packed)
    {
        // 0 and 1 share two hyperedges in h1 and four in h2; 0 and 2 share one in h1.
        // Unweighted pooled: one tie 0-1 per layer, i.e. ties 1 (h1), 2 (h1), 1 (h2)
        var ns = new Nodeset("ns");
        for (uint i = 0; i < 3; i++) ns.AddNode(i);
        var net = new Network("n", ns);
        net.AddLayerTwoMode("h1");
        net.AddLayerTwoMode("h2");
        net.AddHyperedge("h1", "a", [0, 1]);
        net.AddHyperedge("h1", "b", [0, 1]);
        net.AddHyperedge("h1", "c", [0, 2]);
        for (int k = 0; k < 4; k++) net.AddHyperedge("h2", $"x{k}", [0, 1]);
        if (packed) Assert.True(net.Pack(null).Success);
        string[] layers = ["h1", "h2"];
        Assert.Equal(2.0 / 3, Share(net, 0, 1, layers, false, false), 0.02);
        Assert.Equal(6.0 / 7, Share(net, 0, 1, layers, false, true), 0.02);   // 2 + 4 of 2 + 1 + 4
        Assert.Equal(0.75, Share(net, 0, 1, layers, true, false), 0.02);      // h1: 1/2, h2: 1
        Assert.Equal(5.0 / 6, Share(net, 0, 1, layers, true, true), 0.02);    // h1: 2/3, h2: 1
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SingleTwoModeLayer_HeavySharing_StaysUniform(bool packed)
    {
        // 0 shares 300 hyperedges with 1 and one with 2: the rejection loop gives up early and picks from the
        // de-duplicated list, which must still be uniform
        var ns = new Nodeset("ns");
        for (uint i = 0; i < 3; i++) ns.AddNode(i);
        var net = new Network("n", ns);
        net.AddLayerTwoMode("h");
        for (int k = 0; k < 300; k++) net.AddHyperedge("h", $"x{k}", [0, 1]);
        net.AddHyperedge("h", "y", [0, 2]);
        if (packed) Assert.True(net.Pack(null).Success);
        Assert.Equal(0.5, Share(net, 0, 1, ["h"], false, false, 20000), 0.02);
    }
}
