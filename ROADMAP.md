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

## 1. Fix known issues in the current sizing logic

Found while reading the code; each needs a test model to confirm before changing behaviour.

1. **"No reduction downstream" is global, not per flow path.** Pipes are sorted by elevation and the largest size
   seen so far is carried to every lower pipe in the selection, even on unrelated branches. Replace with a walk of
   the connected network in flow direction (via connectors), accumulating DFU and enforcing §710.1.8 per path.
2. **Vertical detection checks the neighbours, not the pipe.** `IsPipeVerticalStack` returns true when any
   *connected* pipe is vertical. It should test the pipe's own direction (with a tolerance, e.g. >45° from horizontal).
3. **Table labels and values need checking.** In the IPC, Table 710.1(1) is building drains/sewers and 710.1(2) is
   horizontal fixture branches and stacks; the code comments have these swapped, and the stack table values don't
   match the 710.1(2) stack columns. Verify every table against the code edition being used.
4. **Out-of-range fallbacks are unsafe.** A horizontal drain above the table returns 4", and slope below 1/8"/ft
   returns 4" regardless of load. These should flag the pipe for review instead of silently picking a size.
5. **Sizes not in the pipe type's segment.** If a computed size (e.g. 2-1/2") isn't available in the pipe type's
   routing preferences, Revit may snap or fail. Check against available segment sizes and report.
6. **Stacks over 3 branch intervals** and **offsets in stacks** (§710.1.x) aren't handled yet.

## 2. Make the code ready to grow

- Split code rules out of the engine: an `ICodeRules` interface (`DrainSize(dfu, slope, role)`,
  `MinSlope(size)`, `BranchLimit(size)` …) with `IpcRules` first, so UPC is a second implementation.
- A system-agnostic network model (nodes = fittings/fixtures, edges = pipes, flow direction, accumulated load) that
  sanitary, vent and storm sizing all use. `FittingResizer` already works for any pipe system.
- Keep `SizingReport` as the single result object that every output (dialog, CSV, HTML) reads.
- Unit tests for the table lookups that run without Revit.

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
