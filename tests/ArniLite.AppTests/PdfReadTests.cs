using System;
using System.IO;
using System.Linq;
using ArniLite.Windows;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Xunit;

namespace ArniLite.AppTests
{
    public class PdfReadTests
    {
        [Fact]
        public void ReadsManyPagesInOneCallAndSaysWhereToResume()
        {
            var root = NewRoot();
            try
            {
                WritePdf(Path.Combine(root, "report.pdf"), "Alpha one", "Bravo two", "Charlie three");
                var workspace = new WorkspaceService();
                workspace.SetRoot(root);

                var first = workspace.ReadPdf("report.pdf", 1, 2);
                var rest = workspace.ReadPdf("report.pdf", first.NextPage, 100);

                Assert.Equal(
                    "3|1:Alpha one|2:Bravo two|next=3 ; 3:Charlie three|next=0",
                    Describe(first) + " ; " + string.Join("|", rest.Pages.Select(page => page.Page + ":" + page.Text)) + "|next=" + rest.NextPage);
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        [Fact]
        public void RejectsFilesThatAreNotPdf()
        {
            var root = NewRoot();
            try
            {
                File.WriteAllText(Path.Combine(root, "notes.txt"), "text");
                var workspace = new WorkspaceService();
                workspace.SetRoot(root);

                Assert.Throws<IOException>(() => workspace.ReadPdf("notes.txt", 1, 10));
                Assert.Throws<IOException>(() => workspace.ReadPdf("../outside.pdf", 1, 10));
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static string Describe(PdfSlice slice)
        {
            return slice.PageCount + "|" + string.Join("|", slice.Pages.Select(page => page.Page + ":" + page.Text)) + "|next=" + slice.NextPage;
        }

        private static string NewRoot()
        {
            var root = Path.Combine(Path.GetTempPath(), "arni-pdf-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            return root;
        }

        private static void WritePdf(string path, params string[] pages)
        {
            var builder = new PdfDocumentBuilder();
            var font = builder.AddStandard14Font(Standard14Font.Helvetica);
            foreach (var text in pages)
            {
                var page = builder.AddPage(PageSize.A4);
                page.AddText(text, 12, new UglyToad.PdfPig.Core.PdfPoint(50, 700), font);
            }

            File.WriteAllBytes(path, builder.Build());
        }
    }
}
