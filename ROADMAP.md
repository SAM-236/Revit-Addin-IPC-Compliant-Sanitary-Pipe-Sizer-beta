# Roadmap

Working plan for extending the IPC Sanitary Pipe Sizer. Items are roughly in the order we expect to do them.
Code-table values must be checked against the adopted code book before release; nothing here replaces engineering review.

## Done

- **Fittings follow resized pipes.** After pipes are sized, every connected fitting / inline accessory is resized
  to its pipe. Where one fitting can't match all its pipes (e.g. an elbow between a 3" and a 4" pipe), the fitting
  takes the larger size and a transition is inserted on the smaller side. Anything that can't be fixed is listed
  in the result dialog with its element id. (`FittingResizer.cs`)
- Buildable project file (`SanitaryPipeSizing.csproj`, Revit 2024 on .NET 4.8, Revit 2025+ on .NET 8) and a
  working relative path in the `.addin` manifest.
- **Whole-system network.** The tool now reads the connected drainage system by following connectors
  (`Network/NetworkBuilder.cs`), finds the outlet (lowest open drain end), and works out flow direction from it.
  Loads are added up along the network from each fixture's drain connector (Revit's own DFU is the fallback).
  Selected pipes are resized; the rest of the system is read for loads and checked. A second command sizes the
  whole system. (`Network/DrainageNetwork.cs`)
- **Pipe roles.** Each pipe gets a role: fixture drain, horizontal branch, branch drop, stack, stack offset,
  building drain, building drain branch, or unloaded; plus a wet-vent flag. A stack is a vertical run that extends
  through a story; branch intervals are counted where branches enter it. The building drain is the main run from
  the outlet. A pipe text parameter `Sanitary Role` overrides the guess. "Show Drainage Roles" colours pipes by role.
- **Sizing per role** (`Network/NetworkSizer.cs`, upstream to downstream): Table 710.1(2) for branches and fixture
  drains, 710.1(2) stack columns with branch intervals and the one-interval limit for stacks (710.1.1 half-size
  minimum), 710.1(1) by slope for building drains, branches and offsets (3" minimum with a water closet),
  Table 912.3 for wet vents. A pipe is never smaller than the drain connector of the fixture/equipment it serves,
  nor than any pipe draining into it (704.2, per flow path). Sizes are rounded up to sizes the pipe type offers.
- **Code rules split out.** `Code/ICodeRules.cs` with `Code/IpcRules.cs` (values identical IPC 2015 to 2027).
  UPC becomes a second implementation.
- Fixed from the original: no-reduction was global by elevation (now per flow path); vertical detection looked at
  neighbours (now the pipe itself, 45° rule); table values/labels were wrong (now IPC values); out-of-range loads
  silently returned 4" (now flagged); pipe slope read the wrong parameter name.
- Scenario tests for the network logic that run without Revit (`tests/NetworkScenarios.cs`).

## 1. Still open in the sanitary sizing

1. **Table 710.1(2) note b** (3" stack: 2 water closets per interval, 6 total) is flagged for review, not resized.
2. **Stack offsets** follow 704.2 and size the offset as a building drain; the 711 rules for offsets less than 45°
   and relief vents at offsets are not handled.
3. **Sewage ejectors / equipment mid-system** are treated as end points.
4. **Pipe taps** (pipe-to-pipe connections) load the whole tapped pipe, not just downstream of the tap.
5. **Existing pipes** (created in a phase before the view's phase, or a phase named "Existing") are never
   resized, only checked. New pipes size to the code minimum but never below anything upstream.
6. **Developed length / trap arm limits** (Table 909.1) and wet vent fixture limits (two bathroom groups) aren't checked.

## 2. Make the code ready to grow

- Keep `SizingReport` (with `PipeResult` per pipe) as the single result object that every output reads.
- Unit tests for the table lookups.
- Vent and storm reuse `NetworkBuilder` / `DrainageNetwork` with their own roles.

## 3. UPC (toggleable code basis)

- UPC Table 703.2 (drainage piping), 702.1 fixture units, slope rules, and its different branch/stack limits.
- Setting (project parameter or dialog) to choose IPC or UPC; record the choice in the report.

## 4. Vent sizing

- IPC Chapter 9 / UPC Chapter 9: vent stack and stack vent sizing from DFU + developed length (IPC Table 906.1),
  individual/branch vents (≥ 1/2 the drain served, min 1-1/4"), circuit and wet vent cases.
- Needs developed-length calculation along the vent network, so depends on the network model in step 2.

## 5. Storm drainage (separate command, same engine)

- IPC Chapter 11 / UPC Chapter 11: roof area + rainfall rate (in/hr, by location) → GPM → size vertical leaders
  (Table 1106.2) and horizontal storm drains by slope (Table 1106.3). Secondary/overflow drains.
- Rainfall rate as a project setting.

## 6. Original project's list

- DFU-to-GPM interpolation and velocity tagging (flush valve logic).
- Write results to shared parameters for documentation and tagging.
- CSV report for QA/QC.
- UPC or metric code logic (toggleable) — covered by step 3; metric units later.

## 7. HTML report with 3D geometry

- Export the sized network (pipe centrelines, diameters, fittings, DFU, slope, governing code clause, issues)
  as JSON from Revit.
- Self-contained HTML report: summary tables plus an interactive 3D view (three.js) built from pipe centrelines
  and diameters, coloured by size or by issue, click an element to see why it got its size.
- Element ids in the report so findings can be traced back in Revit.
