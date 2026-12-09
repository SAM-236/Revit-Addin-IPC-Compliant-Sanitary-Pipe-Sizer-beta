📦 Sanitary Pipe Sizer – IPC-Compliant Revit Add-in

A Revit C# API tool for automating the sizing of sanitary drainage pipes per the International Plumbing Code (IPC).

This add-in was developed by Derek Eubanks, PE – a licensed mechanical engineer and Georgia Tech MSCS (Machine Learning) student – to bring code-accurate plumbing design logic directly into the BIM workflow. It is designed for MEP professionals who need reliable, enforceable sanitary pipe sizing during early design and QA.

⸻

🔍 What It Does

Select any sanitary pipe, fitting or fixture and run one of three commands:

| Command | What it does |
|---|---|
| **Size Selected Sanitary Pipes** | Resizes the selected pipes. The whole connected system is read for loads and flow direction. |
| **Size Whole Sanitary System** | Resizes every pipe in the system(s) the selection touches. |
| **Show Drainage Roles** | Colours every pipe by the role the tool gave it. Changes no sizes; Ctrl+Z removes the colours. |

How it works:
	•	Follows connectors through pipes, fittings and accessories to read the whole drainage system (vent piping is
	not followed, but where it connects is recorded).
	•	Finds the outlet (lowest open drain end) and the direction of flow back to every fixture.
	•	Adds up drainage fixture units along the network from each fixture's drain connector.
	•	Gives each pipe a role: fixture drain, horizontal branch, branch drop, stack, stack offset, building drain,
	building drain branch, plus a wet vent flag. A pipe text parameter named `Sanitary Role` overrides the guess
	(e.g. `Stack`, `Building Drain`, `Branch, Wet Vent`).
	•	Sizes from upstream to downstream by role, never smaller than the drain connector of the fixture or equipment
	it serves or than any pipe draining into it, rounded up to sizes the pipe type offers.
	•	Never resizes pipes created in an existing phase (before the active view's phase, or a phase named
	"Existing"); they are checked and flagged if too small. A warning lets you size them anyway for one run,
	e.g. when using the tool to speed up modelling.
	•	Resizes connected fittings to match, adding transitions where one fitting can't match all its pipes.
	•	Lists anything it couldn't size or fix (with element ids) in the result dialog.

⸻

📘 Code Compliance Overview (IPC; tables identical 2015–2027)

| IPC Reference | Used for | Implemented In |
|---|---|---|
| **Table 710.1(2)** | Horizontal fixture branches and fixture drains; stacks (≤3 / >3 branch intervals, one-interval limit) | `IpcRules.HorizontalBranch`, `IpcRules.Stack` |
| **Table 710.1(1)** | Building drains, building drain branches, stack offsets, by slope; 3" minimum with a water closet (note a) | `IpcRules.BuildingDrain` |
| **§710.1.1** | Stack may reduce going up, not below half its largest size | `NetworkSizer` |
| **Table 912.3** | Wet vent size | `IpcRules.WetVent` |
| **Table 704.1** | Minimum slope by size (flagged, not changed) | `IpcRules.MinSlopeInPerFt` |
| **§704.2** | No reduction in size in the direction of flow, per flow path | `NetworkSizer` |

✅ Notes
	•	Code rules sit behind `ICodeRules`, so UPC can be added as a second set of tables.
	•	Values must be checked against the adopted code edition and local amendments; this is a design aid.
	•	Vent and storm sizing are not included yet (see ROADMAP.md).

🛠️ Technical Stack
	•	Language: C#
	•	API: Autodesk Revit API (.NET)
	•	Revit Version: 2024+ recommended
	•	Platform: Desktop Add-in (.addin file required)
	•	No external dependencies

⸻

🚀 How to Use
	1.	Open your Revit model and select sanitary pipes.
	2.	Run the add-in from: Add-Ins → External Tools → Sanitary Pipe Sizer

 	3.	Pipes will be resized in-place using IPC-compliant logic.
	4.	A popup will confirm how many pipes were updated.

⸻

🧱 Building

	dotnet build -c Release -p:RevitVersion=2024 -p:DeployToRevit=true

Revit 2024 and earlier target .NET Framework 4.8; Revit 2025+ targets .NET 8. DeployToRevit copies the .addin and DLL into %AppData%\Autodesk\Revit\Addins\<version>.

⸻

🔄 Future Enhancements

See ROADMAP.md for the current plan.

	•	✅ Interpolation for DFU-to-GPM + velocity tagging (flush valve logic)
	•	✅ Integration with Revit shared parameters for documentation
	•	✅ CSV report output for QA/QC
	•	✅ UPC or metric code logic (toggleable)

⸻

👤 About the Developer

Derek Eubanks, PE
Licensed Mechanical Engineer | GT OMSCS – Machine Learning
Revit C# API Developer | HVAC & Plumbing Systems | BIM Workflow Automator

This tool is part of my larger effort to bring engineering-grade logic into the BIM environment using real code. I build tools that bridge mechanical design, code compliance, and intelligent automation using C# and Python.
