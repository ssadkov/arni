using System;
using System.IO;
using ArniLite.Core;
using Xunit;

namespace ArniLite.UnitTests
{
    public class AutomationResultFileTests
    {
        [Fact]
        public void WriteCreatesUtf8FileWithSanitizedName()
        {
            var folder = Path.Combine(Path.GetTempPath(), "arni-lite-result-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var path = AutomationResultFile.Write(folder, "Главная новость/дня", "тело", new DateTime(2026, 12, 4, 9, 0, 0));
                Assert.True(File.Exists(path));
                Assert.Equal("Главная новость-дня-20261204-090000.txt", Path.GetFileName(path));
                Assert.Equal("тело", File.ReadAllText(path));
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [Fact]
        public void SanitizeFallsBackWhenNameIsEmpty()
        {
            Assert.Equal("arni", AutomationResultFile.Sanitize("   "));
            Assert.Equal("arni", AutomationResultFile.Sanitize("***"));
        }

        [Fact]
        public void WriteRequiresExistingFolder()
        {
            var missing = Path.Combine(Path.GetTempPath(), "arni-lite-missing-" + Guid.NewGuid().ToString("N"));
            Assert.Throws<DirectoryNotFoundException>(() =>
                AutomationResultFile.Write(missing, "task", "body", DateTime.UtcNow));
        }
    }
}
