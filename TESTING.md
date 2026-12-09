# Revit test checklist: whole-system sizing

Build: `dotnet build -c Release -p:RevitVersion=2024 -p:DeployToRevit=true` (use your Revit version).
The `.addin` now has three commands under Add-Ins > External Tools. Work on a copy of a model.

## 1. Build and load
- [ ] Builds with no errors. If something doesn't compile, send the error text: the Revit-side files
      (`Network/NetworkBuilder.cs`, `SanitaryPipeSizer.cs`, `ShowDrainageRoles.cs`) could not be compiled here.
- [ ] All three commands appear: Size Selected Sanitary Pipes, Size Whole Sanitary System, Show Drainage Roles.

## 2. Does it read the system right? (Show Drainage Roles, nothing gets resized)
Select one pipe in a sanitary system, run **Show Drainage Roles** in a 3D view.
- [ ] Every pipe of that system is coloured, not just the selected one. Vent pipes stay uncoloured.
- [ ] Outlet id in the dialog is the pipe/fitting where the system leaves the building.
- [ ] Purple = building drain from the outlet back to the stack base (or to the end of the main on a slab job).
- [ ] Red = stacks (vertical through a story). Short drops under a fixture are dark green or blue, not red.
- [ ] Dialog lists each stack with a sensible number of branch intervals (about one per floor with fixtures).
- [ ] Green = horizontal branches serving 2+ fixtures; blue = single-fixture drains.
- [ ] Orange = horizontal offsets between two stacks; magenta = horizontals carrying a stack into the main.
- [ ] Yellow = wet vents. In a bathroom group with a dry vent at the lav and an unvented WC, the lav drain from
      the vent fitting down to where the WC joins should be yellow, and nothing in the building drain should be.
- [ ] Type `Stack` (or `Building Drain`, `Branch, Wet Vent`...) into a project text parameter named
      `Sanitary Role` on a pipe, rerun: that pipe takes the role you typed.
- [ ] Ctrl+Z removes the colours.

## 3. Fixture connection size
- [ ] A pipe connected to a fixture/equipment (directly or through a trap fitting) is never smaller than the
      family's drain connector: e.g. a 3" WC connector gives a 3" arm even though 4 DFU alone would allow less.
- [ ] Everything downstream of that arm is at least the same size (no reduction in flow direction).

## 4. Sizing
- [ ] **Size Selected Sanitary Pipes** on a few branch pipes: only those change; loads come from the whole
      system (check one pipe's DFU against the fixtures upstream of it).
- [ ] Unselected pipes that are too small are listed under "Needs review", not changed.
- [ ] **Size Whole Sanitary System**: every pipe in the system gets a size; fittings follow; transitions added
      where needed (as in PR 1).
- [ ] Spot-check against the tables: branch 6 DFU = 2", 20 DFU = 3"; building drain 36 DFU at 1/8" = 3",
      37 DFU at 1/8" = 4"; wet vent with 5 DFU = 2-1/2" (or the next size your pipe type has).
- [ ] A 3" stack with more than 6 water closets (or more than 2 in one floor) is flagged under "Needs review".
- [ ] Flat horizontal pipes are listed under Notes as below the 704.1 minimum slope.
- [ ] New pipes are sized to the code minimum, so an oversized new pipe can get smaller (never smaller than
      anything upstream of it).
- [ ] Pipes whose Phase Created is an existing phase (earlier than the view's phase, or a phase named
      "Existing") keep their size. If one is too small for the load it is listed under "Needs review", and the
      new pipes downstream are still sized for the full load.
- [ ] When the pipes to size include existing-phase pipes, a warning pops up first: "Keep existing pipe sizes"
      (default), "Size existing pipes too", or Cancel (nothing changes). Try all three.

## 5. Messy models
- [ ] A system with a gap (pipe end not connected): the gap is listed as an open drain end; nothing crashes.
- [ ] A system with no open end: dialog says the outlet was assumed.
- [ ] Selecting only vent pipes: dialog says no sanitary drainage found.
- [ ] Pipes in a group (read-only diameter) are reported, not crashed on.

Send back: the dialog text, and a screenshot of Show Drainage Roles on any system that looks wrong.
