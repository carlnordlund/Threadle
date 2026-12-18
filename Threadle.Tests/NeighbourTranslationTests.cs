using System.Reflection;
using Threadle.Core.Analysis;
using Threadle.Core.Model;
using Threadle.Core.Model.Enums;
using Threadle.Core.Utilities;

namespace Threadle.Tests;

/// <summary>
/// Traversal commands translate a packed 1-mode layer's neighbour ids into compact node indices once per
/// command when the ids are too scattered for the direct-address array (and the copy fits in memory), instead
/// of looking each id up on every edge visit. Forced on, forced off and automatic must give exactly the same
/// results, and the same as with small ids, in every kernel that reads packed 1-mode layers: components,
/// betweenness (out/in/both, layer unions), closeness, harmonic, eccentricity, diameter and shortest-path
/// batches; on undirected and directed, binary and valued layers, mixed with unpacked and 2-mode layers, and
/// with nodes added and removed after packing (neighbour ids outside the node set).
/// </summary>
[Collection("MaxThreadsLimit")] // sets maxthreads
public class NeighbourTranslationTests : IDisposable
{
    private static readonly FieldInfo ModeField = typeof(Network).Assembly
        .GetType("Threadle.Core.Analysis.GraphAlgorithms")!
        .GetField("NeighbourTranslationMode", BindingFlags.Static | BindingFlags.NonPublic)!;

    private static void SetMode(string mode) => ModeField.SetValue(null, Enum.Parse(ModeField.FieldType, mode));

    public void Dispose()
    {
        SetMode("Auto");
        UserSettings.MaxDegreeOfParallelism = -1;
    }

    private const int N = 300;
    private static readonly uint[] Removed = [7, 50, 123, 200, 299];

    private static Network Make(Func<uint, uint> id)
    {
        var ns = new Nodeset("ns");
        for (uint i = 0; i < N; i++) ns.AddNode(id(i));
        var net = new Network("net", ns);
        net.AddLayerOneMode("u", EdgeDirectionality.Undirected, EdgeType.Binary, false);
        net.AddLayerOneMode("d", EdgeDirectionality.Directed, EdgeType.Valued, false);
        net.AddLayerOneMode("x", EdgeDirectionality.Undirected, EdgeType.Binary, false);
        net.AddLayerTwoMode("h");
        var rng = new Random(17);
        for (int e = 0; e < 900; e++)
        {
            uint a = (uint)rng.Next(N), b = rng.Next(3) == 0 ? (uint)rng.Next(N) : (a / 30) * 30 + (uint)rng.Next(30);
            if (a != b) net.AddEdge("u", id(a), id(b));
        }
        for (int e = 0; e < 700; e++)
        {
            uint a = (uint)rng.Next(N), b = (a + 1 + (uint)rng.Next(25)) % N;
            net.AddEdge("d", id(a), id(b), 1 + rng.Next(3));
        }
        for (int e = 0; e < 150; e++)
        {
            uint a = (uint)rng.Next(N), b = (uint)rng.Next(N);
            if (a != b) net.AddEdge("x", id(a), id(b));
        }
        for (int h = 0; h < 40; h++)
            net.AddHyperedge("h", $"h{h}", Enumerable.Range(0, 2 + rng.Next(5)).Select(_ => id((uint)rng.Next(N))).Distinct().ToArray());
        Assert.True(net.Pack("u").Success);
        Assert.True(net.Pack("d").Success);
        Assert.True(net.Pack("h").Success);
        // After packing: new isolated nodes, and nodes removed from the node set (their ids stay in the packed
        // layers' neighbour arrays and must be skipped)
        for (uint k = 0; k < 5; k++) ns.AddNode(id(N + k));
        foreach (uint r in Removed) Assert.True(ns.RemoveNode(id(r)).Success);
        return net;
    }

    private static IEnumerable<uint> Indices() => Enumerable.Range(0, N + 5).Select(i => (uint)i).Where(i => !Removed.Contains(i));

    private static double[] Attr(Network net, Func<uint, uint> id, string attr) => Indices().Select(i =>
    {
        var a = net.Nodeset.GetNodeAttribute(id(i), attr);
        return a.Success ? Math.Round(Convert.ToDouble(a.Value.Value.GetValue(a.Value.Type)), 4) : double.NaN;
    }).ToArray();

    private static List<string> Run(Func<uint, uint> id)
    {
        var net = Make(id);
        var results = new List<string>();
        void Add(string label, IEnumerable<double> values) => results.Add(label + ": " + string.Join(",", values));

        Assert.True(Analyses.ConnectedComponents(net, "u", "cu").Success);
        Add("components u", Attr(net, id, "cu"));
        Assert.True(Analyses.ConnectedComponents(net, "d", "cd").Success);
        Add("components d", Attr(net, id, "cd"));
        foreach (var t in new[] { EdgeTraversal.Out, EdgeTraversal.In, EdgeTraversal.Both })
        {
            Assert.True(Analyses.BetweennessCentrality(net, ["d"], "bd", traversal: t).Success);
            Add($"betweenness d {t}", Attr(net, id, "bd"));
        }
        Assert.True(Analyses.BetweennessCentrality(net, ["u"], "bu").Success);
        Add("betweenness u", Attr(net, id, "bu"));
        Assert.True(Analyses.BetweennessCentrality(net, ["u", "x", "h", "d"], "bx", traversal: EdgeTraversal.Both).Success);
        Add("betweenness union", Attr(net, id, "bx"));
        Assert.True(Analyses.ClosenessCentrality(net, ["d"], "cl", traversal: EdgeTraversal.In).Success);
        Add("closeness d in", Attr(net, id, "cl"));
        Assert.True(Analyses.HarmonicCentrality(net, ["u", "h"], "ha").Success);
        Add("harmonic u+h", Attr(net, id, "ha"));
        Assert.True(Analyses.Eccentricity(net, "d", "ec", EdgeTraversal.Both).Success);
        Add("eccentricity d both", Attr(net, id, "ec"));
        Add("diameter u", [Convert.ToDouble(Analyses.Diameter(net, "u", diameterOnly: true).Value!["Diameter"])]);
        Add("diameter d", [Convert.ToDouble(Analyses.Diameter(net, "d", diameterOnly: true).Value!["Diameter"])]);
        // Full diameter (with average distance) and sampled diameter: the other two routes that take the
        // components' translated arrays over for the largest component
        var full = Analyses.Diameter(net, "u").Value!;
        Add("diameter u full", [Convert.ToDouble(full["Diameter"]), Math.Round(Convert.ToDouble(full["AvgDistance"]), 6)]);
        Misc.SetRandomSeed(5);
        var sampled = Analyses.Diameter(net, "d", sampleSize: 40).Value!;
        Add("diameter d sampled", sampled.Where(kv => kv.Value is int or long or double).OrderBy(kv => kv.Key).Select(kv => Math.Round(Convert.ToDouble(kv.Value), 6)));
        var idx = Indices().ToArray();
        var pairs = Enumerable.Range(0, 400).Select(k => (id(idx[(k * 37) % idx.Length]), id(idx[(k * 101 + 7) % idx.Length]))).ToList();
        foreach (var layers in new[] { new[] { "d" }, ["u", "x"] })
        {
            var sp = Analyses.ShortestPaths(net, layers, pairs);
            Assert.True(sp.Success, sp.Message);
            Add($"shortestpaths {string.Join("+", layers)}", sp.Value!.Select(x => (double)x.Result.Distance));
        }
        return results;
    }

    [Fact]
    public void ForcedOnOffAndAuto_SmallAndScatteredIds_GiveIdenticalResults()
    {
        UserSettings.MaxDegreeOfParallelism = 1;
        Func<uint, uint> small = i => i;
        Func<uint, uint> scattered = i => i * 9_999_991u + 13u; // spans ~3e9: no direct-address array
        SetMode("Off");
        var reference = Run(small);
        foreach (var mode in new[] { "Off", "On", "Auto" })
        {
            SetMode(mode);
            foreach (var (name, id) in new[] { ("small", small), ("scattered", scattered) })
            {
                var r = Run(id);
                for (int k = 0; k < reference.Count; k++)
                    Assert.True(reference[k] == r[k], $"{mode}, {name} ids: {r[k].Split(':')[0]} differs");
            }
        }
    }

    [Fact]
    public void Translation_RunsInParallel_SameResults()
    {
        // The translation pass itself is parallel: with several threads it must give the same arrays
        Func<uint, uint> scattered = i => i * 9_999_991u + 13u;
        UserSettings.MaxDegreeOfParallelism = 1;
        SetMode("Off");
        var reference = Run(scattered);
        UserSettings.MaxDegreeOfParallelism = 4;
        SetMode("On");
        var r = Run(scattered);
        // Betweenness sums can differ in the last bits across thread counts; compare everything else exactly
        for (int k = 0; k < reference.Count; k++)
            // (sampled diameter draws its sources per thread: only reproducible single-threaded)
            if (!reference[k].StartsWith("betweenness") && !reference[k].StartsWith("closeness") && !reference[k].StartsWith("harmonic")
                && !reference[k].StartsWith("diameter d sampled"))
                Assert.True(reference[k] == r[k], $"{r[k].Split(':')[0]} differs");
    }
}