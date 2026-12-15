using System;
using System.Collections.Generic;
using System.Linq;

namespace SanitaryPipeSizing.Network
{
    /// <summary>
    /// One connected drainage system, read by following connectors (not by elevation).
    ///
    /// <see cref="Analyse"/> works out, in this order:
    ///  1. the outlet (lowest open drain end),
    ///  2. flow direction for every element (a tree from the outlet back to every fixture),
    ///  3. accumulated load, fixtures, water closets and vents upstream of each element,
    ///  4. vertical runs, and which of them are stacks (extend through a story) with their branch intervals,
    ///  5. the building drain trunk from the outlet,
    ///  6. the role of every pipe (fixture drain, branch, stack, building drain, ...),
    ///  7. which drain pipes also act as wet vents.
    ///
    /// This class has no Revit dependency; NetworkBuilder fills it from the model.
    /// </summary>
    public class DrainageNetwork
    {
        /// <summary>IPC: a horizontal pipe makes an angle of less than 45° with the horizontal.</summary>
        public const double VerticalSine = 0.7071;
        /// <summary>A vertical run shorter than this is a drop in a branch, not a stack, even if it passes a floor.</summary>
        public const double StackMinHeightFt = 7.0;
        /// <summary>Two pipe directions closer than about 25° count as one straight run.</summary>
        public const double AlignDot = 0.9;
        /// <summary>A wet vent serves at most two bathroom groups; anything larger is not treated as one.</summary>
        public const int MaxWetVentFixtures = 10;

        private List<NetNode> _order = new List<NetNode>(); // outlet first, then outward

        public DrainageNetwork(List<NetNode> nodes)
        {
            Nodes = nodes;
        }

        public List<NetNode> Nodes { get; }
        public IEnumerable<NetNode> Pipes => Nodes.Where(n => n.IsPipe);
        public NetNode Outlet { get; private set; }
        public Vec3 OutletPoint { get; private set; }
        /// <summary>No open drain end was found, so the lowest pipe end was taken as the outlet.</summary>
        public bool OutletAssumed { get; private set; }
        public List<StackGroup> StackGroups { get; } = new List<StackGroup>();
        public List<NetworkMessage> Messages { get; } = new List<NetworkMessage>();

        /// <summary>Elements ordered so everything upstream of a node comes before it.</summary>
        public IEnumerable<NetNode> UpstreamFirst()
        {
            for (int i = _order.Count - 1; i >= 0; i--) yield return _order[i];
        }

        /// <summary>Splits a set of linked nodes into separate connected systems.</summary>
        public static List<DrainageNetwork> SplitIntoSystems(IEnumerable<NetNode> nodes)
        {
            var seen = new HashSet<NetNode>();
            var result = new List<DrainageNetwork>();
            foreach (var start in nodes)
            {
                if (start.IsTerminal || seen.Contains(start)) continue;
                var component = new List<NetNode>();
                var terminals = new HashSet<NetNode>();
                var queue = new Queue<NetNode>();
                seen.Add(start);
                queue.Enqueue(start);
                while (queue.Count > 0)
                {
                    var n = queue.Dequeue();
                    component.Add(n);
                    foreach (var m in n.Links.Keys)
                    {
                        if (m.IsTerminal)
                        {
                            if (terminals.Add(m)) component.Add(m);
                        }
                        else if (seen.Add(m))
                        {
                            queue.Enqueue(m);
                        }
                    }
                }
                if (component.Any(n => n.IsPipe)) result.Add(new DrainageNetwork(component));
            }
            return result;
        }

        public void Analyse(IList<double> levelElevationsFt, double branchIntervalFt)
        {
            FindOutlet();
            if (Outlet == null) return;
            BuildFlowTree();
            OrientPipes();
            Accumulate();
            BuildStackGroups(levelElevationsFt ?? new List<double>(), branchIntervalFt);
            ApplyParameterRolesAndStacks();
            PropagateStackFlags();
            FindTrunk();
            ClassifyRemaining();
            FindWetVents();
        }

        // ------------------------------------------------------------------ 1. outlet

        private void FindOutlet()
        {
            NetNode best = null;
            Vec3 bestPoint = default;
            double bestZ = double.MaxValue;

            foreach (var n in Nodes)
            {
                if (n.IsTerminal) continue;
                foreach (var p in n.OpenEnds)
                {
                    if (p.Z < bestZ) { bestZ = p.Z; best = n; bestPoint = p; }
                }
            }

            if (best == null)
            {
                foreach (var p in Pipes)
                {
                    foreach (var end in new[] { p.End0, p.End1 })
                        if (end.Z < bestZ) { bestZ = end.Z; best = p; bestPoint = end; }
                }
                OutletAssumed = true;
                if (best != null)
                    Messages.Add(new NetworkMessage(best,
                        "No open drain end found; the lowest pipe end was taken as the system outlet. Check flow direction.", true));
            }

            Outlet = best;
            OutletPoint = bestPoint;

            // Every other open end is either a future connection or a modelling gap.
            foreach (var n in Nodes)
            {
                if (n.IsTerminal) continue;
                foreach (var p in n.OpenEnds)
                {
                    if (n == Outlet && p.DistanceTo(OutletPoint) < 1e-6) continue;
                    Messages.Add(new NetworkMessage(n, "Open drain end (not connected to anything). Gap in the model?", false));
                }
            }
        }

        // ------------------------------------------------------------------ 2. flow direction

        private void BuildFlowTree()
        {
            var reportedLoops = new HashSet<(int, int)>();
            var queue = new Queue<NetNode>();
            Outlet.Reached = true;
            queue.Enqueue(Outlet);
            _order.Clear();

            while (queue.Count > 0)
            {
                var n = queue.Dequeue();
                _order.Add(n);
                if (n.IsTerminal) continue; // fixtures are where flow starts; never route through them

                foreach (var m in n.Links.Keys)
                {
                    if (m == n.Downstream) continue;
                    if (!m.Reached)
                    {
                        m.Reached = true;
                        m.Downstream = n;
                        n.Upstream.Add(m);
                        queue.Enqueue(m);
                    }
                    else if (!m.IsTerminal && m.Downstream != n)
                    {
                        var key = (Math.Min(n.Index, m.Index), Math.Max(n.Index, m.Index));
                        if (reportedLoops.Add(key))
                            Messages.Add(new NetworkMessage(m,
                                "Drain piping forms a loop here; flow direction was picked from the nearest path to the outlet.", true));
                    }
                }
            }

            foreach (var n in Nodes.Where(n => !n.Reached))
                Messages.Add(new NetworkMessage(n, "Not reachable from the outlet; left out of the calculation.", true));
        }

        private void OrientPipes()
        {
            foreach (var p in _order.Where(x => x.IsPipe))
            {
                Vec3 downRef = OutletPoint;
                if (p.Downstream != null && p.Links.TryGetValue(p.Downstream, out var linkPoint)) downRef = linkPoint;

                bool end0Down = p.End0.DistanceTo(downRef) <= p.End1.DistanceTo(downRef);
                p.DownPoint = end0Down ? p.End0 : p.End1;
                p.UpPoint = end0Down ? p.End1 : p.End0;

                var d = p.End1 - p.End0;
                double len = d.Length;
                p.IsVertical = len > 1e-6 && Math.Abs(d.Z) / len >= VerticalSine;

                if (!p.IsVertical && len > 0.5 && p.DownPoint.Z > p.UpPoint.Z + 0.01)
                    Messages.Add(new NetworkMessage(p, "Slopes up in the direction of flow (toward the outlet).", true));
            }
        }

        // ------------------------------------------------------------------ 3. loads

        private void Accumulate()
        {
            foreach (var n in UpstreamFirst())
            {
                if (n.IsTerminal)
                {
                    n.Dfu = n.FixtureDfu;
                    n.FixtureCount = 1;
                    n.WaterClosets = n.IsWaterCloset ? 1 : 0;
                    continue;
                }

                double dfu = 0;
                int fixtures = 0, closets = 0;
                bool vent = n.HasVentConnection;
                foreach (var u in n.Upstream)
                {
                    dfu += u.Dfu;
                    fixtures += u.FixtureCount;
                    closets += u.WaterClosets;
                    vent |= u.VentUpstream;
                }
                n.Dfu = dfu;
                n.FixtureCount = fixtures;
                n.WaterClosets = closets;
                n.VentUpstream = vent;

                if (!n.IsPipe) continue;

                // Prefer the load added up along the network; fall back to Revit's own value if fixtures carry none.
                n.DesignDfu = n.Dfu;
                if (n.Dfu < 0.01 && n.RevitDfu > 0.01)
                {
                    n.DesignDfu = n.RevitDfu;
                }
                else if (n.RevitDfu > 0.01 && Math.Abs(n.RevitDfu - n.Dfu) > 0.5)
                {
                    n.DesignDfu = Math.Max(n.Dfu, n.RevitDfu);
                    Messages.Add(new NetworkMessage(n,
                        $"Revit shows {n.RevitDfu:0.#} DFU but connected fixtures add up to {n.Dfu:0.#} DFU; used {n.DesignDfu:0.#}.", false));
                }
            }
        }

        /// <summary>Load carried by a node, as used for sizing.</summary>
        public static double Load(NetNode n) => n.IsPipe ? n.DesignDfu : n.Dfu;

        // ------------------------------------------------------------------ 4. stacks

        private void BuildStackGroups(IList<double> levels, double branchIntervalFt)
        {
            var parent = new Dictionary<NetNode, NetNode>();
            Func<NetNode, NetNode> Find = null;
            Find = x =>
            {
                while (parent[x] != x) x = parent[x] = parent[parent[x]];
                return x;
            };

            var vertical = _order.Where(p => p.IsPipe && p.IsVertical).ToList();
            foreach (var p in vertical) parent[p] = p;
            foreach (var p in vertical)
            {
                var below = NextPipeDown(p);
                if (below == null || !below.IsVertical || !parent.ContainsKey(below)) continue;
                if (Direction(p).Dot(Direction(below)) < AlignDot) continue;
                parent[Find(p)] = Find(below);
            }

            foreach (var grp in vertical.GroupBy(x => Find(x)))
            {
                var g = new StackGroup();
                g.Members.AddRange(grp);
                foreach (var m in g.Members)
                {
                    g.ZMin = Math.Min(g.ZMin, Math.Min(m.End0.Z, m.End1.Z));
                    g.ZMax = Math.Max(g.ZMax, Math.Max(m.End0.Z, m.End1.Z));
                }

                const double tol = 0.25;
                g.LevelsCrossed = levels.Count(e => e > g.ZMin + tol && e < g.ZMax - tol);
                g.IsStack = levels.Count > 0
                    ? (g.LevelsCrossed >= 1 && g.Height >= StackMinHeightFt) || g.LevelsCrossed >= 2
                    : g.Height >= branchIntervalFt;

                if (!g.IsStack) continue;

                foreach (var m in g.Members) m.Stack = g;
                StackGroups.Add(g);
            }

            // Flow from another stack (through an offset) continues the stack; it is not a branch entering it.
            var carriesStack = new HashSet<NetNode>();
            foreach (var n in UpstreamFirst())
                if (n.Stack != null || n.Upstream.Any(carriesStack.Contains)) carriesStack.Add(n);

            foreach (var g in StackGroups)
                CountBranchIntervals(g, branchIntervalFt, carriesStack);
        }

        /// <summary>
        /// Finds where branches enter the stack and groups them into branch intervals
        /// (entries less than one interval height apart count as one interval).
        /// </summary>
        private static void CountBranchIntervals(StackGroup g, double branchIntervalFt, HashSet<NetNode> carriesStack)
        {
            var members = new HashSet<NetNode>(g.Members);
            var entries = new List<(double Z, double Dfu, int Closets)>();

            foreach (var m in g.Members)
            {
                var stack = new Stack<(NetNode Node, NetNode Via)>();
                foreach (var u in m.Upstream) stack.Push((u, m));
                while (stack.Count > 0)
                {
                    var (x, via) = stack.Pop();
                    if (members.Contains(x)) continue;
                    if (x.IsPipe || x.IsTerminal)
                    {
                        if (carriesStack.Contains(x)) continue;
                        double z = x.Links.TryGetValue(via, out var pt) ? pt.Z : m.UpPoint.Z;
                        entries.Add((z, Load(x), x.WaterClosets));
                    }
                    else
                    {
                        foreach (var u in x.Upstream) stack.Push((u, x));
                    }
                }
            }

            int intervals = 0, closets = 0, maxClosets = 0;
            double top = 0, sum = 0, max = 0;
            foreach (var e in entries.Where(e => e.Dfu > 0 || e.Closets > 0).OrderByDescending(e => e.Z))
            {
                if (intervals == 0 || top - e.Z >= branchIntervalFt)
                {
                    max = Math.Max(max, sum);
                    maxClosets = Math.Max(maxClosets, closets);
                    intervals++;
                    top = e.Z;
                    sum = 0;
                    closets = 0;
                }
                sum += e.Dfu;
                closets += e.Closets;
            }
            max = Math.Max(max, sum);
            maxClosets = Math.Max(maxClosets, closets);

            g.BaseDfu = g.Members.Max(x => Load(x));
            g.WaterClosets = g.Members.Max(x => x.WaterClosets);
            g.BranchIntervals = Math.Max(1, intervals);
            g.MaxIntervalDfu = max;
            g.MaxIntervalWaterClosets = maxClosets;
        }

        // ------------------------------------------------------------------ 5/6. roles

        private void ApplyParameterRolesAndStacks()
        {
            foreach (var p in _order.Where(x => x.IsPipe))
            {
                if (DrainRoleNames.TryParse(p.RoleOverrideText, out var role, out var wet))
                {
                    p.WetVentFromParameter = true;
                    p.IsWetVent = wet;
                    if (role != DrainRole.Unknown)
                    {
                        p.Role = role;
                        p.RoleFromParameter = true;
                    }
                }

                if (!p.RoleFromParameter && p.Stack != null)
                    p.Role = DrainRole.Stack;
            }
        }

        private void PropagateStackFlags()
        {
            foreach (var n in UpstreamFirst())
                n.StackUpstream = n.Upstream.Any(u => u.IsStackPipe || u.StackUpstream);
            foreach (var n in _order)
                n.StackDownstream = n.Downstream != null && (n.Downstream.IsStackPipe || n.Downstream.StackDownstream);
        }

        /// <summary>
        /// Walks from the outlet up the main horizontal run: around bends, and straight through wyes/tees,
        /// stopping at the base of a stack or where the run ends. Those pipes are the building drain.
        /// </summary>
        private void FindTrunk()
        {
            NetNode current = Outlet.IsPipe
                ? Outlet
                : NearestUp(Outlet).Where(x => x.IsPipe && !x.IsVertical).OrderByDescending(x => Load(x)).FirstOrDefault();

            var visited = new HashSet<NetNode>();
            while (current != null && current.IsPipe && !current.IsVertical && !current.IsStackPipe && visited.Add(current))
            {
                current.OnTrunk = true;
                var up = NearestUp(current).ToList();
                var horizontal = up.Where(x => x.IsPipe && !x.IsVertical).ToList();
                if (horizontal.Count == 0) break;

                if (up.Count == 1)
                {
                    current = horizontal[0]; // a bend: the main continues
                    continue;
                }

                var dir = Direction(current).Horizontal().Normalized();
                current = horizontal
                    .Where(x => Direction(x).Horizontal().Normalized().Dot(dir) >= AlignDot)
                    .OrderByDescending(x => Load(x))
                    .FirstOrDefault();
            }
        }

        private void ClassifyRemaining()
        {
            foreach (var p in _order.Where(x => x.IsPipe))
            {
                if (p.RoleFromParameter || p.Role == DrainRole.Stack) continue;

                if (p.FixtureCount == 0 && p.DesignDfu < 0.01)
                    p.Role = DrainRole.Unloaded;
                else if (p.FixtureCount <= 1 && !p.StackUpstream)
                    p.Role = DrainRole.FixtureDrain;
                else if (p.StackUpstream)
                    p.Role = p.StackDownstream ? DrainRole.StackOffset
                        : p.OnTrunk ? DrainRole.BuildingDrain
                        : DrainRole.BuildingDrainBranch;
                else if (p.IsVertical)
                    p.Role = DrainRole.BranchDrop;
                else if (p.OnTrunk)
                    p.Role = DrainRole.BuildingDrain;
                else
                    p.Role = DrainRole.HorizontalBranch;
            }
        }

        // ------------------------------------------------------------------ 7. wet vents

        /// <summary>
        /// A drain pipe is a wet vent when it has a dry vent connection upstream of it (so it carries air to
        /// the vent) and, where it joins other drainage, a fixture drain with no vent of its own connects
        /// (that fixture is vented through this pipe).
        /// </summary>
        private void FindWetVents()
        {
            foreach (var p in _order.Where(x => x.IsPipe))
            {
                if (p.WetVentFromParameter) continue;
                if (!IsWetVentCandidateRole(p.Role)) continue;
                if (!p.VentUpstream || p.FixtureCount < 1 || p.FixtureCount > MaxWetVentFixtures) continue;

                // Walk down to the junction this pipe feeds (past elbows and inline parts).
                NetNode via = p;
                NetNode junction = p.Downstream;
                while (junction != null && !junction.IsPipe && junction.Upstream.Count == 1)
                {
                    via = junction;
                    junction = junction.Downstream;
                }
                if (junction == null) continue;

                foreach (var s in junction.Upstream)
                {
                    if (s == via) continue;
                    if (!s.VentUpstream && s.FixtureCount == 1)
                    {
                        p.IsWetVent = true;
                        break;
                    }
                }
            }
        }

        private static bool IsWetVentCandidateRole(DrainRole role) =>
            role == DrainRole.FixtureDrain || role == DrainRole.HorizontalBranch ||
            role == DrainRole.BranchDrop || role == DrainRole.Stack;

        // ------------------------------------------------------------------ helpers

        /// <summary>Flow direction of a pipe (from where flow enters to where it leaves).</summary>
        public static Vec3 Direction(NetNode pipe) => (pipe.DownPoint - pipe.UpPoint).Normalized();

        /// <summary>The next pipe toward the outlet, skipping fittings.</summary>
        public static NetNode NextPipeDown(NetNode n)
        {
            var d = n.Downstream;
            while (d != null && !d.IsPipe) d = d.Downstream;
            return d;
        }

        /// <summary>The nearest pipes and fixtures upstream of a node, looking through fittings.</summary>
        public static IEnumerable<NetNode> NearestUp(NetNode n)
        {
            var stack = new Stack<NetNode>(n.Upstream);
            while (stack.Count > 0)
            {
                var x = stack.Pop();
                if (x.IsPipe || x.IsTerminal) yield return x;
                else foreach (var u in x.Upstream) stack.Push(u);
            }
        }
    }
}
