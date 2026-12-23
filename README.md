# AVEVA Marine ⇄ AutoCAD Round-Trip

Edit an AVEVA Marine Draft 2D drawing in AutoCAD and bring **only the new geometry** back into Marine
as native draft elements (or, optionally, through a DXF import).

![Round-trip form](docs/form.png)

## What it does

1. **Open in AutoCAD**
   - Marine exports the active 2D drawing to a temporary `.dxf` (marAPI `DwgDxfExport`).
   - The DXF is opened in a running AutoCAD (or a new one is started).
   - Everything is scaled up by the scale factor (default `50`, i.e. 1:50) around `0,0,0`, and `LTSCALE` is multiplied by the same factor.
   - A red layer `AVEVA_EDIT` is created and made current. Draw your additions on it.
2. **Import Back to AVEVA**
   - Only entities on `AVEVA_EDIT` are read; coordinates are divided by the scale factor and `LTSCALE` is restored.
   - They are drawn in Marine with marAPI (`MarDrafting`) into a **new view** named `Acad_import_1`, `Acad_import_2`, … (the next free number is used automatically). The view is then scaled to 1:N.
   - Supported: lines, polylines (as lines/arcs), arcs, circles, text/mtext, splines (as short line segments), linear/aligned/radius/diameter dimensions.
3. **DXF import for the return** (checkbox, alternative return path)
   - AutoCAD writes the `AVEVA_EDIT` entities, scaled by 1/N, to a temporary DXF.
   - Marine saves and closes the current drawing, imports the DXF into a scratch drawing (`DwgDxfImport`), saves it as a subpicture, reopens your drawing, inserts the subpicture and deletes the scratch drawing.

AutoCAD is driven through late-bound COM (`dynamic`), so **no AutoCAD interop DLLs are needed**.

## Requirements

- AVEVA Marine (developed on 12.1 SP5) with the PML.NET and marAPI assemblies.
- AutoCAD with COM automation (any recent version).
- Windows with the .NET Framework 4.0 MSBuild (`C:\Windows\Microsoft.NET\Framework\v4.0.30319\MSBuild.exe`).
  The DLL is built for **x86** (Marine is a 32-bit process).

## Installation

1. Download or clone this repository.
2. Edit `build.cmd` if your Marine folder is not `C:\AVEVA\Marine\OH12.1.SP5`.
3. **Close Marine** (it locks the DLL), then run `build.cmd`.
   It builds `AvevaAcadBridge.dll` and copies it next to the Marine executables. Check `build.log` if it fails.
4. Copy `acadroundtrip.pmlfrm` into a folder on your PMLLIB path (form name = file name = `acadRoundTrip`).
5. In Marine, run `pml rehash all`, then show the form:

   ```
   show !!acadRoundTrip
   ```

## Usage

1. Open a 2D drawing in Marine Draft and start AutoCAD (log in first).
2. Check the scale (default 50) and press **Open in AutoCAD**.
3. Draw your additions on layer `AVEVA_EDIT` in AutoCAD. You may save the DXF.
4. Back in Marine press **Import Back to AVEVA** (tick *DXF import for the return* for the DXF route).
5. The Status line reports what was drawn and what was skipped.

### Tips for a smooth AutoCAD canvas
Run `GRAPHICSCONFIG` and turn **Hardware acceleration off**, and turn **smooth line display off**.
Because everything is scaled up by N, dashed linetypes (`LTSCALE` × N) can also be heavy to regenerate.

## Technical notes

- PML.NET requirements that matter: `[assembly: PMLNetCallable()]`, the class lives in the **global namespace**, and callable methods only use `string`, `bool` and `void`. Returning an `ArrayList` does not work, so rows are fetched one at a time (`PrepareEntities` / `GetEditRow`).
- AutoCAD `SendCommand` is rejected in some setups, so scaling uses a fallback per-entity loop and dimension data is read from a scratch DXF written with `Wblock`. A `WBLOCK` window may flash up in AutoCAD while this runs; it can be ignored.

## Known issues / unresolved

- **Dimension text and arrow size.** After the view is scaled to 1:N, dimensions returned through the normal route have text and arrows that are N times too small. marAPI offers no call to set dimension size, so use *Modify Dimension* in Draft to restore the defaults. Setting the view scale before drawing was tried but made the position/scale worse.
- **Arc direction/height.** Arc amplitude is computed as the arc height (sagitta) with an assumed sign; not verified on all cases. If arcs come out mirrored, flip the sign in `drawRow` (marked `[CHECK]`).
- **`DimLinearNew` second argument** is assumed to be the dimension type (1 = Normal); not fully verified. Radius dimensions may point in the opposite direction.
- **Unsupported entities** are skipped and counted in the Status line: hatches (`AcDbHatch`), angular and ordinate dimensions, leaders, blocks/inserts, 3D entities. Splines are only approximated by line segments (weights ignored).
- **Speed.** Opening large drawings is slow; the native `SCALE` command via `SendCommand` is attempted first and falls back to a slower per-entity loop. AutoCAD canvas stutter is a graphics-setting issue (see tips) and is not solved by this tool.
- **DXF return route.**
  - `DwgDxfImport` always creates a drawing, which is then deleted. Existing `Acad_import_N` scratch drawings from failed runs must be deleted by hand.
  - The handle of the imported view is found by trial (`'VIEW 1'`, …); `Mar_ViewNotFound` pop-ups from failed guesses are harmless but noisy.
  - Dimension text values/size in the DXF route are adjusted through dimension scale factors; not verified for all dimension styles.
  - `SubpictureSave`/`SubpictureInsert` behaviour depends on your Marine setup and has not been confirmed everywhere.
- **Subpicture/view creation** with `ViewNew` and `SubpictureCurrentSet` works on the tested system; behaviour on other configurations is untested.
- Tested on one workstation only (Marine 12.1 SP5, one AutoCAD version). The code was written without access to a build machine, so expect small compile or runtime issues on other systems.

## Files

| File | Purpose |
|---|---|
| `AcadBridge.cs` | C# bridge (late-bound AutoCAD COM, PML.NET callable class `ACADBRIDGE`) |
| `AvevaAcadBridge.csproj` | Build definition (x86, .NET 4.0) |
| `build.cmd` | Build and copy script |
| `acadroundtrip.pmlfrm` | PML form `!!acadRoundTrip` and the Marine drawing logic |
| `docs/form.png` | Screenshot of the form |

## License

[MIT](LICENSE): free for everyone to use, modify and share, as long as the copyright notice
(Copyright (c) 2026 [sklaic80-dot](https://github.com/sklaic80-dot)) is kept.

## Contact

Questions, bug reports and improvements are welcome through
[GitHub Issues](https://github.com/sklaic80-dot/AvevaMarine-AcadBridge/issues) on this repository.
