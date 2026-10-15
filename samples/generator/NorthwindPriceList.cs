using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace CatalogEngine.Samples;

/// <summary>
/// Lays out the fabricated "Northwind Seating" price list (samples/northwind-pricelist.pdf). Everything in it is
/// invented. It reproduces what makes real price lists awkward: photo captions that repeat codes, series headings,
/// upholstery blocks, three price grades with empty cells, Turkish-style thousands separators, a section running
/// across a page break, a row without any price, footers, running headers and a discontinued row.
/// </summary>
/// <remarks>
/// Uses the standard Helvetica fonts so every PDF viewer renders it; they cannot encode Turkish letters or the lira
/// sign, so the text is English and the currency comes from the profile.
/// </remarks>
public static class NorthwindPriceList
{
    private const double Left = 40;
    private const double DescriptionX = 95;
    private const double RowSize = 9;
    private static readonly double[] GradeRightEdges = [380, 450, 520];

    public static byte[] Build()
    {
        using var builder = new PdfDocumentBuilder();
        var fonts = new Fonts(
            builder.AddStandard14Font(Standard14Font.Helvetica),
            builder.AddStandard14Font(Standard14Font.HelveticaBold),
            builder.AddStandard14Font(Standard14Font.HelveticaOblique));

        var page = new Page(builder.AddPage(PageSize.A4), fonts);
        page.Text(Left, 800, "NORTHWIND SEATING", 20, bold: true);
        page.Text(Left, 784, "Price list 2026  -  prices in Turkish lira, VAT excluded", 9);
        foreach (var (x, caption) in new[] { (40.0, "NW 01 Aria"), (222.0, "NW 02 Aria"), (404.0, "NW 10 Bora") })
        {
            page.Photo(x, 660, 150, 100);
            page.Text(x, 646, caption, 8);
        }

        var y = page.Section(610, "ARIA SERIES");
        y = page.Block(y, "Fabric upholstery");
        y = page.Row(y, "NW 01", "Aria task chair", "22.001", "23.500", "25.250");
        y = page.Row(y, "NW 02", "Aria task chair, high back", "24.750", "26.300", "28.100");
        y = page.Row(y, "NW 03", "Aria visitor chair", "12.400", "13.150", "-");
        y = page.Block(y - 6, "Leather upholstery");
        y = page.Row(y, "NW 04", "Aria task chair", "31.900", "33.450", "-");
        y = page.Row(y, "NW 05", "Aria task chair, high back", "34.200", "35.990", "-");
        y = page.Section(y - 20, "BORA SERIES");
        y = page.Block(y, "Fabric upholstery");
        y = page.Row(y, "NW 10", "Bora lounge chair", "41.500", "44.250", "47.900");
        page.Row(y, "NW 11", "Bora sofa, 2 seats", "68.990", "72.400", "76.800");
        page.Footer(1, 2);

        // The Bora section continues on page 2 without repeating its heading.
        page = new Page(builder.AddPage(PageSize.A4), fonts);
        page.Text(Left, 800, "NORTHWIND SEATING", 20, bold: true);
        page.Text(Left, 784, "Price list 2026  -  continued", 9);
        y = page.TableHeader(770);
        y = page.Row(y, "NW 12", "Bora sofa, 3 seats", "89.500", "93.990", "99.400");
        y = page.Row(y, "NW 13", "Bora ottoman", "18.750", "19.900", "21.300");
        y = page.Section(y - 20, "COVE SERIES");
        y = page.Block(y, "Mesh upholstery");
        y = page.Row(y, "NW 20", "Cove meeting chair", "9.850", "-", "-");
        y = page.Row(y, "NW 21", "Cove meeting chair, armrests", "11.200", "-", "-");
        y = page.Row(y, "NW 22", "Cove stacking chair", "8.990,50", "-", "-");
        y = page.Row(y, "NW 23", "Cove lounge chair, price on request", "-", "-", "-");
        y = page.Row(y, "NW 99", "Cove prototype, not for sale", "1", "-", "-");
        page.Text(Left, y - 30, "Notes: NW 20 to NW 22 are sold in packs of four. Prices are valid from 1 March 2026.", 8);
        page.Footer(2, 2);

        return builder.Build();
    }

    private sealed record Fonts(
        PdfDocumentBuilder.AddedFont Regular,
        PdfDocumentBuilder.AddedFont Bold,
        PdfDocumentBuilder.AddedFont Italic);

    private sealed class Page(PdfPageBuilder page, Fonts fonts)
    {
        public void Text(double x, double y, string text, double size, bool bold = false, bool italic = false) =>
            page.AddText(text, size, new PdfPoint(x, y), bold ? fonts.Bold : italic ? fonts.Italic : fonts.Regular);

        /// <summary>Right-aligned text, as price columns are typeset.</summary>
        public void TextRight(double right, double y, string text, double size, bool bold = false)
        {
            var font = bold ? fonts.Bold : fonts.Regular;
            var letters = page.MeasureText(text, size, new PdfPoint(0, 0), font);
            var width = letters.Count == 0 ? 0 : letters[^1].EndBaseLine.X - letters[0].StartBaseLine.X;
            page.AddText(text, size, new PdfPoint(right - width, y), font);
        }

        public void Photo(double x, double y, double width, double height) =>
            page.DrawRectangle(new PdfPoint(x, y), width, height);

        /// <summary>A series heading followed by the column titles; returns the baseline of the next line.</summary>
        public double Section(double y, string title)
        {
            Text(Left, y, title, 16, bold: true);
            return TableHeader(y - 20);
        }

        public double TableHeader(double y)
        {
            Text(Left, y, "Code", RowSize, bold: true);
            Text(DescriptionX, y, "Description", RowSize, bold: true);
            string[] grades = ["Grade A", "Grade B", "Grade C"];
            for (var i = 0; i < grades.Length; i++)
            {
                TextRight(GradeRightEdges[i], y, grades[i], RowSize, bold: true);
            }

            return y - 18;
        }

        public double Block(double y, string title)
        {
            Text(Left, y, title, 10, italic: true);
            return y - 16;
        }

        public double Row(double y, string code, string description, params string[] prices)
        {
            Text(Left, y, code, RowSize);
            Text(DescriptionX, y, description, RowSize);
            for (var i = 0; i < prices.Length; i++)
            {
                TextRight(GradeRightEdges[i], y, prices[i], RowSize);
            }

            return y - 15;
        }

        public void Footer(int number, int count)
        {
            Text(Left, 30, "www.northwind.example", 8);
            TextRight(555, 30, $"Page {number} / {count}", 8);
        }
    }
}
