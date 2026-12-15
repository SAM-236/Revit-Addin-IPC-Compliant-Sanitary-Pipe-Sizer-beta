using System;
using System.Collections.Generic;

namespace SanitaryPipeSizing.Network
{
    /// <summary>Minimal 3D point/vector so the network logic does not depend on Revit. Units: feet.</summary>
    public struct Vec3
    {
        public Vec3(double x, double y, double z) { X = x; Y = y; Z = z; }
        public double X { get; }
        public double Y { get; }
        public double Z { get; }

        public static Vec3 operator -(Vec3 a, Vec3 b) => new Vec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
        public double DistanceTo(Vec3 o) => (this - o).Length;
        public Vec3 Normalized() { double l = Length; return l < 1e-9 ? this : new Vec3(X / l, Y / l, Z / l); }
        public double Dot(Vec3 o) => X * o.X + Y * o.Y + Z * o.Z;
        public Vec3 Horizontal() => new Vec3(X, Y, 0);
    }

    public enum NodeKind
    {
        Pipe,
        /// <summary>Pipe fitting or inline pipe accessory (trap, cleanout, valve).</summary>
        Fitting,
        /// <summary>Plumbing fixture or equipment: where drainage enters the system.</summary>
        Terminal,
    }

    /// <summary>What a drain pipe is doing in the system. Decides which code table sizes it.</summary>
    public enum DrainRole
    {
        Unknown,
        /// <summary>Carries no fixture load (e.g. a cleanout extension).</summary>
        Unloaded,
        /// <summary>Serves one fixture, from its connection to where it joins other drainage.</summary>
        FixtureDrain,
        /// <summary>Horizontal drain collecting two or more fixtures, upstream of any stack.</summary>
        HorizontalBranch,
        /// <summary>Vertical piece of a branch that does not extend through a story (not a stack).</summary>
        BranchDrop,
        /// <summary>Vertical soil/waste line extending through at least one story.</summary>
        Stack,
        /// <summary>Horizontal pipe between two stacks.</summary>
        StackOffset,
        /// <summary>Main horizontal drain to the outlet.</summary>
        BuildingDrain,
        /// <summary>Horizontal pipe carrying a stack's flow into the building drain.</summary>
        BuildingDrainBranch,
    }

    public static class DrainRoleNames
    {
        public static string ToText(DrainRole role)
        {
            switch (role)
            {
                case DrainRole.Unloaded: return "Unloaded";
                case DrainRole.FixtureDrain: return "Fixture drain";
                case DrainRole.HorizontalBranch: return "Horizontal branch";
                case DrainRole.BranchDrop: return "Branch drop";
                case DrainRole.Stack: return "Stack";
                case DrainRole.StackOffset: return "Stack offset";
                case DrainRole.BuildingDrain: return "Building drain";
                case DrainRole.BuildingDrainBranch: return "Building drain branch";
                default: return "Unknown";
            }
        }

        /// <summary>
        /// Reads a manual role from text such as "Stack", "Building Drain", "Branch, Wet Vent".
        /// Returns false if the text names no role. Wet vent is read separately.
        /// </summary>
        public static bool TryParse(string text, out DrainRole role, out bool wetVent)
        {
            role = DrainRole.Unknown;
            wetVent = false;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string t = text.Trim().ToLowerInvariant();
            wetVent = t.Contains("wet");

            if (t.Contains("offset")) role = DrainRole.StackOffset;
            else if (t.Contains("stack")) role = DrainRole.Stack;
            else if (t.Contains("building drain branch") || t.Contains("main branch")) role = DrainRole.BuildingDrainBranch;
            else if (t.Contains("building drain") || t.Contains("main")) role = DrainRole.BuildingDrain;
            else if (t.Contains("fixture") || t.Contains("trap")) role = DrainRole.FixtureDrain;
            else if (t.Contains("drop")) role = DrainRole.BranchDrop;
            else if (t.Contains("branch")) role = DrainRole.HorizontalBranch;

            return role != DrainRole.Unknown || wetVent;
        }
    }

    /// <summary>
    /// One element of the drainage system: a pipe, a fitting/accessory, or a fixture/equipment.
    /// Filled in from Revit by NetworkBuilder; everything below "Computed" is set by DrainageNetwork and NetworkSizer.
    /// </summary>
    public class NetNode
    {
        public NetNode(int index, NodeKind kind, object source)
        {
            Index = index;
            Kind = kind;
            Source = source;
        }

        public int Index { get; }
        public NodeKind Kind { get; }
        /// <summary>The Revit ElementId (kept as object so this file has no Revit dependency).</summary>
        public object Source { get; }
        public string Name { get; set; } = "";

        /// <summary>Connected drainage elements, with the point where each connection is made.</summary>
        public Dictionary<NetNode, Vec3> Links { get; } = new Dictionary<NetNode, Vec3>();

        /// <summary>Location of the element (fittings, fixtures). For pipes, the midpoint.</summary>
        public Vec3 Point { get; set; }

        /// <summary>Unconnected drain connector locations (a possible system outlet, or a modelling gap).</summary>
        public List<Vec3> OpenEnds { get; } = new List<Vec3>();

        /// <summary>True if this element connects directly to vent piping.</summary>
        public bool HasVentConnection { get; set; }

        // ---- Pipe data ----
        public Vec3 End0 { get; set; }
        public Vec3 End1 { get; set; }
        public double DiameterIn { get; set; }
        /// <summary>Slope from Revit, inches per foot.</summary>
        public double SlopeInPerFt { get; set; }
        /// <summary>The drainage fixture units Revit calculated for this pipe.</summary>
        public double RevitDfu { get; set; }
        /// <summary>Sizes the pipe type's segment offers, inches. Empty if unknown.</summary>
        public List<double> AvailableSizesIn { get; } = new List<double>();
        /// <summary>Created in an existing phase: never resized, only checked.</summary>
        public bool IsExisting { get; set; }
        /// <summary>Selected by the user to be resized.</summary>
        public bool ToSize { get; set; }
        /// <summary>Role typed by a person in the pipe's "Sanitary Role" parameter, if any.</summary>
        public string RoleOverrideText { get; set; }

        // ---- Terminal (fixture / equipment) data ----
        public double FixtureDfu { get; set; }
        /// <summary>Size of the family's drain connector, inches. Pipes from it never go smaller.</summary>
        public double ConnectorDiameterIn { get; set; }
        public bool IsWaterCloset { get; set; }

        // ---- Computed: flow ----
        /// <summary>The next element toward the outlet. Null for the outlet itself.</summary>
        public NetNode Downstream { get; set; }
        public List<NetNode> Upstream { get; } = new List<NetNode>();
        public bool Reached { get; set; }

        /// <summary>Pipe end where flow leaves (toward the outlet) and where it enters.</summary>
        public Vec3 DownPoint { get; set; }
        public Vec3 UpPoint { get; set; }
        public bool IsVertical { get; set; }

        /// <summary>Accumulated load of everything upstream (including this element).</summary>
        public double Dfu { get; set; }
        public int FixtureCount { get; set; }
        public int WaterClosets { get; set; }
        public bool VentUpstream { get; set; }
        public bool StackUpstream { get; set; }
        public bool StackDownstream { get; set; }

        // ---- Computed: classification ----
        public DrainRole Role { get; set; }
        public bool IsWetVent { get; set; }
        public bool RoleFromParameter { get; set; }
        /// <summary>The "Sanitary Role" parameter decided whether this is a wet vent.</summary>
        public bool WetVentFromParameter { get; set; }
        public bool OnTrunk { get; set; }
        public StackGroup Stack { get; set; }

        // ---- Computed: sizing ----
        public double DesignDfu { get; set; }
        public double RequiredIn { get; set; }
        public double FinalIn { get; set; }
        public string Governing { get; set; } = "";
        public bool Sized { get; set; }

        public bool IsPipe => Kind == NodeKind.Pipe;
        public bool IsTerminal => Kind == NodeKind.Terminal;
        public bool IsStackPipe => IsPipe && Role == DrainRole.Stack;

        public override string ToString() => $"{Kind} {Source} {Name}";
    }

    /// <summary>A vertical run of pipe through fittings (one straight line of pipe going up/down).</summary>
    public class StackGroup
    {
        public List<NetNode> Members { get; } = new List<NetNode>();
        public double ZMin { get; set; } = double.MaxValue;
        public double ZMax { get; set; } = double.MinValue;
        public double Height => ZMax - ZMin;
        public int LevelsCrossed { get; set; }
        /// <summary>Extends through at least one story, so it is a stack in code terms.</summary>
        public bool IsStack { get; set; }
        public int BranchIntervals { get; set; }
        public double MaxIntervalDfu { get; set; }
        public double BaseDfu { get; set; }
        public int WaterClosets { get; set; }
        public int MaxIntervalWaterClosets { get; set; }
        public double LargestRequiredIn { get; set; }
    }

    /// <summary>Something found while reading or sizing the network.</summary>
    public class NetworkMessage
    {
        public NetworkMessage(NetNode node, string text, bool needsReview)
        {
            Node = node;
            Text = text;
            NeedsReview = needsReview;
        }

        public NetNode Node { get; }
        public string Text { get; }
        /// <summary>True for problems a person must look at; false for information.</summary>
        public bool NeedsReview { get; }
    }
}
