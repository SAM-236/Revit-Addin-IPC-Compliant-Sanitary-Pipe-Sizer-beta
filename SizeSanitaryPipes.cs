using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace SanitaryPipeSizing
{
    /// <summary>Resizes the selected sanitary pipes, using the whole connected system for loads and flow.</summary>
    [Transaction(TransactionMode.Manual)]
    public class SizeSanitaryPipes : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
            => SizingCommand.Run(commandData, SizingScope.SelectedPipes);
    }

    /// <summary>Resizes every pipe in the sanitary system(s) that the selection touches.</summary>
    [Transaction(TransactionMode.Manual)]
    public class SizeSanitarySystem : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
            => SizingCommand.Run(commandData, SizingScope.WholeSystem);
    }

    internal static class SizingCommand
    {
        public static Result Run(ExternalCommandData commandData, SizingScope scope)
        {
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            if (uidoc.Selection.GetElementIds().Count == 0)
            {
                TaskDialog.Show("Sanitary Pipe Sizing",
                    scope == SizingScope.WholeSystem
                        ? "Select any pipe, fitting or fixture in the sanitary system(s) to size, then run again."
                        : "Select the sanitary pipes to size, then run again.");
                return Result.Cancelled;
            }

            SizingReport report = SanitaryPipeSizer.Run(uidoc, scope);

            var dialog = new TaskDialog("Sanitary Pipe Sizing")
            {
                MainInstruction = report.Systems == 0
                    ? "No sanitary drainage found in the selection."
                    : $"Resized {report.PipesSized} sanitary pipe(s).",
                MainContent = report.ToSummaryText()
            };
            dialog.Show();

            return Result.Succeeded;
        }
    }
}
