using System;
using System.IO;
using ArniLite.Storage;
using Xunit;

namespace ArniLite.UnitTests
{
    public class ChatArchiveTests
    {
        [Fact]
        public void ArchivePersistsChatsAndProjectsAndIgnoresBrokenFiles()
        {
            var directory = Path.Combine(Path.GetTempPath(), "arni-archive-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var path = Path.Combine(directory, "archive.json");
                var archive = new ChatArchive(path);
                archive.ArchiveChat("chat-1");
                archive.ArchiveProject(@"C:\work\demo\");
                Assert.True(archive.IsChatArchived("chat-1"));
                Assert.True(archive.IsProjectArchived(@"C:\work\demo"));

                var restored = new ChatArchive(path);
                Assert.True(restored.IsChatArchived("CHAT-1"));
                Assert.True(restored.IsProjectArchived(@"C:\work\demo\"));
                restored.UnarchiveChat("chat-1");
                restored.UnarchiveProject(@"C:\work\demo");
                Assert.False(new ChatArchive(path).IsChatArchived("chat-1"));
                Assert.False(new ChatArchive(path).IsProjectArchived(@"C:\work\demo"));

                File.WriteAllText(path, "{");
                var recovered = new ChatArchive(path);
                Assert.Empty(recovered.Chats);
                Assert.Empty(recovered.Projects);
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }
    }
}
