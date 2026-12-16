# ShiftDrop

A local file converter for Windows, built on [OpenShelf](https://github.com/Manan-Santoki/OpenShelf) (MIT, see `LICENSE`).
The app is in `windows/`; project and namespace names still say `OpenShelf.*`, so changes from the original stay easy to merge.

- Branch `shiftdrop`: this app. Remote `upstream`: the original project (read only, never push there).
- Build: `.dotnet\dotnet.exe build windows\OpenShelf.sln` (.NET SDK 10)
- Installer: `windows\scripts\package.ps1 -Version x.y.z` with `.dotnet` first on PATH; the result is in `windows\.artifacts\release`

## Versions

### Next
- 3D models: STL, 3MF, OBJ, PLY to each other, also from AMF, OFF, glTF and GLB. Built in; points are joined, triangles without area removed, wrong-way faces turned and missing triangles closed on the way
- CAD files (STEP, IGES, BREP) to the same formats with [Mayo](https://github.com/fougue/mayo) from Extra Formats
- Fusion, SOLIDWORKS and other programs' own files: a "How to" wedge says how to export them
- A wheel with nothing but ZIP says which tool is missing ("MKV needs ffmpeg")

### 1.0.0 (2026-12-16)
- One wheel with categories (or three separate wheels)
- Drop into app: convert while dragging and drop the result straight into another app
- MP3 bitrate in the wheel; converted files are saved where you choose, beside the original or in one folder
- English and Czech
- Starts with Windows; updates are off until ShiftDrop has its own release source
- Fixed: a second launch hung instead of opening Settings
