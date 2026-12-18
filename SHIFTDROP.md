# ShiftDrop

A local file converter for Windows, built on [OpenShelf](https://github.com/Manan-Santoki/OpenShelf) (MIT, see `LICENSE`).
The app is in `windows/`; project and namespace names still say `OpenShelf.*`, so changes from the original stay easy to merge.

- Branch `main`: this app. Remote `upstream`: the original project (read only, never push there).
- Build: `.dotnet\dotnet.exe build windows\OpenShelf.sln` (.NET SDK 10)
- Installer: `windows\scripts\package.ps1 -Version x.y.z` with `.dotnet` first on PATH; the result is in `windows\.artifacts\release`

## Releasing

Add the version below, commit, then push a tag; GitHub Actions tests, builds and publishes it, and installed copies update themselves:

```powershell
git tag -a shiftdrop-v1.3.0 -m "ShiftDrop 1.3.0"
git push origin main shiftdrop-v1.3.0
```

Never `git push --tags`: the original project's tags are in this clone too.

## Known limits

- IGES stores every surface on its own, so the meshes of neighbouring faces don't share points along the seams and stay open (Repair reports them).
  Size and volume are right. STEP of the same part comes out closed, so prefer it. Checked with Mayo 0.10.0 on Creality's SpeedTestStructure:
  STEP and BREP 0 bad edges, IGES 20,294. The gaps can't be welded by distance; that would change the shape.

## Versions

### 1.3.0 (2026-12-18)
- Paste pictures into folders: with a picture copied, Ctrl+V in an Explorer folder or on the desktop saves it there as a PNG and selects it (Settings > General > Clipboard, on by default)

### 1.2.1 (2026-12-16)
- Automatic updates from ShiftDrop's own releases on GitHub

### 1.2.0 (2026-12-16)
- 3D models: STL, 3MF, OBJ, PLY to each other, also from AMF, OFF, glTF and GLB. Built in; points are joined, triangles without area removed, wrong-way faces turned and missing triangles closed on the way
- CAD files (STEP, IGES, BREP) to the same formats with [Mayo](https://github.com/fougue/mayo) from Extra Formats
- Fusion, SOLIDWORKS and other programs' own files: a "How to" wedge says how to export them
- A wheel with nothing but ZIP says which tool is missing ("MKV needs ffmpeg")
- Repair, a tool for 3D models: saves a cleaned copy in the same format and says whether bad edges remain

### 1.1.0 (2026-12-16)
- Drag pictures straight from a web page, attachments from a mail program and files out of a ZIP: convert, edit, read a QR code, drop into another app
- "Save" and "Read QR" are on the first wheel for those; results go to Downloads unless you choose a place
- A format that appears right under the pointer is picked with a small move, no need to leave it and come back

### 1.0.0 (2026-12-16)
- One wheel with categories (or three separate wheels)
- Drop into app: convert while dragging and drop the result straight into another app
- MP3 bitrate in the wheel; converted files are saved where you choose, beside the original or in one folder
- English and Czech
- Starts with Windows; updates are off until ShiftDrop has its own release source
- Fixed: a second launch hung instead of opening Settings
