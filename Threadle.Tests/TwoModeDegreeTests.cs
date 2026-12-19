using Threadle.Core.Analysis;
using Threadle.Core.Model;
using Threadle.Core.Model.Enums;
using Threadle.Core.Utilities;

namespace Threadle.Tests;

/// <summary>
/// degree() on a 2-mode layer (each node's number of distinct co-members) is computed in parallel with a
/// thread-local stamp array over the layer copied into compact indices. It must give exactly
/// <c>GetNodeAlters(id).Length</c> for every node - and so must the other commands that sum or use that degree:
/// degreeassortativity(), dyadcensus() and exact density(). Covered: packed and unpacked layers, compact and
/// scattered node ids, 1 and 4 threads, isolates, singleton hyperedges, a pair sharing three hyperedges, a node
/// listed twice in one hyperedge, a large hyperedge, and member ids no longer in the nodeset.
/// </summary>
[Collection("MaxThreadsLimit")] // sets maxthreads
public class TwoModeDegreeTests : IDisposable
{
    public void Dispose() => UserSettings.MaxDegreeOfParallelism = -1;

    private const int N = 400;

    private static uint Id(bool scattered, int i) => scattered ? (uint)(3_000_017L + (long)i * 7_654_321 % 4_000_000_000L) : (uint)i;

    private static Network Make(bool scattered, bool packed, bool removeAfter)
    {
        var ns = new Nodeset("ns");
        for (int i = 0; i < N; i++) ns.AddNode(Id(scattered, i));
        var net = new Network("net", ns);
        net.AddLayerTwoMode("h");
        var rng = new Random(5);
        int h = 0;
        void Add(IEnumerable<int> members) => net.AddHyperedge("h", $"h{h++}", members.Select(i => Id(scattered, i)).ToArray());
        // Nodes 380..399 are isolates (no hyperedges)
        for (int g = 0; g < 120; g++)
        {
            int c = rng.Next(370);
            Add(Enumerable.Range(0, 2 + rng.Next(8)).Select(_ => Math.Clamp(c + rng.Next(-15, 15), 0, 369)).Distinct());
        }
        Add([370]);            // node only in singleton hyperedges
        Add([370]);
        Add([371, 372]);       // a pair sharing three hyperedges: degree 1 each
        Add([371, 372]);
        Add([371, 372]);
        Add([373, 374, 373]);  // a node listed twice in one hyperedge (if the layer keeps duplicates)
        Add(Enumerable.Range(0, 120).Select(_ => rng.Next(370)).Distinct()); // one large hyperedge
        if (packed) Assert.True(net.Pack("h").Success);
        if (removeAfter)
            // Removed from the nodeset only (not through removenode(), which also cleans the layers): their ids
            // stay in the hyperedges and GetNodeAlters still counts them
            foreach (int r in new[] { 5, 77, 200 })
                Assert.True(ns.RemoveNode(Id(scattered, r)).Success);
        return net;
    }

    private static int[] Reference(Network net) =>
        net.Nodeset.NodeIdArray.Select(id => net.Layers["h"].GetNodeAlters(id, EdgeTraversal.Both).Length).ToArray();

    public static IEnumerable<object[]> Cases()
    {
        foreach (bool scattered in new[] { false, true })
            foreach (bool packed in new[] { false, true })
                foreach (bool removeAfter in new[] { false, true })
                    foreach (int threads in new[] { 1, 4 })
                        yield return [scattered, packed, removeAfter, threads];
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Degree_EqualsDistinctAlterCount(bool scattered, bool packed, bool removeAfter, int threads)
    {
        var net = Make(scattered, packed, removeAfter);
        UserSettings.Set("maxthreads", threads);
        var expected = Reference(net);
        var r = Analyses.DegreeCentralities(net, "h", "deg");
        Assert.True(r.Success, r.Message);
        var ids = net.Nodeset.NodeIdArray;
        for (int i = 0; i < ids.Length; i++)
        {
            var a = net.Nodeset.GetNodeAttribute(ids[i], "deg");
            Assert.True(a.Success, a.Message);
            Assert.Equal(expected[i], Convert.ToInt32(a.Value.Value.GetValue(a.Value.Type)));
        }
        // The edge cases
        int Deg(int i) => expected[Array.IndexOf(ids, Id(scattered, i))];
        Assert.Equal(0, Deg(385));   // isolate
        Assert.Equal(0, Deg(370));   // only singleton hyperedges
        Assert.Equal(1, Deg(371));   // shares three hyperedges with 372, counted once
        Assert.Equal(1, Deg(373));   // listed twice in a hyperedge with 374
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void DyadCensusAndExactDensity_UseTheSameDegrees(bool scattered, bool packed, bool removeAfter, int threads)
    {
        var net = Make(scattered, packed, removeAfter);
        UserSettings.Set("maxthreads", threads);
        long sum = Reference(net).Sum(d => (long)d);
        int n = net.Nodeset.Count;

        var census = Analyses.DyadCensus(net, "h");
        Assert.True(census.Success, census.Message);
        Assert.Equal(sum / 2, Convert.ToInt64(census.Value!["Mutual"]));

        var density = Analyses.Density(net, "h", sampleSize: 0);
        Assert.True(density.Success, density.Message);
        Assert.Equal((double)sum / ((double)n * (n - 1)), density.Value);
    }

    [Theory]
    [InlineData(false, false, ProjectionMethod.Binary)]
    [InlineData(true, true, ProjectionMethod.Binary)]
    [InlineData(false, true, ProjectionMethod.Count)]
    [InlineData(true, false, ProjectionMethod.Count)]
    public void DegreeAssortativity_EqualsAttributeAssortativityOnReferenceDegrees(bool scattered, bool packed, ProjectionMethod projection)
    {
        var net = Make(scattered, packed, removeAfter: false);
        UserSettings.Set("maxthreads", 1); // the binary path's sums are added in a thread-dependent order
        var ids = net.Nodeset.NodeIdArray;
        var expected = Reference(net);
        Assert.True(net.Nodeset.DefineNodeAttribute("refdeg", "int").Success);
        for (int i = 0; i < ids.Length; i++)
            Assert.True(net.Nodeset.SetNodeAttribute(ids[i], "refdeg", expected[i].ToString()).Success);

        var viaAttribute = Analyses.Assortativity(net, "h", "refdeg", projection);
        var viaDegree = Analyses.DegreeAssortativity(net, "h", projection);
        Assert.True(viaAttribute.Success && viaDegree.Success, viaAttribute.Message + viaDegree.Message);
        Assert.Equal(viaAttribute.Value, viaDegree.Value);
    }
}
