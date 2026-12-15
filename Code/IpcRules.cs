using System;
using System.Collections.Generic;
using System.Linq;

namespace SanitaryPipeSizing.Code
{
    /// <summary>
    /// International Plumbing Code drainage sizing.
    /// The values below are the same in IPC 2015, 2018, 2021, 2024 and 2027 (checked 2026-12-09).
    /// Every value must still be checked against the adopted edition and local amendments before use.
    /// </summary>
    public class IpcRules : ICodeRules
    {
        public IpcRules(string edition = "2027")
        {
            Name = "IPC " + edition;
        }

        public string Name { get; }

        private static readonly double[] Sizes = { 1.25, 1.5, 2, 2.5, 3, 4, 5, 6, 8, 10, 12, 15 };
        public IReadOnlyList<double> NominalSizesIn => Sizes;

        // Table 710.1(2) Horizontal fixture branches and stacks (max DFU).
        // Columns: total for horizontal branch | one branch interval | stack, 3 branch intervals or less | stack, more than 3 intervals.
        // null = not permitted / not listed.
        private static readonly (double Size, double? Branch, double? OneInterval, double? Stack3, double? StackMore)[] Table710_1_2 =
        {
            (1.5,  3,    2,    4,    8),
            (2,    6,    6,    10,   24),
            (2.5,  12,   9,    20,   42),
            (3,    20,   20,   48,   72),
            (4,    160,  90,   240,  500),
            (5,    360,  200,  540,  1100),
            (6,    620,  350,  960,  1900),
            (8,    1400, 600,  2200, 3600),
            (10,   2500, 1000, 3800, 5600),
            (12,   3900, 1500, 6000, 8400),
            (15,   7000, null, null, null),
        };

        // Table 710.1(1) Building drains and sewers (max DFU) by slope 1/16, 1/8, 1/4, 1/2 in/ft.
        private static readonly double[] DrainSlopes = { 1.0 / 16, 1.0 / 8, 1.0 / 4, 1.0 / 2 };
        private static readonly (double Size, double?[] BySlope)[] Table710_1_1 =
        {
            (1.25, new double?[] { null, null, 1,     1 }),
            (1.5,  new double?[] { null, null, 3,     3 }),
            (2,    new double?[] { null, null, 21,    26 }),
            (2.5,  new double?[] { null, null, 24,    31 }),
            (3,    new double?[] { null, 36,   42,    50 }),
            (4,    new double?[] { null, 180,  216,   250 }),
            (5,    new double?[] { null, 390,  480,   575 }),
            (6,    new double?[] { null, 700,  840,   1000 }),
            (8,    new double?[] { 1400, 1600, 1920,  2300 }),
            (10,   new double?[] { 2500, 2900, 3500,  4200 }),
            (12,   new double?[] { 3900, 4600, 5600,  6700 }),
            (15,   new double?[] { 7000, 8300, 10000, 12000 }),
        };

        // Table 912.3 Wet vent size (max DFU).
        private static readonly (double Size, double Dfu)[] Table912_3 =
        {
            (1.5, 1), (2, 4), (2.5, 6), (3, 12),
        };

        public SizeResult HorizontalBranch(double dfu)
        {
            foreach (var row in Table710_1_2)
                if (row.Branch.HasValue && dfu <= row.Branch.Value + 1e-9)
                    return new SizeResult(row.Size, "IPC Table 710.1(2), horizontal fixture branch");
            return new SizeResult(Table710_1_2.Last().Size, "IPC Table 710.1(2), horizontal fixture branch", true);
        }

        public SizeResult BuildingDrain(double dfu, double slopeInPerFt)
        {
            foreach (var row in Table710_1_1)
            {
                // A pipe laid flatter than 704.1 allows is sized as if laid at the minimum; the slope check flags it.
                double slope = Math.Max(slopeInPerFt, MinSlopeInPerFt(row.Size));
                int col = SlopeColumn(slope);
                if (col < 0) continue;
                var capacity = row.BySlope[col];
                if (capacity.HasValue && dfu <= capacity.Value + 1e-9)
                    return new SizeResult(row.Size, $"IPC Table 710.1(1), building drain at {FormatSlope(DrainSlopes[col])}/ft");
            }
            return new SizeResult(Table710_1_1.Last().Size, "IPC Table 710.1(1), building drain", true);
        }

        public SizeResult Stack(double totalDfu, int branchIntervals, double maxIntervalDfu)
        {
            bool tall = branchIntervals > 3;
            string column = tall ? "stack, more than 3 branch intervals" : "stack, 3 branch intervals or less";
            foreach (var row in Table710_1_2)
            {
                var stackLimit = tall ? row.StackMore : row.Stack3;
                if (!stackLimit.HasValue || !row.OneInterval.HasValue) continue;
                if (totalDfu <= stackLimit.Value + 1e-9 && maxIntervalDfu <= row.OneInterval.Value + 1e-9)
                    return new SizeResult(row.Size, $"IPC Table 710.1(2), {column}");
            }
            return new SizeResult(12, $"IPC Table 710.1(2), {column}", true);
        }

        public SizeResult WetVent(double dfu)
        {
            foreach (var row in Table912_3)
                if (dfu <= row.Dfu + 1e-9)
                    return new SizeResult(row.Size, "IPC Table 912.3, wet vent");
            return new SizeResult(Table912_3.Last().Size, "IPC Table 912.3, wet vent", true);
        }

        // Table 704.1 Minimum slope of horizontal drainage piping.
        public double MinSlopeInPerFt(double diameterIn)
        {
            if (diameterIn <= 2.5 + 1e-9) return 0.25;
            if (diameterIn <= 6 + 1e-9) return 0.125;
            return 0.0625;
        }

        public double MinBuildingDrainWithWaterClosetIn => 3;
        public string MinBuildingDrainWithWaterClosetClause => "IPC Table 710.1(1) note a, building drain serving a water closet";
        public double StackMinFractionOfLargest => 0.5;
        public string StackReductionClause => "IPC 710.1.1, stack not less than half its largest size";
        public string NoReductionClause => "IPC 704.2, no reduction in direction of flow";
        public double BranchIntervalHeightFt => 8;

        /// <summary>Index of the steepest table column not steeper than the pipe, or -1 if flatter than 1/16".</summary>
        private static int SlopeColumn(double slopeInPerFt)
        {
            int col = -1;
            for (int i = 0; i < DrainSlopes.Length; i++)
                if (slopeInPerFt + 1e-4 >= DrainSlopes[i]) col = i;
            return col;
        }

        private static string FormatSlope(double s)
        {
            if (Math.Abs(s - 0.0625) < 1e-6) return "1/16\"";
            if (Math.Abs(s - 0.125) < 1e-6) return "1/8\"";
            if (Math.Abs(s - 0.25) < 1e-6) return "1/4\"";
            return "1/2\"";
        }
    }
}
