# Changes

## 1.3.1

### New features

- **`communitydetection()` gained `maxsweeps`** (default 0 = no limit), for
  `louvain`, `plm`, `leiden` and `lpam`, on 1-mode and 2-mode layers: caps the
  number of local-moving sweeps per level. By default local moving repeats
  until a full sweep moves no node; on weakly structured networks most of the
  time can go into long tails of sweeps that each move only a few nodes. With
  the default, results are unchanged (verified byte-for-byte against the
  previous build). Measured with `maxsweeps=32` on 100,000-node test networks:
  scale-free `louvain` 11.3 s → 1.7 s, `leiden` 11.6 s → 2.2 s, `lpam`
  10.7 s → 1.5 s; random `louvain`/`leiden`/`lpam` about 3.5× faster; a
  small-world network with clear communities and a random 2-mode network
  hardly changed (local moving converged within 32 sweeps). Modularity moved
  by a few percent either way for `louvain`/`leiden` (within run-to-run
  variation), but `lpam`, having a single level, lost up to 7% on the
  scale-free network. For `plm`, `maxsweeps` replaces its own default cap of 32.

- **New community detection type `plm`** (`communitydetection(..., type=plm)`):
  the parallel Louvain method of Staudt & Meyerhenke (2016), as in NetworKit.
  Same multi-level local moving and aggregation as `louvain`, but each
  local-moving sweep processes nodes in parallel across up to `maxthreads`
  threads, sharing one community assignment without locking around each move
  (per-community totals are updated atomically; sweeps per level are capped at
  32). Works on 1-mode layers and on a single 2-mode layer, with the same
  `resolution`; `numrestarts` runs one after another. Modularity is typically
  close to `louvain`'s, but results can differ between runs even with the same
  `randomseed()` unless `maxthreads` is 1. `louvain` itself is unchanged.
  Measured on 4 cores: a 300,000-node random 1-mode network (≈5M edges)
  `louvain` 92 s, `plm` 6 s, modularity 0.2429 vs 0.2428; a 382,000-node random
  2-mode network `louvain` 23.5 s, `plm` 13.0 s.

- **New `setattrstorage()` command**: `setattrstorage(structure,
  storage = ['sparse','dense','auto'], *attrname)` converts node attributes
  between sparse and dense storage in place — same names, types and values.
  - **With `attrname`**, only that attribute changes. `'auto'` picks the
    storage estimated to use less memory for it: dense costs 4 bytes plus
    1 bit for every node, sparse about 5 bytes per stored value (more where
    it is a node's only value). In practice dense wins once more than about
    80% of nodes have a value. The estimate depends only on which nodes have
    values, not on the other attributes' current storage, so converting
    attributes one at a time gives the same result in any order. The message
    includes both estimates.
  - **Without `attrname`**, all attributes change: `'sparse'`/`'dense'` set
    every attribute to that storage, and `'auto'` picks the combination
    estimated to use the least memory for the nodeset as a whole. It
    compares the exact total of "the j most populated attributes dense, the
    rest sparse" for every j, so it also accounts for costs that only exist
    while some attribute is sparse (e.g. the 8-byte-per-node array of
    references to sparse values, released once no sparse value is left).
    The message reports the estimate before and after and which attributes
    ended up dense and sparse.
  - If an attribute already has the chosen storage, it is left unchanged.

- **`setting()` gained `executiontime`** (boolean, default `false`): when enabled,
  each dispatched command's wall-clock execution time (in milliseconds) and name
  are measured and stored internally. **New `lastexecutiontime()` command**
  retrieves the most recently measured value — both as a human-readable message
  (`Last execution time: 12.34 ms (betweennesscentrality).`) and as a
  structured payload (`ExecutionTimeMs`, `Command`), machine-readable like any
  other command's metrics. If the setting is off, or nothing has been measured
  yet, it says so instead, with no payload — turning the setting off clears
  any previously measured value immediately, so `lastexecutiontime()` never
  keeps answering from before the setting was disabled. No threadleR wrapper
  is needed — call it via the existing `th_cmd("lastexecutiontime")` escape
  hatch.
- **New `memoryinfo()` command**: reports `ManagedMemoryBytes` (live managed
  heap, `GC.GetTotalMemory`), `GCHeapSizeBytes` (total committed managed
  heap, `GC.GetGCMemoryInfo().HeapSizeBytes`), and `WorkingSetBytes` (the
  process's OS-reported resident memory) — useful when benchmarking memory
  externally (e.g. inspecting the Threadle process from Python), since
  resident memory can sit well above what's actually live until the .NET
  GC returns freed pages to the OS, which it doesn't do reliably on an
  ordinary collection. Passive by default (same as `systeminfo()`); an
  optional `forcegc=true` first runs a blocking, compacting Gen2 collection
  — the specific combination that reliably decommits freed segments — for
  an accurate snapshot. Not cheap: a full compacting collection can pause
  the process noticeably on a large heap, so `forcegc=true` is meant to be
  used deliberately, not in a tight loop. No threadleR wrapper needed —
  call via `th_cmd("memoryinfo")`.

### New capability on existing commands

- **`pagerank()` gained `projection` and `lowmemory`** (for 1.4.0). On 2-mode
  layers PageRank ran on the binary projection through a table of every
  node's distinct co-affiliates, whose memory grows with the number of
  projected ties rather than with the layer (Washtenaw: ~1.8 GB peak for a
  45 MB layer; Michigan: an estimated 57 GB and 14.2 billion entries, more
  than one .NET array can hold).
  - `projection` sets how 2-mode layers contribute: `'binary'` (default; each
    distinct co-affiliate is one tie, today's behaviour), `'count'` (a tie
    weighted by the number of shared hyperedges) or `'newman'` (weighted by
    the sum over shared hyperedges of 1/(k − 1), k being the hyperedge's
    size; Newman 2001). A 1-mode tie still has weight 1 (edge values are
    ignored). With several layers, `'binary'` uses the union of distinct
    alters; under `'count'` and `'newman'` weights and out-strengths add
    across layers. A hyperedge's size k counts its distinct members in the
    network's node set.
  - `'count'` and `'newman'` never build a table: per iteration each
    hyperedge sums its members' shares once and each member takes that sum
    minus its own share, so time and memory are linear in the memberships.
  - `lowmemory` sets how `'binary'` is computed: `'false'` builds the table
    (today's code); `'true'` finds every node's distinct co-affiliates again
    in every iteration (memory proportional to the node count per thread,
    O(Σ k²) time per iteration); `'auto'` (default) counts the exact table
    size first and builds the table if it fits in half of the memory still
    available and in one array, otherwise works without it. Results are
    identical either way (bit for bit). `lowmemory='false'` on a table too
    large for one array fails with a message instead of overflowing.
  - The response says which way was used, e.g. "PageRank: binary
    projection, neighbour table (218.5 MB)" or "binary projection,
    low-memory (table would need 57.0 GB, over the budget of 30.0 GB)".
  - The defaults reproduce the previous scores exactly (compared bit for
    bit against the previous build, packed and unpacked).
  - 343,000 nodes in 127,000 households, workplaces and schools (3 packed
    2-mode layers), 4 threads: binary with table 1.9 s and 239 MB above the
    graph; binary low-memory 5.4 s and 65 MB; `'count'` 0.9 s and 80 MB;
    `'newman'` 0.8 s and 82 MB.
  - New test `PageRankProjectionTests.cs`: `'count'` and `'newman'` against
    an independent weighted PageRank and against PageRank on
    `projecttwomode()`'s count/newman layer; `'binary'` with and without the
    table bit for bit, and `'auto'` switching when the budget is forced low;
    1-mode/2-mode mixes, directed layers, dangling nodes, singleton
    hyperedges, packed and unpacked, compact and scattered ids, nodes removed
    after the layers were built, one vs four threads.

- **`defineattr()` gained an optional `storage` argument** (`'sparse'` (default)
  or `'dense'`). Sparse attributes keep values per node, only for nodes that
  have them set — suited to register-style attributes that only a subset of
  nodes have. Dense attributes keep values in one flat column with an entry per
  node plus a presence bitmap — suited to attributes (almost) every node has.
  Both behave identically otherwise: a dense attribute can still be unset for
  a node, so `getattr()`, `removeattr()`, `filter()` with `isnull`/`notnull`,
  `convertattr()` etc. work exactly as before. The storage mode is shown by
  `info()`. Attributes created by analyses (degree, centralities, components,
  etc.) and by `generateattr()` are now dense; an already existing attribute
  keeps its storage mode. Imported attributes (`importnodeattributes()`,
  GraphML/Pajek import) are sparse; `setattrstorage()` can convert them. `duplicate(type=attribute)` and `convertattr()` copy the storage mode
  of the source attribute, and merging nodesets yields a dense attribute if it
  is dense in either source.

> No new commands. Every change below loosens an existing restriction — existing
> 1-mode calls to any of these commands are unaffected.

- **`diameter()`/`eccentricity()`** now accept a 2-mode layer directly, pseudo-projected
  (traversed node-hyperedge-node, without materializing a 1-mode projection).
  `components()` and `shortestpathsattributes()` turn out to already have had no gate
  rejecting a 2-mode layer either — though their own traversal needed a Performance fix
  (below) to actually get the same pseudo-projected cost as these two.
- **`assortativity()`/`degreeassortativity()`** now accept a 2-mode layer, with a new
  `projection = ['binary'(default),'count']` parameter controlling how a pair of
  co-affiliates (members sharing a hyperedge) is counted: `binary` counts a pair once
  regardless of how many hyperedges it shares; `count` counts it once per shared
  hyperedge (matching `getedge()`'s count-weighted projection). Degree itself is always
  the existing binary projected degree (distinct co-affiliate count) regardless of
  `projection`.
- **`communitydetection()`** (`type = 'louvain'/'leiden'/'lp'/'lpam'`) now accepts a
  single 2-mode layer on its own (not combined with other layers), genuinely
  pseudo-projected — no pairwise structure, not even an ephemeral in-memory one, is
  ever materialized. Tie strength is always count-weighted (matching
  `eigenvectorcentrality()`'s convention) — no `projection=` parameter here: local
  moving itself already costs O(sum of hyperedge sizes squared) *per sweep*, not
  O(sum of hyperedge sizes) — it calls the same non-memoized per-node lookup
  `degree()`/`pagerank()` use, repeated every sweep until convergence — so a 2-mode
  layer's level-0 pass does not get the same clean linear-time advantage
  `diameter()`/`components()` get, though it still avoids materializing anything, so
  the memory advantage holds. A binary option would cost about the same at local
  moving; it would add a further, smaller, one-time O(sum of hyperedge sizes squared)
  pass at aggregation specifically, to recover cross-hyperedge pair identity the
  per-hyperedge community histogram otherwise discards — not the reason binary isn't
  offered on its own, since local moving's own recurring cost is paid either way.
  `type = 'gn'` (Girvan-Newman) has no 2-mode
  support: edge betweenness has no hyperedge analogue. For `type = 'leiden'` on a
  2-mode layer, only the very first (hyperedge-direct) level skips the usual
  connectivity-guaranteeing refinement step, so that guarantee is **not** established
  for a community formed entirely within that first pass — refinement runs normally
  from the first aggregation onward.
- **`constraint()`/`effectivesize()`** now accept a single 2-mode layer on its own, with
  a new `samplesize` parameter that becomes **required** (`samplesize > 0`) for a
  2-mode layer: only that many randomly sampled nodes get an exact (not approximated)
  value, since a 2-mode ego network's cost grows with the square of its (potentially
  large) projected degree. `samplesize` is ignored for 1-mode layers, which are still
  always computed exactly for every node.
- **`dyadcensus()`** now accepts a 2-mode layer: since an affiliation has no direction,
  the result is the same trivially-all-mutual shape as an undirected 1-mode layer.
- **`getlayerstats()`** now accepts a 2-mode layer: instead of edge-value statistics, it
  reports Mean/Median/StdDev/Min/Max/Q1/Q3 over hyperedge *sizes*, plus `NbrHyperedges`,
  `NbrAffiliations`, and two estimates meant to help decide whether `projecttwomode()`
  is memory-feasible before calling it: `EstimatedProjectedEdgesUpperBound` (a safe
  upper bound on the number of distinct projected edges, dominated by the single
  largest hyperedge) and `EstimatedProjectionMemoryBytes` (a rough, order-of-magnitude
  byte estimate from that bound) — neither is a precise prediction, just a smell test.
- **`density()`** on a 2-mode layer can now be computed exactly on request
  (`samplesize=0`), rather than only ever being a sampled estimate. The default stays a
  200-node sample, though: unlike most other `samplesize`-bearing commands, exact 2-mode
  density is deliberately *not* the default here, since it needs every node's true
  deduplicated degree — O(sum of hyperedge sizes squared), the same order as
  materializing a full projection, not the O(sum of hyperedge sizes) a "nothing gets
  materialized" framing might otherwise suggest.
- **`diameter()`** gains a new `diameteronly` parameter (default `false`). The default
  mode is completely unchanged — still computes `Diameter` and `AvgDistance`/
  `PairsConsidered` together, at the same cost as before. `diameteronly=true` trades
  `AvgDistance`/`PairsConsidered` away for a faster diameter-only computation: an exact
  mean over every pair inherently needs a full BFS from every node regardless (no
  shortcut exists for a sum the way one exists for a max), so this is a genuine opt-in,
  not a transparent speed-up of the default. When the layer/traversal combination is
  effectively symmetric (a 2-mode layer, a symmetric 1-mode layer, or an explicit
  `traversal=both`), this uses the iFUB algorithm (Crescenzi, Grossi, Habib, Lanzi &
  Marino 2013, the undirected-graph paper) — exact, but often examining only a small fraction of a component's nodes on
  real-world graphs (no improved worst-case bound — e.g. a path graph still needs most
  nodes examined — so this is an empirical/typical-case win, not an asymptotic one).
  Otherwise (a directed layer queried with `out`/`in` traversal, where distances aren't
  symmetric and iFUB's exactness proof doesn't apply) falls back to the same exhaustive
  all-pairs pass as the default mode, same cost, just without `AvgDistance`/
  `PairsConsidered` in the result. Either way the result also carries `Algorithm`
  (`"iFUB"` or `"AllPairs"`) so a caller can see which path actually ran.
  - **iFUB fixed to actually stop early.** As first implemented it gave exact
    results but examined nearly every node, so `diameteronly=true` was no faster
    than the exhaustive pass: its stopping test used the bound `(i−1) + ecc(root)`
    instead of iFUB's `2(i−1)`, and it started from a peripheral root (the far end
    of a double sweep), whose eccentricity is close to the diameter. It now uses
    `2(i−1)` and starts from a central root — the midpoint of the double-sweep
    path, found with one extra BFS — with the double sweep's longest distance as
    the initial lower bound, as iFUB is designed. Still exact for any root; on a
    382,000-node 2-mode test network with a sparse periphery, the exact diameter
    now takes 2.5 s where it previously ran for over 5 minutes without finishing.
    On graphs with no periphery (e.g. uniformly random ones, where almost every
    node is equally far from everything) iFUB still has to examine a large share
    of the nodes.

### Behavior changes

- **Shortest paths are returned as lists of node ids.** `shortestpath(...,
  returnpath=true)` and `shortestpaths(..., returnpaths=true)` used to
  return each path as a semicolon-separated string (`"34957;4176;..."`);
  the `Path`/`path` fields are now arrays of node ids, so JSON clients
  (threadleR, threadlepy) get vectors directly. Text output shows them as
  `[34957, 4176, ...]`; the message line still shows the path.
- **The `nodecache` setting was removed; the node-id array is always
  cached.** A nodeset's array of all node ids is built the first time it
  is needed and kept until a node is added or removed (about 4 bytes per
  node). Turning the cache off saved only that memory, but made every use
  of the array rebuild it, which many analyses do repeatedly.
  `setting(nodecache, …)` now fails as an unknown setting. The remaining
  settings are `maxthreads`, `verbose` and `executiontime`.
- **Multiedges are never allowed; the `blockmultiedges` setting was
  removed.** Adding an edge through the public API (`addedge()`,
  threadleR) always refuses a tie that already exists. Edgelist and matrix
  imports and TSV loading add ties without a per-edge check and remove
  duplicates once at the end, silently keeping the first occurrence (an
  undirected edgelist that lists both `a b` and `b a` gives one tie).
  TSV loading and matrix import used to go through the checked public
  method; they now use the same import route as edgelists. Binary `.bin`
  loading is unchecked, as before: Threadle's own files never contain
  multiedges. `setting(blockmultiedges, …)` now fails as an unknown
  setting.
- **`betweennesscentrality()` is now computed on the binary union of the
  selected layers.** On a 2-mode layer, two nodes are tied if they share at
  least one hyperedge, and the tie counts once. Before, a pair sharing three
  hyperedges acted like three parallel ties, multiplying the shortest paths
  through it. Likewise, with several layers, a tie present in more than one
  selected layer (including a 1-mode tie that also exists as a shared
  hyperedge) now counts once. Results now equal betweenness on a
  materialized binary projection or union, which is what igraph, NetworKit
  and graph-tool give after a standard projection, without ever
  materializing it. Single-layer 1-mode results are unchanged, and so are
  2-mode results where no pair shares more than one hyperedge. How it works:
  the fast per-hyperedge computation is kept, and the double counting is
  subtracted exactly. Once per command, the pairs connected more than once
  are found (stored only for those pairs). In each BFS, their surplus path
  counts are removed as soon as a level is complete, and the matching
  surplus dependency is removed in the backward pass. Verified against
  betweenness on Threadle's own materialized binary projection (identical
  on a 200,000-node network with 1.7 million repeated pairs) and against
  the independent reference in `BetweennessReferenceTests.cs`. Cost:
  sampled betweenness with 100 sources took 5.2 s instead of 4.5 s on a
  random 382,000-node 2-mode network (few repeated pairs), and 4.0 s
  instead of 2.7 s, with about 50 MB more memory, on the repeat-heavy
  200,000-node network.
- **The `onlyoutboundedges` setting was removed.** It let a directed 1-mode layer
  skip its per-node inbound edge index while dynamic, to save memory for
  walker-only workloads — but it was a global, live-toggled flag with no
  safeguard against leaving a single layer with inconsistent per-edge inbound
  coverage (edges added before a mid-session toggle kept their inbound entry,
  edges added after didn't), and packing the same layer to its static (CSR)
  form turns out to be the more memory-efficient choice for that workload
  anyway — walker operations (`getrandomalter()`/`rwfpt()`) already work
  correctly and efficiently on packed layers, which always maintain both
  directions regardless of this setting. Directed layers now always maintain
  both directions while dynamic too, matching what packed layers already did
  unconditionally.

### Performance

- **Parallel `degree()` on 2-mode layers** (for 1.4.0). A node's 2-mode
  degree is its number of distinct co-affiliates. It was computed one node
  at a time on a single thread, each node building a set of its
  co-affiliates and copying it to an array only to count it (Michigan,
  packed: about 280 s at any thread count). Now the layer's hyperedges are
  first copied into the command's compact node numbering (hyperedge →
  members, node → hyperedges, as int arrays, about 8 bytes per
  membership), and each node's distinct co-members are counted with a
  per-thread marker array, in parallel over nodes (up to `maxthreads`, in
  dynamic chunks since the work per node varies widely). The cost class is
  unchanged, O(Σ squared hyperedge sizes) in total; memory is 4 bytes per
  node per thread for the markers.
  - Results are identical, for every node and any thread count, including
    member ids no longer in the nodeset (possible only after removing a node
    from the nodeset alone), which are still counted once.
  - The same routine now also gives the degrees used by
    `degreeassortativity()` and the exact counts in `dyadcensus()` and
    `density(samplesize=0)` on 2-mode layers. Sampled `density()` and
    single-node lookups are unchanged.
  - 343,000 nodes in 127,000 households, workplaces and schools (one 2-mode
    layer), previous build (1 thread) → now at 1 / 4 threads: packed,
    compact ids 1.23 s → 0.25 / 0.07 s; packed, scattered ids 1.57 s →
    0.35 / 0.14 s; unpacked 2.05 s → 0.25 / 0.19 s.
  - New test `TwoModeDegreeTests.cs`: the degree equals the distinct-alter
    count for every node, packed and unpacked, compact and scattered ids, 1
    and 4 threads, with isolates, singleton hyperedges, a pair sharing three
    hyperedges, a node listed twice in a hyperedge and ids removed from the
    nodeset; `dyadcensus()`, exact `density()` and `degreeassortativity()`
    give the same results as from those counts.
- **Fast traversal also for widely scattered node ids.** When node ids are
  spread too thinly for the direct-address array (for example a county's
  residents keeping statewide person ids: 343,000 ids spread over 818
  million values), every edge visit in a packed 1-mode layer looked its id up
  in a dictionary. Such a layer's neighbour ids are now translated into the
  command's compact node numbers once, in parallel, before the traversal
  starts, and the traversal reads those directly. This applies to
  `components()`, `diameter()`, `eccentricity()`, `closenesscentrality()`,
  `harmoniccentrality()`, `shortestpathsattributes()`, `betweenness()` (both
  passes) and large `shortestpaths()` batches (a small batch, whose
  early-stopping searches touch only a few edges, keeps the lookup).
  - The translated copy takes 4 bytes per neighbour entry, for the duration
    of the command only; nothing is stored on the layer and files are
    unchanged. It is made only when it fits in a quarter of the memory still
    available; otherwise the lookup is used as before.
  - Results are identical (new test `NeighbourTranslationTests.cs` compares
    translation forced on, forced off and automatic, with small and scattered
    ids, on directed, valued, unpacked and 2-mode layers and with nodes
    added and removed after packing).
  - 60,000-node test network with 14.5 million neighbour entries and
    scattered ids, 4 threads: `components()` 0.29 s → 0.15 s,
    betweenness (40 sources) 8.4 s → 2.1 s (the same as with compact ids),
    exact diameter about 340 s → 35 s. The translation pass itself took
    0.07 s and 55 MB.
  - `diameter()` first finds the largest component with a traversal over
    all nodes, then measures the diameter with a second traversal limited to
    that component. Each translated the layer, so two translated copies were
    alive at the same time (Arrhenius: peak 3.4 GB above the graph). The
    component traversal now takes over the first copy and renumbers it in
    place to the component's numbering (`BFSContext.Rebase`), so only one
    copy exists. Test network: peak above the graph 175 MB → 130 MB (one
    copy is 46 MB), with the same diameter. `NeighbourTranslationTests.cs`
    now also covers diameter on a whole undirected layer and sampled
    diameter.
- **Fast node-id lookup also for large node ids.** The traversal kernels
  (components, BFS-based distances, diameter, betweenness, shortest paths,
  PageRank's neighbour table, community detection's working graph)
  translate each neighbour's node id to a compact index once per edge. A
  direct-address array did this only when the largest id was small (at
  most about 4 × the node count); otherwise every per-edge lookup went
  through a dictionary, several times slower, especially on CPUs with
  small caches. The array is now offset by the smallest id and allowed up
  to 32 slots per node, so ids that are large but lie in a compact range
  (e.g. synthetic-population person ids starting at 1,640,000,000) get the
  fast path too; scattered ids still use the dictionary. Results are
  unchanged (new test `NodeIdLookupTests.cs` compares small, large and
  scattered ids). 120,000-node projected test network (34 million edges)
  with ids from 1,640,000,000: `components()` 0.48 s → 0.26 s, sampled
  betweenness (100 sources) 34 s → 16 s, exact diameter 1.9 s → 1.1 s —
  the same as with small ids.
- **1-mode community detection: a third of the working memory on binary
  layers, and faster setup.** For a single binary layer without self-ties
  (the usual input), the working graph no longer stores a weight per
  neighbour entry: every weight is 1, so all rows share one array of ones,
  cutting it from 12 to 4 bytes per entry. When the layer is packed and
  sorted (checked), the rows are taken directly from its neighbour arrays
  in parallel, instead of being scattered row by row; otherwise the general
  build is used, and a layer that still gives a repeated pair (a directed
  layer with ties in both directions, weight 2) falls back to real weights.
  Communities and modularity are unchanged (verified byte-for-byte across
  all five methods, and by new tests comparing every route with the
  weighted build). 120,000-node projected synthetic population (34 million
  edges): peak heap above the graph 0.96 GB → 0.30 GB (total about 2.1×
  the graph, was 4.4×); `louvain` 7.0 s → 3.0 s, `leiden` 8.5 s → 4.2 s,
  `lpam` 6.6 s → 2.5 s, `plm` 7.1 s / 5.0 s → 3.3 s / 1.4 s (1 / 4
  threads; local moving itself already scaled, the sequential setup did
  not). `louvain` on the 382,000-node actor–movie-like projection:
  55 s → 20 s.
- **`pagerank()` scales with threads and uses less memory.** Each node's
  distinct out-neighbours used to be collected in a new `HashSet` and
  copied into an array of their own, and each iteration scattered into a
  per-task n-sized buffer merged under a lock. The neighbour table is now
  built in two passes straight into one CSR array, de-duplicating with a
  reusable per-thread marker array; iterations are pull-based (each node
  sums the shares of the nodes pointing to it; the table is transposed
  once for directed layers), with no locks or per-thread buffers, so the
  result no longer depends on the number of threads. Stored values are
  unchanged at float precision. 120,000-node projected synthetic
  population (34 million edges), 1 → 4 threads: 5.7 s / 2.5 s → 4.6 s /
  1.7 s; the same population as a 2-mode layer: 6.0 s / 2.9 s → 4.8 s /
  1.9 s. Total allocation 3.5 GB → 0.3 GB, and the peak no longer grows
  with the thread count.
- **Faster `shortestpaths()` batches on dense or large inputs.** A batch now
  builds the node numbering and packed-layer lookups once and gives each
  thread reusable per-node arrays (distances, predecessors, visit stamps),
  instead of hash maps per pair; neighbour order and early stops are as
  before, so distances and paths are identical (verified on 24,060 pairs).
  The setup is proportional to the number of nodes, so it is used when
  8 × pairs × average degree reaches the number of nodes; smaller batches
  keep the per-pair search. 4 threads, 5,000 pairs: 382,000-node sparse
  projection 0.75 s → 0.28 s; 120,000-node dense projected synthetic
  population 0.53 s → 0.17 s (500 pairs: 0.12 s → 0.06 s).
- **Faster `components()`, `diameter()` and the storing of analysis
  results, especially on dense 1-mode layers.**
  - `components()` (and the largest-component search inside `diameter()`)
    now label all components in one pass over the packed neighbour arrays,
    with a direct node-id index and each hyperedge expanded once, instead
    of a per-edge callback and dictionary lookup in a separate BFS per
    component. Component numbers and node order are unchanged. On a
    120,000-node projected synthetic population (34 million edges):
    0.65 s → 0.26 s (NetworKit: 0.15 s).
  - `diameter(diameteronly=true)` on symmetric distances now combines iFUB
    (Crescenzi, Grossi, Habib, Lanzi & Marino 2013) with BoundingDiameters
    (Takes & Kosters 2011). The two share one set of per-node eccentricity
    bounds; each round runs one BFS per thread, half chosen by each method,
    and it stops as soon as either can prove the diameter. Still exact.
    iFUB alone must run a BFS from every node in its outermost BFS levels,
    which on some dense graphs means tens of thousands of BFS; bounds alone
    stall when nearly all nodes have the same eccentricity; the
    combination costs at most about twice the better of the two. Same
    network: 2.7 s → 0.93 s (NetworKit's exact diameter: 14 s). The
    reported `Algorithm` is now `iFUB+BoundingDiameters`.
  - Analyses that store a node attribute (degree, components, centralities,
    eccentricity, coreness, clustering, constraint, effective size,
    community detection) now store the numbers directly instead of
    converting each one to text and parsing it back. Float values are
    rounded from double to float directly, which in rare cases differs from
    the text route in the last bit (and is the more accurate of the two).
- **Categorical `assortativity()` on a 2-mode layer in count mode is now
  linear in the total hyperedge size.** It used to enumerate every pair of
  co-members, O(Σ hyperedge size²); it now builds one category histogram
  per hyperedge and sums the pair counts in closed form, as numeric
  attributes already did. The result is the same (all intermediate sums are
  integers, so exact). On an OpenAlex-like network (989 hyperedges,
  ~250,000 memberships): 11.2 s → 0.13 s. Binary mode must count a pair
  once however many hyperedges it shares, so it still enumerates each
  node's distinct co-members (O(Σ hyperedge size²)), but it now runs in
  parallel across up to `maxthreads` threads, for both categorical and
  numeric attributes: 10.8 s → 4.2 s with 4 threads on the same network.
- **Much faster `shortestpath()`/`shortestpaths()`, identical results.** The
  bidirectional BFS now stops at the first node reached from both sides,
  instead of finishing that BFS level. This is exact: every meeting found in
  that level has the same length, and the first one found was already the
  one kept, so distances and returned paths are unchanged. It also stops as
  soon as either side has nothing left to expand: that side has then reached
  everything it can, so there is no path. Before, the other side kept going;
  for a pair involving an isolated node, that meant traversing the whole
  rest of the network. Packed 1-mode layers are read straight from their
  neighbour arrays instead of through a copied array per node. Verified
  against the previous implementation (identical distances and paths on
  24,060 pairs: 1-mode directed and undirected, packed and unpacked,
  multilayer, 2-mode, mixed) and against a plain-BFS reference in the new
  tests. On a 382,000-node projected 1-mode network: 1,000 pairs 20.6 s →
  0.32 s; a single `shortestpath()` call about 70 ms → 0.3 ms.
- **1-mode community detection uses about a third of the memory, identical
  results.** `louvain`, `plm`, `leiden`, `lp` and `lpam` on 1-mode layers
  built their symmetrized working copy of the network as one
  `Dictionary<int, double>` per node, then copied it into arrays while the
  dictionaries were still alive. They now count each node's neighbours
  first and fill the final arrays directly, in the same order and with the
  same weight sums. Packed layers are read straight from their own arrays.
  `plm` also reuses its per-thread working arrays across sweeps, instead of
  allocating new ones for every sweep. Communities and modularity are
  unchanged (verified byte-for-byte across all five methods on directed,
  undirected, valued and multilayer networks with self-ties and sparse node
  ids). Measured peak heap on a 382,000-node projected 1-mode network (97 MB
  as loaded): `louvain` 1.97 GB → 0.61 GB, `plm` 2.17 GB → 0.66 GB, `leiden`
  2.12 GB → 0.74 GB, `lpam` 1.77 GB → 0.43 GB. All four also got faster:
  `louvain` 77 s → 55 s, `plm` 40 s → 23 s, `leiden` 62 s → 45 s, `lpam`
  51 s → 35 s. Most of what remains is needed data: the level-0 working copy
  (kept for the final modularity) plus the first aggregated levels, which
  on a weakly clustered network are still large.
- **Faster `betweennesscentrality()` and `edgebetweennesscentrality()`, on 1-mode and
  2-mode layers.** The Brandes pass no longer stores a predecessor list per
  node or uses dictionaries for distances and path counts: it works on plain
  arrays indexed by the command's compact node numbering, reused per thread,
  and the backward pass finds predecessors by re-scanning neighbours. On a
  2-mode layer, each hyperedge's path counts are now summed once per BFS level
  rather than once per arriving member, so the cost per source drops from up
  to O(Σ hyperedge size²) to O(Σ hyperedge size). (Ties are now counted
  once on the binary union of the selected layers; see Behavior changes.)
  1-mode results are identical to before (verified
  byte-for-byte). 2-mode results can differ only in the last floating-point
  digits (at most about 2e-15 relative), because sums are added in a
  different order. Checked against the previous implementation on 132 cases
  (1-mode directed/undirected, multilayer, valued, packed and unpacked 2-mode,
  mixed 1-mode + 2-mode, sampled) and against a separate textbook Brandes
  reference in the new tests. Sampled `betweennesscentrality()` with 100
  sources (4 cores): 382,000-node random 2-mode network 65.8 s → 5.4 s;
  300,000-node random 1-mode network 52.5 s → 8.4 s; 100,000-node
  scale-free 1-mode network 6.3 s → 1.9 s. GC heap after the run also
  dropped (e.g. 1.46 GB → 74 MB on the 300,000-node network).
- **1-mode community detection without per-node dictionaries, identical
  results.** `louvain`, `leiden`, `lp` and `lpam` on 1-mode layers (and
  `plm`'s aggregation) cleared and refilled a dictionary for every node visit,
  built a dictionary per community when aggregating, and used dictionaries for
  renumbering and the modularity calculation. They now use a weight array plus
  a list of keys in first-seen order, and aggregate by grouping each
  community's members. Keys are visited and weights summed in exactly the same
  order as before, so communities, tie-breaks and modularity are identical
  (verified byte-for-byte across methods, layer types and seeds). Measured on a
  300,000-node random 1-mode network: `louvain` 81.6 s → 70.1 s, `leiden`
  72.8 s → 55.8 s, `lpam` 27.5 s → 22.4 s, `lp` 11.4 s → 9.5 s. Most of
  `louvain`'s remaining time is spent in long tails of local-moving sweeps that
  move only a few nodes each (`plm` caps these at 32 per level).
- **Faster 2-mode community detection, identical results.** `louvain`,
  `leiden`, `lp` and `lpam` on a 2-mode layer built a fresh co-member
  dictionary (plus two arrays) for every node on every sweep, and did a
  dictionary lookup and update per co-member. They now share a node–hyperedge
  incidence built once per call, as plain int arrays, and add shared-hyperedge
  counts per community into one reusable array; degrees are computed in one
  linear pass. Co-members are visited in exactly the same order as before, so
  communities and modularity are unchanged (verified byte-for-byte on saved
  results across seeds, packed and unpacked layers). `louvain` on a
  382,000-node random 2-mode network: 86 s → 35 s.
- **Faster BFS for distance-based commands on 2-mode layers.** `diameter()` (all
  modes), `eccentricity()`, `closenesscentrality()`, `harmoniccentrality()` and
  `shortestpathsattributes()` run one BFS per source node. Each command now
  builds, once, a re-indexed copy of every packed 2-mode layer in the command's
  compact node numbering (node → hyperedges, hyperedge → members, as plain int
  arrays), and each worker thread reuses its distance array, queue and a
  per-hyperedge visited stamp across all its BFS calls — instead of allocating a
  new distance array and hyperedge set per call and doing a dictionary lookup
  per member scanned. Results are unchanged. Measured on random 2-mode test
  networks (4 cores): sampled `diameter()` with 64 sources on 382,000 nodes
  6.4 s → 1.8 s; exact `diameter()` on 38,200 nodes 110 s → 22 s. 1-mode
  layers gain little (closeness on a 30,000-node 1-mode network 54 s → 49 s),
  since their neighbour lookups are unchanged. Extra memory per command: two
  int arrays the size of the layer's affiliation count per packed 2-mode layer
  (≈12 MB for a 1.5M-affiliation layer), plus per thread one distance array,
  one queue and one hyperedge stamp array.
- **Node attribute storage rewritten.** Node membership is now a single
  node-id-to-slot map (replacing the separate HashSet for nodes without
  attributes and Dictionary for nodes with attributes). Sparse attribute
  values are stored as one compact byte array per node (attribute indices
  followed by raw 4-byte values) instead of two `List`s per node, and dense
  attributes as flat per-slot columns. Measured on 1M nodes with 5 attributes
  set on every node: managed memory down from 225 MB to 91 MB (sparse) or
  48 MB (dense), and the script setting them runs 2–3.5× faster. Nodesets
  without any attributes cost about 5 bytes more per node (19 → 23 MB per 1M
  nodes).
- **Binary format version 4**: each attribute definition now carries its
  storage mode; nodes are written once (sorted), followed by sparse values
  per node and dense columns (presence bitmap + values). Version 3 (and
  earlier) files still load, with all attributes as sparse. TSV nodeset
  headers mark dense attributes as `name:Type:dense`; plain `name:Type` headers
  load as sparse, as before.

- **`projecttwomode()`** no longer builds a single global dictionary holding every
  distinct projected pair before writing the result — that dictionary coexisting with
  the layer being built from it was the actual peak-memory driver. It now computes each
  node's projected edges directly, one node at a time, writing them straight into the
  result; total work stays the same, but peak memory is now roughly the finished
  layer's own size plus one node's hyperedges at a time, instead of also holding every
  projected pair in memory at once. No behavior change — every method (`count`,
  `binary`, `newman`) produces identical results to before.
- **`projecttwomode()`** gains a new `lowmemory` parameter (default `false`). When
  `true`, it instead takes two passes to build the result directly as a packed
  (static) layer, with no dynamic layer ever created along the way: the first pass
  sizes each node's final slot, the second fills it, so peak memory is roughly just
  the finished layer's own size (no list-growth slack, and nothing built-then-packed-
  afterward that would briefly double up). Costs roughly twice the time of the default
  path, since each node's projected edges are computed twice. Same result either way —
  check `getlayerstats()`'s `EstimatedProjectedEdgesUpperBound`/
  `EstimatedProjectionMemoryBytes` on the 2-mode layer first to decide whether this is
  worth turning on.
- **`closenesscentrality()`/`harmoniccentrality()`** on a 2-mode layer no longer pay
  for betweenness-style bookkeeping they never use. Both only ever need shortest-path
  *distances*, not path *counts*, but previously shared `betweennesscentrality()`'s
  BFS pass unconditionally — which, on a 2-mode layer, must re-scan a hyperedge's
  member list once per same-level arriving member to keep Brandes' path count
  correct (worst case O(sum of hyperedge sizes squared)). Both now use the plain
  (count-free) BFS traversal instead — the same one `diameter()`/`eccentricity()`
  already use — genuinely linear in hyperedge sizes. `betweennesscentrality()` is
  unaffected; no behavior change for either — same distances either way, just a
  cheaper traversal.
- **`assortativity()`/`degreeassortativity()`** with `projection='count'` on a
  2-mode layer no longer enumerate co-affiliate pairs one by one. A hyperedge's
  Count-weighted contribution to every needed Pearson moment can be folded from two
  per-hyperedge running sums (Σx and Σx² over its members) in one pass, since
  Count-weight contributions from different hyperedges are simply additive — unlike
  `binary`, which genuinely needs to know individual pair identity across
  hyperedges and keeps the previous per-node enumeration. Lowers `count`'s cost from
  O(sum of hyperedge sizes squared) to O(sum of hyperedge sizes). No behavior
  change — identical correlation value either way.
- **`components()`/`shortestpathsattributes()`** on a 2-mode layer no longer
  re-derive each node's alters node-by-node (which, via the non-memoized
  `GetNodeAlters`, costs O(sum of hyperedge sizes squared) in aggregate across a
  traversal). Both now use the same hyperedge-aware BFS primitive `diameter()`/
  `eccentricity()` already use, which gates each hyperedge behind a per-traversal
  visited set so it is expanded at most once — genuinely O(sum of hyperedge sizes).
  No behavior change — identical component assignments and shortest-path distances
  either way, just a cheaper traversal.
- **`pagerank()`** is now parallelized (up to `maxthreads`, see `setting()`), same as
  `betweennesscentrality()`/`closenesscentrality()`/`harmoniccentrality()` already
  were — it was the one centrality measure (besides `eigenvectorcentrality()`) with no
  parallel construct anywhere. Both the one-time out-neighbor precompute (each node
  writes only its own disjoint output slot, no merge needed) and the per-iteration
  update (a scatter-add, using the same thread-local-accumulator-merged-under-lock
  pattern the other centralities already use) are parallelized; the outer iteration
  loop itself stays sequential, since each iteration needs the previous one's fully-
  merged result. No behavior change in the converged value — floating-point summation
  order can differ slightly between a sequential and parallel run, same as any other
  parallel reduction in this codebase, but this doesn't change the result beyond
  ordinary floating-point rounding.

### Internal cleanup

- **`coreness()`, `clusteringcoefficient()`, `transitivity()`, and community
  detection's Girvan-Newman path** now share one helper
  (`ResolveOneModeOnlyLayers`) for "resolve these layer names (or all layers),
  rejecting any 2-mode layer" instead of four separately hand-written copies of
  the same loop. No behavior change to any of these commands' results; the one
  user-visible effect is that `transitivity()`'s and Girvan-Newman's 2-mode
  rejection error messages are now as specific as `coreness()`'s/
  `clusteringcoefficient()`'s already were (both previously gave a terser
  message that didn't mention `projecttwomode()`) — confirmed no test asserted
  on the old wording. Also removed ~220 lines of dead, commented-out code in
  `Analyses.cs` (an old `ShortestPath` implementation superseded by
  `PathFunctions.BidirectionalBFS`, never deleted after that refactor).
- **`constraint()`/`effectivesize()` and community detection's Louvain/Leiden/
  LabelPropagation/LPAm** similarly now share one helper
  (`ResolveSingleTwoModeOrManyOneModeLayers`) for their "a single 2-mode layer
  on its own, or any number of 1-mode layers, never mixed" layer-resolution
  policy, instead of two separately hand-written near-duplicates. No behavior
  change; the one user-visible effect is that `constraint()`'s/
  `effectivesize()`'s "a 1-mode layer was specified after a 2-mode layer"
  error now mentions the `samplesize > 0` requirement, matching the wording
  their other 2-mode-conflict error already used (confirmed no test asserted
  on the old wording).
- **`shortestpathsattributes()`/`rwfpt()`** now dispatch through
  `Analyses.cs` (new thin wrappers `ShortestPathsAttributes`/
  `RandomWalkerFirstPassageTime`), like every other CLI command, instead of
  calling into `Distance.cs` directly — restores the one-facade rule for
  the CLI layer. `Distance.cs` itself is unchanged and remains the real
  implementation file for both.

### Fixes

- **Network TSV files: layer headers are read strictly, and empty layers and
  hyperedge names with ':' load correctly.** Four ways the reader could
  silently give a different network than the file described:
  - An empty 2-mode layer (or an empty 1-mode layer before a 2-mode one)
    saved to TSV came back as the other layer type: Threadle writes each
    layer's `LayerMode:` line before its `LayerName:` line, and an empty
    layer took the next layer's `LayerMode:`. Each layer now keeps its own.
  - A hyperedge whose name contains ':' (`school:12`, `08:00-09:00`) was read
    as an unknown header line and dropped. Only `LayerMode:`,
    `Directionality:`, `ValueType:` and `Selfties:` are header lines now;
    anything else in a 2-mode layer is a hyperedge.
  - A header value other than the expected ones (`LayerMode: 3`,
    `Directionality: direkted`, `ValueType: weighted`, `Selfties: yes`) was
    read as the default (1-mode, undirected, binary, no selfties). Loading now
    fails with the key, the value and the line number. Values are still
    case-insensitive.
  - A layer without some header lines took those settings from the previous
    layer (e.g. a layer after a 2-mode layer, without `LayerMode:`, became
    2-mode). Missing lines now give the defaults.
  Files written by Threadle are unaffected apart from the empty-layer case; the
  bundled examples load identically. New tests: `TsvLayerHeaderTests.cs`.

- **`getrandomalter()` and `rwfpt()` on a single 2-mode layer, unweighted, now
  pick each co-member equally often.** With exactly one 2-mode layer in use and
  `weighted=false` (also when `layernames` is omitted and the network has only
  that layer), an alter sharing several hyperedges with the node was picked
  more often, in proportion to the shared hyperedges, as if weighted. Every
  other combination already gave each distinct co-member once per 2-mode layer.
  The pick is now uniform over distinct co-members, still without building the
  alter list (a co-member is drawn as before and kept with probability
  1 / shared hyperedges, else drawn again; when a node shares very many
  hyperedges with few co-members, the pick falls back to the de-duplicated
  list after a bounded number of attempts). `weighted=true` is unchanged: a co-member weighs the
  number of hyperedges it shares with the node.

- **Attribute values that do not fit their type are no longer silently
  dropped.** An 11-digit census tract code in an `Int` column (32-bit,
  −2,147,483,648 to 2,147,483,647), or text in a numeric column, used to
  leave that node without a value, without any message.
  - `importnodeattributes()` now checks every value first and fails as a
    whole, changing nothing, with the number of offending values in the
    column and the first one. Empty cells still mean "no value".
  - Loading a nodeset TSV file with such a value (only possible in an
    edited file) fails with the line and node.
  - `setattr()`/`setattrs()` already refused such values; their message
    now explains why (e.g. the `Int` range).
  - A whole number too large to be exact as a 32-bit `Float` (more than
    about 7 significant digits) is accepted by `importnodeattributes()`,
    with a warning and an example of the rounded value.
  - A GraphML integer key (`int`/`long`) with values outside the `Int`
    range is imported as a String attribute, so no value is lost.
  - The `defineattr()` help now states the type ranges and that every
    value takes 4 bytes, and recommends `string` for long codes and
    identifiers.
- **`subnet()` no longer keeps empty hyperedges in packed 2-mode layers.**
  A packed 2-mode layer kept every hyperedge of the source network, even
  those with no members among the subset's nodes (e.g. all 447,433
  hyperedges for a 4,968-node subset of OpenAlex), so the subnet's size did
  not follow the subset. Such hyperedges are now dropped (unpacked layers
  already dropped them); hyperedges with one or more remaining members,
  including single-member ones, are always kept. New option
  `keepemptyhyperedges=true` keeps them all, e.g. for identical hyperedge
  sets across subnets. Layers in the subnet now also keep their source
  name internally (they were named `…_filtered`). `duplicate()` (layer) and
  network merging keep empty hyperedges, as a copy should.
- **Duplicate ties in an imported file now keep the first value.** When an
  edgelist (or a matrix, or a hand-edited TSV file) listed the same tie
  more than once with different values on a valued layer, the value that
  survived duplicate removal was effectively arbitrary for nodes with more
  than 16 ties (the sort used was not stable). On a directed layer, the
  outbound and inbound copies of the tie could even keep different values.
  The first occurrence is now kept, on both copies.
- **Edgelist import no longer adds self-ties to a layer that does not
  allow them.** Such rows are now skipped, as `addedge()` and matrix import
  already did.
- **`randomseed()` ignored a positional seed.** It only read `seed=…`, so
  `randomseed(42)` silently set the default seed (6031769). It now accepts the
  positional form, and rejects a value that isn't an integer instead of
  ignoring it.
- **`setattr()`, `setattrs()`, `removeattr()` and `generateattr()` now mark
  the nodeset as modified.** Previously they changed attribute values
  without setting the flag, so saving a *network* afterwards — which
  re-saves its nodeset only if that nodeset is marked modified — silently
  left those changes out of the nodeset file. Saving the nodeset itself was
  never affected.

- **`constraint()`'s CLI command name was wrong.** The dispatcher had
  registered it under the key `"constraints"` (plural) — to dodge a
  same-name collision between the `Commands.Constraint` class and
  `System.Data.Constraint` — but the command's own `Syntax`/help text
  always advertised the singular `constraint(...)`, which didn't actually
  work. The collision was only ever about the C# *type* name, not the
  dispatch *string*, so the key is now simply `"constraint"`, matching the
  class, the `Syntax` string, and every other command's convention. (No
  real users depend on `constraints(...)` yet, since this hasn't shipped.)

### Deliberately out of scope

- **`clusteringcoefficient()`/`transitivity()`** stay 1-mode only: projecting a 2-mode
  layer and running the existing clique-counting formula on it would be actively
  *wrong* (every hyperedge becomes a clique, trivially inflating clustering), not
  merely unsupported — a genuinely different two-mode-native measure would be needed
  instead.
- **`coreness()`** stays 1-mode only for now — k-core peeling's interaction with
  pseudo-projected degree on node removal needs its own careful design.
- **`degree()`** stays binary-only (distinct-alter count) on a 2-mode layer for now.
  A `count` (node-strength) variant — summing shared-hyperedge counts instead of
  deduplicating alters — would be a straightforward O(sum of hyperedge sizes)
  addition: visit each hyperedge once and add `k−1` to every member's running
  total, no pair enumeration needed. Identified and verified sound, but deliberately
  deferred past this freeze, since it would be a new quantity (weighted node
  strength), not a faster version of the existing distinct-alter-count degree.
- **`smallworldcoefficient()`** stays 1-mode only: it depends on both
  `clusteringcoefficient()` (above) and `rewire()`'s null model, which has no defined
  2-mode (degree-preserving affiliation-swap) analogue.

## 1.3

### New features

- **Centrality measures**: betweenness, closeness, harmonic, eigenvector, and edge
  betweenness centrality. All but eigenvector centrality are multithreaded
  (eigenvector centrality is sequential; an earlier version of this entry
  wrongly called it multithreaded).
- **Clustering coefficient**: multiple methods (Watts-Strogatz, Fagiolo, Barrat,
  Onnela) plus overall transitivity, auto-selected by layer type unless overridden.
- **Coreness** (k-core decomposition, Batagelj & Zaversnik 2003).
- **Assortativity**: degree assortativity and attribute-based assortativity.
- **Burt's structural holes**: `constraint()` and `effectivesize()`.
- **Dyad census** (`dyadcensus()`) and **triadic census** (`triadiccensus()`), the
  latter with an optional sampled mode returning confidence intervals (Wilson score).
- **Community detection**: Louvain, Label Propagation, Leiden, and Girvan-Newman, all
  under one `communitydetection()` command (`type=` argument), multithreaded with
  optional multi-restart search.
- **Diameter** (`diameter()`): exact or sampled (two-sweep) estimation, with average
  shortest path length.
- **Eccentricity** and **small-world coefficient**.
- **Network/layer rewiring** (`rewire()`): degree-preserving 2-edge swap, or the
  3-edge (networkx-style) swap for directed layers.
- **Shortest paths**: `shortestpaths()` now computes a batch of specific node pairs
  (optionally returning the actual path); `shortestpathsattributes()` (previously
  `shortestpaths()`) computes shortest-path distance distributions between node
  attribute values, multithreaded.
- **Random walker first-passage time** (`rwfpt()`), multithreaded, with optional
  per-layer weighting (`layerweights`) and histogram output.
- **File formats**: GraphML and Pajek (.net) import/export, alongside the existing
  formats; `export()`/`importlayer()` support string node labels in place of raw ids,
  and importing an edgelist can filter rows by column value.
- **Layer operations**: `mergelayers()` (1-mode and 2-mode), `binarytovalued()`,
  `symmetrictodirected()`, `duplicate()` and `rename()` (for layers and node
  attributes).
- **Network/nodeset operations**: `mergenetworks()` and `mergenodesets()`, with
  configurable conflict handling for attributes defined in both sources.
- **Node attribute tools**: `setattrs()` (set a value across many nodes at once) and
  `getattrstable()` (tabular export of attribute values).
- **`getalterdetails()`**: detailed, row-per-relationship table of multiple nodes'
  alters across layers — suited to feeding SEIR/SIR-style epidemic models.
- **`getlayerstats()`**: summary statistics for a valued 1-mode layer's edge values.
- **`convertattr()`**: converts a node attribute to a new type, storing the result
  under a new name and leaving the original untouched. Each node's value is converted
  independently; a value that doesn't convert (e.g. a non-numeric string to `int`) is
  simply left unset on the new attribute for that node, rather than failing the whole
  command.
- **Multithreading**: configurable via `setting(maxthreads=...)`, with system core
  info via `systeminfo()`, and persistent defaults via an optional `appconfig.json`.
  Applied throughout: all centralities, clustering coefficient, constraint/
  effectivesize, triadic census, community detection, and shortestpathsattributes.

### Behavior changes

> These change the numeric result of an existing command — not new bugs. The old
> result was computed incorrectly in each case.

- **Betweenness and edge betweenness centrality on undirected layers** were
  previously normalized incorrectly (effectively double-counted), producing values
  up to 2x too large. Both now normalize correctly; as a consequence, the `directed`
  parameter on `betweennesscentrality()` no longer affects the result and has been
  removed.
- **Degree and attribute-based assortativity on undirected layers** previously only
  sampled each edge from one endpoint, which doesn't just halve the sample but changes
  the correlation itself — a pure star graph, for example, came out as 0 instead of
  the correct -1. Now correctly samples each undirected edge from both endpoints.
- **Self-loops on symmetric (undirected) layers allowing self-ties** were silently
  dropped or miscounted by several functions that enumerate or query an edge list —
  including `getalledges()`, the `preview()` edge list, `removeedge()`'s success
  reporting, and the random-network generators. All now correctly account for
  self-loops, which are stored once (not twice) per the layer's internal
  representation.
- **`constraint()`/`effectivesize()`** (Burt's structural holes) now refuse to run on
  any layer that allows self-ties, since the underlying formula has no defined
  treatment for a self-tie — even if the layer happens to have none.
- **`clusteringcoefficient()` with the Onnela method** likewise now refuses layers
  that allow self-ties, for the same reason (use `barrat` for such layers instead).
- **`rwed` (random walker exposure distance)** was removed; only `rwfpt` (first-
  passage time) remains.

### Fixes

- Fixed hyperedge membership corruption in 2-mode layers when an import source (or a
  raw `.bin` file) contained a duplicate node id within one hyperedge's row — this
  could overcount shared affiliations between two nodes and, in one code path, cause
  an infinite loop when picking a random alter.
- Fixed `symmetrize()` with the `sum` method producing a binary layer instead of the
  intended valued one.
- Fixed a default-settings bug in eigenvector centrality.
- Fixed `GenerateErdosRenyiLayer`/`GenerateBarabasiAlbertLayer`/
  `GenerateWattsStrogatzLayer`: self-ties could be double-added on symmetric layers,
  `GenerateWattsStrogatzLayer` had no validation that `k` fit the network size, and
  `GenerateBarabasiAlbertLayer` cleared a layer's existing edges *before* validating
  its `m` parameter, destroying data even when the call failed.
- Fixed `rewire()`: picking two existing self-loops as the pair to swap could merge
  them into a single ordinary edge, silently dropping the layer's edge count by one
  and (for a valued layer) discarding one of the two original weights.
- Fixed loading a `.tsv` nodeset or network file crashing with an out-of-range error
  when a data row had more columns than the header defined.
- Fixed file save/load failing with "unsupported format" for any filename containing
  more than one dot before its real extension (e.g. `my.network.tsv`).
- Fixed import/filter value parsing stripping a leading or trailing quote character
  even when it wasn't paired with a matching closing quote — corrupting a value that
  legitimately started or ended with an apostrophe or curly quote (e.g. `'80s Club`).

### Known limitations

- GraphML has no native character attribute type, so round-tripping a `Char` node
  attribute through `export(...,format=graphml)`/`importnetwork()` converts it to a
  `String` (the value survives; the type does not). This is a limitation of the
  GraphML format, not a bug — use `convertattr(...,attrtype=char)` to restore it to a
  `Char` attribute (under a new name) after import.
- Exact reproducibility via `randomseed()` for community-detection multi-restart
  search and diameter's sampled mode is only guaranteed when `maxthreads` is set to 1,
  since the underlying random number generator is not seeded per worker thread.
