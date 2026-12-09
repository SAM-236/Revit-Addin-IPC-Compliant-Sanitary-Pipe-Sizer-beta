using System.Collections.Generic;

namespace SanitaryPipeSizing.Code
{
    /// <summary>
    /// Result of a code-table lookup: the smallest nominal size that carries the load, and the clause that set it.
    /// </summary>
    public struct SizeResult
    {
        public SizeResult(double diameterIn, string clause, bool exceedsTable = false)
        {
            DiameterIn = diameterIn;
            Clause = clause;
            ExceedsTable = exceedsTable;
        }

        /// <summary>Nominal diameter in inches. When <see cref="ExceedsTable"/> is true this is the largest size in the table.</summary>
        public double DiameterIn { get; }
        public string Clause { get; }
        /// <summary>The load is beyond the table; a person has to size this pipe.</summary>
        public bool ExceedsTable { get; }
    }

    /// <summary>
    /// Everything the sizing engine needs to know about one plumbing code.
    /// The engine (network, roles, no-reduction, fixture connections) is code-agnostic; IPC is the first
    /// implementation and UPC can be added as a second one without touching the engine.
    ///
    /// All sizes are nominal inches, slopes are inches per foot, loads are drainage fixture units.
    /// Implementations must not depend on Revit so they can be unit tested on their own.
    /// </summary>
    public interface ICodeRules
    {
        /// <summary>Short name shown in reports, e.g. "IPC 2027".</summary>
        string Name { get; }

        /// <summary>Nominal sizes the tables know about, ascending.</summary>
        IReadOnlyList<double> NominalSizesIn { get; }

        /// <summary>Horizontal fixture branch (and fixture drains / short vertical drops in a branch).</summary>
        SizeResult HorizontalBranch(double dfu);

        /// <summary>Building drain, building drain branch, horizontal stack offset. Slope in inches per foot.</summary>
        SizeResult BuildingDrain(double dfu, double slopeInPerFt);

        /// <summary>Soil or waste stack, given the stack's branch intervals and the largest load entering in one interval.</summary>
        SizeResult Stack(double totalDfu, int branchIntervals, double maxIntervalDfu);

        /// <summary>Wet-vented section of drain pipe.</summary>
        SizeResult WetVent(double dfu);

        /// <summary>Minimum slope for a horizontal drain of this size.</summary>
        double MinSlopeInPerFt(double diameterIn);

        /// <summary>Minimum building drain size when a water closet discharges to it.</summary>
        double MinBuildingDrainWithWaterClosetIn { get; }
        string MinBuildingDrainWithWaterClosetClause { get; }

        /// <summary>A stack may get smaller going up, but not below this fraction of its largest required size.</summary>
        double StackMinFractionOfLargest { get; }
        string StackReductionClause { get; }

        /// <summary>Clause that forbids reducing drain size in the direction of flow.</summary>
        string NoReductionClause { get; }

        /// <summary>Clause that sets the branch-interval height (used to count intervals on a stack).</summary>
        double BranchIntervalHeightFt { get; }
    }
}
