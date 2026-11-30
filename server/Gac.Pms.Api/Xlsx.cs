using System.IO.Compression;
using System.Security;
using System.Text;

namespace Gac.Pms.Api;

/// <summary>
/// كاتب Excel بسيط بلا مكتبات خارجية: ورقة واحدة من اليمين إلى اليسار، صف عناوين مثبت ومنسّق، ونصوص وأرقام.
/// يكفي للتقارير المصدَّرة (RP-03 وما بعده) ويُفتح في Excel وGoogle Sheets.
/// </summary>
public static class Xlsx
{
    public static byte[] Write(string sheetName, IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<object?>> rows, IReadOnlyList<double>? widths = null)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            void Add(string path, string xml)
            {
                using var w = new StreamWriter(zip.CreateEntry(path, CompressionLevel.Fastest).Open(), new UTF8Encoding(false));
                w.Write(xml);
            }
            Add("[Content_Types].xml", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/><Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/></Types>""");
            Add("_rels/.rels", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>""");
            Add("xl/_rels/workbook.xml.rels", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/><Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/></Relationships>""");
            Add("xl/workbook.xml", $"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><bookViews><workbookView/></bookViews><sheets><sheet name="{Esc(sheetName.Length > 31 ? sheetName[..31] : sheetName)}" sheetId="1" r:id="rId1"/></sheets></workbook>""");
            // 0 عادي، 1 عنوان (عريض بخلفية)، 2 نص ملتف
            Add("xl/styles.xml", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><fonts count="2"><font><sz val="11"/><name val="Arial"/></font><font><b/><sz val="11"/><color rgb="FFFFFFFF"/><name val="Arial"/></font></fonts><fills count="3"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FF1E5D6B"/></patternFill></fill></fills><borders count="1"><border/></borders><cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs><cellXfs count="3"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0" applyAlignment="1"><alignment vertical="top" readingOrder="2"/></xf><xf numFmtId="0" fontId="1" fillId="2" borderId="0" xfId="0" applyFont="1" applyFill="1" applyAlignment="1"><alignment vertical="center" wrapText="1" readingOrder="2"/></xf><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0" applyAlignment="1"><alignment vertical="top" wrapText="1" readingOrder="2"/></xf></cellXfs><cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles></styleSheet>""");

            var sb = new StringBuilder();
            sb.Append("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetViews><sheetView rightToLeft="1" workbookViewId="0"><pane ySplit="1" topLeftCell="A2" activePane="bottomLeft" state="frozen"/></sheetView></sheetViews><cols>""");
            for (var i = 0; i < headers.Count; i++)
                sb.Append($"""<col min="{i + 1}" max="{i + 1}" width="{(widths is not null && i < widths.Count ? widths[i] : 18)}" customWidth="1"/>""");
            sb.Append("</cols><sheetData>");
            Row(sb, 1, headers.Cast<object?>().ToList(), 1);
            var n = 1;
            foreach (var r in rows) Row(sb, ++n, r, 2);
            sb.Append($"""</sheetData><autoFilter ref="A1:{Col(headers.Count - 1)}{Math.Max(n, 1)}"/></worksheet>""");
            Add("xl/worksheets/sheet1.xml", sb.ToString());
        }
        return ms.ToArray();
    }

    private static void Row(StringBuilder sb, int r, IReadOnlyList<object?> cells, int style)
    {
        sb.Append($"""<row r="{r}">""");
        for (var i = 0; i < cells.Count; i++)
        {
            var refName = Col(i) + r;
            switch (cells[i])
            {
                case null: break;
                case int or long or decimal or double or float:
                    sb.Append($"""<c r="{refName}" s="{(style == 1 ? 1 : 0)}"><v>{Convert.ToString(cells[i], System.Globalization.CultureInfo.InvariantCulture)}</v></c>""");
                    break;
                case DateTime d:
                    sb.Append($"""<c r="{refName}" s="{style}" t="inlineStr"><is><t>{d:yyyy-MM-dd}</t></is></c>""");
                    break;
                default:
                    sb.Append($"""<c r="{refName}" s="{style}" t="inlineStr"><is><t xml:space="preserve">{Esc(cells[i]!.ToString()!)}</t></is></c>""");
                    break;
            }
        }
        sb.Append("</row>");
    }

    private static string Col(int i) => i < 26 ? ((char)('A' + i)).ToString() : Col(i / 26 - 1) + (char)('A' + i % 26);

    // يحذف محارف التحكم التي لا يقبلها XML
    private static string Esc(string s) => SecurityElement.Escape(new string(s.Where(ch => ch is '\t' or '\n' or '\r' || ch >= ' ').ToArray())) ?? "";
}
