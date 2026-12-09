using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;

namespace SanitaryPipeSizing
{
    [Transaction(TransactionMode.Manual)]
    public class SizeSanitaryPipes : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            Document doc = uidoc.Document;

            SizingReport report = SanitaryPipeSizer.SizeSelectedSanitaryPipes(uidoc, doc);

            var dialog = new TaskDialog("Sanitary Pipe Sizing")
            {
                MainInstruction = $"Finished sizing {report.PipesSized} sanitary pipe(s).",
                MainContent = report.ToSummaryText()
            };
            dialog.Show();

            return Result.Succeeded;
        }
    }
}