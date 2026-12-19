using Threadle.Core.Model;
using Threadle.Core.Model.Enums;
using Threadle.Core.Utilities;

namespace Threadle.Tests;

/// <summary>
/// Tests for how the network tsv reader interprets the layer header lines (LayerMode, Directionality,
/// ValueType, Selfties): unknown values are rejected rather than silently read as a default, each layer
/// starts from the defaults rather than from the previous layer's settings, an empty layer keeps its own
/// LayerMode, and a hyperedge whose name contains ':' is read as a hyperedge rather than as a header line.
/// </summary>
public class TsvLayerHeaderTests : IDisposable
{
    private readonly List<string> _tempFiles = [];

    private string TempFile(string extension)
    {
        string path = Path.Combine(Path.GetTempPath(), $"threadle_test_{Guid.NewGuid()}{extension}");
        _tempFiles.Add(path);
        return path;
    }

    public void Dispose()
    {
        foreach (var f in _tempFiles)
            if (File.Exists(f))
                File.Delete(f);
    }

    /// <summary>Writes a nodeset with nodes 1-5 and a network file with the given layer lines.</summary>
    private string WriteNetworkFile(params string[] layerLines)
    {
        var ns = new Nodeset("ns");
        for (uint i = 1; i <= 5; i++)
            ns.AddNode(i);
        string nsPath = TempFile(".tsv");
        Assert.True(FileManager.Save(ns, nsPath).Success);

        string netPath = TempFile(".tsv");
        var lines = new List<string> { "Name: net", $"NodesetFile: {Path.GetFileName(nsPath)}" };
        lines.AddRange(layerLines);
        File.WriteAllLines(netPath, lines);
        return netPath;
    }

    private static Network LoadOk(string path)
    {
        var result = FileManager.Load(path, "network");
        Assert.True(result.Success, result.Message);
        return (Network)result.Value!.MainStructure;
    }

    // ── Unknown header values are rejected ───────────────────────────────────

    [Theory]
    [InlineData("LayerMode: 3", "LayerMode")]
    [InlineData("LayerMode: two", "LayerMode")]
    [InlineData("LayerMode:", "LayerMode")]
    [InlineData("Directionality: direkted", "Directionality")]
    [InlineData("Directionality: both", "Directionality")]
    [InlineData("ValueType: weighted", "ValueType")]
    [InlineData("ValueType: 1", "ValueType")]
    [InlineData("Selfties: yes", "Selfties")]
    [InlineData("Selfties: 1", "Selfties")]
    public void UnknownHeaderValue_FailsWithKeyAndLineNumber(string badLine, string key)
    {
        // The bad line is line 5 of the file (after Name, NodesetFile, LayerName, and LayerMode/blank).
        string path = WriteNetworkFile(
            "LayerName: friends",
            badLine.StartsWith("LayerMode") ? "" : "LayerMode: 1",
            badLine,
            "1\t2");

        var result = FileManager.Load(path, "network");
        Assert.False(result.Success);
        Assert.Contains(key, result.Message);
        Assert.Contains("line 5", result.Message);
    }

    [Theory]
    [InlineData("LayerMode: 1", "Directionality: Directed", "ValueType: VALUED", "Selfties: True")]
    [InlineData("LayerMode:1", "Directionality:directed", "ValueType:valued", "Selfties:true")]
    [InlineData("layermode: 1", "DIRECTIONALITY: directed", "valuetype: valued", "selfties: TRUE")]
    public void KnownHeaderValues_AreCaseInsensitive(string mode, string dir, string valueType, string selfties)
    {
        string path = WriteNetworkFile(mode, "LayerName: friends", dir, valueType, selfties, "1\t2;0.5\t1;2");
        var net = LoadOk(path);

        var layer = (ILayerOneMode)net.Layers["friends"];
        Assert.Equal(EdgeDirectionality.Directed, layer.Directionality);
        Assert.Equal(EdgeType.Valued, layer.EdgeValueType);
        Assert.True(layer.Selfties);
        Assert.Equal(0.5f, layer.GetEdgeValue(1, 2));
        Assert.Equal(2f, layer.GetEdgeValue(1, 1));
    }

    [Fact]
    public void MissingHeaderLines_GiveDefaults()
    {
        string path = WriteNetworkFile("LayerName: friends", "1\t2");
        var net = LoadOk(path);

        var layer = (ILayerOneMode)net.Layers["friends"];
        Assert.Equal(EdgeDirectionality.Undirected, layer.Directionality);
        Assert.Equal(EdgeType.Binary, layer.EdgeValueType);
        Assert.False(layer.Selfties);
    }

    // ── Each layer starts from the defaults ──────────────────────────────────

    [Fact]
    public void LayerWithoutHeaders_DoesNotInheritPreviousLayersSettings()
    {
        string path = WriteNetworkFile(
            "LayerMode: 1",
            "LayerName: first",
            "Directionality: directed",
            "ValueType: valued",
            "Selfties: true",
            "1\t2;3",
            "",
            "LayerName: second",
            "1\t2");
        var net = LoadOk(path);

        var second = (ILayerOneMode)net.Layers["second"];
        Assert.Equal(EdgeDirectionality.Undirected, second.Directionality);
        Assert.Equal(EdgeType.Binary, second.EdgeValueType);
        Assert.False(second.Selfties);
        Assert.True(second.CheckEdgeExists(2, 1));
    }

    [Fact]
    public void OneModeLayerAfterTwoModeLayer_WithoutLayerMode_IsOneMode()
    {
        string path = WriteNetworkFile(
            "LayerMode: 2",
            "LayerName: clubs",
            "chess\t1\t2",
            "",
            "LayerName: friends",
            "1\t2");
        var net = LoadOk(path);

        Assert.IsAssignableFrom<ILayerTwoMode>(net.Layers["clubs"]);
        Assert.IsAssignableFrom<ILayerOneMode>(net.Layers["friends"]);
        Assert.True(((ILayerOneMode)net.Layers["friends"]).CheckEdgeExists(1, 2));
    }

    // ── Empty layers keep their own LayerMode ────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EmptyLayers_RoundTripWithTheirOwnTypes(bool pack)
    {
        // Saved by Threadle's own writer: each layer's LayerMode line comes before its LayerName line,
        // so an empty layer must not take the LayerMode of the layer that follows it.
        var ns = new Nodeset("ns");
        for (uint i = 1; i <= 5; i++)
            ns.AddNode(i);
        string nsPath = TempFile(".tsv");
        Assert.True(FileManager.Save(ns, nsPath).Success);

        var net = new Network("net", ns);
        net.AddLayerTwoMode("emptyclubs");
        net.AddLayerOneMode("emptydirected", EdgeDirectionality.Directed, EdgeType.Valued, true);
        net.AddLayerOneMode("friends", EdgeDirectionality.Undirected, EdgeType.Binary, false);
        net.AddEdge("friends", 1, 2);
        net.AddLayerTwoMode("emptyclubs2");
        net.AddLayerTwoMode("clubs");
        net.AddHyperedge("clubs", "chess", new uint[] { 1, 2, 3 });
        net.AddLayerOneMode("emptylast", EdgeDirectionality.Directed, EdgeType.Binary, false);

        string netPath = TempFile(".tsv");
        Assert.True(FileManager.Save(net, netPath).Success);

        var result = FileManager.Load(netPath, "network", pack);
        Assert.True(result.Success, result.Message);
        var loaded = (Network)result.Value!.MainStructure;

        Assert.Equal(6, loaded.Layers.Count);
        Assert.IsAssignableFrom<ILayerTwoMode>(loaded.Layers["emptyclubs"]);
        Assert.IsAssignableFrom<ILayerTwoMode>(loaded.Layers["emptyclubs2"]);
        Assert.IsAssignableFrom<ILayerTwoMode>(loaded.Layers["clubs"]);

        var emptyDirected = Assert.IsAssignableFrom<ILayerOneMode>(loaded.Layers["emptydirected"]);
        Assert.Equal(EdgeDirectionality.Directed, emptyDirected.Directionality);
        Assert.Equal(EdgeType.Valued, emptyDirected.EdgeValueType);
        Assert.True(emptyDirected.Selfties);

        var friends = Assert.IsAssignableFrom<ILayerOneMode>(loaded.Layers["friends"]);
        Assert.Equal(EdgeDirectionality.Undirected, friends.Directionality);
        Assert.True(friends.CheckEdgeExists(1, 2));

        var emptyLast = Assert.IsAssignableFrom<ILayerOneMode>(loaded.Layers["emptylast"]);
        Assert.Equal(EdgeDirectionality.Directed, emptyLast.Directionality);
        Assert.Equal(EdgeType.Binary, emptyLast.EdgeValueType);

        Assert.Equal(new uint[] { 1, 2, 3 }, loaded.GetHyperedgeNodes("clubs", "chess").Value!.Order().ToArray());
    }

    [Fact]
    public void LayerModeAfterLayerName_AppliesToThatLayer()
    {
        // Hand-written order: LayerName first, then LayerMode, for an empty layer followed by another.
        string path = WriteNetworkFile(
            "LayerName: clubs",
            "LayerMode: 2",
            "",
            "LayerName: friends",
            "LayerMode: 1",
            "1\t2");
        var net = LoadOk(path);

        Assert.IsAssignableFrom<ILayerTwoMode>(net.Layers["clubs"]);
        Assert.IsAssignableFrom<ILayerOneMode>(net.Layers["friends"]);
    }

    // ── Hyperedge names containing ':' ───────────────────────────────────────

    [Theory]
    [InlineData("school:12")]
    [InlineData("08:00-09:00")]
    [InlineData("https://example.org/x")]
    [InlineData("Selftie:s")]
    public void HyperedgeNameWithColon_IsReadAsHyperedge(string name)
    {
        string path = WriteNetworkFile(
            "LayerMode: 2",
            "LayerName: clubs",
            $"{name}\t1\t2",
            "plain\t3");
        var net = LoadOk(path);

        var nodes = net.GetHyperedgeNodes("clubs", name);
        Assert.True(nodes.Success, nodes.Message);
        Assert.Equal(new uint[] { 1, 2 }, nodes.Value!.Order().ToArray());
        Assert.True(net.GetHyperedgeNodes("clubs", "plain").Success);
    }

    [Fact]
    public void HyperedgeNameWithColon_RoundTrips()
    {
        var ns = new Nodeset("ns");
        for (uint i = 1; i <= 5; i++)
            ns.AddNode(i);
        string nsPath = TempFile(".tsv");
        Assert.True(FileManager.Save(ns, nsPath).Success);

        var net = new Network("net", ns);
        net.AddLayerTwoMode("meetings");
        net.AddHyperedge("meetings", "2024-05-01 08:00", new uint[] { 1, 4 });
        net.AddHyperedge("meetings", "room:B", new uint[] { 2, 3, 5 });
        net.AddHyperedge("meetings", "empty:one", Array.Empty<uint>());

        string netPath = TempFile(".tsv");
        Assert.True(FileManager.Save(net, netPath).Success);
        var loaded = LoadOk(netPath);

        Assert.Equal(new uint[] { 1, 4 }, loaded.GetHyperedgeNodes("meetings", "2024-05-01 08:00").Value!.Order().ToArray());
        Assert.Equal(new uint[] { 2, 3, 5 }, loaded.GetHyperedgeNodes("meetings", "room:B").Value!.Order().ToArray());
        Assert.True(loaded.GetHyperedgeNodes("meetings", "empty:one").Success);
    }
}
