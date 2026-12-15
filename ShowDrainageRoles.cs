using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using SanitaryPipeSizing.Code;
using SanitaryPipeSizing.Network;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SanitaryPipeSizing
{
    /// <summary>
    /// Colours every pipe of the selected sanitary system(s) in the active view by the role the tool gave it,
    /// without resizing anything. Use it to check the tool reads the system the way a designer would.
    /// Undo (Ctrl+Z) removes the colours.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class ShowDrainageRoles : IExternalCommand
    {
        private static readonly Dictionary<DrainRole, Color> RoleColors = new Dictionary<DrainRole, Color>
        {
            { DrainRole.FixtureDrain,        new Color(0, 160, 255) },   // light blue
            { DrainRole.HorizontalBranch,    new Color(0, 170, 0) },     // green
            { DrainRole.BranchDrop,          new Color(0, 110, 60) },    // dark green
            { DrainRole.Stack,               new Color(220, 0, 0) },     // red
            { DrainRole.StackOffset,         new Color(255, 140, 0) },   // orange
            { DrainRole.BuildingDrain,       new Color(120, 0, 180) },   // purple
            { DrainRole.BuildingDrainBranch, new Color(230, 0, 200) },   // magenta
            { DrainRole.Unloaded,            new Color(150, 150, 150) }, // grey
            { DrainRole.Unknown,             new Color(0, 0, 0) },
        };
        private static readonly Color WetVentColor = new Color(255, 215, 0); // yellow

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            Document doc = uidoc.Document;
            View view = doc.ActiveView;

            if (uidoc.Selection.GetElementIds().Count == 0)
            {
                TaskDialog.Show("Show Drainage Roles", "Select any pipe, fitting or fixture in a sanitary system, then run again.");
                return Result.Cancelled;
            }
            if (!view.AreGraphicsOverridesAllowed())
            {
                TaskDialog.Show("Show Drainage Roles", "The active view does not allow graphic overrides. Open a plan, section or 3D view.");
                return Result.Cancelled;
            }

            var rules = new IpcRules();
            var report = new SizingReport { CodeName = rules.Name };
            var networks = SanitaryPipeSizer.Analyse(uidoc, SizingScope.WholeSystem, rules, report);
            var pipes = networks.SelectMany(n => n.Pipes).Where(p => p.Reached).ToList();

            var solidFill = new FilteredElementCollector(doc)
                .OfClass(typeof(FillPatternElement))
                .Cast<FillPatternElement>()
                .FirstOrDefault(f => f.GetFillPattern().IsSolidFill);

            using (var tx = new Transaction(doc, "Show Drainage Roles"))
            {
                tx.Start();
                foreach (var p in pipes)
                {
                    var color = p.IsWetVent ? WetVentColor : RoleColors[p.Role];
                    var ogs = new OverrideGraphicSettings();
                    ogs.SetProjectionLineColor(color);
                    ogs.SetProjectionLineWeight(p.IsWetVent ? 9 : 6);
                    if (solidFill != null)
                    {
                        ogs.SetSurfaceForegroundPatternId(solidFill.Id);
                        ogs.SetSurfaceForegroundPatternColor(color);
                    }
                    view.SetElementOverrides((ElementId)p.Source, ogs);
                }
                tx.Commit();
            }

            var sb = new StringBuilder();
            sb.AppendLine($"{pipes.Count} pipes in {networks.Count} system(s): {RoleSummary(pipes)}");
            sb.AppendLine();
            sb.AppendLine("Blue fixture drain · Green horizontal branch · Dark green branch drop · Red stack");
            sb.AppendLine("Orange stack offset · Purple building drain · Magenta building drain branch");
            sb.AppendLine("Yellow (thick) wet vent · Grey no load");
            sb.AppendLine();
            sb.AppendLine($"Outlet(s): {string.Join(", ", report.Outlets)}");
            foreach (var net in networks)
            {
                foreach (var g in net.StackGroups)
                    sb.AppendLine($"Stack from {g.ZMin:0.0}' to {g.ZMax:0.0}': {g.BranchIntervals} branch interval(s), {g.BaseDfu:0.#} DFU at base");
            }
            if (report.Issues.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine($"Needs review ({report.Issues.Count}):");
                foreach (var i in report.Issues.Take(10)) sb.AppendLine($"  • [{i.ElementId}] {i.Message}");
            }
            sb.AppendLine();
            sb.AppendLine("Nothing was resized. Ctrl+Z removes the colours. To force a role, fill the pipe's");
            sb.AppendLine($"\"{NetworkBuilder.RoleParameterName}\" text parameter (e.g. Stack, Building Drain, Branch, Wet Vent).");

            new TaskDialog("Show Drainage Roles") { MainInstruction = "Pipes coloured by role", MainContent = sb.ToString() }.Show();
            return Result.Succeeded;
        }

        private static string RoleSummary(List<NetNode> pipes)
        {
            var parts = pipes.GroupBy(p => p.Role).OrderBy(g => (int)g.Key)
                .Select(g => $"{DrainRoleNames.ToText(g.Key)} {g.Count()}").ToList();
            int wet = pipes.Count(p => p.IsWetVent);
            if (wet > 0) parts.Add($"wet vent {wet}");
            return string.Join(", ", parts);
        }
    }
}
