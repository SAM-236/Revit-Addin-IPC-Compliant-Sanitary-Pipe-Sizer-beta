using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using SanitaryPipeSizing.Code;
using SanitaryPipeSizing.Network;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SanitaryPipeSizing
{
    public enum SizingScope
    {
        /// <summary>Resize only the selected pipes; the rest of the system is read for loads and checks.</summary>
        SelectedPipes,
        /// <summary>Resize every pipe in the drainage system(s) the selection touches.</summary>
        WholeSystem,
    }

    /// <summary>What to do with existing-phase pipes that would be resized.</summary>
    public enum ExistingPipeChoice
    {
        KeepSize,
        SizeAnyway,
        Cancel,
    }

    public static class SanitaryPipeSizer
    {
        /// <summary>
        /// Reads the whole connected drainage system around the selection, works out flow direction and the
        /// role of every pipe (fixture drain, branch, stack, building drain, wet vent ...), sizes from upstream
        /// to downstream, then resizes the fittings to match.
        /// </summary>
        /// <param name="askAboutExisting">
        /// Called with the number of existing-phase pipes in the sizing scope, if any. Returning SizeAnyway sizes
        /// them like new pipes (useful while modelling); KeepSize leaves them as they are; Cancel stops the run.
        /// Null keeps their size without asking.
        /// </param>
        public static SizingReport Run(UIDocument uidoc, SizingScope scope, ICodeRules rules = null,
            Func<int, ExistingPipeChoice> askAboutExisting = null)
        {
            var doc = uidoc.Document;
            rules = rules ?? new IpcRules();
            var report = new SizingReport { CodeName = rules.Name };

            var networks = Analyse(uidoc, scope, rules, report);
            if (networks.Count == 0) return report;

            var existing = networks.SelectMany(n => n.Pipes).Where(p => p.ToSize && p.IsExisting).ToList();
            if (existing.Count > 0 && askAboutExisting != null)
            {
                var choice = askAboutExisting(existing.Count);
                if (choice == ExistingPipeChoice.Cancel)
                {
                    report.Cancelled = true;
                    return report;
                }
                if (choice == ExistingPipeChoice.SizeAnyway)
                {
                    foreach (var p in existing) p.IsExisting = false;
                    report.ExistingPipesSizedAnyway = existing.Count;
                }
            }

            var sizer = new NetworkSizer(rules);
            foreach (var net in networks) sizer.Size(net);
            AddMessages(report, sizer.Messages);

            var allPipes = networks.SelectMany(n => n.Pipes).Where(p => p.Reached).ToList();
            foreach (var p in allPipes) report.Pipes.Add(PipeResult.From(p));

            using (var tx = new Transaction(doc, "Size Sanitary Pipes"))
            {
                var failureOptions = tx.GetFailureHandlingOptions();
                failureOptions.SetFailuresPreprocessor(new WarningCollector(report));
                tx.SetFailureHandlingOptions(failureOptions);
                tx.Start();

                var targets = new Dictionary<ElementId, double>(); // pipe id -> diameter (ft)
                var changedPipes = new List<Pipe>();

                foreach (var node in allPipes.Where(p => p.Sized))
                {
                    var id = (ElementId)node.Source;
                    if (!(doc.GetElement(id) is Pipe pipe)) continue;
                    report.PipesChecked++;

                    double targetFt = node.FinalIn / 12.0;
                    var diaParam = pipe.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);
                    if (diaParam == null || diaParam.IsReadOnly)
                    {
                        report.AddIssue(id, $"Pipe diameter is read-only (in a group or locked?); needs {NetworkSizer.Inches(node.FinalIn)}\".");
                        continue;
                    }
                    if (Math.Abs(diaParam.AsDouble() - targetFt) < 0.001) continue;

                    try
                    {
                        diaParam.Set(targetFt);
                        targets[id] = targetFt;
                        changedPipes.Add(pipe);
                        report.PipesSized++;
                    }
                    catch (Exception ex)
                    {
                        report.AddIssue(id, $"Could not set {NetworkSizer.Inches(node.FinalIn)}\": {ex.Message}");
                    }
                }

                // Resize fittings to match the resized pipes.
                if (changedPipes.Count > 0)
                {
                    doc.Regenerate();

                    // Resizing a fitting can push its size onto the pipes it connects to, so the pipe
                    // sizes are put back afterwards and the fittings checked a second time.
                    FittingResizer.ResizeConnectedFittings(doc, changedPipes, report);
                    if (ReapplyPipeDiameters(changedPipes, targets))
                    {
                        doc.Regenerate();
                        FittingResizer.ResizeConnectedFittings(doc, changedPipes, report);
                        ReapplyPipeDiameters(changedPipes, targets);
                        doc.Regenerate();
                    }

                    FittingResizer.VerifyConnections(changedPipes, report);
                }

                tx.Commit();
            }

            return report;
        }

        /// <summary>
        /// Builds and classifies the drainage network(s) around the current selection without changing anything.
        /// </summary>
        public static List<DrainageNetwork> Analyse(UIDocument uidoc, SizingScope scope, ICodeRules rules, SizingReport report)
        {
            var doc = uidoc.Document;
            var seeds = uidoc.Selection.GetElementIds().Select(id => doc.GetElement(id)).Where(e => e != null).ToList();
            var builder = new NetworkBuilder(doc);
            var networks = builder.Build(seeds, scope == SizingScope.WholeSystem);
            var levels = builder.LevelElevations();

            foreach (var net in networks)
            {
                net.Analyse(levels, rules.BranchIntervalHeightFt);
                AddMessages(report, net.Messages);
                if (net.Outlet != null)
                    report.Outlets.Add((ElementId)net.Outlet.Source);
            }

            report.Systems = networks.Count;
            report.PipesInNetwork = networks.Sum(n => n.Pipes.Count());
            report.PipesSelected = networks.Sum(n => n.Pipes.Count(p => p.ToSize));
            return networks;
        }

        private static void AddMessages(SizingReport report, IEnumerable<NetworkMessage> messages)
        {
            foreach (var m in messages)
            {
                var id = (ElementId)m.Node.Source;
                if (m.NeedsReview) report.AddIssue(id, m.Text);
                else report.AddNote(id, m.Text);
            }
        }

        /// <summary>
        /// Puts back any pipe diameter that changed while fittings were being resized.
        /// Returns true if any pipe had to be corrected.
        /// </summary>
        private static bool ReapplyPipeDiameters(IEnumerable<Pipe> pipes, Dictionary<ElementId, double> targets)
        {
            bool corrected = false;
            foreach (var pipe in pipes)
            {
                if (!pipe.IsValidObject || !targets.TryGetValue(pipe.Id, out double target)) continue;
                var diaParam = pipe.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);
                if (diaParam == null || diaParam.IsReadOnly) continue;
                if (Math.Abs(diaParam.AsDouble() - target) < 0.001) continue;
                diaParam.Set(target);
                corrected = true;
            }
            return corrected;
        }
    }
}
