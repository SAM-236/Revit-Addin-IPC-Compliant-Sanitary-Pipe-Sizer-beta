using Autodesk.Revit.DB;

namespace SanitaryPipeSizing
{
    /// <summary>
    /// Collects Revit warnings raised while resizing into the report instead of showing
    /// one pop-up per warning. Errors are left for Revit to handle as normal.
    /// </summary>
    public class WarningCollector : IFailuresPreprocessor
    {
        private readonly SizingReport _report;

        public WarningCollector(SizingReport report)
        {
            _report = report;
        }

        public FailureProcessingResult PreprocessFailures(FailuresAccessor failuresAccessor)
        {
            foreach (FailureMessageAccessor failure in failuresAccessor.GetFailureMessages())
            {
                if (failure.GetSeverity() != FailureSeverity.Warning) continue;
                _report.RevitWarnings.Add(failure.GetDescriptionText());
                failuresAccessor.DeleteWarning(failure);
            }
            return FailureProcessingResult.Continue;
        }
    }
}
