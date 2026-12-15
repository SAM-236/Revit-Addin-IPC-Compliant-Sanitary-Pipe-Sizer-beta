using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SanitaryPipeSizing
{
    /// <summary>
    /// Brings pipe fittings (and inline pipe accessories) back in line with the pipes they connect to
    /// after those pipes have been resized.
    ///
    /// This class knows nothing about plumbing codes: it only matches fitting connectors to the
    /// actual size of the connected pipe, so the same pass can be reused for sanitary, vent and storm.
    ///
    /// Must be called inside an open Transaction.
    /// </summary>
    public static class FittingResizer
    {
        // Revit internal units are feet. 0.001 ft is about 1/80", well under any nominal size step.
        private const double Tolerance = 0.001;

        /// <summary>
        /// Resize every fitting connected to the given pipes so each fitting connector matches its pipe.
        /// Where one fitting size cannot fit all its pipes (e.g. an elbow between a 3" and a 4" pipe),
        /// the fitting takes the larger size and a transition is inserted on the smaller side.
        /// </summary>
        public static void ResizeConnectedFittings(Document doc, IEnumerable<Pipe> pipes, SizingReport report,
            bool insertTransitions = true)
        {
            var fittings = CollectConnectedFittings(pipes);

            foreach (var fitting in fittings)
            {
                // A fitting may have been deleted by Revit while handling a neighbour.
                if (!fitting.IsValidObject) continue;
                report.CheckedFittingIds.Add(fitting.Id);
                ResizeFitting(doc, fitting, report, insertTransitions);
            }
        }

        /// <summary>
        /// Distinct fittings / accessories that are directly connected to any of the pipes.
        /// </summary>
        private static List<FamilyInstance> CollectConnectedFittings(IEnumerable<Pipe> pipes)
        {
            var result = new Dictionary<ElementId, FamilyInstance>();
            foreach (var pipe in pipes)
            {
                foreach (Connector conn in pipe.ConnectorManager.Connectors)
                {
                    if (!conn.IsConnected) continue;
                    foreach (Connector other in conn.AllRefs)
                    {
                        if (other.Owner is FamilyInstance fi && IsInlinePart(fi) && !result.ContainsKey(fi.Id))
                            result.Add(fi.Id, fi);
                    }
                }
            }
            return result.Values.ToList();
        }

        internal static bool IsInlinePart(FamilyInstance fi)
        {
            if (fi.MEPModel?.ConnectorManager == null) return false;
            var cat = fi.Category?.Id;
            if (cat == null) return false;
            return cat == new ElementId(BuiltInCategory.OST_PipeFitting)
                || cat == new ElementId(BuiltInCategory.OST_PipeAccessory);
        }

        private static void ResizeFitting(Document doc, FamilyInstance fitting, SizingReport report, bool insertTransitions)
        {
            // 1. Work out the size each fitting connector should be, from the pipe it connects to.
            var targets = new List<(Connector FittingConn, Connector PipeConn, double Radius)>();
            foreach (Connector fc in fitting.MEPModel.ConnectorManager.Connectors)
            {
                if (fc.ConnectorType != ConnectorType.End || fc.Shape != ConnectorProfileType.Round) continue;
                var pipeConn = GetConnectedPipeConnector(fc);
                if (pipeConn == null) continue; // open end, or connected to another fitting/equipment
                targets.Add((fc, pipeConn, pipeConn.Radius));
            }

            if (targets.Count == 0) return;
            if (targets.All(t => Math.Abs(t.FittingConn.Radius - t.Radius) < Tolerance)) return; // already matches

            // 2. Set connector radii, smallest first. Many families tie several connectors to one
            //    size parameter (both ends of an elbow, the run of a tee/wye); setting smallest first
            //    means the largest size wins on shared parameters, which is the safe direction.
            bool changed = false;
            foreach (var t in targets.OrderBy(t => t.Radius))
            {
                if (Math.Abs(t.FittingConn.Radius - t.Radius) < Tolerance) continue;
                try
                {
                    t.FittingConn.Radius = t.Radius;
                    changed = true;
                }
                catch (Exception ex)
                {
                    report.AddIssue(fitting.Id,
                        $"{Describe(fitting)}: could not set connector to {ToInches(t.Radius)}\" ({ex.Message})");
                }
            }

            doc.Regenerate();
            if (changed) report.ResizedFittingIds.Add(fitting.Id);

            // 3. Any connector still not matching its pipe needs a transition (or a person).
            foreach (var t in targets)
            {
                if (!fitting.IsValidObject) return;
                double actual = t.FittingConn.Radius;
                if (Math.Abs(actual - t.Radius) < Tolerance) continue;

                bool fittingIsLarger = actual > t.Radius;
                if (insertTransitions && fittingIsLarger && TryInsertTransition(doc, t.FittingConn, t.PipeConn))
                {
                    report.TransitionsAdded++;
                    continue;
                }

                report.AddIssue(fitting.Id,
                    $"{Describe(fitting)}: connector is {ToInches(actual)}\" but pipe {t.PipeConn.Owner.Id} is {ToInches(t.Radius)}\"" +
                    (fittingIsLarger ? " (transition could not be added)" : " (fitting family may not support this size)"));
            }
        }

        /// <summary>
        /// Disconnects the pipe from the fitting and places a transition between them.
        /// Runs in a sub-transaction so a failure leaves the model as it was.
        /// </summary>
        private static bool TryInsertTransition(Document doc, Connector fittingConn, Connector pipeConn)
        {
            using (var sub = new SubTransaction(doc))
            {
                sub.Start();
                try
                {
                    fittingConn.DisconnectFrom(pipeConn);
                    var transition = doc.Create.NewTransitionFitting(fittingConn, pipeConn);
                    if (transition == null)
                    {
                        sub.RollBack();
                        return false;
                    }
                    doc.Regenerate();
                    sub.Commit();
                    return true;
                }
                catch (Exception)
                {
                    sub.RollBack();
                    return false;
                }
            }
        }

        /// <summary>The pipe connector this fitting connector is joined to, if it is joined to a pipe.</summary>
        private static Connector GetConnectedPipeConnector(Connector fittingConn)
        {
            if (!fittingConn.IsConnected) return null;
            foreach (Connector other in fittingConn.AllRefs)
            {
                if (other.Owner is Pipe && other.ConnectorType == ConnectorType.End)
                    return other;
            }
            return null;
        }

        /// <summary>
        /// Final check across the given pipes: lists every pipe end whose connected fitting still
        /// does not match. Call after all resizing is done.
        /// </summary>
        public static void VerifyConnections(IEnumerable<Pipe> pipes, SizingReport report)
        {
            var alreadyReported = new HashSet<ElementId>(report.Issues.Select(i => i.ElementId));
            foreach (var pipe in pipes)
            {
                if (!pipe.IsValidObject) continue;
                foreach (Connector pc in pipe.ConnectorManager.Connectors)
                {
                    if (!pc.IsConnected || pc.ConnectorType != ConnectorType.End) continue;
                    foreach (Connector other in pc.AllRefs)
                    {
                        if (!(other.Owner is FamilyInstance fi) || !IsInlinePart(fi)) continue;
                        if (other.Shape != ConnectorProfileType.Round) continue;
                        if (Math.Abs(other.Radius - pc.Radius) < Tolerance) continue;
                        if (alreadyReported.Contains(fi.Id)) continue;

                        report.AddIssue(fi.Id,
                            $"{Describe(fi)}: still {ToInches(other.Radius)}\" against pipe {pipe.Id} at {ToInches(pc.Radius)}\"");
                        alreadyReported.Add(fi.Id);
                    }
                }
            }
        }

        private static string Describe(FamilyInstance fi)
        {
            string part = (fi.MEPModel as MechanicalFitting)?.PartType.ToString() ?? fi.Category?.Name ?? "Fitting";
            return $"{part} '{fi.Symbol?.FamilyName}'";
        }

        private static string ToInches(double radiusFt) => (radiusFt * 2 * 12).ToString("0.##");
    }
}
