# ACViewer

**ACViewer is a currently work-in-progress tool for viewing objects contained within the Asheron's Call game DAT files**
 * Latest client dat files supported.
 * Currently intended for developers and content editors.
 * Eventual dat file editing and WorldBuilder-like functionality are goals for this project

## Asheron's Call 2 DAT preview

Use **File → Open AC2 DAT files…**, or open an AC2 archive through the existing
**File → Open** command. AC2 archives are detected from their header, independently
of their filenames. The AC2 browser opens in its own window alongside the AC1 viewer.

Choose `portal.dat` for model records. **Open folder…** indexes the DAT archives in
any selected folder; **Open DAT files…** accepts multiple files, including renamed
archives. The archive selector shows which file is being inspected. Archives remain
separate, so files from different installations are never silently merged. Files
without an AC2 BT header (such as `Country.dat`) are skipped with an explanation.

Supported features:

* Read-only archive browsing, hexadecimal ID filtering, and raw record export.
* Mesh (`06`) and setup (`04`) previews at the highest available detail level.
* Static setup placement, including rigid parts and skinned meshes in their bind pose.
* Base-color textures resolved through material instances and overrides.
* A **Textured** toggle and a **Textures** tab for inspecting images and saving PNGs.
* Direct texture (`40`) and surface (`41`) previews, including DXT1–5, BGR/BGRA, A8, and JPEG.
* Orbit, pan, zoom, fit, and Wavefront OBJ export with materials and PNG textures.

To view a textured model, open `portal.dat`, search for its hexadecimal setup or
mesh ID (for example, `04000041`), and select the record. Leave **Textured** checked.
With **Use highres.dat** checked, the viewer looks for a matching `highres.dat` in
the same folder and chooses the largest available texture mip. Without it, the
viewer uses the texture levels available in the selected archive. The **Textures**
tab shows each referenced texture's ID, dimensions, format, and source archive;
**Save PNG…** exports the selected image. Choose **Textures and surfaces** in the
record filter to browse images directly.

**Export OBJ…** saves the selected model's highest-detail geometry, normals, and
material-selected UV coordinates. It also creates a companion `.mtl` and a
`<model>_textures` folder beside the OBJ. Keep all three together when moving or
importing the model into Blender or another OBJ-compatible application. All asset
references are relative. Spaces and punctuation are replaced in sidecar names for
importer compatibility, and existing sidecars are preserved by choosing a numbered
name on subsequent exports.

The material PNGs bake the preview's diffuse tint and use a separate opacity map
when needed. Original referenced textures are included in the texture folder too.
Export uses the loaded texture resolution (**Use highres.dat**) even if the
**Textured** preview toggle is off. Unavailable materials export with neutral
shading and a status message. Exported images and game archives should remain
local; `/exports`, `*_textures`, OBJ/MTL files, and DAT/raw files are ignored by Git.

Rendering is a static base-color preview. Additional material passes and shader
effects, animation, appearance/VisualDesc assembly, cell meshes, and world rendering
are not implemented. OBJ/MTL represents the static base-color appearance and cannot
reproduce those additional shader effects. Missing or unsupported assets use
neutral shading with a status message. Other record types can be inspected and
exported raw. Other AC2
releases can be selected, but only the locally tested Legions set is verified;
unsupported layouts report an error instead of being interpreted as AC1 data.

The AC2 browser can also run independently of the AC1/MonoGame dependencies:

```powershell
dotnet run --project ACViewer.AC2.Wpf -- "C:\Games\AC2\portal.dat"
```

The independent reader checks include synthetic malformed archives and an optional
read-only sweep of a locally owned DAT. They also exercise texture decoding,
material overrides, and high-resolution fallback. Game data is not included in this repository.

```powershell
dotnet run --project ACViewer.AC2.Tests
dotnet run --project ACViewer.AC2.Tests -- "C:\Games\AC2\portal.dat"
```

Windows image/export checks verify OBJ/MTL references, PNG encoding, opacity,
repeat exports, and cleanup after a failed export. Supply a Legions portal archive
to also check setup `04000041` and its high-resolution/portal-only texture fallback:

```powershell
dotnet run --project ACViewer.AC2.Wpf.Tests
dotnet run --project ACViewer.AC2.Wpf.Tests -- "C:\Games\AC2\portal.dat"
```

Build the solution with a .NET 8 or later SDK. If the legacy MonoGame content
builder requests the absent .NET Core 3.1 runtime, this command uses an installed
newer runtime for that build tool:

```powershell
dotnet build ACViewer.sln -c Release '-p:DotnetCommand=dotnet --roll-forward Major'
```

AC2 binary-layout references: [AC2_Rusted](https://github.com/CrimsonMage/AC2_Rusted)
(`ac2-dat`, `ac2-assets`, and `ac2-anim/setup`). The C# reader is independent
and has no runtime dependency on that project.

***
## Disclaimer
**This project is for educational and non-commercial purposes only, use of the game client is for interoperability with the emulated server.**
- Asheron's Call was a registered trademark of Turbine, Inc. and WB Games Inc which has since expired.
- ACEmulator is not associated or affiliated in any way with Turbine, Inc. or WB Games Inc.
***

## Getting Started

For quick start, precompiled binaries:
* Click [here](https://github.com/ACEmulator/ACViewer/releases/latest) to download the [latest release](https://github.com/ACEmulator/ACViewer/releases/latest) of ACViewer.
* Download either the Release or Debug version as desired.
* Extract the zip file.
* Double click on ACViewer.exe to start.

### **Visit the [Help](https://acemulator.github.io/ACViewer/) site for further information on usage**

For Developers To Build:
* Install Visual Studio 2017
  - [Visual Studio minimum required version - VS Community 2017 15.7.0](https://www.visualstudio.com/thank-you-downloading-visual-studio/?sku=Community&rel=15)
  - [.NET Core 2.1 x64 SDK; .NET Framework 4.7.2 Developer Pack Required](https://www.microsoft.com/net/download/visual-studio-sdks)
  - If using Visual Studio Community Edition, make sure the following two workloads are installed: .NET Core cross-platform development and .NET Desktop Development
* Clone repo and submodules
* Load ACViewer.sln and build.

## Contributions

* Contributions in the form of issues and pull requests are welcomed and encouraged.
* The preferred way to contribute is to fork the repo and submit a pull request on GitHub.

Please note that this project is released with a [Contributor Code of Conduct](https://github.com/ACEmulator/ACE/blob/master/CODE_OF_CONDUCT.md). By participating in this project you agree to abide by its terms.

## Bug Reports

* Please use the [issue tracker](https://github.com/ACEmulator/ACViewer/issues) provided by GitHub to send us bug reports.
* You may also discuss issues and bug reports on our discord listed below.

## Contact

- [Discord Channel](https://discord.gg/C2WzhP9)
