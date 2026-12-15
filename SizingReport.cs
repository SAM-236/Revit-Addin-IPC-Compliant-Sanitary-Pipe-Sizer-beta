using Autodesk.Revit.DB;
using SanitaryPipeSizing.Network;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SanitaryPipeSizing
{
    /// <summary>
    /// Collects what a sizing run changed and anything that needs a person to look at it.
    /// Kept separate from the sizing logic so later outputs (CSV, HTML report) can reuse it.
    /// </summary>
    public class SizingReport
    {
        public string CodeName { get; set; } = "";
        public int Systems { get; set; }
        public int PipesInNetwork { get; set; }
        public int PipesSelected { get; set; }
        public int PipesChecked { get; set; }
        /// <summary>Pipes whose diameter was changed.</summary>
        public int PipesSized { get; set; }
        /// <summary>The user stopped the run before anything changed.</summary>
        public bool Cancelled { get; set; }
        /// <summary>Existing-phase pipes the user chose to size like new ones.</summary>
        public int ExistingPipesSizedAnyway { get; set; }
        public List<ElementId> Outlets { get; } = new List<ElementId>();

        /// <summary>Every pipe in the analysed systems: role, load, old/new size and the rule that set it.</summary>
        public List<PipeResult> Pipes { get; } = new List<PipeResult>();

        public HashSet<ElementId> CheckedFittingIds { get; } = new HashSet<ElementId>();
        public HashSet<ElementId> ResizedFittingIds { get; } = new HashSet<ElementId>();
        public int FittingsChecked => CheckedFittingIds.Count;
        public int FittingsResized => ResizedFittingIds.Count;
        public int TransitionsAdded { get; set; }

        /// <summary>Things the tool could not fix on its own, with the element they concern.</summary>
        public List<SizingIssue> Issues { get; } = new List<SizingIssue>();

        /// <summary>Information worth knowing but not blocking (open ends, flat slopes, DFU differences).</summary>
        public List<SizingIssue> Notes { get; } = new List<SizingIssue>();

        /// <summary>Revit warnings raised during the run (collected instead of shown as pop-ups).</summary>
        public List<string> RevitWarnings { get; } = new List<string>();

        public void AddIssue(ElementId id, string message)
        {
            if (Issues.Any(i => i.ElementId == id && i.Message == message)) return;
            Issues.Add(new SizingIssue(id, message));
        }

        public void AddNote(ElementId id, string message)
        {
            if (Notes.Any(i => i.ElementId == id && i.Message == message)) return;
            Notes.Add(new SizingIssue(id, message));
        }

        public string RoleSummary()
        {
            var parts = Pipes
                .GroupBy(p => p.Role)
                .OrderBy(g => (int)g.Key)
                .Select(g => $"{DrainRoleNames.ToText(g.Key)} {g.Count()}")
                .ToList();
            int wet = Pipes.Count(p => p.WetVent);
            if (wet > 0) parts.Add($"wet vent {wet}");
            return string.Join(", ", parts);
        }

        public string ToSummaryText(int maxIssues = 15)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Code: {CodeName}");
            sb.AppendLine($"Systems found: {Systems} ({PipesInNetwork} pipes, {PipesSelected} to size)");
            if (Pipes.Count > 0) sb.AppendLine($"Pipe roles: {RoleSummary()}");
            int existing = Pipes.Count(p => p.Existing);
            if (existing > 0) sb.AppendLine($"Existing-phase pipes kept at their size: {existing}");
            if (ExistingPipesSizedAnyway > 0) sb.AppendLine($"Existing-phase pipes sized anyway (your choice): {ExistingPipesSizedAnyway}");
            sb.AppendLine($"Pipes resized: {PipesSized} of {PipesChecked} checked");
            sb.AppendLine($"Fittings checked: {FittingsChecked}, resized: {FittingsResized}, transitions added: {TransitionsAdded}");

            if (Issues.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine($"Needs review ({Issues.Count}):");
                foreach (var issue in Issues.Take(maxIssues))
                    sb.AppendLine($"  • [{issue.ElementId}] {issue.Message}");
                if (Issues.Count > maxIssues)
                    sb.AppendLine($"  … and {Issues.Count - maxIssues} more");
            }

            if (Notes.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine($"Notes ({Notes.Count}):");
                foreach (var group in Notes.GroupBy(n => NoteKind(n.Message)).OrderByDescending(g => g.Count()))
                    sb.AppendLine($"  • {group.Count()} × {group.Key} (first: [{group.First().ElementId}])");
            }

            if (RevitWarnings.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine($"Revit warnings: {RevitWarnings.Distinct().Count()} (first: {RevitWarnings.First()})");
            }

            return sb.ToString();
        }

        /// <summary>Groups notes by their kind so the dialog stays short.</summary>
        private static string NoteKind(string message)
        {
            if (message.StartsWith("Slope")) return "slope below IPC 704.1 minimum";
            if (message.StartsWith("Open drain end")) return "open drain end";
            if (message.StartsWith("Revit shows")) return "Revit DFU differs from connected fixtures";
            return message;
        }
    }

    public class SizingIssue
    {
        public SizingIssue(ElementId elementId, string message)
        {
            ElementId = elementId;
            Message = message;
        }

        public ElementId ElementId { get; }
        public string Message { get; }
    }

    /// <summary>One pipe's result. This is what the CSV / HTML report will be built from.</summary>
    public class PipeResult
    {
        public ElementId Id { get; set; }
        public DrainRole Role { get; set; }
        public bool WetVent { get; set; }
        public bool RoleFromParameter { get; set; }
        public bool Vertical { get; set; }
        public double Dfu { get; set; }
        public double RevitDfu { get; set; }
        public int Fixtures { get; set; }
        public int WaterClosets { get; set; }
        public double SlopeInPerFt { get; set; }
        public double OldDiameterIn { get; set; }
        public double RequiredIn { get; set; }
        public double NewDiameterIn { get; set; }
        public string Governing { get; set; }
        public bool Selected { get; set; }
        public bool Existing { get; set; }
        public int StackBranchIntervals { get; set; }

        public static PipeResult From(NetNode p) => new PipeResult
        {
            Id = (ElementId)p.Source,
            Role = p.Role,
            WetVent = p.IsWetVent,
            RoleFromParameter = p.RoleFromParameter,
            Vertical = p.IsVertical,
            Dfu = p.DesignDfu,
            RevitDfu = p.RevitDfu,
            Fixtures = p.FixtureCount,
            WaterClosets = p.WaterClosets,
            SlopeInPerFt = p.SlopeInPerFt,
            OldDiameterIn = p.DiameterIn,
            RequiredIn = p.RequiredIn,
            NewDiameterIn = p.FinalIn,
            Governing = p.Governing,
            Selected = p.ToSize,
            Existing = p.IsExisting,
            StackBranchIntervals = p.Stack?.BranchIntervals ?? 0,
        };
    }
}
