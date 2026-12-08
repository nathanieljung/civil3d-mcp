# C# References for Civil 3D Plugin

Optional. By default the plugin builds against the DLLs in your Civil 3D install
(`C:\Program Files\Autodesk\AutoCAD <version>`, with `ACA\` and `C3D\` subfolders).
Use this folder only to build on a machine without Civil 3D, or against a version
that isn't installed.

## Required DLLs

Copy these from the Civil 3D version you're building for:

| DLL | Install location | Purpose |
|-----|------------------|---------|
| `accoremgd.dll` | `AutoCAD <version>\` | AutoCAD Core Managed |
| `AcDbMgd.dll` | `AutoCAD <version>\` | AutoCAD Database Managed |
| `acmgd.dll` | `AutoCAD <version>\` | AutoCAD Managed |
| `AecBaseMgd.dll` | `AutoCAD <version>\ACA\` | AEC Base Managed |
| `AeccDbMgd.dll` | `AutoCAD <version>\C3D\` | Civil 3D Database Managed |

## Instructions

1. Copy the DLLs listed above into this `C_References/` directory
2. Build from `plugin/Civil3dMcpPlugin/`, naming the version and this folder:
   `dotnet build -c Release -p:Civil3DVersion=2025 -p:Civil3DReferencesPath=..\..\C_References`

> **Note**: These DLLs are proprietary Autodesk files and must NOT be committed to version control.
> They are already excluded by `.gitignore`.
