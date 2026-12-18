using System.Reflection;
using Threadle.Core.Analysis;
using Threadle.Core.Model;
using Threadle.Core.Model.Enums;
using Threadle.Core.Processing;
using Threadle.Core.Utilities;

namespace Threadle.Tests;

/// <summary>
/// pagerank()'s 'projection' ('binary', 'count', 'newman') and 'lowmemory' ('auto', 'true', 'false') arguments.
/// 'count' and 'newman' must equal a weighted PageRank on the projected ties (and on projecttwomode()'s layer);
/// 'binary' with and without the neighbour table must give exactly the same scores. Covered: undirected and
/// directed 1-mode layers mixed with 2-mode layers, dangling nodes, singleton hyperedges, packed and unpacked
/// layers, compact and scattered node ids, nodes removed from the node set after the layers were built.
/// </summary>
[Collection("MaxThreadsLimit")] // sets maxthreads
public class PageRankProjectionTests : IDisposable
{
    private static readonly FieldInfo BudgetField = typeof(Network).Assembly
        .GetType("Threadle.Core.Analysis.CentralityFunctions")!
        .GetField("PageRankTableBudgetOverride", BindingFlags.Static | BindingFlags.NonPublic)!;

    public void Dispose()
    {
        BudgetField.SetValue(null, null);
        UserSettings.MaxDegreeOfParallelism = -1;
    }

    private const int N = 200;
    private const double Damping = 0.85;
    private static readonly uint[] Removed = [11, 90, 150];

    /// <summary>The raw relations, kept to compute the reference independently of Threadle.</summary>
    private sealed class Data
    {
        public HashSet<(int, int)> U = [];   // undirected 1-mode, a < b
        public HashSet<(int, int)> D = [];   // directed 1-mode, a -> b
        public Dictionary<string, List<int[]>> H = new() { ["h1"] = [], ["h2"] = [] };
        public HashSet<int> Live = [];
    }

    private static (Network Net, Data Data) Make(bool scattered, bool packed, bool removeAfter = true)
    {
        uint Id(int i) => scattered ? (uint)(5_000_017L + (long)i * 9_999_991 % 4_000_000_000L) : (uint)i;
        var ns = new Nodeset("ns");
        var data = new Data();
        for (int i = 0; i < N; i++) { ns.AddNode(Id(i)); data.Live.Add(i); }
        var net = new Network("net", ns);
        net.AddLayerOneMode("u", EdgeDirectionality.Undirected, EdgeType.Binary, false);
        net.AddLayerOneMode("d", EdgeDirectionality.Directed, EdgeType.Valued, false);
        net.AddLayerTwoMode("h1");
        net.AddLayerTwoMode("h2");
        var rng = new Random(23);
        // Nodes 180..199 have no 1-mode or 2-mode ties at all (dangling); 170..179 only receive directed ties
        for (int e = 0; e < 300; e++)
        {
            int a = rng.Next(170), b = rng.Next(3) == 0 ? rng.Next(170) : a / 20 * 20 + rng.Next(20);
            if (a == b || b >= 170) continue;
            net.AddEdge("u", Id(a), Id(b));
            data.U.Add((Math.Min(a, b), Math.Max(a, b)));
        }
        for (int e = 0; e < 250; e++)
        {
            int a = rng.Next(170), b = rng.Next(5) == 0 ? 170 + rng.Next(10) : (a + 1 + rng.Next(15)) % 170;
            net.AddEdge("d", Id(a), Id(b), 1 + rng.Next(3)); // values are ignored by pagerank()
            data.D.Add((a, b));
        }
        foreach (var (layer, count, maxSize) in new[] { ("h1", 50, 7), ("h2", 15, 25) })
            for (int h = 0; h < count; h++)
            {
                // A few singleton hyperedges (k = 1: no ties)
                int size = h % 13 == 0 ? 1 : 2 + rng.Next(maxSize - 1);
                int c = rng.Next(170);
                var m = Enumerable.Range(0, size).Select(_ => Math.Clamp(c + rng.Next(-20, 20), 0, 169)).Distinct().ToArray();
                net.AddHyperedge(layer, $"{layer}_{h}", m.Select(Id).ToArray());
                data.H[layer].Add(m);
            }
        if (packed)
            foreach (var l in new[] { "u", "d", "h1", "h2" })
                Assert.True(net.Pack(l).Success);
        if (removeAfter)
            foreach (uint r in Removed)
            {
                Assert.True(ns.RemoveNode(Id((int)r)).Success);
                data.Live.Remove((int)r);
            }
        return (net, data);
    }

    /// <summary>Dense weighted PageRank in double, from the raw relations.</summary>
    private static Dictionary<int, double> Reference(Data data, string[] layers, ProjectionMethod projection)
    {
        var live = data.Live.OrderBy(i => i).ToArray();
        int n = live.Length;
        var pos = new Dictionary<int, int>();
        for (int i = 0; i < n; i++) pos[live[i]] = i;
        var w = new double[n, n];
        var distinct = new HashSet<(int, int)>();
        void Tie(int a, int b, double weight)
        {
            if (!pos.TryGetValue(a, out int pa) || !pos.TryGetValue(b, out int pb)) return;
            if (projection == ProjectionMethod.Binary) { if (distinct.Add((pa, pb))) w[pa, pb] = 1; }
            else w[pa, pb] += weight;
        }
        foreach (var l in layers)
        {
            if (l == "u") foreach (var (a, b) in data.U) { Tie(a, b, 1); Tie(b, a, 1); }
            else if (l == "d") foreach (var (a, b) in data.D) Tie(a, b, 1);
            else
                foreach (var members in data.H[l])
                {
                    var m = members.Where(data.Live.Contains).Distinct().ToArray();
                    if (m.Length < 2) continue;
                    double hw = projection == ProjectionMethod.Newman ? 1.0 / (m.Length - 1) : 1.0;
                    foreach (int a in m) foreach (int b in m) if (a != b) Tie(a, b, hw);
                }
        }
        var s = new double[n];
        for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) s[i] += w[i, j];
        var pr = Enumerable.Repeat(1.0 / n, n).ToArray();
        for (int iter = 0; iter < 5000; iter++)
        {
            double dangling = 0;
            for (int i = 0; i < n; i++) if (s[i] == 0) dangling += pr[i];
            var next = new double[n];
            for (int j = 0; j < n; j++)
            {
                double sum = 0;
                for (int i = 0; i < n; i++) if (w[i, j] != 0) sum += w[i, j] * pr[i] / s[i];
                next[j] = (1 - Damping) / n + Damping * (dangling / n + sum);
            }
            double diff = 0;
            for (int i = 0; i < n; i++) diff = Math.Max(diff, Math.Abs(next[i] - pr[i]));
            pr = next;
            if (diff < 1e-15) break;
        }
        return live.Select((v, i) => (v, i)).ToDictionary(t => t.v, t => pr[t.i]);
    }

    private static uint IdOf(Network net, bool scattered, int i) => scattered ? (uint)(5_000_017L + (long)i * 9_999_991 % 4_000_000_000L) : (uint)i;

    private static double Get(Network net, uint id, string attr)
    {
        var a = net.Nodeset.GetNodeAttribute(id, attr);
        Assert.True(a.Success, a.Message);
        return Convert.ToDouble(a.Value.Value.GetValue(a.Value.Type));
    }

    /// <summary>The internal scores in double (the node attribute is float, which would hide rounding differences).</summary>
    private static Dictionary<uint, double> RawScores(Network net, string[] layers, string lowMemory)
    {
        var cf = typeof(Network).Assembly.GetType("Threadle.Core.Analysis.CentralityFunctions")!;
        var mode = Enum.Parse(cf.GetNestedType("PageRankLowMemory", BindingFlags.NonPublic)!, lowMemory, ignoreCase: true);
        var method = cf.GetMethod("PageRank", BindingFlags.Static | BindingFlags.NonPublic)!;
        var ls = layers.Select(l => net.Layers[l]).ToList();
        var result = (OperationResult<Dictionary<uint, double>>)method.Invoke(null, [net.Nodeset.NodeIdArray,
            ls.OfType<ILayerOneMode>().ToList(), ls.OfType<LayerTwoMode>().ToList(), ls.OfType<LayerTwoModeStatic>().ToList(),
            Damping, 100, 1e-8, ProjectionMethod.Binary, mode])!;
        Assert.True(result.Success, result.Message);
        return result.Value!;
    }

    private static OperationResult Run(Network net, string[] layers, string attr, ProjectionMethod projection, string lowMemory = "auto") =>
        Analyses.PageRank(net, layers, attr, Damping, maxIterations: 2000, tolerance: 1e-14, projection, lowMemory);

    public static IEnumerable<object[]> Cases()
    {
        string[][] combos = [["h1"], ["h1", "h2"], ["u", "h1"], ["d", "h1", "h2"], ["u", "d"], ["d"], ["u", "d", "h2"]];
        foreach (var projection in new[] { ProjectionMethod.Binary, ProjectionMethod.Count, ProjectionMethod.Newman })
            foreach (bool scattered in new[] { false, true })
                foreach (bool packed in new[] { false, true })
                    foreach (var layers in combos)
                        yield return [projection, scattered, packed, string.Join(";", layers)];
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void MatchesWeightedReference(ProjectionMethod projection, bool scattered, bool packed, string layerList)
    {
        var layers = layerList.Split(';');
        var (net, data) = Make(scattered, packed);
        var r = Run(net, layers, "pr", projection);
        Assert.True(r.Success, r.Message);
        var expected = Reference(data, layers, projection);
        foreach (var (v, value) in expected)
            Assert.Equal(value, Get(net, IdOf(net, scattered, v), "pr"), 1e-9);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Binary_LowMemoryOnOff_IdenticalScores(ProjectionMethod projection, bool scattered, bool packed, string layerList)
    {
        if (projection != ProjectionMethod.Binary) return;
        var layers = layerList.Split(';');
        var (net, data) = Make(scattered, packed);
        var table = Run(net, layers, "table", projection, "false");
        var onTheFly = Run(net, layers, "fly", projection, "true");
        var auto = Analyses.PageRank(net, layers, "auto"); // defaults
        Assert.True(table.Success && onTheFly.Success && auto.Success);
        Assert.Contains("neighbour table", table.Message);
        Assert.Contains("low-memory", onTheFly.Message);
        Assert.Contains("neighbour table", auto.Message);
        var rawTable = RawScores(net, layers, "False");
        var rawFly = RawScores(net, layers, "True");
        foreach (var (id, value) in rawTable)
            Assert.Equal(value, rawFly[id]); // bit-identical doubles
        foreach (int v in data.Live)
        {
            uint id = IdOf(net, scattered, v);
            Assert.Equal(Get(net, id, "table"), Get(net, id, "fly"));
        }
        // The defaults (projection 'binary', lowmemory 'auto') give the table's scores
        var tableDefault = Analyses.PageRank(net, layers, "table_default", lowMemory: "false");
        foreach (int v in data.Live)
        {
            uint id = IdOf(net, scattered, v);
            Assert.Equal(Get(net, id, "table_default"), Get(net, id, "auto"));
        }
    }

    [Fact]
    public void Auto_SwitchesToLowMemory_WhenBudgetTooSmall_SameScores()
    {
        var (net, data) = Make(scattered: true, packed: true);
        string[] layers = ["d", "h1", "h2"];
        var withTable = Analyses.PageRank(net, layers, "a");
        Assert.Contains("neighbour table", withTable.Message);
        BudgetField.SetValue(null, (long?)1000);
        var low = Analyses.PageRank(net, layers, "b");
        Assert.True(low.Success, low.Message);
        Assert.Contains("low-memory (table would need", low.Message);
        foreach (int v in data.Live)
            Assert.Equal(Get(net, IdOf(net, true, v), "a"), Get(net, IdOf(net, true, v), "b"));
    }

    [Theory]
    [InlineData(ProjectionMethod.Count, false)]
    [InlineData(ProjectionMethod.Count, true)]
    [InlineData(ProjectionMethod.Newman, false)]
    [InlineData(ProjectionMethod.Newman, true)]
    public void CountAndNewman_EqualWeightedPageRankOnProjectTwoModeLayer(ProjectionMethod projection, bool packed)
    {
        var (net, data) = Make(scattered: false, packed, removeAfter: false);
        Assert.True(Run(net, ["h2"], "pr", projection).Success);
        Assert.True(NetworkProcessor.ProjectTwoModeToOneMode(net, "h2", projection, "proj").Success);
        var proj = (ILayerOneMode)net.Layers["proj"];

        // Weighted PageRank on the projected layer's edge values
        var ids = net.Nodeset.NodeIdArray;
        int n = ids.Length;
        var pos = ids.Select((id, i) => (id, i)).ToDictionary(t => t.id, t => t.i);
        var inTies = new List<(int From, double W)>[n];
        var s = new double[n];
        for (int i = 0; i < n; i++) inTies[i] = [];
        for (int i = 0; i < n; i++)
        {
            var (alters, weights) = proj.GetNodeAltersWithWeights(ids[i], EdgeTraversal.Out);
            for (int k = 0; k < alters.Length; k++)
            {
                s[i] += weights.Span[k];
                inTies[pos[alters.Span[k]]].Add((i, weights.Span[k]));
            }
        }
        var pr = Enumerable.Repeat(1.0 / n, n).ToArray();
        for (int iter = 0; iter < 5000; iter++)
        {
            double dangling = 0;
            for (int i = 0; i < n; i++) if (s[i] == 0) dangling += pr[i];
            var next = new double[n];
            for (int j = 0; j < n; j++)
                next[j] = (1 - Damping) / n + Damping * (dangling / n + inTies[j].Sum(t => t.W * pr[t.From] / s[t.From]));
            double diff = next.Zip(pr, (a, b) => Math.Abs(a - b)).Max();
            pr = next;
            if (diff < 1e-15) break;
        }
        // The projected layer stores weights as float, hence the looser tolerance
        for (int i = 0; i < n; i++)
            Assert.Equal(pr[i], Get(net, ids[i], "pr"), 1e-8);
    }

    [Theory]
    [InlineData(ProjectionMethod.Binary, "true")]
    [InlineData(ProjectionMethod.Count, "auto")]
    [InlineData(ProjectionMethod.Newman, "auto")]
    public void OneVsManyThreads_IdenticalScores(ProjectionMethod projection, string lowMemory)
    {
        var (net, data) = Make(scattered: true, packed: false);
        string[] layers = ["u", "d", "h1", "h2"];
        UserSettings.Set("maxthreads", 1);
        Assert.True(Run(net, layers, "one", projection, lowMemory).Success);
        UserSettings.Set("maxthreads", 4);
        Assert.True(Run(net, layers, "many", projection, lowMemory).Success);
        foreach (int v in data.Live)
            Assert.Equal(Get(net, IdOf(net, true, v), "one"), Get(net, IdOf(net, true, v), "many"));
    }

    [Fact]
    public void Messages_And_InvalidLowMemory()
    {
        var (net, _) = Make(scattered: false, packed: false);
        var count = Analyses.PageRank(net, ["h1"], "c", projection: ProjectionMethod.Count, lowMemory: "true");
        Assert.True(count.Success);
        Assert.Contains("count projection", count.Message); // lowmemory has no effect on count/newman
        var bad = Analyses.PageRank(net, ["h1"], "x", lowMemory: "maybe");
        Assert.False(bad.Success);
    }
}
