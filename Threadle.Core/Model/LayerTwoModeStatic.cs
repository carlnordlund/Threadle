using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Threadle.Core.Model.Enums;
using Threadle.Core.Utilities;

namespace Threadle.Core.Model
{
    public class LayerTwoModeStatic : ILayer, ILayerTwoMode
    {
        #region Fields
        /// <summary>
        /// List of hyperedge names, ordered by ther indexes
        /// </summary>
        private string[] _hyperedgeNames = [];

        /// <summary>
        /// The offsets for hyperedge indexes for looking in _hyperedgeNodeIdsFlat, i.e. to quickly find the sets of node ids that a hyperedge has
        /// </summary>
        private int[] _offsetsHyperedges = [0];

        /// <summary>
        /// This is where I store consecutive series of node ids that each hyperedge has (long flat array)
        /// </summary>
        private uint[] _hyperedgeNodeIdsFlat = [];

        // Then, given a node id, quickly find its location in the nodeIdOffsets array:

        /// <summary>
        /// Dictionary to map node Ids to node index
        /// </summary>
        private Dictionary<uint, int> _nodeIdToIndexMapper = [];

        // this is the offset lookup for looking in _nodeIdHyperedges, i.e. to quickly find the hyperedge indexes that a node Id has
        /// <summary>
        /// The offsets for node indexes for looking in _nodeIdHyperedgesFlat, i.e. to quickly find the sets of hyperedge indexes that each node is affiliated to
        /// </summary>
        private int[] _offsetsNodeIds = [0];

        /// <summary>
        /// This is where I store consecutive series of hyperedge indexes that each node Id is affiliated to (long flat array)
        /// </summary>
        private int[] _nodeIdHyperedgesFlat = [];

        [ThreadStatic]
        private static HashSet<uint>? _alterDedupeBuffer;

        // So: a checkedge(node1id, node2id) would then be like this:
        // 1. Use _nodeIdToIndexMapper to find the index of the node: indexNode
        // 2. Go into _offsetsNodeIds: start = _offsetNodeIds[indexNode], end = _offsetNodeIds[indexNode+1]
        // 3. Get the set of hyperedgeIndices that this nodeId is connected to: indexHyper. Iterate through them
        // 4.   For each hyperedge: Go into _offsetHyperedges: get the start = _offsetHyperedges[indexHyper], end = _offsetHyperedges[indexHyper+1]
        // 5.   Check in _hyperedgeNodeIds if node2Id is there: if yes, return true

        // Getedge would be similar, but in step 5: instead of returning, just increase a value, continue etc. return that value.

        // So, no dictionary to get hyperedge content: the CLI command 'gethyperedgenodes(... hypername=[str])' would thus be slow and having to iterate through hyperedgeNames
        // to find the index, then from there get the node ids. Fairly rare function so probably okay. The CSR is basically snapshotting with focus on having
        // speedy getedge, checkedge, and getnodealters only

        #endregion



        #region Constructors
        private LayerTwoModeStatic(string name, string[] hyperedgeNames, int[] offsetsHyperedges, uint[] hyperedgesNodeIdsFlat, Dictionary<uint, int> nodeIdToIndexMapper, int[] offsetsNodeIds, int[] nodeIdHyperedgesFlat)
        {
            Name = name;
            _hyperedgeNames = hyperedgeNames;
            _offsetsHyperedges = offsetsHyperedges;
            _hyperedgeNodeIdsFlat = hyperedgesNodeIdsFlat;
            _nodeIdToIndexMapper = nodeIdToIndexMapper;
            _offsetsNodeIds = offsetsNodeIds;
            _nodeIdHyperedgesFlat = nodeIdHyperedgesFlat;
        }
        #endregion


        #region Properties
        /// <summary>
        /// The name of the layer.
        /// </summary>
        public string Name { get; set; } = "";

        /// <summary>
        /// Returns the number of Hyperedge objects in this layer.
        /// </summary>
        public uint NbrHyperedges { get => (uint)_hyperedgeNames.Length; }

        public long NbrAffiliations { get => _hyperedgeNodeIdsFlat.Length; }

        /// <summary>
        /// Returns metadata about the layer (as a dictionary of objects).
        /// </summary>
        public Dictionary<string, object> GetMetadata => new()
        {
            ["Name"] = Name,
            ["Mode"] = 2,
            ["Static"] = true,
            ["NbrHyperedges"] = _hyperedgeNames.Length,
            ["NbrAffiliations"] = _hyperedgeNodeIdsFlat.Length
        };

        /// <summary>
        /// Returns a string with metadata info about the layer
        /// </summary>
        public string GetLayerInfo => $" {Name} [2-mode; Nbr hyperedges:{_hyperedgeNames.Length}]";

        public bool IsStatic => true;
        #endregion


        #region Methods (public)

        public static LayerTwoModeStatic FromHyperedgeRows(string name, List<(string hyperName, uint[] nodeIds)> rows)
        {
            var hyperedgeNames = rows.Select(r => r.hyperName).ToArray();
            // Build hyperedge → nodes CSR, and simultaneously collect node → hyperedge index mapping
            var hyperedgeNodeIdsList = new List<uint>();
            var offsetHyperedges = new int[hyperedgeNames.Length + 1];
            var nodeToHyperedges = new Dictionary<uint, List<int>>();
            for (int i = 0; i < rows.Count; i++)
            {
                offsetHyperedges[i] = hyperedgeNodeIdsList.Count;
                // A duplicate node id within a single row (untrusted input - this is the raw
                // import path, e.g. from a .bin file) would otherwise be added to this
                // hyperedge's member list twice, making GetEdgeValue/CheckEdgeExists for that
                // node overcount its shared hyperedges, and making PickRandomAlterO1 able to
                // loop forever if a degenerate hyperedge ends up containing only repeats of one
                // node id.
                List<uint> sortedNodeIdsList = [.. rows[i].nodeIds];
                Misc.DeduplicateUintList(sortedNodeIdsList);
                uint[] sortedNodeIds = sortedNodeIdsList.ToArray();
                hyperedgeNodeIdsList.AddRange(sortedNodeIds);
                foreach (uint nodeId in sortedNodeIds)
                {
                    if (!nodeToHyperedges.TryGetValue(nodeId, out var list))
                        nodeToHyperedges[nodeId] = list = [];
                    list.Add(i);
                }
            }
            offsetHyperedges[rows.Count] = hyperedgeNodeIdsList.Count;

            // Build node → hyperedge CSR
            uint[] sortedNodes = [.. nodeToHyperedges.Keys.Order()];
            var mapper = new Dictionary<uint, int>(sortedNodes.Length);
            var nodeIdHyperedgesList = new List<int>();
            var offsetNodeIds = new int[sortedNodes.Length + 1];

            for (int i = 0; i < sortedNodes.Length; i++)
            {
                mapper[sortedNodes[i]] = i;
                offsetNodeIds[i] = nodeIdHyperedgesList.Count;
                nodeIdHyperedgesList.AddRange(nodeToHyperedges[sortedNodes[i]]);
            }
            offsetNodeIds[sortedNodes.Length] = nodeIdHyperedgesList.Count;

            return new LayerTwoModeStatic(name, hyperedgeNames, offsetHyperedges,
                hyperedgeNodeIdsList.ToArray(), mapper, offsetNodeIds, nodeIdHyperedgesList.ToArray());

        }

        /// <summary>
        /// Wraps already-built CSR arrays into a LayerTwoModeStatic. Used by FileSerializerBin's
        /// two-pass binary loader, which builds these arrays directly from file bytes across two
        /// passes (count, then fill) without ever holding a full per-layer row list or the
        /// Dictionary&lt;uint, List&lt;int&gt;&gt; node-to-hyperedge adjacency structure that
        /// <see cref="FromHyperedgeRows"/> builds as an intermediate step. The caller must have
        /// already sorted+deduplicated each hyperedge's own node-id slice (ascending) - the same
        /// invariant <see cref="FromHyperedgeRows"/> establishes via <see cref="Misc.DeduplicateUintList"/> -
        /// since GetEdgeValue/CheckEdgeExists rely on it via binary search.
        /// </summary>
        internal static LayerTwoModeStatic FromPrebuiltCsr(string name, string[] hyperedgeNames, int[] offsetsHyperedges, uint[] hyperedgeNodeIdsFlat, Dictionary<uint, int> mapper, int[] offsetsNodeIds, int[] nodeIdHyperedgesFlat)
            => new(name, hyperedgeNames, offsetsHyperedges, hyperedgeNodeIdsFlat, mapper, offsetsNodeIds, nodeIdHyperedgesFlat);

        public static LayerTwoModeStatic FromDynamic(LayerTwoMode source)
        {
            var hyperedgeNames = source.AllHyperEdges.Keys.ToArray();
            var hyperedgeNameToIndex = hyperedgeNames.Select((name, i) => (name, i)).ToDictionary(x => x.name, x => x.i);

            var hyperedgeNodeIdsList = new List<uint>();
            var offsetHyperedges = new int[hyperedgeNames.Length + 1];
            for (int i = 0; i < hyperedgeNames.Length; i++)
            {
                offsetHyperedges[i] = hyperedgeNodeIdsList.Count;
                var nodeIds = source.AllHyperEdges[hyperedgeNames[i]].NodeIds.OrderBy(x => x).ToArray();
                hyperedgeNodeIdsList.AddRange(nodeIds);
            }
            offsetHyperedges[hyperedgeNames.Length] = hyperedgeNodeIdsList.Count;

            var sortedNodeIds = source.HyperEdgeCollections.Keys.OrderBy(x => x).ToArray();
            var mapper = new Dictionary<uint, int>(sortedNodeIds.Length);
            var nodeIdHyperedgesList = new List<int>();
            var offsetNodeIds = new int[sortedNodeIds.Length + 1];

            for (int i = 0; i < sortedNodeIds.Length; i++)
            {
                uint nodeId = sortedNodeIds[i];
                mapper[nodeId] = i;
                offsetNodeIds[i] = nodeIdHyperedgesList.Count;
                foreach (var hyperedge in source.HyperEdgeCollections[nodeId].HyperEdges)
                    nodeIdHyperedgesList.Add(hyperedgeNameToIndex[hyperedge.Name]);
            }
            offsetNodeIds[sortedNodeIds.Length] = nodeIdHyperedgesList.Count;
            return new LayerTwoModeStatic(source.Name, hyperedgeNames, offsetHyperedges, hyperedgeNodeIdsList.ToArray(), mapper, offsetNodeIds, nodeIdHyperedgesList.ToArray());

        }





        /// <summary>
        /// Gets the edge value between node1Id and node2Id if this exists.
        /// As this is a 2-mode layer, this returns the number of shared Hyperedge objects that these two
        /// node ids have, as such reflecting the value that would emerge when a 2-mode network is projected
        /// to a 1-mode counterpart.
        /// </summary>
        /// <param name="node1Id">The first node id.</param>
        /// <param name="node2Id">The second node id.</param>
        /// <returns>The value of the projected edge, i.e. the number of shared affiliations they have.</returns>
        public float GetEdgeValue(uint node1Id, uint node2Id)
        {
            // First, check if this node is mapped on this layer: if not, it has no hyperedges here. Otherwise: get the index of this node
            if (!_nodeIdToIndexMapper.TryGetValue(node1Id, out int node1Index))
                return 0f;
            // Use the node index to get the start and end indices in the _nodeIdHyperedges (which stores the hyperedge indexes for each node)
            int start = _offsetsNodeIds[node1Index], end = _offsetsNodeIds[node1Index + 1];
            // Counter for the number of shared hyperedges
            int sharedHyperedges = 0;

            // Iterate through these hyperedge indices
            for (int k = start; k < end; k++)
            {
                // Get the index of each hyperedge
                int h = _nodeIdHyperedgesFlat[k];
                // Get the start and end indices in the _hyperedgeNodeIds (which stores the node Ids for each hyperedge)
                int hStart = _offsetsHyperedges[h];
                int hEnd = _offsetsHyperedges[h + 1];
                // Search through these parts of the _hyperedgeNodeIds to see if node2Id is there somewhere. If so, return true
                if (Array.BinarySearch(_hyperedgeNodeIdsFlat, hStart, hEnd - hStart, node2Id) >= 0)
                    sharedHyperedges++;
            }
            // Nope, iterated through all the hyperedges that node1Id belongs to, iterating through the node Ids for these hyperedges,
            // but couldn't find node2Id there anywhere
            return sharedHyperedges;
        }

        /// <summary>
        /// Checks if an edge exists between node1Id and node2Id.
        /// As this is a 2-mode layer, this checks if there is at least one Hyperedge where both exist.
        /// Goes through the set of Hyperedge objects of node1Id and checks if node2Id is in any of these.
        /// </summary>
        /// <param name="node1Id">The first node id.</param>
        /// <param name="node2Id">The second node id.</param>
        /// <returns>Returns true if the two nodes share at least one affiliation (hyperedge).</returns>
        public bool CheckEdgeExists(uint node1Id, uint node2Id)
        {
            // First, check if this node is mapped on this layer: if not, it has no hyperedges here. Otherwise: get the index of this node
            if (!_nodeIdToIndexMapper.TryGetValue(node1Id, out int node1Index))
                return false;
            // Use the node index to get the start and end indices in the _nodeIdHyperedges (which stores the hyperedge indexes for each node)
            int start = _offsetsNodeIds[node1Index], end = _offsetsNodeIds[node1Index + 1];
            // Iterate through these hyperedge indices
            for (int k = start; k < end; k++)
            {
                // Get the index of each hyperedge
                int h = _nodeIdHyperedgesFlat[k];
                // Get the start and end indices in the _hyperedgeNodeIds (which stores the node Ids for each hyperedge)
                int hStart = _offsetsHyperedges[h];
                int hEnd = _offsetsHyperedges[h + 1];
                // Search through these parts of the _hyperedgeNodeIds to see if node2Id is there somewhere. If so, return true
                if (Array.BinarySearch(_hyperedgeNodeIdsFlat, hStart, hEnd - hStart, node2Id) >= 0)
                    return true;
            }
            // Nope, iterated through all the hyperedges that node1Id belongs to, iterating through the node Ids for these hyperedges,
            // but couldn't find node2Id there anywhere
            return false;
        }

        /// <summary>
        /// Determines whether a hyperedge with the specified name exists in the collection.
        /// </summary>
        /// <param name="hyperName">The name of the hyperedge.</param>
        /// <returns>true if a hyperedge with the specified name exists; otherwise, false.</returns>
        public bool ContainsHyperedge(string hyperName) => _hyperedgeNames.Contains(hyperName);

        /// <summary>
        /// Returns an array of node ids in the edgeset, i.e. the set of alters.
        /// As this is 2-mode data, this is the set of all unique node ids of the Hyperedge objects of a particular
        /// node id, minus the actual ego node id.
        /// </summary>
        /// <param name="edgeTraversal">As this is a 2-mode network, this is moot here.</param>
        /// <returns>An array of node ids.</returns>
        public uint[] GetNodeAlters(uint nodeId, EdgeTraversal edgeTraversal = EdgeTraversal.Both)
        {
            // First, check if this node is mapped on this layer: if not, it has no hyperedges here. Otherwise: get the index of this node
            if (!_nodeIdToIndexMapper.TryGetValue(nodeId, out int nodeIndex))
                return [];
            // Use the node index to get the start and end indices in the _nodeIdHyperedges (which stores the hyperedge indexes for each node)
            int start = _offsetsNodeIds[nodeIndex], end = _offsetsNodeIds[nodeIndex + 1];
            // Prepare Hashset for storing alters. HashSets are nice here as they keep only unique values.
            var alters = new HashSet<uint>();

            for (int k = start; k < end; k++)
            {
                int h = _nodeIdHyperedgesFlat[k];
                int hStart = _offsetsHyperedges[h];
                int hEnd = _offsetsHyperedges[h + 1];
                for (int j = hStart; j < hEnd; j++)
                {
                    uint alterId = _hyperedgeNodeIdsFlat[j];
                    if (alterId != nodeId)
                        alters.Add(alterId);
                }
            }
            return alters.ToArray();
        }

        /// <summary>
        /// Returns alter node ids together with their associated edge weights for use in weighted random selection.
        /// As this is 2-mode data, the weights are the number of affiliations ego node shares with the alter
        /// </summary>
        /// <param name="nodeId">The ego node id.</param>
        /// <param name="edgeTraversal">Edge traversal direction. Ignored for 2-mode layers.</param>
        /// <returns>A tuple of parallel alter-id and weight memory regions. Weights reflect number of shared hyperedges.</returns>
        public (ReadOnlyMemory<uint> alters, ReadOnlyMemory<float> weights) GetNodeAltersWithWeights(uint nodeId, EdgeTraversal edgeTraversal)
        {
            if (!_nodeIdToIndexMapper.TryGetValue(nodeId, out int nodeIndex))
                return (ReadOnlyMemory<uint>.Empty, ReadOnlyMemory<float>.Empty);

            int start = _offsetsNodeIds[nodeIndex], end = _offsetsNodeIds[nodeIndex + 1];
            Dictionary<uint, float> coMemberWeights = [];
            for (int k = start; k < end; k++)
            {
                int h = _nodeIdHyperedgesFlat[k];
                int hStart = _offsetsHyperedges[h], hEnd = _offsetsHyperedges[h + 1];
                for (int j = hStart; j < hEnd; j++)
                {
                    uint alterId = _hyperedgeNodeIdsFlat[j];
                    if (alterId != nodeId)
                        coMemberWeights[alterId] = coMemberWeights.GetValueOrDefault(alterId) + 1f;
                }
            }
            uint[] a = new uint[coMemberWeights.Count];
            float[] w = new float[coMemberWeights.Count];
            int idx = 0;
            foreach (var (alterId, weight) in coMemberWeights) { a[idx] = alterId; w[idx++] = weight; }
            return (a, w);
        }

        /// <summary>
        /// Single-hyperedge: O(1) rejection sampling directly into the flat CSR array, zero allocation.
        /// Multi-hyperedge: two-step proportional pick weighted by (size-1), O(k).
        /// </summary>
        public uint? PickRandomAlterO1(uint nodeId)
        {
            if (!_nodeIdToIndexMapper.TryGetValue(nodeId, out int nodeIndex)) return null;
            int nStart = _offsetsNodeIds[nodeIndex];
            int nEnd = _offsetsNodeIds[nodeIndex + 1];
            if (nStart == nEnd) return null;

            if (nEnd - nStart == 1)
            {
                // Single hyperedge: rejection-sample directly from flat array
                int h = _nodeIdHyperedgesFlat[nStart];
                int hStart = _offsetsHyperedges[h];
                int hSize = _offsetsHyperedges[h + 1] - hStart;
                if (hSize <= 1) return null;
                uint pick;
                do { pick = _hyperedgeNodeIdsFlat[hStart + Misc.Random.Next(hSize)]; } while (pick == nodeId);
                return pick;
            }
            else
            {
                // Multiple hyperedges: draw a co-member in proportion to shared hyperedges (hyperedge by size-1,
                // then a random other member), accept it with probability 1 / (shared hyperedges), else redraw:
                // uniform over distinct co-members
                int total = 0;
                for (int k = nStart; k < nEnd; k++)
                {
                    int h = _nodeIdHyperedgesFlat[k];
                    total += _offsetsHyperedges[h + 1] - _offsetsHyperedges[h] - 1;
                }
                if (total == 0) return null;
                // Each attempt costs about one pass over nodeId's hyperedges; once the attempts together have cost
                // as much as listing all co-members (total), pick from the de-duplicated list instead. Still exactly
                // uniform: whether that happens depends only on the number of rejections, not on what was drawn.
                long budget = total;
                int attemptCost = nEnd - nStart + 1;
                while (true)
                {
                    if ((budget -= attemptCost) < 0)
                    {
                        uint[] alters = GetNodeAlters(nodeId, EdgeTraversal.Both);
                        return alters.Length == 0 ? null : alters[Misc.Random.Next(alters.Length)];
                    }
                    int r = Misc.Random.Next(total);
                    int offset = 0;
                    uint pick = nodeId;
                    for (int k = nStart; k < nEnd; k++)
                    {
                        int h = _nodeIdHyperedgesFlat[k];
                        int hStart = _offsetsHyperedges[h];
                        int hCount = _offsetsHyperedges[h + 1] - hStart - 1;
                        if (r < offset + hCount)
                        {
                            int hSize = hCount + 1;
                            do { pick = _hyperedgeNodeIdsFlat[hStart + Misc.Random.Next(hSize)]; } while (pick == nodeId);
                            break;
                        }
                        offset += hCount;
                    }
                    // Shared hyperedges: members of each hyperedge are sorted, so a binary search per hyperedge
                    int shared = 0;
                    for (int k = nStart; k < nEnd; k++)
                    {
                        int h = _nodeIdHyperedgesFlat[k];
                        int hStart = _offsetsHyperedges[h];
                        if (Array.BinarySearch(_hyperedgeNodeIdsFlat, hStart, _offsetsHyperedges[h + 1] - hStart, pick) >= 0)
                            shared++;
                    }
                    if (shared <= 1 || Misc.Random.Next(shared) == 0)
                        return pick;
                }
            }
        }

        /// <summary>
        /// Streams projected alters into a running reservoir sample.
        /// Single-hyperedge: iterates flat array directly, no dedup.
        /// Multi-hyperedge: deduplicates via thread-local HashSet.
        /// Zero allocation per call.
        /// </summary>
        public void AppendProjectedAltersReservoir(uint nodeId, ref uint? selected, ref int totalCount)
        {
            if (!_nodeIdToIndexMapper.TryGetValue(nodeId, out int nodeIndex)) return;
            int nStart = _offsetsNodeIds[nodeIndex];
            int nEnd = _offsetsNodeIds[nodeIndex + 1];
            if (nStart == nEnd) return;

            if (nEnd - nStart == 1)
            {
                // Single hyperedge: iterate flat array directly
                int h = _nodeIdHyperedgesFlat[nStart];
                int hStart = _offsetsHyperedges[h];
                int hEnd = _offsetsHyperedges[h + 1];
                for (int j = hStart; j < hEnd; j++)
                {
                    uint m = _hyperedgeNodeIdsFlat[j];
                    if (m == nodeId) continue;
                    totalCount++;
                    if (Misc.Random.Next(totalCount) == 0) selected = m;
                }
            }
            else
            {
                // Multiple hyperedges: deduplicate via thread-local buffer
                _alterDedupeBuffer ??= new HashSet<uint>(256);
                _alterDedupeBuffer.Clear();
                for (int k = nStart; k < nEnd; k++)
                {
                    int h = _nodeIdHyperedgesFlat[k];
                    int hStart = _offsetsHyperedges[h];
                    int hEnd = _offsetsHyperedges[h + 1];
                    for (int j = hStart; j < hEnd; j++)
                    {
                        uint m = _hyperedgeNodeIdsFlat[j];
                        if (m != nodeId && _alterDedupeBuffer.Add(m))
                        {
                            totalCount++;
                            if (Misc.Random.Next(totalCount) == 0) selected = m;
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Clears the layer, i.e. clears all Edgeset objects and removes these.
        /// </summary>
        public void ClearLayer()
        {
            _hyperedgeNames = [];
            _offsetsHyperedges = [0];
            _hyperedgeNodeIdsFlat = [];
            _nodeIdToIndexMapper.Clear();
            _offsetsNodeIds = [0];
            _nodeIdHyperedgesFlat = [];
        }

        /// <summary>
        /// Removes all Hyperedge references for a nodeId. Also goes through all existing Hyperedge objects
        /// and removes the references to this node ids. Used when a node is deleted and all edges must be
        /// remove.
        /// </summary>
        /// <param name="nodeId">The node id that is to be removed from Hyperedge references.</param>
        public void RemoveNodeEdges(uint nodeId)
        {
            var newOffsetHyperedges = new int[_hyperedgeNames.Length + 1];
            var newHyperedgeNodeIds = new List<uint>(_hyperedgeNodeIdsFlat.Length);

            for (int h = 0; h < _hyperedgeNames.Length; h++)
            {
                newOffsetHyperedges[h] = newHyperedgeNodeIds.Count;
                for (int j = _offsetsHyperedges[h]; j < _offsetsHyperedges[h + 1]; j++)
                    if (_hyperedgeNodeIdsFlat[j] != nodeId)
                        newHyperedgeNodeIds.Add(_hyperedgeNodeIdsFlat[j]);

            }
            newOffsetHyperedges[_hyperedgeNames.Length] = newHyperedgeNodeIds.Count;

            var newMapper = new Dictionary<uint, int>(_nodeIdToIndexMapper.Count);
            var newOffsetNodeIds = new List<int> { 0 };
            var newNodeIdHyperedges = new List<int>(_nodeIdHyperedgesFlat.Length);

            foreach (uint egoId in _nodeIdToIndexMapper.Keys.OrderBy(id => _nodeIdToIndexMapper[id]))
            {
                if (egoId == nodeId)
                    continue;
                int i = _nodeIdToIndexMapper[egoId];
                newMapper[egoId] = newMapper.Count;
                for (int k = _offsetsNodeIds[i]; k < _offsetsNodeIds[i + 1]; k++)
                    newNodeIdHyperedges.Add(_nodeIdHyperedgesFlat[k]);
                newOffsetNodeIds.Add(newNodeIdHyperedges.Count);
            }

            _offsetsHyperedges = newOffsetHyperedges;
            _hyperedgeNodeIdsFlat = newHyperedgeNodeIds.ToArray();
            _nodeIdToIndexMapper = newMapper;
            _offsetsNodeIds = newOffsetNodeIds.ToArray();
            _nodeIdHyperedgesFlat = newNodeIdHyperedges.ToArray();
        }

        /// <summary>
        /// Create a new filtered version of this layer that only includes affiliations with the nodes
        /// in the provided Nodeset. Hyperedges left with no members are dropped (and the remaining ones
        /// renumbered) unless <paramref name="keepEmptyHyperedges"/> is true; hyperedges with one or more
        /// remaining members are always kept.
        /// </summary>
        /// <returns>A copy of the current <see cref="ILayer"/> object.</returns>
        public ILayer CreateFilteredCopy(Nodeset nodeset, bool keepEmptyHyperedges = false)
        {
            int nbrHyperedges = _hyperedgeNames.Length;
            var newIndex = new int[nbrHyperedges]; // old hyperedge index -> new index, -1 if dropped
            var newNames = new List<string>(nbrHyperedges);
            var newOffsetHyperedgesList = new List<int>(nbrHyperedges + 1);
            var newHyperedgeNodeIds = new List<uint>(_hyperedgeNodeIdsFlat.Length);

            for (int h = 0; h < nbrHyperedges; h++)
            {
                int start = newHyperedgeNodeIds.Count;
                for (int j = _offsetsHyperedges[h]; j < _offsetsHyperedges[h + 1]; j++)
                    if (nodeset.Contains(_hyperedgeNodeIdsFlat[j]))
                        newHyperedgeNodeIds.Add(_hyperedgeNodeIdsFlat[j]);
                if (newHyperedgeNodeIds.Count == start && !keepEmptyHyperedges)
                {
                    newIndex[h] = -1;
                    continue;
                }
                newIndex[h] = newNames.Count;
                newNames.Add(_hyperedgeNames[h]);
                newOffsetHyperedgesList.Add(start);
            }
            newOffsetHyperedgesList.Add(newHyperedgeNodeIds.Count);
            int[] newOffsetHyperedges = newOffsetHyperedgesList.ToArray();

            var newMapper = new Dictionary<uint, int>(_nodeIdToIndexMapper.Count);
            var newOffsetNodeIds = new List<int> { 0 };
            var newNodeIdHyperedges = new List<int>(_nodeIdHyperedgesFlat.Length);

            foreach (uint egoId in _nodeIdToIndexMapper.Keys.OrderBy(id => _nodeIdToIndexMapper[id]))
            {
                if (!nodeset.Contains(egoId))
                    continue;
                int i = _nodeIdToIndexMapper[egoId];
                newMapper[egoId] = newMapper.Count;
                for (int k = _offsetsNodeIds[i]; k < _offsetsNodeIds[i + 1]; k++)
                {
                    // A node in the nodeset belongs only to hyperedges it keeps non-empty, so this is
                    // never -1; checked anyway
                    int nh = newIndex[_nodeIdHyperedgesFlat[k]];
                    if (nh >= 0)
                        newNodeIdHyperedges.Add(nh);
                }
                newOffsetNodeIds.Add(newNodeIdHyperedges.Count);
            }

            return new LayerTwoModeStatic(Name + "_filtered", newNames.ToArray(), newOffsetHyperedges, newHyperedgeNodeIds.ToArray(), newMapper, newOffsetNodeIds.ToArray(), newNodeIdHyperedges.ToArray());
        }

        /// <summary>
        /// Returns a list of strings with the first n node-to-hyperedge affiliations Layer.
        /// Used by the preview() CLI command.
        /// </summary>
        /// <param name="n">Number of edges to return (defaults to 10)</param>
        /// <returns>A list of strings</returns>
        public List<string> GetNFirstEdges(int n = 10)
        {
            List<string> lines = new(n);
            foreach (var kvp in _nodeIdToIndexMapper)
            {
                if (lines.Count >= n)
                    break;
                uint nodeId = kvp.Key;
                int nodeIndex = kvp.Value;
                int start = _offsetsNodeIds[nodeIndex], end = _offsetsNodeIds[nodeIndex + 1];
                for (int j = start; j < end && lines.Count < n; j++)
                {
                    int hIndex = _nodeIdHyperedgesFlat[j];
                    lines.Add($"{nodeId} <-> {_hyperedgeNames[hIndex]}");
                }
            }
            return lines;
        }

        public string[] GetAllHyperedgeNames(int offset, int limit) => _hyperedgeNames.Skip(offset).Take(limit).ToArray();

        /// <summary>
        /// Returns the node ids affiliated to the specified hyperedge, sorted by ascending node id.
        /// Returns an empty array if no hyperedge with that name exist, or if the hyperedge has no node ids
        /// affiliated to it.
        /// </summary>
        public uint[] GetHyperedgeNodeIds(string hyperName)
        {
            int h = Array.IndexOf(_hyperedgeNames, hyperName);
            if (h < 0)
                return [];
            int start = _offsetsHyperedges[h], end = _offsetsHyperedges[h + 1];
            uint[] result = new uint[end - start];
            Array.Copy(_hyperedgeNodeIdsFlat, start, result, 0, end - start);
            return result;
        }

        public string[] GetNodeHyperedgeNames(uint nodeId)
        {
            if (!_nodeIdToIndexMapper.TryGetValue(nodeId, out int nodeIndex))
                return [];
            int start = _offsetsNodeIds[nodeIndex], end = _offsetsNodeIds[nodeIndex + 1];
            string[] result = new string[end - start];
            for (int j = 0; j < end - start; j++)
                result[j] = _hyperedgeNames[_nodeIdHyperedgesFlat[start + j]];
            return result;
        }

        public IEnumerable<(string hypername, ReadOnlyMemory<uint> nodeIds)> GetNodeHyperedgesWithMembers(uint nodeId)
        {
            if (!_nodeIdToIndexMapper.TryGetValue(nodeId, out int nodeIndex))
                yield break;
            for (int i = _offsetsNodeIds[nodeIndex]; i < _offsetsNodeIds[nodeIndex + 1]; i++)
            {
                int h = _nodeIdHyperedgesFlat[i];
                // No copying: a slice of the flat array of hyperedge members
                yield return (_hyperedgeNames[h], new ReadOnlyMemory<uint>(_hyperedgeNodeIdsFlat, _offsetsHyperedges[h], _offsetsHyperedges[h + 1] - _offsetsHyperedges[h]));
            }
        }

        public IEnumerable<(string hypername, uint[] nodeIds)> GetAllHyperedgeData()
        {
            for (int h = 0; h < _hyperedgeNames.Length; h++)
            {
                int start = _offsetsHyperedges[h], end = _offsetsHyperedges[h + 1];
                uint[] nodeIds = new uint[end - start];
                Array.Copy(_hyperedgeNodeIdsFlat, start, nodeIds, 0, end - start);
                yield return (_hyperedgeNames[h], nodeIds);
            }
        }

        public long GetEstimatedBytes()
        {
            int H = _hyperedgeNames.Length;
            int N = _nodeIdToIndexMapper.Count;
            int Mh = _hyperedgeNodeIdsFlat.Length;
            int Mn = _nodeIdHyperedgesFlat.Length;
            // Estimate average length of hyperedge names based on sampling up to 20
            int nameSampleSize = Math.Min(H, 20);
            double averageHyperedgeNameLength = nameSampleSize > 0 ? _hyperedgeNames.Take(nameSampleSize).Average(s => (double)s.Length) : 10.0;
            long bytesPerName = 20 + (long)Math.Round(averageHyperedgeNameLength) * 2;
            // string[] _hyperedgeNames: 8 bytes per ref + string objects (so pointing to the strings)
            long bytes = (long)H * (8 + bytesPerName);
            // dict<uint,int> _nodeIdToINdexMapper
            bytes += (long)(N * 16 + (N / 0.72 + 1) * 4);
            // int[] _offsetHyperedges
            bytes += (long)(H + 1) * 4;
            // uint[] _hyperedgeNodeIdsFlat:
            bytes += (long)Mh * 4;
            // int[] _offsetNodeIds
            bytes += (long)(N + 1) * 4;
            // int[] _nodeIdHyperedgesFlat
            bytes += (long)Mn * 4;
            return bytes;
        }
        #endregion

        #region Methods (internal)
        // CSR accessors for hyperedge-aware BFS in Analyses.ShortestPath.
        // Allows direct iteration of the flat arrays without allocating intermediate arrays.

        internal bool TryGetNodeHyperedgeRange(uint nodeId, out int start, out int end)
        {
            if (_nodeIdToIndexMapper.TryGetValue(nodeId, out int nodeIndex))
            {
                start = _offsetsNodeIds[nodeIndex];
                end = _offsetsNodeIds[nodeIndex + 1];
                return start < end;
            }
            start = end = 0;
            return false;
        }

        internal int GetNodeHyperedgeIndex(int flatIdx) => _nodeIdHyperedgesFlat[flatIdx];

        internal void GetHyperedgeRange(int h, out int start, out int end)
        {
            start = _offsetsHyperedges[h];
            end = _offsetsHyperedges[h + 1];
        }

        internal uint GetHyperedgeNodeAt(int flatIdx) => _hyperedgeNodeIdsFlat[flatIdx];
        #endregion

    }
}