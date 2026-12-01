Option Explicit
Dim word, doc, toc, args, docPath, pdfPath, exportError, exportDescription
Set args = WScript.Arguments
If args.Count <> 2 Then WScript.Quit 2
docPath = CStr(args(0))
pdfPath = CStr(args(1))
On Error Resume Next
ExportDocument
exportError = Err.Number
exportDescription = Err.Description
Err.Clear
If IsObject(doc) Then doc.Close 0
If IsObject(word) Then word.Quit
On Error GoTo 0
If exportError <> 0 Then
    WScript.StdErr.WriteLine exportDescription
    WScript.Quit 1
End If

Sub ExportDocument
Set word = CreateObject("Word.Application")
word.Visible = False
word.DisplayAlerts = 0
Set doc = word.Documents.Open(docPath, False, False)
WScript.Echo "Updating document fields..."
doc.Fields.Update
For Each toc In doc.TablesOfContents
    toc.Update
    toc.Range.Font.Size = 10.5
    With toc.Range.ParagraphFormat
        .SpaceBefore = 0
        .SpaceAfter = 0
        .DisableLineHeightGrid = -1
        .PageBreakBefore = 0
        .KeepWithNext = 0
        .KeepTogether = 0
        .LineSpacingRule = 4
        .LineSpacing = 13
    End With
Next
doc.Repaginate
For Each toc In doc.TablesOfContents
    toc.UpdatePageNumbers
Next
doc.Save
WScript.Echo "Exporting PDF..."
doc.ExportAsFixedFormat pdfPath, 17
WScript.Echo "Pages: " & doc.ComputeStatistics(2)
End Sub
