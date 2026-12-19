using Threadle.CLIconsole.Parsing;
using Threadle.CLIconsole.Results;
using Threadle.CLIconsole.Runtime;
using Threadle.Core.Analysis;
using Threadle.Core.Model;
using Threadle.Core.Model.Enums;

namespace Threadle.CLIconsole.Commands
{
    /// <summary>
    /// Class representing the 'pagerank' CLI command.
    /// </summary>
    public class PageRank : ICommand
    {
        /// <summary>
        /// Gets the command syntax definition as shown in help and usage output.
        /// </summary>
        public string Syntax => "pagerank(network=[var:network], *layernames=[semicolon-separated], *attrname=[str], *dampingfactor=[double], *maxiterations=[int], *tolerance=[double], *projection=['binary'(default)|'count'|'newman'], *lowmemory=['auto'(default)|'true'|'false'])";

        /// <summary>
        /// Gets a human-readable description of what the command does.
        /// </summary>
        public string Description => "Calculates PageRank scores for each node and stores the result as a node attribute. Uses directed out-edges of 1-mode layers (edge values are ignored: each tie has weight 1) and a projection of 2-mode layers. Dangling nodes (no out-ties) redistribute their mass uniformly. Default damping factor 0.85. Iterates until convergence within tolerance or maxiterations is reached. See Page, Brin, Motwani, Winograd (1999). 'projection' sets how 2-mode layers contribute: 'binary' (default) makes each distinct co-affiliate one tie (with several layers, the union of distinct alters); 'count' weights a tie by the number of shared hyperedges; 'newman' weights it by the sum over shared hyperedges of 1/(k-1), k being the hyperedge's size (Newman 2001, Phys. Rev. E 64, 016132). With 'count' and 'newman', weights and out-strengths add across layers. 'binary' builds a table of each node's distinct co-affiliates: O(sum of squared hyperedge sizes) once, after which each iteration is linear in the number of projected ties, but its memory also grows with the projected ties and can far exceed the layer's own size. 'lowmemory' sets how 'binary' is computed: 'false' builds the table; 'true' finds the co-affiliates again in every iteration (memory proportional to the number of nodes per thread, O(sum of squared hyperedge sizes) time per iteration); 'auto' (default) builds the table if it fits in the memory available, otherwise works without it. Results are identical either way, and the response says which way was used. 'count' and 'newman' never build a table: each iteration is linear in the number of memberships, in time and memory.";

        /// <summary>
        /// Gets a value indicating whether this command produces output that must be assigned to a variable.
        /// </summary>
        public bool ToAssign => false;

        /// <summary>
        /// Executes the command.
        /// </summary>
        /// <param name="command">The parsed <see cref="CommandPackage"/> to be executed.</param>
        /// <param name="context">The <see cref="CommandContext"/> providing shared console variable memory.</param>
        public CommandResult Execute(CommandPackage command, CommandContext context)
        {
            if (CommandHelpers.TryGetVariable<Network>(context, command.GetArgumentThrowExceptionIfMissingOrNull("network", "arg0"), out var network) is CommandResult commandResult)
                return commandResult;
            string layerNames = command.GetArgumentParseString("layernames", "");
            string? attrName = command.GetArgumentParseString("attrname", "");
            double dampingFactor = command.GetArgumentParseDouble("dampingfactor", 0.85);
            int maxIterations = command.GetArgumentParseInt("maxiterations", 100);
            double tolerance = command.GetArgumentParseDouble("tolerance", 1e-8);
            string projectionArg = command.GetArgumentParseString("projection", "binary");
            if (!Enum.TryParse<ProjectionMethod>(projectionArg, true, out var projection) || !Enum.IsDefined(projection))
                return CommandResult.Fail("InvalidArgument", $"projection must be 'binary', 'count' or 'newman', not '{projectionArg}'.");
            string lowMemory = command.GetArgumentParseString("lowmemory", "auto");
            string[]? layers = layerNames.Length > 0 ? layerNames.Split(';') : null;
            string? attr = attrName.Length > 0 ? attrName : null;
            return CommandResult.FromOperationResult(Analyses.PageRank(network, layers, attr, dampingFactor, maxIterations, tolerance, projection, lowMemory));
        }
    }
}