using Autodesk.Revit.DB;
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
        public int PipesSized { get; set; }
        public HashSet<ElementId> CheckedFittingIds { get; } = new HashSet<ElementId>();
        public HashSet<ElementId> ResizedFittingIds { get; } = new HashSet<ElementId>();
        public int FittingsChecked => CheckedFittingIds.Count;
        public int FittingsResized => ResizedFittingIds.Count;
        public int TransitionsAdded { get; set; }

        /// <summary>Things the tool could not fix on its own, with the element they concern.</summary>
        public List<SizingIssue> Issues { get; } = new List<SizingIssue>();

        /// <summary>Revit warnings raised during the run (collected instead of shown as pop-ups).</summary>
        public List<string> RevitWarnings { get; } = new List<string>();

        public void AddIssue(ElementId id, string message)
        {
            if (Issues.Any(i => i.ElementId == id && i.Message == message)) return;
            Issues.Add(new SizingIssue(id, message));
        }

        public string ToSummaryText(int maxIssues = 15)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Pipes sized: {PipesSized}");
            sb.AppendLine($"Fittings checked: {FittingsChecked}");
            sb.AppendLine($"Fittings resized: {FittingsResized}");
            sb.AppendLine($"Transitions added: {TransitionsAdded}");

            if (Issues.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine($"Needs review ({Issues.Count}):");
                foreach (var issue in Issues.Take(maxIssues))
                    sb.AppendLine($"  • [{issue.ElementId}] {issue.Message}");
                if (Issues.Count > maxIssues)
                    sb.AppendLine($"  … and {Issues.Count - maxIssues} more");
            }

            if (RevitWarnings.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine($"Revit warnings: {RevitWarnings.Distinct().Count()} (first: {RevitWarnings.First()})");
            }

            return sb.ToString();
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
}
