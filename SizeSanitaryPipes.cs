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

            SizingReport report = SanitaryPipeSizer.Run(uidoc, scope, askAboutExisting: AskAboutExisting);
            if (report.Cancelled) return Result.Cancelled;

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

        private static ExistingPipeChoice AskAboutExisting(int count)
        {
            var dialog = new TaskDialog("Sanitary Pipe Sizing")
            {
                MainIcon = TaskDialogIcon.TaskDialogIconWarning,
                MainInstruction = $"{count} pipe(s) to size are in an existing phase.",
                MainContent = "Existing pipes normally keep their size; any that are too small are listed for review. " +
                              "If you are using the tool to speed up modelling existing work, you can size them anyway.",
                CommonButtons = TaskDialogCommonButtons.Cancel,
                DefaultButton = TaskDialogResult.CommandLink1,
            };
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Keep existing pipe sizes",
                "Size only new pipes. Existing pipes are checked, not changed.");
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, "Size existing pipes too",
                "Treat existing-phase pipes like new ones for this run.");

            switch (dialog.Show())
            {
                case TaskDialogResult.CommandLink1: return ExistingPipeChoice.KeepSize;
                case TaskDialogResult.CommandLink2: return ExistingPipeChoice.SizeAnyway;
                default: return ExistingPipeChoice.Cancel;
            }
        }
    }
}
