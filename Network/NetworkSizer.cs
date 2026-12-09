using SanitaryPipeSizing.Code;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SanitaryPipeSizing.Network
{
    /// <summary>
    /// Sizes every pipe of an analysed network from upstream to downstream, so each pipe sees the final
    /// size of everything that drains into it.
    ///
    /// A pipe's size is the largest of:
    ///  - the code table for its role and load (branch, stack, building drain),
    ///  - the wet vent table, if it is a wet vent,
    ///  - the drain connector size of any fixture/equipment connected to it,
    ///  - the size of any pipe draining into it (no reduction in the direction of flow),
    ///  - stack and water-closet minimums,
    /// then rounded up to a size the pipe type offers.
    /// Pipes that are not selected keep their size; if they are too small that is reported.
    /// </summary>
    public class NetworkSizer
    {
        private readonly ICodeRules _rules;

        public NetworkSizer(ICodeRules rules)
        {
            _rules = rules;
        }

        public List<NetworkMessage> Messages { get; } = new List<NetworkMessage>();

        public void Size(DrainageNetwork network)
        {
            foreach (var g in network.StackGroups)
                g.LargestRequiredIn = _rules.Stack(g.BaseDfu, g.BranchIntervals, g.MaxIntervalDfu).DiameterIn;

            foreach (var node in network.UpstreamFirst())
            {
                if (node.IsPipe && node.Reached) SizePipe(node);
            }
        }

        private void SizePipe(NetNode p)
        {
            double dfu = p.DesignDfu;
            var candidates = new List<(double Size, string Clause)>();

            Action<SizeResult, string> Add = (r, what) =>
            {
                candidates.Add((r.DiameterIn, r.Clause));
                if (r.ExceedsTable)
                    Messages.Add(new NetworkMessage(p,
                        $"{what}: {dfu:0.#} DFU is beyond {r.Clause}; size set to the table maximum, needs engineering review.", true));
            };

            switch (p.Role)
            {
                case DrainRole.Unloaded:
                    break;

                case DrainRole.Stack:
                    if (p.Stack != null)
                    {
                        Add(_rules.Stack(dfu, p.Stack.BranchIntervals, p.Stack.MaxIntervalDfu), "Stack");
                        candidates.Add((RoundUpToNominal(p.Stack.LargestRequiredIn * _rules.StackMinFractionOfLargest),
                            _rules.StackReductionClause));
                    }
                    else
                    {
                        Add(_rules.Stack(dfu, 1, dfu), "Stack");
                    }
                    break;

                case DrainRole.BuildingDrain:
                case DrainRole.BuildingDrainBranch:
                case DrainRole.StackOffset:
                    Add(_rules.BuildingDrain(dfu, p.SlopeInPerFt), DrainRoleNames.ToText(p.Role));
                    if (p.WaterClosets > 0)
                        candidates.Add((_rules.MinBuildingDrainWithWaterClosetIn, _rules.MinBuildingDrainWithWaterClosetClause));
                    break;

                default: // fixture drain, horizontal branch, branch drop, unknown
                    Add(_rules.HorizontalBranch(dfu), DrainRoleNames.ToText(p.Role));
                    break;
            }

            if (p.IsWetVent && p.Role != DrainRole.Unloaded)
                Add(_rules.WetVent(dfu), "Wet vent");

            // Fixture / equipment connections and pipes draining into this one.
            foreach (var up in DrainageNetwork.NearestUp(p))
            {
                if (up.IsTerminal && up.ConnectorDiameterIn > 0)
                    candidates.Add((up.ConnectorDiameterIn, $"connection size of {Describe(up)}"));
                else if (up.IsPipe && up.FinalIn > 0)
                    candidates.Add((up.FinalIn, _rules.NoReductionClause));
            }

            if (candidates.Count == 0)
            {
                p.RequiredIn = 0;
                p.FinalIn = p.DiameterIn;
                p.Governing = "no load; size left as is";
                return;
            }

            // Largest wins; on a tie the first listed (the code table) is named.
            var governing = candidates[0];
            foreach (var c in candidates.Skip(1))
                if (c.Size > governing.Size + 1e-6) governing = c;

            p.RequiredIn = governing.Size;
            p.Governing = governing.Clause;

            if (p.IsExisting)
            {
                // Existing-phase pipe: stays at its size. Downstream pipes are sized against it as it is.
                p.FinalIn = p.DiameterIn;
                if (p.RequiredIn > p.DiameterIn + 0.01)
                    Messages.Add(new NetworkMessage(p,
                        $"Existing pipe kept at {Inches(p.DiameterIn)}\" but needs {Inches(p.RequiredIn)}\" ({p.Governing}).", true));
                p.Governing = "existing pipe, size kept";
            }
            else if (p.ToSize)
            {
                p.FinalIn = SnapToAvailable(p, p.RequiredIn);
                p.Sized = true;
            }
            else
            {
                p.FinalIn = p.DiameterIn;
                if (p.RequiredIn > p.DiameterIn + 0.01)
                    Messages.Add(new NetworkMessage(p,
                        $"Not selected, so not resized: is {Inches(p.DiameterIn)}\" but needs {Inches(p.RequiredIn)}\" ({p.Governing}).", true));
            }

            // Table 710.1(2) note b: a 3" stack takes at most 2 water closets per branch interval and 6 in total.
            if (p.Role == DrainRole.Stack && p.Stack != null && p.FinalIn <= 3 + 1e-6 && NextIsNotSameStack(p)
                && (p.Stack.WaterClosets > 6 || p.Stack.MaxIntervalWaterClosets > 2))
                Messages.Add(new NetworkMessage(p,
                    $"3\" stack with {p.Stack.WaterClosets} water closets ({p.Stack.MaxIntervalWaterClosets} in one branch interval); " +
                    "check Table 710.1(2) note b (max 2 per interval, 6 on the stack).", true));

            if (!p.IsVertical && p.Role != DrainRole.Unloaded)
            {
                double min = _rules.MinSlopeInPerFt(p.FinalIn);
                if (p.SlopeInPerFt + 1e-4 < min)
                    Messages.Add(new NetworkMessage(p,
                        $"Slope {p.SlopeInPerFt:0.###}\"/ft is below the {min:0.###}\"/ft minimum for {Inches(p.FinalIn)}\" pipe (IPC 704.1).", false));
            }
        }

        /// <summary>True for the lowest pipe of a stack, so stack-wide checks are reported once.</summary>
        private static bool NextIsNotSameStack(NetNode p)
        {
            var below = DrainageNetwork.NextPipeDown(p);
            return below == null || below.Stack != p.Stack;
        }

        private double SnapToAvailable(NetNode p, double required)
        {
            if (p.AvailableSizesIn.Count == 0) return required;
            foreach (var s in p.AvailableSizesIn.OrderBy(s => s))
            {
                if (s + 0.01 < required) continue;
                if (s > required + 0.01)
                    p.Governing += $"; {Inches(required)}\" not in pipe type, next size up used";
                return s;
            }
            Messages.Add(new NetworkMessage(p,
                $"Needs {Inches(required)}\" but the pipe type's largest size is {Inches(p.AvailableSizesIn.Max())}\".", true));
            return required;
        }

        private double RoundUpToNominal(double inches)
        {
            foreach (var s in _rules.NominalSizesIn)
                if (s + 1e-6 >= inches) return s;
            return inches;
        }

        private static string Describe(NetNode terminal) =>
            string.IsNullOrEmpty(terminal.Name) ? "fixture" : $"'{terminal.Name}'";

        public static string Inches(double d) => d.ToString("0.##");
    }
}
