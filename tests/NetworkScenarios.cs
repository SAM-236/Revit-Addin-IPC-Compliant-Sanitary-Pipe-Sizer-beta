using System;
using System.Collections.Generic;
using System.Linq;
using SanitaryPipeSizing.Code;
using SanitaryPipeSizing.Network;

// Scenario checks for the drainage network logic. No Revit needed.
// Run (Mono):   mcs -out:/tmp/nt.exe Code/*.cs Network/NetNode.cs Network/DrainageNetwork.cs Network/NetworkSizer.cs tests/NetworkScenarios.cs && mono /tmp/nt.exe
// Run (.NET):   any console project that includes the same files.
class T {
  static int failures = 0;
  static void Check(bool ok, string what){ Console.WriteLine((ok ? "  PASS " : "  FAIL ") + what); if(!ok) failures++; }
  static NetNode ById(DrainageNetwork n, string id) => n.Nodes.First(x => (string)x.Source == id);
  static List<DrainageNetwork> last;
  static List<NetNode> all = new List<NetNode>();
  static NetNode Pipe(Vec3 a, Vec3 b, double dia=2, double slope=0.25){ var n=new NetNode(all.Count,NodeKind.Pipe,"P"+all.Count); n.End0=a;n.End1=b;n.DiameterIn=dia;n.SlopeInPerFt=slope;n.ToSize=true; n.AvailableSizesIn.AddRange(new double[]{1.25,1.5,2,3,4,5,6,8}); all.Add(n); return n;}
  static NetNode Fit(Vec3 p, bool vent=false){ var n=new NetNode(all.Count,NodeKind.Fitting,"F"+all.Count); n.Point=p; n.HasVentConnection=vent; all.Add(n); return n;}
  static NetNode Fix(string name, double dfu, double conn, bool wc=false){ var n=new NetNode(all.Count,NodeKind.Terminal,"T"+all.Count); n.Name=name;n.FixtureDfu=dfu;n.ConnectorDiameterIn=conn;n.IsWaterCloset=wc; all.Add(n); return n;}
  static void L(NetNode a, NetNode b, Vec3 p){ a.Links[b]=p; b.Links[a]=p; }
  static Vec3 V(double x,double y,double z)=>new Vec3(x,y,z);
  static void Dump(DrainageNetwork net){
    Console.WriteLine($"Outlet {net.Outlet} assumed={net.OutletAssumed}");
    foreach(var g in net.StackGroups) Console.WriteLine($"  stack {g.ZMin}-{g.ZMax} intervals={g.BranchIntervals} maxInt={g.MaxIntervalDfu} base={g.BaseDfu} largest={g.LargestRequiredIn}");
    foreach(var p in net.Pipes) Console.WriteLine($"  {p.Source,-4} {DrainRoleNames.ToText(p.Role),-22} wet={p.IsWetVent,-5} vert={p.IsVertical,-5} dfu={p.DesignDfu,-5} fx={p.FixtureCount} trunk={p.OnTrunk,-5} {p.DiameterIn}->{p.FinalIn}  [{p.Governing}]");
    foreach(var m in net.Messages) Console.WriteLine($"  MSG {m.Node.Source}: {m.Text}");
  }
  static void Run(string title, double[] levels){
    Console.WriteLine("=== "+title);
    var rules=new IpcRules();
    last = DrainageNetwork.SplitIntoSystems(all);
    foreach(var net in last){ net.Analyse(levels, rules.BranchIntervalHeightFt); var s=new NetworkSizer(rules); s.Size(net); Dump(net); foreach(var m in s.Messages) Console.WriteLine($"  SZ {m.Node.Source}: {m.Text}"); }
    all=new List<NetNode>();
  }
  static void Main(){
    // Scenario 1: slab-on-grade bathroom group. Building drain runs +X to outlet at x=0 (open end).
    // Bath group branch: lav (vented, dry vent at lav tee) -> pipe -> WC joins (unvented) -> branch -> building drain.
    double z=-1;
    var bd1 = Pipe(V(0,0,z-0.5), V(10,0,z-0.4), 4, 0.125); bd1.OpenEnds.Add(V(0,0,z-0.5)); bd1.IsExisting = true; // existing 4" main
    var wye1 = Fit(V(10,0,z-0.4)); L(bd1,wye1,V(10,0,z-0.4));
    var bd2 = Pipe(V(10,0,z-0.4), V(20,0,z-0.3), 3, 0.125); L(wye1,bd2,V(10,0,z-0.4));
    var cap = Fit(V(20,0,z-0.3)); L(bd2,cap,V(20,0,z-0.3)); // cleanout at end
    // kitchen sink straight at end? add floor drain on bd2 via tap-less wye
    var br1 = Pipe(V(10,5,z-0.3), V(10,0,z-0.4), 2, 0.25); L(wye1,br1,V(10,0,z-0.4));
    var tee = Fit(V(10,5,z-0.3)); L(br1,tee,V(10,5,z-0.3));
    var wcArm = Pipe(V(12,5,z-0.25), V(10,5,z-0.3), 3, 0.25); L(tee,wcArm,V(10,5,z-0.3));
    var wc = Fix("WC",4,3,true); L(wcArm,wc,V(12,5,z-0.25));
    var wetv = Pipe(V(10,10,z-0.2), V(10,5,z-0.3), 2, 0.25); L(tee,wetv,V(10,5,z-0.3));
    var lavTee = Fit(V(10,10,z-0.2), vent:true); L(wetv,lavTee,V(10,10,z-0.2));
    var lavArm = Pipe(V(10,10,0.5), V(10,10,z-0.2), 1.5); L(lavTee,lavArm,V(10,10,z-0.2));
    var lav = Fix("Lav",1,1.25); L(lavArm,lav,V(10,10,0.5));
    Run("slab bathroom", new double[]{0, 12});
    { var n = last[0];
      Check(n.Outlet == bd1, "outlet is the open end of the building drain");
      Check(bd1.Role == DrainRole.BuildingDrain, "main to outlet is building drain");
      Check(br1.Role == DrainRole.HorizontalBranch, "bathroom branch is a horizontal branch");
      Check(wcArm.Role == DrainRole.FixtureDrain && wcArm.FinalIn == 3, "WC fixture drain keeps 3\" connection size");
      Check(wetv.IsWetVent, "lav drain between dry vent and WC is a wet vent");
      Check(!wcArm.IsWetVent && !br1.IsWetVent, "WC arm and branch below are not wet vents");
      Check(br1.FinalIn >= 3, "branch not smaller than WC drain (704.2)");
      Check(bd2.Role == DrainRole.Unloaded, "cleanout extension has no load");
      Check(bd1.FinalIn == 4 && !bd1.Sized, "existing-phase 4\" building drain is not shrunk to the 3\" the load needs"); }

    // Scenario 1b: existing pipe too small for the new load is kept and flagged; new pipe downstream not smaller.
    var o1 = Pipe(V(0,0,0), V(10,0,0.1), 4, 0.125); o1.OpenEnds.Add(V(0,0,0));
    var f1 = Fit(V(10,0,0.1)); L(o1,f1,V(10,0,0.1));
    var ex = Pipe(V(10,0,0.1), V(20,0,0.2), 2, 0.25); ex.IsExisting = true; L(f1,ex,V(10,0,0.1));
    var f2 = Fit(V(20,0,0.2)); L(ex,f2,V(20,0,0.2));
    for (int k=0;k<3;k++){ var a = Pipe(V(20,k+1,0.3), V(20,0,0.2), 3); L(f2,a,V(20,0,0.2)); var w=Fix("WC",4,3,true); L(a,w,V(20,k+1,0.3)); }
    Run("existing pipe", new double[]{0, 12});
    { var n = last[0];
      Check(ex.FinalIn == 2 && !ex.Sized, "existing 2\" pipe keeps its size");
      Check(o1.FinalIn >= 3, "new pipe downstream still sized for the load"); }

    // Scenario 2: 3-story stack. Levels 0,12,24. Stack at (0,0) from z=-2 to z=30 (vent above). Building drain from base to outlet.
    var bd = Pipe(V(0,0,-2), V(30,0,-2.5), 4, 0.125); bd.OpenEnds.Add(V(30,0,-2.5));
    var elb = Fit(V(0,0,-2)); L(bd,elb,V(0,0,-2));
    NetNode below = elb; double prevZ=-2;
    foreach (var lvl in new double[]{0,12,24}) {
      var seg = Pipe(V(0,0,lvl-1), V(0,0,prevZ), 4, 0); L(below,seg,V(0,0,prevZ));
      var w = Fit(V(0,0,lvl-1), vent: lvl==24); L(seg,w,V(0,0,lvl-1));
      var b = Pipe(V(8,0,lvl-0.8), V(0,0,lvl-1), 3, 0.25); L(w,b,V(0,0,lvl-1));
      var t = Fit(V(8,0,lvl-0.8)); L(b,t,V(8,0,lvl-0.8));
      var a1 = Pipe(V(8,2,lvl), V(8,0,lvl-0.8),3); L(t,a1,V(8,0,lvl-0.8)); var w1=Fix("Toilet "+lvl,4,3,true); L(a1,w1,V(8,2,lvl));
      var a2 = Pipe(V(8,-2,lvl), V(8,0,lvl-0.8),1.5); L(t,a2,V(8,0,lvl-0.8)); var l1=Fix("Lav "+lvl,1,1.25); L(a2,l1,V(8,-2,lvl));
      below = w; prevZ = lvl-1;
    }
    Run("3-story stack", new double[]{0,12,24,36});
    { var n = last[0];
      Check(n.StackGroups.Count == 1 && n.StackGroups[0].BranchIntervals == 3, "one stack with 3 branch intervals");
      Check(n.Pipes.Count(p => p.Role == DrainRole.Stack) == 3, "3 stack segments");
      Check(bd.Role == DrainRole.BuildingDrain && bd.FinalIn == 3, "building drain 15 DFU at 1/8 is 3\"");
      Check(n.Pipes.Where(p => p.Role == DrainRole.Stack).All(p => p.FinalIn >= 3), "stack not smaller than 3\" WC branches"); }

    // Scenario 3: stack offset, no open end (outlet assumed), 5 floors of 2 WCs each above offset.
    var bdx = Pipe(V(0,0,-2), V(30,0,-2.5), 4, 0.125);
    var e0 = Fit(V(0,0,-2)); L(bdx,e0,V(0,0,-2));
    var low = Pipe(V(0,0,10), V(0,0,-2), 4, 0); L(e0,low,V(0,0,-2));
    var e1 = Fit(V(0,0,10)); L(low,e1,V(0,0,10));
    var off = Pipe(V(6,0,10.5), V(0,0,10), 4, 0.25); L(e1,off,V(0,0,10));
    var e2 = Fit(V(6,0,10.5)); L(off,e2,V(6,0,10.5));
    NetNode bel = e2; double pz = 10.5;
    foreach (var lvl in new double[]{12,24,36,48,60}) {
      var seg = Pipe(V(6,0,lvl+1), V(6,0,pz), 4, 0); L(bel,seg,V(6,0,pz));
      var w = Fit(V(6,0,lvl+1)); L(seg,w,V(6,0,lvl+1));
      var b = Pipe(V(12,0,lvl+1.5), V(6,0,lvl+1), 3, 0.25); L(w,b,V(6,0,lvl+1));
      var t = Fit(V(12,0,lvl+1.5)); L(b,t,V(12,0,lvl+1.5));
      for (int k=0;k<2;k++){ var a = Pipe(V(12,k*2+1,lvl+2), V(12,0,lvl+1.5),3); L(t,a,V(12,0,lvl+1.5)); var f=Fix("WC",4,3,true); L(a,f,V(12,k*2+1,lvl+2)); }
      bel = w; pz = lvl+1;
    }
    Run("offset stack", new double[]{0,12,24,36,48,60,72});
    { var n = last[0];
      Check(n.OutletAssumed, "no open end: outlet assumed and reported");
      Check(off.Role == DrainRole.StackOffset, "horizontal between stacks is a stack offset");
      Check(n.StackGroups.Any(g => g.BranchIntervals == 5), "upper stack has 5 branch intervals");
      Check(n.StackGroups.Any(g => g.MaxIntervalDfu == 0), "flow through an offset is not counted as a branch interval");
      Check(bdx.FinalIn == 4, "building drain 40 DFU at 1/8 is 4\"");
      Check(low.FinalIn >= off.FinalIn, "stack below offset not smaller than offset"); }
    Console.WriteLine(failures == 0 ? "ALL PASSED" : failures + " FAILED");
    Environment.Exit(failures == 0 ? 0 : 1);
  }
}
