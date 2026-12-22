# Aerial imagery to existing linework

**Status:** scoped. **Goal:** from an aerial image in the drawing, sketch existing conditions (edge of pavement and
curb, sidewalk, lane lines, trees and other features) as linework on the right layers, clearly marked as a sketch
from imagery, not survey.

## What exists today

- Scripts (`civil3d_query`, `civil3d_execute`) can find `RasterImage` entities, read their `RasterImageDef`
  (`SourceFileName`, `ActiveFileName`, pixel size), their placement (`Orientation`, clip boundary) and the drawing's
  `GeoLocationData`, and can draw polylines and feature lines on any layer.
- Scripts can't read the image pixels: `ScriptGuard` blocks `System.IO.File`, `FileStream` and `System.Net`, and the
  `ReadText` / `ReadLines` helpers (`ScriptFileAccess`) read text only, from the drawing's project folders.
- The MCP tools return text only (`src/tools/queryTool.ts`, `executeTool.ts`). Claude sees a picture only when the user
  clicks Attach view (`ViewImageFeature`): `Document.CapturePreviewImage` of the current view, at most 1568 px on the
  long side, once per message, with no world coordinates attached.
- Palette sessions have no shell or Python (see the "Native file read and write" roadmap row), so a model can't be run
  from the conversation today.

## Findings (2026-12-22)

How drawings hold aerials (from documentation; not checked in a project drawing yet):

- **Attached raster image** (`IMAGEATTACH`, or Map 3D `MAPIINSERT`, which reads a world file or GeoTIFF tags and places
  it): a `RasterImage` entity and a `RasterImageDef` pointing at a file. The pixel-to-world transform is known from the
  entity's origin and u/v vectors and the image's pixel size (ObjectARX has `AcDbRasterImage::getPixelToModelTransform`;
  check the .NET name). This is the reliable case: a file on disk with a known transform.
- **Map 3D connected imagery** (Data Connect / FDO raster, often a county ortho service or a large mosaic): a Map
  layer, not an entity. Reading pixels needs the Map 3D Platform API or reading the same source directly. Harder.
- **Online map** (`GEOGRAPHICLOCATION` then `GEOMAP` aerial, or a `GeoMapImage` captured with `GEOMAPIMAGE`): tiles
  from Autodesk's map provider. The provider's terms may not allow tracing features from it, and its accuracy is
  unknown. Treat as a last resort.

Accuracy, rough numbers:

- County and state orthos are commonly 3 to 6 in (7.5 to 15 cm) per pixel; commercial ones (Nearmap and others) about
  2 to 3 in; NAIP is 60 cm and too coarse for curbs.
- An edge found to within 1 to 2 pixels at 3 in is 0.25 to 0.5 ft, on top of the ortho's own horizontal error (often
  about 1 to 2 pixels RMSE). Expect 0.5 to 1 ft at best on 3-in imagery, worse under trees, shadows and parked cars.
  Face of curb and edge of gutter often can't be told apart from above. That is a planning sketch, never design grade.
- Claude's vision reads images at about 1568 px on the long side and points to locations only to within several
  pixels. On a 1568-px tile of 3-in imagery (about 390 ft across) that is 1 to 2 ft, and lines drift. Claude is good at
  saying what is in a tile (curb, lane line, driveway, tree); it is not a tracing tool.
- Lane lines are bright paint on dark pavement: thresholding plus line fitting works well, no learned model needed.
- Open segmentation models: SAM 2 and SAM 3 (Meta; SAM 3 takes text prompts such as "curb"), `segment-geospatial`
  (Python, GeoTIFF in, vectors out), and smaller ONNX models (MobileSAM) that could run on a CPU. Commercial: Ecopia,
  Nearmap AI feature layers, Esri's pretrained ArcGIS Pro models (roads, trees). None was tried.

Still unknown: which imagery Toole Design projects actually have in drawings (attached files, Map 3D connections or
online maps), and their resolution; how close a model gets on our imagery; how Claude does on a tile with a pixel grid.

## Design

### Image source

Recommendation: start with an attached `RasterImage` with a file on disk. Add Map 3D connected imagery once the
pipeline works. Online map imagery only after checking the provider's terms.

### Reading pixels

A plugin helper, not open file access for scripts: `ScriptContext.ReadImageTile(imageId, worldWindow, maxSide)` reads
the image file named by the entity's `RasterImageDef` (inside the allowed folders), crops to a world window, and returns
the pixels plus the pixel-to-world transform. A new MCP tool (for example `civil3d_image_tile`) returns the tile as an
MCP image block with the transform as text, so Claude can look at any part of the image, not only the current view.

### Who traces

Recommendation: a hybrid. A model or classical image processing makes the geometry; Claude picks the area, says which
classes to extract, checks the result against the tile, and cleans up and draws it.

- Lane lines and other paint: threshold and line fitting, in C# in the plugin (no model).
- Curbs, edge of pavement, sidewalk, tree canopy: a segmentation model run outside the Civil 3D process (a Python or
  ONNX sidecar started by the MCP server), so a crash or a large model never takes down Civil 3D.
- Claude-only tracing (vision on tiles, points read from a grid) is the fallback and the spike's baseline.

### Cleanup and output

- Vectorize masks to centerlines or edges; simplify (Douglas-Peucker at about one pixel), snap near-parallel edges,
  join gaps under cars and shadows, drop pieces shorter than a few feet.
- Draw polylines (not feature lines: no elevations from imagery) on separate sketch layers mapped from a small config,
  never on survey layers. Each object carries data saying it came from imagery: source image, pixel size, date and
  method, as xdata or a property set.
- Show it's a sketch: a distinct color and linetype for the sketch layers, a note on the drawing, and Claude's recap
  states the expected accuracy from the pixel size.

## Phases

| Phase | Scope | Why this order |
|---|---|---|
| 0. Spike | One block of a project with an attached georeferenced ortho and a survey of the same block. Read the image outside Civil 3D (Python is fine). Extract curb and lane lines three ways: Claude on tiles with a grid, threshold and line fitting for paint, SAM for curbs. Compare each with the survey: offset distance along the line, and the share of length found | Answers whether any method is close enough to be worth the build, and which |
| 1. Pixels in the plugin | `ReadImageTile`, the pixel-to-world transform, the `civil3d_image_tile` MCP tool returning an image | Needed by every method |
| 2. Lane lines | Paint extraction in C#, cleanup, sketch layers and source data | Simplest feature, no model |
| 3. Curbs and the rest | Segmentation sidecar, vectorizing, Claude's review loop; sidewalk, edge of pavement, trees as blocks | Biggest piece; depends on the spike's result |
| 4. More sources | Map 3D connected imagery, then online maps if allowed | Only once the attached-image case works |

## Open questions

- What imagery do projects have, at what resolution, and who owns it (client, county, vendor)? Do the licenses allow
  extracting features?
- What accuracy do users need for this to save time (for example, 1 ft for a concept plan)? This sets whether the
  spike passes.
- Where does the sidecar run, and can every user install it (Python, model files of hundreds of MB, GPU or not)?
- Layer names: the company standard or per project? Recommendation: a config with defaults, overridable per project in
  `claude-notes.md`.
- Should trees be blocks with a canopy size, or canopy outlines?
