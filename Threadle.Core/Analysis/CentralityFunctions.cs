using System.Globalization;
using Threadle.Core.Model;
using Threadle.Core.Model.Enums;
using Threadle.Core.Utilities;

namespace Threadle.Core.Analysis
{
    internal static class CentralityFunctions
    {
        #region Methods (internal)

        /// <summary>
        /// Fisher-Yates partial shuffle to pick sampleSize nodes without replacement.
        /// Returns the full array unchanged if sampleSize <= 0 or >= nodeIds.Length.
        /// </summary>
        internal static uint[] SampleNodes(uint[] nodeIds, int sampleSize)
        {
            if (sampleSize <= 0 || sampleSize >= nodeIds.Length)
                return nodeIds;
            uint[] pool = (uint[])nodeIds.Clone();
            for (int i = 0; i < sampleSize; i++)
            {
                int j = Misc.Random.Next(i, pool.Length);
                (pool[i], pool[j]) = (pool[j], pool[i]);
            }
            return pool[..sampleSize];
        }

        /// <summary>
        /// Single-source plain-BFS pass that accumulates contributions to closeness and harmonic
        /// centrality only, fed by GraphAlgorithms.BFS. Closeness/harmonic only need distances, so
        /// this skips the path counting and backward pass that betweenness (BrandesBetweenness)
        /// needs - the same "distances only" traversal NetworkLevelFunctions.Diameter/Eccentricity
        /// use.
        /// </summary>
        internal static void AccumulateDistanceCentralities(uint source, GraphAlgorithms.BFSContext bfsContext, GraphAlgorithms.BFSScratch scratch, Dictionary<uint, double> closenessDistSum, Dictionary<uint, int> closenessReachable, Dictionary<uint, double> harmonic)
        {
            var dist = GraphAlgorithms.BFS(source, bfsContext, scratch);

            foreach (var (v, d) in dist)
            {
                if (v == source) continue;
                closenessDistSum[source] = closenessDistSum.GetValueOrDefault(source) + d;
                closenessReachable[source] = closenessReachable.GetValueOrDefault(source) + 1;
                harmonic[source] = harmonic.GetValueOrDefault(source) + 1.0 / d;
            }
        }

        /// <summary>
        /// Runs AccumulateDistanceCentralities for every source node in parallel (up to
        /// 'maxthreads', see 'setting()'), then merges the per-source contributions into shared
        /// accumulators (thread-local partial sums, merged under a lock once per thread's batch).
        /// Used by ClosenessCentrality and HarmonicCentrality; betweenness uses
        /// BrandesBetweenness.NodeBetweenness.
        /// </summary>
        internal static (Dictionary<uint, double> ClosenessDistSum, Dictionary<uint, int> ClosenessReachable, Dictionary<uint, double> Harmonic)
            AccumulateDistanceCentralitiesForSources(uint[] sources, Dictionary<uint, int> nodeIndex, uint[] nodeIds, List<ILayerOneMode> oneModes, List<LayerTwoMode> twoModesDynamic, List<LayerTwoModeStatic> twoModesStatic, EdgeTraversal traversal)
        {
            var closenessDistSum = new Dictionary<uint, double>();
            var closenessReachable = new Dictionary<uint, int>();
            var harmonic = new Dictionary<uint, double>();
            var mergeLock = new object();
            if (sources.Length == 0)
                return (closenessDistSum, closenessReachable, harmonic);
            var bfsContext = GraphAlgorithms.BFSContext.Create(nodeIndex, nodeIds, oneModes, twoModesDynamic, twoModesStatic, traversal);

            System.Threading.Tasks.Parallel.For(0, sources.Length, UserSettings.GetParallelOptions(),
                () => (
                    ClosenessDistSum: new Dictionary<uint, double>(),
                    ClosenessReachable: new Dictionary<uint, int>(),
                    Harmonic: new Dictionary<uint, double>(),
                    Scratch: new GraphAlgorithms.BFSScratch()
                ),
                (i, loopState, local) =>
                {
                    AccumulateDistanceCentralities(sources[i], bfsContext, local.Scratch,
                        local.ClosenessDistSum, local.ClosenessReachable, local.Harmonic);
                    return local;
                },
                local =>
                {
                    lock (mergeLock)
                    {
                        foreach (var (node, value) in local.ClosenessDistSum)
                            closenessDistSum[node] = closenessDistSum.GetValueOrDefault(node) + value;
                        foreach (var (node, value) in local.ClosenessReachable)
                            closenessReachable[node] = closenessReachable.GetValueOrDefault(node) + value;
                        foreach (var (node, value) in local.Harmonic)
                            harmonic[node] = harmonic.GetValueOrDefault(node) + value;
                    }
                });

            return (closenessDistSum, closenessReachable, harmonic);
        }

        /// <summary>
        /// Normalizes raw betweenness scores. raw[v] is accumulated by running Brandes' backward
        /// pass from every node as source (BrandesBetweenness.NodeBetweenness), which sums over
        /// every ORDERED pair (s,t). For a directed graph that already matches the (n-1)(n-2)
        /// denominator (the count of ordered pairs excluding v). For an undirected graph (or any
        /// traversal where paths are symmetric, i.e. sigma_st(v) == sigma_ts(v)), each unordered
        /// pair {s,t} is summed twice this way - once as (s,t), once as (t,s) - so the true,
        /// unordered-pair sum is raw/2, which then divides by the unordered-pair count
        /// (n-1)(n-2)/2. Algebraically (raw/2)/((n-1)(n-2)/2) == raw/(n-1)(n-2): the same
        /// denominator as the directed case, so both directed and undirected always use (n-1)(n-2).
        /// When sampled (totalSources < n): scale up by n/totalSources.
        /// </summary>
        internal static Dictionary<uint, double> FinalizeBetweenness(Dictionary<uint, double> raw, uint[] allNodeIds, int totalSources)
        {
            int n = allNodeIds.Length;
            double norm = (n - 1.0) * (n - 2.0);
            double scale = (totalSources > 0 && totalSources < n) ? (double)n / totalSources : 1.0;

            var result = new Dictionary<uint, double>(n);
            foreach (uint v in allNodeIds)
                result[v] = norm > 0 ? raw.GetValueOrDefault(v) * scale / norm : 0.0;
            return result;
        }

        /// <summary>
        /// Normalizes raw edge betweenness scores. See FinalizeBetweenness for why both the
        /// directed and undirected case use the same (n-1)(n-2) denominator once the implicit
        /// double-counting in the undirected (symmetric-path) case is correctly accounted for.
        /// When sampled (totalSources &lt; n): scale up by n/totalSources.
        /// </summary>
        internal static Dictionary<(uint From, uint To), double> FinalizeEdgeBetweenness(Dictionary<(uint From, uint To), double> raw, int n, int totalSources)
        {
            double norm = (n - 1.0) * (n - 2.0);
            double scale = (totalSources > 0 && totalSources < n) ? (double)n / totalSources : 1.0;

            var result = new Dictionary<(uint From, uint To), double>(raw.Count);
            foreach (var (edge, value) in raw)
                result[edge] = norm > 0 ? value * scale / norm : 0.0;
            return result;
        }

        /// <summary>
        /// Wasserman-Faust closeness: ((reachable)^2) / ((n-1) * distSum).
        /// Handles disconnected components gracefully (unreachable nodes get 0).
        /// </summary>
        internal static Dictionary<uint, double> FinalizeCloseness(Dictionary<uint, double> distSums, Dictionary<uint, int> reachable, uint[] allNodeIds)
        {
            int n = allNodeIds.Length;
            var result = new Dictionary<uint, double>(n);
            foreach (uint v in allNodeIds)
            {
                double dSum = distSums.GetValueOrDefault(v);
                int reach = reachable.GetValueOrDefault(v);
                result[v] = (dSum > 0 && reach > 0)
                    ? ((double)reach * reach) / ((n - 1.0) * dSum)
                    : 0.0;
            }
            return result;
        }

        /// <summary>
        /// Finalizes harmonic centrality, optionally normalizing by 1/(n-1).
        /// </summary>
        internal static Dictionary<uint, double> FinalizeHarmonic(Dictionary<uint, double> raw, uint[] allNodeIds, bool normalize)
        {
            int n = allNodeIds.Length;
            double norm = (normalize && n > 1) ? 1.0 / (n - 1) : 1.0;
            var result = new Dictionary<uint, double>(n);
            foreach (uint v in allNodeIds)
                result[v] = raw.GetValueOrDefault(v) * norm;
            return result;
        }

        /// <summary>
        /// Power iteration for eigenvector centrality over a multilayer network.
        /// 2-mode layers: per-hyperedge summation prevents O(k^2) expansion —
        /// heSum = Σ x[m] over all members, then each member m receives heSum - x[m].
        /// </summary>
        internal static Dictionary<uint, double> EigenvectorCentrality(
            uint[] nodeIds,
            List<ILayerOneMode> oneModes,
            List<LayerTwoMode> twoModesDynamic,
            List<LayerTwoModeStatic> twoModesStatic,
            EdgeTraversal traversal,
            int maxIterations = 100,
            double tolerance = 1e-8)
        {
            int n = nodeIds.Length;
            if (n == 0) return [];

            // Build nodeId → array-index map (used only during setup, not inside the hot loop)
            var idx = new Dictionary<uint, int>(n);
            for (int i = 0; i < n; i++) idx[nodeIds[i]] = i;

            // Pre-compute 1-mode adjacency as (neighborIdx, weight)[] per node.
            // Done once so the iteration loop has zero dictionary lookups.
            var adj = new (int vi, double w)[n][];
            for (int ui = 0; ui < n; ui++)
            {
                uint u = nodeIds[ui];
                var edges = new List<(int, double)>();
                foreach (var layer in oneModes)
                {
                    var (alters, weights) = layer.GetNodeAltersWithWeights(u, traversal);
                    bool hasWeights = weights.Length > 0;
                    for (int i = 0; i < alters.Length; i++)
                        if (idx.TryGetValue(alters.Span[i], out int vi))
                            edges.Add((vi, hasWeights ? weights.Span[i] : 1.0));
                }
                adj[ui] = [.. edges];
            }

            // Pre-compute 2-mode dynamic
            var dynHeMembers = new List<int[]>();
            foreach (var layer in twoModesDynamic)
            {
                var processed = new HashSet<Hyperedge>(ReferenceEqualityComparer.Instance);
                foreach (uint u in nodeIds)
                {
                    var hec = layer.GetNonEmptyHyperedgeCollection(u);
                    if (hec == null) continue;
                    foreach (var he in hec.HyperEdges)
                    {
                        if (!processed.Add(he)) continue;
                        var members = new List<int>();
                        foreach (uint m in he.NodeIds)
                            if (idx.TryGetValue(m, out int mi)) members.Add(mi);
                        if (members.Count > 1) dynHeMembers.Add([.. members]);
                    }
                }
            }

            var statHeMembers = new List<int[]>();
            foreach (var layer in twoModesStatic)
            {
                var processed = new HashSet<int>();
                foreach (uint u in nodeIds)
                {
                    if (!layer.TryGetNodeHyperedgeRange(u, out int nStart, out int nEnd)) continue;
                    for (int k = nStart; k < nEnd; k++)
                    {
                        int hIdx = layer.GetNodeHyperedgeIndex(k);
                        if (!processed.Add(hIdx)) continue;
                        layer.GetHyperedgeRange(hIdx, out int hStart, out int hEnd);
                        var members = new List<int>();
                        for (int j = hStart; j < hEnd; j++)
                            if (idx.TryGetValue(layer.GetHyperedgeNodeAt(j), out int mi)) members.Add(mi);
                        if (members.Count > 1) statHeMembers.Add([.. members]);
                    }
                }
            }

            // Power iteration — all hot-path operations are array accesses (~1 ns each)
            double[] x = new double[n];
            double[] xNew = new double[n];
            for (int i = 0; i < n; i++) x[i] = 1.0 / n;

            for (int iter = 0; iter < maxIterations; iter++)
            {
                Array.Clear(xNew, 0, n);

                // 1-mode: pure array access, no dictionary lookups
                for (int ui = 0; ui < n; ui++)
                {
                    double xu = x[ui];
                    foreach (var (vi, w) in adj[ui])
                        xNew[vi] += w * xu;
                }

                // 2-mode dynamic — pure array access now
                foreach (int[] members in dynHeMembers)
                {
                    double heSum = 0;
                    foreach (int mi in members) heSum += x[mi];
                    foreach (int mi in members) xNew[mi] += heSum - x[mi];
                }

                // 2-mode static — pure array access now
                foreach (int[] members in statHeMembers)
                {
                    double heSum = 0;
                    foreach (int mi in members) heSum += x[mi];
                    foreach (int mi in members) xNew[mi] += heSum - x[mi];
                }

                // L2 normalize
                double l2 = 0;
                for (int i = 0; i < n; i++) l2 += xNew[i] * xNew[i];
                l2 = Math.Sqrt(l2);
                if (l2 < 1e-15) break;
                for (int i = 0; i < n; i++) xNew[i] /= l2;

                // Convergence check, then swap buffers (no allocation)
                double maxDiff = 0;
                for (int i = 0; i < n; i++) maxDiff = Math.Max(maxDiff, Math.Abs(xNew[i] - x[i]));
                (x, xNew) = (xNew, x);
                if (maxDiff < tolerance) break;
            }

            var result = new Dictionary<uint, double>(n);
            for (int i = 0; i < n; i++) result[nodeIds[i]] = x[i];
            return result;
        }
        /// <summary>
        /// Which way <see cref="PageRank"/> computes the binary projection of 2-mode layers: with a neighbour
        /// table (<see cref="False"/>), on the fly without one (<see cref="True"/>), or the table when it fits
        /// (<see cref="Auto"/>).
        /// </summary>
        internal enum PageRankLowMemory { Auto, True, False }

        /// <summary>
        /// Share of the memory still available that <see cref="PageRankLowMemory.Auto"/> lets the binary
        /// neighbour table (and its transpose, for directed layers) take.
        /// </summary>
        internal static double PageRankTableMemoryShare = 0.5;

        /// <summary>Test hook: when set, the memory budget in bytes for the binary neighbour table.</summary>
        internal static long? PageRankTableBudgetOverride = null;

        /// <summary>
        /// PageRank with teleportation, on directed out-edges of 1-mode layers (edge values ignored) and on a
        /// projection of 2-mode layers. Dangling nodes (no out-ties) distribute their mass uniformly to all
        /// nodes. The outer iteration loop is sequential; each iteration is parallel over nodes and pulls
        /// (sums its in-ties) in a fixed order, so the result does not depend on the number of threads.
        /// <para><paramref name="projection"/>: 'binary' (each distinct co-affiliate or 1-mode alter is one tie,
        /// united across layers), 'count' (a tie per shared hyperedge; weights add across layers) or 'newman'
        /// (each shared hyperedge h adds 1/(k_h - 1); weights add across layers). A 1-mode tie has weight 1.</para>
        /// <para>'binary' builds a table of each node's distinct out-neighbours (memory proportional to the
        /// projected ties, O(sum of squared hyperedge sizes) once), or with <paramref name="lowMemory"/> finds
        /// them again in every iteration (memory O(n) per thread, O(sum of squared hyperedge sizes) time per
        /// iteration); identical results. 'count' and 'newman' never build a table: per iteration, each
        /// hyperedge sums its members' shares once and each member takes that sum minus its own share,
        /// linear in the memberships.</para>
        /// </summary>
        /// <returns>The scores, with a message saying which way they were computed; or a failure.</returns>
        internal static OperationResult<Dictionary<uint, double>> PageRank(uint[] nodeIds, List<ILayerOneMode> oneModes, List<LayerTwoMode> twoModesDynamic, List<LayerTwoModeStatic> twoModesStatic,
            double dampingFactor = 0.85, int maxIterations = 100, double tolerance = 1e-8,
            ProjectionMethod projection = ProjectionMethod.Binary, PageRankLowMemory lowMemory = PageRankLowMemory.Auto)
        {
            int n = nodeIds.Length;
            if (n == 0) return OperationResult<Dictionary<uint, double>>.Ok([], "No nodes.");

            var idx = new Dictionary<uint, int>(n);
            for (int i = 0; i < n; i++) idx[nodeIds[i]] = i;
            int[]? direct = GraphAlgorithms.BuildDirectIndex(nodeIds, out uint directBase);

            double[] pr;
            string how;
            if (projection == ProjectionMethod.Binary)
            {
                var r = PageRankBinary(nodeIds, idx, direct, directBase, oneModes, twoModesDynamic, twoModesStatic, dampingFactor, maxIterations, tolerance, lowMemory);
                if (!r.Success) return OperationResult<Dictionary<uint, double>>.Fail(r.Code, r.Message);
                pr = r.Value!;
                how = r.Message;
            }
            else
            {
                pr = PageRankWeighted(nodeIds, idx, direct, directBase, oneModes, twoModesDynamic, twoModesStatic, dampingFactor, maxIterations, tolerance, projection == ProjectionMethod.Newman);
                how = (projection == ProjectionMethod.Newman ? "newman" : "count") + " projection, linear in memberships";
            }

            var result = new Dictionary<uint, double>(n);
            for (int i = 0; i < n; i++) result[nodeIds[i]] = pr[i];
            return OperationResult<Dictionary<uint, double>>.Ok(result, how);
        }

        private static string FormatBytes(double bytes) =>
            bytes >= 1e9 ? (bytes / 1e9).ToString("0.0", CultureInfo.InvariantCulture) + " GB"
                         : (bytes / 1e6).ToString("0.0", CultureInfo.InvariantCulture) + " MB";

        /// <summary>
        /// The binary projection: each node's distinct out-neighbours (1-mode out-alters and 2-mode co-members,
        /// united across layers). A count pass gives every node's out-degree and the exact table size; then
        /// either the table is built (today's code) or each iteration finds the neighbours again.
        /// </summary>
        private static OperationResult<double[]> PageRankBinary(uint[] nodeIds, Dictionary<uint, int> idx, int[]? direct, uint directBase,
            List<ILayerOneMode> oneModes, List<LayerTwoMode> twoModesDynamic, List<LayerTwoModeStatic> twoModesStatic,
            double dampingFactor, int maxIterations, double tolerance, PageRankLowMemory lowMemory)
        {
            int n = nodeIds.Length;
            // Count pass, with a reusable per-thread marker array for de-duplication
            var deg = new int[n];
            System.Threading.Tasks.Parallel.For(0, n, UserSettings.GetParallelOptions(),
                () => new PageRankNeighbourScratch(n, idx, direct, directBase),
                (ui, loopState, sc) =>
                {
                    deg[ui] = sc.Collect(nodeIds[ui], ui, EdgeTraversal.Out, oneModes, twoModesDynamic, twoModesStatic, null, 0);
                    return sc;
                },
                _ => { });
            long total = 0;
            for (int i = 0; i < n; i++) total += deg[i];

            // For symmetric relations (undirected 1-mode layers, 2-mode co-membership) a node's in-neighbours are
            // its out-neighbours; otherwise the table is also transposed, which doubles it
            bool symmetric = oneModes.All(l => !l.IsDirectional);
            int copies = symmetric ? 1 : 2;
            double tableBytes = copies * (4.0 * total + 4.0 * (n + 1));
            bool fitsArray = total <= Array.MaxLength;
            bool useTable;
            string how;
            switch (lowMemory)
            {
                case PageRankLowMemory.True:
                    useTable = false;
                    how = "binary projection, low-memory (lowmemory=true)";
                    break;
                case PageRankLowMemory.False:
                    if (!fitsArray)
                        return OperationResult<double[]>.Fail("TableTooLarge",
                            $"The binary projection's neighbour table would have {total:N0} entries, more than one array can hold ({Array.MaxLength:N0}); use lowmemory='auto' or 'true'.");
                    useTable = true;
                    how = $"binary projection, neighbour table ({FormatBytes(tableBytes)})";
                    break;
                default:
                    long budget = PageRankTableBudgetOverride
                        ?? (long)(PageRankTableMemoryShare * Math.Max(0, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes - GC.GetTotalMemory(false)));
                    useTable = fitsArray && tableBytes <= budget;
                    how = useTable
                        ? $"binary projection, neighbour table ({FormatBytes(tableBytes)})"
                        : fitsArray
                            ? $"binary projection, low-memory (table would need {FormatBytes(tableBytes)}, over the budget of {FormatBytes(budget)})"
                            : $"binary projection, low-memory (table would need {total:N0} entries, more than one array can hold)";
                    break;
            }

            double[] pr = new double[n];
            double[] prNew = new double[n];
            double[] share = new double[n];
            for (int i = 0; i < n; i++) pr[i] = 1.0 / n;
            double teleport = (1.0 - dampingFactor) / n;

            int[] inOffsets = [], inNeighbours = [];
            if (useTable)
            {
                var offsets = new int[n + 1];
                for (int i = 0; i < n; i++) offsets[i + 1] = offsets[i] + deg[i];
                var neighbours = new int[offsets[n]];
                System.Threading.Tasks.Parallel.For(0, n, UserSettings.GetParallelOptions(),
                    () => new PageRankNeighbourScratch(n, idx, direct, directBase),
                    (ui, loopState, sc) =>
                    {
                        sc.Collect(nodeIds[ui], ui, EdgeTraversal.Out, oneModes, twoModesDynamic, twoModesStatic, neighbours, offsets[ui]);
                        return sc;
                    },
                    _ => { });
                inOffsets = offsets; inNeighbours = neighbours;
                if (!symmetric)
                {
                    inOffsets = new int[n + 1];
                    foreach (int v in neighbours) inOffsets[v + 1]++;
                    for (int i = 0; i < n; i++) inOffsets[i + 1] += inOffsets[i];
                    inNeighbours = new int[neighbours.Length];
                    var fill = (int[])inOffsets.Clone();
                    for (int u = 0; u < n; u++)
                        for (int k = offsets[u]; k < offsets[u + 1]; k++)
                            inNeighbours[fill[neighbours[k]]++] = u;
                }
            }
            // Without the table, node v's in-neighbours are found again in every iteration: its distinct
            // out-neighbours when symmetric (the same order the table would have), otherwise the distinct union of
            // its 1-mode in-alters and 2-mode co-members, sorted to the transposed table's order (ascending)
            EdgeTraversal gather = symmetric ? EdgeTraversal.Out : EdgeTraversal.In;

            for (int iter = 0; iter < maxIterations; iter++)
            {
                double danglingSum = 0;
                for (int u = 0; u < n; u++)
                {
                    if (deg[u] == 0) { danglingSum += pr[u]; share[u] = 0; }
                    else share[u] = dampingFactor * pr[u] / deg[u];
                }
                double baseValue = teleport + dampingFactor * danglingSum / n;
                if (useTable)
                    System.Threading.Tasks.Parallel.For(0, n, UserSettings.GetParallelOptions(), v =>
                    {
                        double sum = 0;
                        for (int k = inOffsets[v]; k < inOffsets[v + 1]; k++)
                            sum += share[inNeighbours[k]];
                        prNew[v] = baseValue + sum;
                    });
                else
                    System.Threading.Tasks.Parallel.For(0, n, UserSettings.GetParallelOptions(),
                        () => new PageRankNeighbourScratch(n, idx, direct, directBase, withBuffer: true),
                        (v, loopState, sc) =>
                        {
                            int[] buf = sc.Buffer!;
                            int cnt = sc.Collect(nodeIds[v], v, gather, oneModes, twoModesDynamic, twoModesStatic, buf, 0);
                            if (!symmetric) Array.Sort(buf, 0, cnt);
                            double sum = 0;
                            for (int k = 0; k < cnt; k++)
                                sum += share[buf[k]];
                            prNew[v] = baseValue + sum;
                            return sc;
                        },
                        _ => { });

                double maxDiff = 0;
                for (int i = 0; i < n; i++) maxDiff = Math.Max(maxDiff, Math.Abs(prNew[i] - pr[i]));
                (pr, prNew) = (prNew, pr);
                if (maxDiff < tolerance) break;
            }
            return OperationResult<double[]>.Ok(pr, how);
        }

        /// <summary>
        /// One 2-mode layer as distinct members per hyperedge (only nodes in the node set) and each node's
        /// hyperedges, with the hyperedge's tie weight under the 'count' or 'newman' projection.
        /// </summary>
        private sealed class PageRankHyperedges
        {
            internal int[] HOffsets = [], HMembers = [], NOffsets = [], NHyperedges = [];
            internal double[] Weight = [];

            internal static PageRankHyperedges Build(uint[] nodeIds, ILayerTwoMode layer, bool newman)
            {
                int n = nodeIds.Length;
                var inc = CommunityFunctions.TwoModeIncidence.Build(nodeIds, layer);
                int h = inc.HyperedgeOffsets.Length - 1;
                var hOff = new int[h + 1];
                var members = new int[inc.Members.Length];
                var stamp = new int[n];
                int pos = 0;
                for (int he = 0; he < h; he++)
                {
                    int gen = he + 1;
                    for (int j = inc.HyperedgeOffsets[he]; j < inc.HyperedgeOffsets[he + 1]; j++)
                    {
                        int m = inc.Members[j];
                        if (m < 0 || stamp[m] == gen) continue;
                        stamp[m] = gen;
                        members[pos++] = m;
                    }
                    hOff[he + 1] = pos;
                }
                Array.Resize(ref members, pos);
                var weight = new double[h];
                for (int he = 0; he < h; he++)
                {
                    int k = hOff[he + 1] - hOff[he];
                    weight[he] = k < 2 ? 0 : newman ? 1.0 / (k - 1) : 1.0;
                }
                var nOff = new int[n + 1];
                for (int j = 0; j < pos; j++) nOff[members[j] + 1]++;
                for (int i = 0; i < n; i++) nOff[i + 1] += nOff[i];
                var nHe = new int[pos];
                var fill = (int[])nOff.Clone();
                for (int he = 0; he < h; he++)
                    for (int j = hOff[he]; j < hOff[he + 1]; j++)
                        nHe[fill[members[j]]++] = he;
                return new PageRankHyperedges { HOffsets = hOff, HMembers = members, NOffsets = nOff, NHyperedges = nHe, Weight = weight };
            }
        }

        /// <summary>
        /// PageRank under the 'count' or 'newman' projection of 2-mode layers, without a neighbour table. Node
        /// i's out-strength is its 1-mode out-degree (summed over layers) plus, per hyperedge h it is in,
        /// w_h (k_h - 1): k_h - 1 for 'count', 1 for 'newman' (hyperedges with k_h >= 2). Per iteration, with
        /// y_i = d r_i / s_i: Y_h = sum of y over h's members, and node j takes sum over its hyperedges of
        /// w_h (Y_h - y_j), plus y_u for each 1-mode in-tie u -> j.
        /// </summary>
        private static double[] PageRankWeighted(uint[] nodeIds, Dictionary<uint, int> idx, int[]? direct, uint directBase,
            List<ILayerOneMode> oneModes, List<LayerTwoMode> twoModesDynamic, List<LayerTwoModeStatic> twoModesStatic,
            double dampingFactor, int maxIterations, double tolerance, bool newman)
        {
            int n = nodeIds.Length;
            var layers = new List<PageRankHyperedges>();
            foreach (var l in twoModesDynamic) layers.Add(PageRankHyperedges.Build(nodeIds, l, newman));
            foreach (var l in twoModesStatic) layers.Add(PageRankHyperedges.Build(nodeIds, l, newman));

            int IndexOf(uint v)
            {
                if (direct != null)
                    return v - directBase < (uint)direct.Length ? direct[v - directBase] : -1;
                return idx.TryGetValue(v, out int i) ? i : -1;
            }

            // 1-mode: out-degrees and in-ties (each layer's tie counted once per layer: weights add)
            var strength = new double[n];
            var inOffsets = new int[n + 1];
            int[] inTies = [];
            if (oneModes.Count > 0)
            {
                var outDeg = new int[n];
                var inDeg = new int[n];
                System.Threading.Tasks.Parallel.For(0, n, UserSettings.GetParallelOptions(), i =>
                {
                    int o = 0, c = 0;
                    foreach (var layer in oneModes)
                    {
                        layer.VisitAlters(nodeIds[i], EdgeTraversal.Out, v => { if (IndexOf(v) >= 0) o++; });
                        layer.VisitAlters(nodeIds[i], EdgeTraversal.In, v => { if (IndexOf(v) >= 0) c++; });
                    }
                    outDeg[i] = o;
                    inDeg[i] = c;
                });
                for (int i = 0; i < n; i++) { inOffsets[i + 1] = inOffsets[i] + inDeg[i]; strength[i] = outDeg[i]; }
                inTies = new int[inOffsets[n]];
                System.Threading.Tasks.Parallel.For(0, n, UserSettings.GetParallelOptions(), i =>
                {
                    int p = inOffsets[i];
                    foreach (var layer in oneModes)
                        layer.VisitAlters(nodeIds[i], EdgeTraversal.In, v => { int vi = IndexOf(v); if (vi >= 0) inTies[p++] = vi; });
                });
            }
            foreach (var L in layers)
                for (int i = 0; i < n; i++)
                    for (int k = L.NOffsets[i]; k < L.NOffsets[i + 1]; k++)
                    {
                        int he = L.NHyperedges[k];
                        int size = L.HOffsets[he + 1] - L.HOffsets[he];
                        if (size >= 2) strength[i] += newman ? 1.0 : size - 1;
                    }

            double[] pr = new double[n];
            double[] prNew = new double[n];
            double[] y = new double[n];
            var hSum = layers.Select(L => new double[L.Weight.Length]).ToArray();
            for (int i = 0; i < n; i++) pr[i] = 1.0 / n;
            double teleport = (1.0 - dampingFactor) / n;

            for (int iter = 0; iter < maxIterations; iter++)
            {
                double danglingSum = 0;
                for (int i = 0; i < n; i++)
                {
                    if (strength[i] == 0) { danglingSum += pr[i]; y[i] = 0; }
                    else y[i] = dampingFactor * pr[i] / strength[i];
                }
                double baseValue = teleport + dampingFactor * danglingSum / n;
                for (int li = 0; li < layers.Count; li++)
                {
                    var L = layers[li];
                    var Y = hSum[li];
                    System.Threading.Tasks.Parallel.For(0, Y.Length, UserSettings.GetParallelOptions(), he =>
                    {
                        double sum = 0;
                        for (int j = L.HOffsets[he]; j < L.HOffsets[he + 1]; j++)
                            sum += y[L.HMembers[j]];
                        Y[he] = sum;
                    });
                }
                System.Threading.Tasks.Parallel.For(0, n, UserSettings.GetParallelOptions(), v =>
                {
                    double sum = 0;
                    for (int k = inOffsets[v]; k < inOffsets[v + 1]; k++)
                        sum += y[inTies[k]];
                    double yv = y[v];
                    for (int li = 0; li < layers.Count; li++)
                    {
                        var L = layers[li];
                        var Y = hSum[li];
                        for (int k = L.NOffsets[v]; k < L.NOffsets[v + 1]; k++)
                        {
                            int he = L.NHyperedges[k];
                            double w = L.Weight[he];
                            if (w != 0) sum += w * (Y[he] - yv);
                        }
                    }
                    prNew[v] = baseValue + sum;
                });

                double maxDiff = 0;
                for (int i = 0; i < n; i++) maxDiff = Math.Max(maxDiff, Math.Abs(prNew[i] - pr[i]));
                (pr, prNew) = (prNew, pr);
                if (maxDiff < tolerance) break;
            }
            return pr;
        }


        /// <summary>
        /// Per-thread helper for PageRank's binary projection: collects a node's distinct neighbours (1-mode
        /// layers via VisitAlters in the given direction, 2-mode co-members excluding the node itself), counting
        /// them or writing them to a table or buffer, with a generation-stamped marker array for de-duplication.
        /// </summary>
        private sealed class PageRankNeighbourScratch
        {
            private readonly int[] _stamp;
            private readonly Dictionary<uint, int> _idx;
            private readonly Action<uint> _visit;
            private int _gen;
            private int _count;
            private int[]? _target;
            private int _pos;

            private readonly int[]? _direct;
            private readonly uint _directBase;

            /// <summary>Room for one node's distinct neighbours (at most n), for the low-memory path.</summary>
            internal readonly int[]? Buffer;

            internal PageRankNeighbourScratch(int n, Dictionary<uint, int> idx, int[]? direct, uint directBase, bool withBuffer = false)
            {
                _stamp = new int[n];
                _idx = idx;
                _direct = direct;
                _directBase = directBase;
                _visit = v => { int vi = IndexOf(v); if (vi >= 0) Add(vi); };
                if (withBuffer) Buffer = new int[n];
            }

            private int IndexOf(uint v)
            {
                if (_direct != null)
                    return v - _directBase < (uint)_direct.Length ? _direct[v - _directBase] : -1;
                return _idx.TryGetValue(v, out int i) ? i : -1;
            }

            private void Add(int vi)
            {
                if (_stamp[vi] == _gen) return;
                _stamp[vi] = _gen;
                if (_target != null) _target[_pos + _count] = vi;
                _count++;
            }

            internal int Collect(uint u, int ui, EdgeTraversal oneModeDirection, List<ILayerOneMode> oneModes, List<LayerTwoMode> twoModesDynamic, List<LayerTwoModeStatic> twoModesStatic, int[]? target, int pos)
            {
                if (++_gen == int.MaxValue) { Array.Clear(_stamp); _gen = 1; }
                _count = 0; _target = target; _pos = pos;
                foreach (var layer in oneModes)
                    layer.VisitAlters(u, oneModeDirection, _visit);
                foreach (var layer in twoModesDynamic)
                {
                    var hec = layer.GetNonEmptyHyperedgeCollection(u);
                    if (hec == null) continue;
                    foreach (var he in hec.HyperEdges)
                        foreach (uint m in he.NodeIds)
                            if (m != u && IndexOf(m) is int mi && mi >= 0) Add(mi);
                }
                foreach (var layer in twoModesStatic)
                {
                    if (!layer.TryGetNodeHyperedgeRange(u, out int nStart, out int nEnd)) continue;
                    for (int k = nStart; k < nEnd; k++)
                    {
                        layer.GetHyperedgeRange(layer.GetNodeHyperedgeIndex(k), out int hStart, out int hEnd);
                        for (int j = hStart; j < hEnd; j++)
                        {
                            uint m = layer.GetHyperedgeNodeAt(j);
                            if (m != u && IndexOf(m) is int mi && mi >= 0) Add(mi);
                        }
                    }
                }
                return _count;
            }
        }

        #endregion
    }
}