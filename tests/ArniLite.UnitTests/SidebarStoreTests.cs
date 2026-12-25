using System;
using System.IO;
using ArniLite.Storage;
using Xunit;

namespace ArniLite.UnitTests
{
    public class SidebarStoreTests
    {
        [Fact]
        public void TitlesAndSortPersistAndIgnoreBrokenFiles()
        {
            var directory = Path.Combine(Path.GetTempPath(), "arni-sidebar-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var path = Path.Combine(directory, "sidebar.json");
                var store = new SidebarStore(path);
                Assert.Equal(SidebarStore.SortRecent, store.ProjectSort);
                store.SetProjectSort(SidebarStore.SortName);
                store.SetChatTitle("chat-1", "  Своё имя  ");
                store.SetProjectName(@"C:\work\demo\", "Витрина");

                var restored = new SidebarStore(path);
                Assert.Equal(SidebarStore.SortName, restored.ProjectSort);
                Assert.Equal("Своё имя", restored.ChatTitle("CHAT-1"));
                Assert.Equal("Витрина", restored.ProjectName(@"C:\work\demo"));

                restored.SetChatTitle("chat-1", " ");
                restored.SetProjectName(@"C:\work\demo", "");
                var cleared = new SidebarStore(path);
                Assert.Equal(string.Empty, cleared.ChatTitle("chat-1"));
                Assert.Equal(string.Empty, cleared.ProjectName(@"C:\work\demo"));

                File.WriteAllText(path, "{");
                var recovered = new SidebarStore(path);
                Assert.Equal(SidebarStore.SortRecent, recovered.ProjectSort);
                Assert.Equal(string.Empty, recovered.ChatTitle("chat-1"));
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }
    }
}
