using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SanitaryPipeSizing.Network
{
    /// <summary>
    /// Reads the sanitary drainage system(s) around the selected elements from Revit by following
    /// connectors, and turns them into <see cref="DrainageNetwork"/>s.
    ///
    /// - Pipes in a Sanitary system, and the fittings / inline accessories between them, are followed.
    /// - Vent piping is not followed; an element touching vent piping is marked as having a vent connection.
    /// - Fixtures and equipment are end points: their drain connector gives the load (fixture units) and
    ///   the minimum size of the pipe connected to them. Other systems (domestic water etc.) are ignored.
    /// Read-only: no transaction needed.
    /// </summary>
    public class NetworkBuilder
    {
        /// <summary>Optional pipe text parameter a person can fill to force a role, e.g. "Stack" or "Branch, Wet Vent".</summary>
        public const string RoleParameterName = "Sanitary Role";

        private enum SystemKind { Sanitary, Vent, Other, Unknown }

        private static readonly Regex WaterClosetName =
            new Regex(@"water\s*closet|toilet|\bwc\b|\bw\.c\.", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly Document _doc;
        private readonly Dictionary<ElementId, NetNode> _nodes = new Dictionary<ElementId, NetNode>();
        private readonly List<NetNode> _all = new List<NetNode>();

        private readonly HashSet<ElementId> _existingPhases;

        /// <param name="view">Its phase decides which pipes are existing; defaults to the active view.</param>
        public NetworkBuilder(Document doc, View view = null)
        {
            _doc = doc;
            _existingPhases = FindExistingPhases(doc, view ?? doc.ActiveView);
        }

        /// <summary>
        /// Phases whose pipes count as existing: any phase before the view's phase, and any phase whose name
        /// contains "existing". Pipes created in them keep their size.
        /// </summary>
        private static HashSet<ElementId> FindExistingPhases(Document doc, View view)
        {
            var result = new HashSet<ElementId>();
            var viewPhase = view?.get_Parameter(BuiltInParameter.VIEW_PHASE)?.AsElementId();
            bool beforeViewPhase = viewPhase != null && viewPhase != ElementId.InvalidElementId;
            foreach (Phase phase in doc.Phases)
            {
                if (beforeViewPhase && phase.Id == viewPhase) beforeViewPhase = false;
                if (beforeViewPhase || phase.Name.IndexOf("existing", StringComparison.OrdinalIgnoreCase) >= 0)
                    result.Add(phase.Id);
            }
            return result;
        }

        /// <summary>
        /// Builds every drainage system that touches the seeds. Seeds can be pipes, fittings, fixtures or equipment.
        /// Selected sanitary pipes are marked to be sized; with <paramref name="sizeWholeSystem"/> every pipe is.
        /// </summary>
        public List<DrainageNetwork> Build(IEnumerable<Element> seeds, bool sizeWholeSystem)
        {
            var queue = new Queue<Element>();
            var selectedPipes = new HashSet<ElementId>();

            foreach (var e in seeds)
            {
                if (e is Pipe pipe)
                {
                    if (GetSystemKind(pipe) == SystemKind.Vent || GetSystemKind(pipe) == SystemKind.Other) continue;
                    selectedPipes.Add(pipe.Id);
                }
                else if (!(e is FamilyInstance fi) || GetConnectorManager(fi) == null)
                {
                    continue;
                }

                if (_nodes.ContainsKey(e.Id)) continue;
                if (GetOrAdd(e) != null) queue.Enqueue(e);
            }

            while (queue.Count > 0)
                Expand(queue.Dequeue(), queue);

            foreach (var n in _all.Where(n => n.IsPipe))
                n.ToSize = sizeWholeSystem || selectedPipes.Contains((ElementId)n.Source);

            return DrainageNetwork.SplitIntoSystems(_all);
        }

        /// <summary>Level elevations in model coordinates (feet), used to tell stacks from short drops.</summary>
        public List<double> LevelElevations()
        {
            return new FilteredElementCollector(_doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .Select(l => l.ProjectElevation)
                .Distinct()
                .OrderBy(z => z)
                .ToList();
        }

        private void Expand(Element e, Queue<Element> queue)
        {
            var node = _nodes[e.Id];
            var cm = GetConnectorManager(e);
            if (cm == null) return;

            foreach (Connector c in cm.Connectors)
            {
                if (c.Domain != Domain.DomainPiping) continue;
                if (c.ConnectorType != ConnectorType.End && c.ConnectorType != ConnectorType.Curve) continue;
                if (node.IsTerminal)
                {
                    if (!IsSanitaryConnector(c)) continue;
                    RecordTerminalConnector(node, c);
                }

                if (!c.IsConnected)
                {
                    if (!node.IsTerminal && c.ConnectorType == ConnectorType.End)
                        node.OpenEnds.Add(ToVec(c.Origin));
                    continue;
                }

                foreach (Connector r in c.AllRefs)
                {
                    var owner = r.Owner;
                    if (owner == null || owner.Id == e.Id) continue;
                    if (r.ConnectorType == ConnectorType.Logical) continue;
                    if (!(owner is Pipe) && !(owner is FamilyInstance)) continue;

                    var kind = ClassifyConnector(r);
                    if (kind == SystemKind.Vent) { node.HasVentConnection = true; continue; }
                    if (kind == SystemKind.Other) continue;

                    bool isNew = !_nodes.ContainsKey(owner.Id);
                    var other = GetOrAdd(owner);
                    if (other == null) continue;
                    if (node.IsTerminal && other.IsTerminal) continue;

                    Link(node, other, ToVec(c.Origin));

                    if (other.IsTerminal)
                        RecordTerminalConnector(other, r);
                    else if (isNew)
                        queue.Enqueue(owner);
                }
            }
        }

        private NetNode GetOrAdd(Element e)
        {
            if (_nodes.TryGetValue(e.Id, out var existing)) return existing;

            NetNode node;
            if (e is Pipe pipe)
            {
                node = new NetNode(_all.Count, NodeKind.Pipe, pipe.Id);
                FillPipe(node, pipe);
            }
            else if (e is FamilyInstance fi && GetConnectorManager(fi) != null)
            {
                bool inline = FittingResizer.IsInlinePart(fi);
                node = new NetNode(_all.Count, inline ? NodeKind.Fitting : NodeKind.Terminal, fi.Id);
                node.Name = $"{fi.Symbol?.FamilyName}: {fi.Name}";
                if (fi.Location is LocationPoint lp) node.Point = ToVec(lp.Point);
                if (!inline)
                {
                    string text = $"{fi.Symbol?.FamilyName} {fi.Name} {fi.Category?.Name}";
                    node.IsWaterCloset = WaterClosetName.IsMatch(text);
                }
            }
            else
            {
                return null;
            }

            _nodes[e.Id] = node;
            _all.Add(node);
            return node;
        }

        private void FillPipe(NetNode node, Pipe pipe)
        {
            node.Name = pipe.Name;
            if ((pipe.Location as LocationCurve)?.Curve is Curve curve)
            {
                node.End0 = ToVec(curve.GetEndPoint(0));
                node.End1 = ToVec(curve.GetEndPoint(1));
                node.Point = ToVec(curve.Evaluate(0.5, true));
            }

            node.DiameterIn = (pipe.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM)?.AsDouble() ?? 0) * 12.0;
            // Revit stores slope as rise/run; IPC tables use inches per foot.
            node.SlopeInPerFt = (pipe.get_Parameter(BuiltInParameter.RBS_PIPE_SLOPE)?.AsDouble() ?? 0) * 12.0;
            node.RevitDfu = pipe.get_Parameter(BuiltInParameter.RBS_DRAIN_FIXTURE_UNITS_PARAM)?.AsDouble() ?? 0;
            node.RoleOverrideText = pipe.LookupParameter(RoleParameterName)?.AsString();
            node.IsExisting = _existingPhases.Contains(pipe.CreatedPhaseId);

            try
            {
                var segment = pipe.PipeSegment;
                if (segment != null)
                {
                    var sizes = segment.GetSizes().ToList();
                    var used = sizes.Where(s => s.UsedInSizing).ToList();
                    foreach (var s in (used.Count > 0 ? used : sizes))
                        node.AvailableSizesIn.Add(Math.Round(s.NominalDiameter * 12.0, 3));
                }
            }
            catch (Exception)
            {
                // Size list unavailable: sizes are used as calculated.
            }
        }

        /// <summary>Takes the load and drain size of a fixture/equipment from its sanitary connector.</summary>
        private static void RecordTerminalConnector(NetNode terminal, Connector c)
        {
            if (c.Shape == ConnectorProfileType.Round)
                terminal.ConnectorDiameterIn = Math.Max(terminal.ConnectorDiameterIn, Math.Round(c.Radius * 24.0, 3));

            double dfu = GetConnectorFixtureUnits(c);
            if (dfu <= 0 && c.Owner is FamilyInstance fi)
            {
                foreach (var name in new[] { "Drainage Fixture Units", "DFU", "Sanitary Fixture Units" })
                {
                    var p = fi.LookupParameter(name);
                    if (p != null && p.StorageType == StorageType.Double) { dfu = p.AsDouble(); break; }
                    if (p != null && p.StorageType == StorageType.Integer) { dfu = p.AsInteger(); break; }
                }
            }
            terminal.FixtureDfu = Math.Max(terminal.FixtureDfu, dfu);
        }

        private static double GetConnectorFixtureUnits(Connector c)
        {
            try
            {
                if (c.GetMEPConnectorInfo() is MEPFamilyConnectorInfo info)
                {
                    var value = info.GetConnectorParameterValue(new ElementId(BuiltInParameter.RBS_PIPE_FIXTURE_UNITS_PARAM));
                    if (value is DoubleParameterValue d) return d.Value;
                    if (value is IntegerParameterValue i) return i.Value;
                }
            }
            catch (Exception)
            {
                // Not a family connector or no fixture units on it.
            }
            return 0;
        }

        private SystemKind ClassifyConnector(Connector r)
        {
            if (r.Owner is Pipe p) return GetSystemKind(p);

            if (r.Owner is FamilyInstance fi && !FittingResizer.IsInlinePart(fi))
                return IsSanitaryConnector(r) ? SystemKind.Sanitary : SystemKind.Other;

            // Fittings and accessories are always followed: Revit can put the tee where drain meets vent in
            // either system. Vent piping is recognised by its pipes, which stop the walk.
            return SystemKind.Sanitary;
        }

        private SystemKind GetSystemKind(Pipe pipe)
        {
            var typeId = pipe.get_Parameter(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM)?.AsElementId();
            if (typeId != null && typeId != ElementId.InvalidElementId && _doc.GetElement(typeId) is MEPSystemType st)
                return KindOf(st.SystemClassification);

            var kind = KindOf(pipe.MEPSystem);
            return kind == SystemKind.Unknown ? SystemKind.Sanitary : kind;
        }

        private SystemKind KindOf(MEPSystem system)
        {
            if (system == null) return SystemKind.Unknown;
            if (_doc.GetElement(system.GetTypeId()) is MEPSystemType st) return KindOf(st.SystemClassification);
            return SystemKind.Unknown;
        }

        private static SystemKind KindOf(MEPSystemClassification c)
        {
            switch (c)
            {
                case MEPSystemClassification.Sanitary: return SystemKind.Sanitary;
                case MEPSystemClassification.Vent: return SystemKind.Vent;
                default: return SystemKind.Other;
            }
        }

        private static bool IsSanitaryConnector(Connector c)
        {
            try
            {
                return c.PipeSystemType == PipeSystemType.Sanitary;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static ConnectorManager GetConnectorManager(Element e)
        {
            if (e is MEPCurve curve) return curve.ConnectorManager;
            if (e is FamilyInstance fi) return fi.MEPModel?.ConnectorManager;
            return null;
        }

        private static void Link(NetNode a, NetNode b, Vec3 point)
        {
            if (!a.Links.ContainsKey(b)) a.Links[b] = point;
            if (!b.Links.ContainsKey(a)) b.Links[a] = point;
        }

        private static Vec3 ToVec(XYZ p) => new Vec3(p.X, p.Y, p.Z);
    }
}
