---
name: sheet_fields
category: sheetsets
description: Put sheet set number and title fields into title block attributes on every layout (AcSm fields), and check that they evaluate
requires_write: true
parameters:
  - name: blockName
    type: string
    required: true
    description: Title block name
  - name: numberTag
    type: string
    required: false
    description: Attribute tag for the sheet number
  - name: titleTag
    type: string
    required: false
    description: Attribute tag for the sheet title
---

## Code Template (civil3d_execute)

```csharp
string blockName = "TITLEBLOCK";      // title block name
string numberTag = "SHEET_NO";        // null to leave alone
string titleTag = "SHEET_TITLE";      // null to leave alone
bool upper = true;                    // \f "%tc1" = uppercase; false keeps the sheet set's capitalization

string Code(string prop) => upper ? $"%<\\AcSm Sheet.{prop} \\f \"%tc1\">%" : $"%<\\AcSm Sheet.{prop}>%";

var results = new List<object>();
int failed = 0;
var layouts = (DBDictionary)Transaction.GetObject(Database.LayoutDictionaryId, OpenMode.ForRead);
foreach (DBDictionaryEntry entry in layouts)
{
    var layout = (Layout)Transaction.GetObject(entry.Value, OpenMode.ForRead);
    if (layout.ModelType) continue;
    var space = (BlockTableRecord)Transaction.GetObject(layout.BlockTableRecordId, OpenMode.ForRead);
    foreach (ObjectId id in space)
    {
        if (id.ObjectClass.DxfName != "INSERT") continue;
        var br = (BlockReference)Transaction.GetObject(id, OpenMode.ForRead);
        var btr = (BlockTableRecord)Transaction.GetObject(br.DynamicBlockTableRecord, OpenMode.ForRead);
        if (!btr.Name.Equals(blockName, StringComparison.OrdinalIgnoreCase)) continue;
        foreach (ObjectId attId in br.AttributeCollection)
        {
            var att = (AttributeReference)Transaction.GetObject(attId, OpenMode.ForRead);
            string prop = att.Tag.Equals(numberTag, StringComparison.OrdinalIgnoreCase) ? "Number"
                        : att.Tag.Equals(titleTag, StringComparison.OrdinalIgnoreCase) ? "Title" : null;
            if (prop == null) continue;
            att.UpgradeOpen();
            var f = new Field(Code(prop));
            att.SetField(f);
            Transaction.AddNewlyCreatedDBObject(f, true);
            f.Evaluate();
            // The top field always says Success: check the child
            var child = f.GetChildren().FirstOrDefault();
            if (att.TextString.Contains("####") || child?.EvaluationStatus.Status.ToString() != "Success") failed++;
            results.Add(new
            {
                layout = layout.LayoutName, att.Tag, prop,
                status = child?.EvaluationStatus.Status.ToString(),
                value = child?.GetStringValue(),
                text = att.TextString,
            });
        }
    }
}
return new { updated = results.Count, failed, results };
```

## Usage Notes
- Use `AcSm Sheet.Number` / `Sheet.Title` fields. `AcVar CurrentSheetNumber` / `CurrentSheetTitle` fields created
  through the API show `####` (child status OtherError) even when the drawing is linked to the sheet set.
- AcSm sheet fields have no link to a particular sheet: each resolves to the sheet for the layout it's on, so the
  same code works on every layout. The drawing must belong to the sheet set (its named object dictionary has an
  `AcSheetSetData` entry pointing to the `.dst`), and each layout must be a sheet in the set.
- Check the **child** field: `f.GetChildren()[0].EvaluationStatus.Status`, `GetStringValue()`, and the attribute's
  `TextString`. The top-level field always reports Success. `####` means the field failed.
- `Field` has no way to list or count its data items (`GetData` takes string keys only). Fields made in the Field
  dialog store no data keys, so there's nothing hidden to copy.
- After a renumber, fields show the new values once each drawing's fields are evaluated again (UPDATEFIELD or REGEN).
