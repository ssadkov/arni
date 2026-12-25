using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using ArniLite.Api;
using ArniLite.Core;
using ArniLite.Storage;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace ArniLite.AppTests
{
    public class ChatSessionTests
    {
        [Fact]
        public Task RestartPreservesDraftAndDictationLocksChatNavigationAndSending() => OnDispatcher(async () =>
        {
            using var fixture = new SessionFixture();
            var session = fixture.CreateSession();
            session.SelectedCatalog = new CatalogModel { Id = "local-test" };
            session.Draft = "Несохранённая голосовая задача";
            session.SetInputLocked(true);
            Assert.False(session.CanChangeContext);
            Assert.False(session.SendCommand.CanExecute(null));
            Assert.False(session.NewChatCommand.CanExecute(null));
            session.OpenChatCommand.Execute(fixture.ChatA);
            Assert.Equal(fixture.ProjectB, session.ProjectPath);
            Assert.Throws<InvalidOperationException>(() => session.SaveDraftForRestart());
            session.SetInputLocked(false);
            session.SaveDraftForRestart();
            var restored = fixture.CreateSession();
            Assert.Equal("Несохранённая голосовая задача", restored.Draft);
            Assert.Equal(fixture.ProjectB, restored.ProjectPath);
            Assert.Empty(fixture.CreateSession().Draft); // one-time recovery; never resurrect a sent draft
            await Task.CompletedTask;
        });
        [Fact]
        public Task ChoosingAChatOrStartingANewOneAsksToShowTheConversation() => OnDispatcher(() =>
        {
            using var fixture = new SessionFixture();
            var session = fixture.CreateSession();
            var shown = 0;
            session.ChatShown += (_, _) => shown++;
            session.OpenChatCommand.Execute(fixture.ChatA);
            session.OpenChatCommand.Execute(fixture.ChatA);
            session.NewChatCommand.Execute(null);
            Assert.Equal(3, shown);
            return Task.CompletedTask;
        });

        [Fact]
        public Task PauseSkipsMissedRunsAndEditKeepsTheSameTask() => OnDispatcher(() =>
        {
            using var fixture = new SessionFixture();
            var session = fixture.CreateSession();
            session.Models.Add(new CatalogModel { Id = "test/model-a", Name = "Model A" });
            var path = Path.Combine(fixture.DirectoryPath, "automations.json");
            var automations = new AutomationListViewModel(session, () => false, new AutomationCatalog(path));
            automations.Prompt = "Проверь отчёт";
            automations.CreateCommand.Execute(null);
            var row = automations.Rows[0];
            row.PauseCommand.Execute(null);
            var paused = new AutomationCatalog(path).Items[0];
            Assert.True(paused.Paused);
            Assert.False(AutomationSchedule.IsDue(true, AutomationSchedule.FormatUtc(DateTime.UtcNow.AddMinutes(-5)), DateTime.UtcNow, paused: true));
            row.EditCommand.Execute(null);
            Assert.True(automations.IsEditing);
            automations.Prompt = "Новый текст";
            automations.CreateCommand.Execute(null);
            var edited = new AutomationCatalog(path).Items[0];
            Assert.Equal(paused.Id, edited.Id);
            Assert.Equal("Новый текст", edited.Prompt);
            Assert.True(edited.Paused);
            Assert.Equal(paused.TimeZoneId, edited.TimeZoneId);
            edited.Runs.Insert(0, new StoredAutomationRun
            {
                Status = "completed",
                Trigger = "schedule",
                ModelId = "test/model-a",
                StartedAt = DateTime.UtcNow.ToString("o")
            });
            var catalog = new AutomationCatalog(path);
            catalog.Items[0].Runs.Insert(0, edited.Runs[0]);
            catalog.Save();
            var reloaded = new AutomationListViewModel(session, () => false, new AutomationCatalog(path));
            reloaded.Rows[0].HistoryCommand.Execute(null);
            Assert.Contains(reloaded.History, row => row.Headline.Contains("По расписанию") && row.Headline.Contains("Model A") && row.ResultLine.Contains("Ответ готов"));
            reloaded.Rows[0].PauseCommand.Execute(null);
            var resumed = new AutomationCatalog(path).Items[0];
            Assert.False(resumed.Paused);
            Assert.False(AutomationSchedule.IsDue(resumed.Enabled, resumed.NextRunAt, DateTime.UtcNow, resumed.Paused));
            automations.Stop();
            reloaded.Stop();
            return Task.CompletedTask;
        });

        [Fact]
        public Task TasksFollowTheSignedInAccount() => OnDispatcher(() =>
        {
            using var fixture = new SessionFixture();
            var session = fixture.CreateSession();
            var legacy = Path.Combine(fixture.DirectoryPath, "automations.json");
            File.WriteAllText(legacy, "[{\"Id\":\"a1\",\"Name\":\"Первая\",\"Prompt\":\"один\",\"Interval\":\"manual\",\"Enabled\":false,\"Runs\":[]}]");
            var automations = new AutomationListViewModel(session, () => true, fixture.DirectoryPath);
            Assert.Empty(automations.Rows);
            automations.UseAccount("user-a");
            Assert.Equal("Первая", Assert.Single(automations.Rows).Title);
            Assert.False(File.Exists(legacy));
            automations.UseAccount("user-b");
            Assert.Empty(automations.Rows);
            automations.Prompt = "Вторая задача";
            automations.CreateCommand.Execute(null);
            Assert.Equal("Вторая задача", Assert.Single(automations.Rows).Title);
            automations.UseAccount(null);
            Assert.Empty(automations.Rows);
            automations.UseAccount("user-a");
            Assert.Equal("Первая", Assert.Single(automations.Rows).Title);
            automations.UseAccount("user-b");
            Assert.Equal("Вторая задача", Assert.Single(automations.Rows).Title);
            automations.Stop();
            return Task.CompletedTask;
        });

        [Fact]
        public Task SwitchingChatsRestoresTheirProjectAndGeneralChatClearsIt() => OnDispatcher(async () =>
        {
            using var fixture = new SessionFixture();
            var session = fixture.CreateSession();
            Assert.Equal(fixture.ProjectB, session.ProjectPath);
            session.OpenChatCommand.Execute(fixture.ChatA);
            Assert.Equal(fixture.ProjectA, session.ProjectPath);
            session.NewChatCommand.Execute(null);
            Assert.False(session.HasProject);
            session.NewProjectChatCommand.Execute(fixture.ProjectB);
            Assert.Equal(fixture.ProjectB, session.ProjectPath);
            Assert.Contains(session.ChatRows, row => row.Title == "Новый чат" && row.ProjectPath == fixture.ProjectB);
            await Task.CompletedTask;
        });

        [Fact]
        public Task SearchFindsChatsInsideCollapsedProjects() => OnDispatcher(async () =>
        {
            using var fixture = new SessionFixture();
            var session = fixture.CreateSession();
            session.ToggleProjectCommand.Execute(fixture.ProjectA);
            Assert.DoesNotContain(session.ChatRows, row => row.ChatId == fixture.ChatA);
            session.Search = "альфа";
            Assert.Contains(session.ChatRows, row => row.ChatId == fixture.ChatA);
            Assert.DoesNotContain(session.ChatRows, row => row.ChatId == fixture.ChatB);
            session.Search = string.Empty;
            Assert.DoesNotContain(session.ChatRows, row => row.ChatId == fixture.ChatA);
            await Task.CompletedTask;
        });

        [Fact]
        public Task ArchiveHidesChatsAndProjectsAndSettingsCanRestoreThem() => OnDispatcher(() =>
        {
            using var fixture = new SessionFixture();
            var session = fixture.CreateSession();
            session.OpenChatCommand.Execute(fixture.ChatA);
            var chat = session.ChatRows.First(row => row.ChatId == fixture.ChatA);
            session.ArchiveCommand.Execute(chat);
            Assert.DoesNotContain(session.ChatRows, row => row.ChatId == fixture.ChatA);
            Assert.Contains(session.ChatRows, row => row.ChatId == fixture.ChatB);
            Assert.NotEqual(fixture.ChatA, session.SelectedEntry?.ChatId);
            Assert.Contains(session.ArchivedItems, item => !item.IsProject && item.Key == fixture.ChatA);
            Assert.True(File.Exists(fixture.History.ChatPath(fixture.ChatA)));

            session.Search = "альфа";
            Assert.DoesNotContain(session.ChatRows, row => row.ChatId == fixture.ChatA);
            session.Search = string.Empty;

            var project = session.ChatRows.First(row => row.IsHeader && string.Equals(row.ProjectPath, fixture.ProjectB, StringComparison.OrdinalIgnoreCase));
            session.ArchiveCommand.Execute(project);
            Assert.DoesNotContain(session.ChatRows, row => row.ChatId == fixture.ChatB);
            Assert.DoesNotContain(session.ChatRows, row => row.IsHeader && string.Equals(row.ProjectPath, fixture.ProjectB, StringComparison.OrdinalIgnoreCase));
            Assert.True(Directory.Exists(fixture.ProjectB));

            var reopened = fixture.CreateSession();
            Assert.DoesNotContain(reopened.ChatRows, row => row.ChatId == fixture.ChatA);
            Assert.DoesNotContain(reopened.ChatRows, row => row.ChatId == fixture.ChatB);

            var archivedChat = reopened.ArchivedItems.First(item => !item.IsProject && item.Key == fixture.ChatA);
            reopened.RestoreArchiveCommand.Execute(archivedChat);
            Assert.Contains(reopened.ChatRows, row => row.ChatId == fixture.ChatA);

            var archivedProject = reopened.ArchivedItems.First(item => item.IsProject && string.Equals(item.Key, fixture.ProjectB, StringComparison.OrdinalIgnoreCase));
            reopened.RestoreArchiveCommand.Execute(archivedProject);
            Assert.Contains(reopened.ChatRows, row => row.ChatId == fixture.ChatB);
            Assert.Contains(reopened.ChatRows, row => row.IsHeader && string.Equals(row.ProjectPath, fixture.ProjectB, StringComparison.OrdinalIgnoreCase));
            return Task.CompletedTask;
        });

        [Fact]
        public Task ProjectsSortByFreshChatsThenAlphabetAndKeepFiveVisible() => OnDispatcher(() =>
        {
            using var fixture = new SessionFixture();
            File.SetLastWriteTime(fixture.History.ChatPath(fixture.ChatA), new DateTime(2026, 12, 20, 10, 0, 0));
            File.SetLastWriteTime(fixture.History.ChatPath(fixture.ChatB), new DateTime(2026, 12, 21, 10, 0, 0));
            var extra = new List<string>();
            for (var i = 0; i < 5; i++)
            {
                var id = fixture.History.AllocateChatId();
                fixture.History.Append(id, new ChatMessage { Role = "user", Content = "Ещё чат " + i });
                File.SetLastWriteTime(fixture.History.ChatPath(id), new DateTime(2026, 12, 22, 10, i, 0));
                extra.Add(id);
            }

            var general = fixture.History.AllocateChatId();
            fixture.History.Append(general, new ChatMessage { Role = "user", Content = "Общий свежий" });
            File.SetLastWriteTime(fixture.History.ChatPath(general), new DateTime(2026, 12, 24, 12, 0, 0));
            File.AppendAllLines(Path.Combine(fixture.DirectoryPath, "chat-folders.txt"), extra.ConvertAll(id => id + "\t" + fixture.ProjectA));

            var session = fixture.CreateSession(promptRename: (current, hint) => hint == "RenameProjectHint" ? "Витрина" : "Своё имя");
            var headers = session.ChatRows.Where(row => row.IsHeader).Select(row => row.Title).ToArray();
            Assert.Equal(new[] { "Общие чаты", "project-a", "project-b" }, headers);
            Assert.Equal(5, session.ChatRows.Count(row => !row.IsHeader && !row.IsShowMore && string.Equals(row.ProjectPath, fixture.ProjectA, StringComparison.OrdinalIgnoreCase)));
            Assert.Contains(session.ChatRows, row => row.IsShowMore && string.Equals(row.ProjectPath, fixture.ProjectA, StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(session.ChatRows, row => row.ChatId == fixture.ChatA);

            session.ShowMoreChatsCommand.Execute(session.ChatRows.First(row => row.IsShowMore));
            Assert.Contains(session.ChatRows, row => row.ChatId == fixture.ChatA);
            Assert.DoesNotContain(session.ChatRows, row => row.IsShowMore);

            session.SortByName = true;
            headers = session.ChatRows.Where(row => row.IsHeader).Select(row => row.Title).ToArray();
            Assert.Equal(new[] { "project-a", "project-b", "Общие чаты" }, headers);

            var chat = session.ChatRows.First(row => row.ChatId == fixture.ChatB);
            session.RenameCommand.Execute(chat);
            Assert.Contains(session.ChatRows, row => row.ChatId == fixture.ChatB && row.Title == "Своё имя");
            session.OpenChatCommand.Execute(fixture.ChatB);
            Assert.Equal("Своё имя", session.ChatTitle);

            var project = session.ChatRows.First(row => row.IsHeader && string.Equals(row.ProjectPath, fixture.ProjectA, StringComparison.OrdinalIgnoreCase));
            session.RenameCommand.Execute(project);
            Assert.Contains(session.ChatRows, row => row.IsHeader && row.Title == "Витрина");
            session.OpenChatCommand.Execute(extra[0]);
            Assert.Equal("Витрина", session.ProjectName);

            var reopened = fixture.CreateSession();
            Assert.Equal(SidebarStore.SortName, reopened.ProjectSort);
            Assert.Contains(reopened.ChatRows, row => row.ChatId == fixture.ChatB && row.Title == "Своё имя");
            Assert.Contains(reopened.ChatRows, row => row.IsHeader && row.Title == "Витрина");
            return Task.CompletedTask;
        });

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public Task LinkingAFolderKeepsTheCurrentChatAndPersistsTheProject(bool hasHistory) => OnDispatcher(() =>
        {
            using var fixture = new SessionFixture();
            var initialChatId = fixture.History.NewChat();
            if (hasHistory)
                fixture.History.Append(initialChatId, new ChatMessage { Role = "user", Content = "Начало обсуждения" });
            var notePath = Path.Combine(fixture.ProjectA, "note.txt");
            File.WriteAllText(notePath, "Содержимое проекта", new UTF8Encoding(false));
            string? selectedFolder = null;
            var selections = 0;
            var session = fixture.CreateSession(selectProjectFolder: _ => { selections++; return selectedFolder; });
            var chatId = session.SelectedEntry!.ChatId;
            session.Draft = "Продолжение черновика";
            var attachment = ComposerAttachments.ReadFile(notePath, _ => { });
            session.Attachments.Add(attachment);
            session.ToggleProjectCommand.Execute(fixture.ProjectA);
            var transcript = session.Items.ToArray();
            var originalChatCount = session.Chats.Count;

            session.SetInputLocked(true);
            Assert.False(session.AttachFolderCommand.CanExecute(null));
            session.AttachFolderCommand.Execute(null);
            Assert.Equal(0, selections);
            session.SetInputLocked(false);
            session.AttachFolderCommand.Execute(null); // Cancelled folder picker.
            Assert.False(session.HasProject);

            selectedFolder = fixture.ProjectA;
            session.AttachFolderCommand.Execute(null);

            Assert.Equal(chatId, fixture.History.CurrentChatId());
            Assert.Equal(originalChatCount, session.Chats.Count);
            Assert.Equal(transcript, session.Items.ToArray());
            Assert.Equal("Продолжение черновика", session.Draft);
            Assert.Same(attachment, Assert.Single(session.Attachments));
            Assert.Equal(fixture.ProjectA, session.ProjectPath);
            Assert.Equal(chatId, session.SelectedEntry?.ChatId);
            Assert.Equal(fixture.ProjectA, session.SelectedEntry?.ProjectPath);
            Assert.False(session.AttachFolderCommand.CanExecute(null));
            Assert.Contains("note.txt", session.ProjectFiles);
            session.OpenProjectFileCommand.Execute("note.txt");
            Assert.Equal("Содержимое проекта", session.FilePreviewBody);

            var reopened = fixture.CreateSession();
            Assert.Equal(chatId, reopened.SelectedEntry?.ChatId);
            Assert.Equal(fixture.ProjectA, reopened.ProjectPath);
            Assert.Equal(transcript.Select(row => row.Body), reopened.Items.Select(row => row.Body));
            return Task.CompletedTask;
        });

        [Fact]
        public Task FolderPickersStartAtTheParentOfTheLastProjectAfterRestart() => OnDispatcher(() =>
        {
            using var fixture = new SessionFixture();
            var projects = Path.Combine(fixture.DirectoryPath, "other-projects");
            var lastProject = Path.Combine(projects, "recent");
            Directory.CreateDirectory(lastProject);
            var session = fixture.CreateSession(selectProjectFolder: startPath =>
            {
                Assert.Equal(fixture.DirectoryPath, startPath);
                return lastProject;
            });
            session.NewChatCommand.Execute(null);
            session.AttachFolderCommand.Execute(null);
            Assert.Equal(lastProject, session.ProjectPath);

            session.NewChatCommand.Execute(null);
            fixture.History.Append(session.SelectedEntry!.ChatId, new ChatMessage { Role = "user", Content = "Общий чат" });
            var startPaths = new System.Collections.Generic.List<string>();
            var reopened = fixture.CreateSession(selectProjectFolder: startPath =>
            {
                startPaths.Add(startPath);
                return null;
            });
            reopened.AttachFolderCommand.Execute(null);
            reopened.ChooseFolderCommand.Execute(null);
            Assert.Equal(new[] { projects, projects }, startPaths);
            Assert.False(reopened.HasProject);

            Directory.Delete(lastProject);
            reopened.AttachFolderCommand.Execute(null);
            Assert.Equal(fixture.DirectoryPath, startPaths.Last());
            return Task.CompletedTask;
        });

        [Fact]
        public Task FolderPickerKeepsATopLevelProjectInsteadOfSelectingTheDrive() => OnDispatcher(() =>
        {
            using var fixture = new SessionFixture();
            var topLevelProject = new DirectoryInfo(fixture.DirectoryPath);
            while (topLevelProject.Parent?.Parent != null) topLevelProject = topLevelProject.Parent;
            File.WriteAllLines(Path.Combine(fixture.DirectoryPath, "folders.txt"),
                new[] { topLevelProject.Root.FullName, topLevelProject.FullName });
            var generalChatId = fixture.History.NewChat();
            fixture.History.Append(generalChatId, new ChatMessage { Role = "user", Content = "Общий чат" });
            string? initialPath = null;
            var session = fixture.CreateSession(selectProjectFolder: startPath =>
            {
                initialPath = startPath;
                return null;
            });
            session.AttachFolderCommand.Execute(null);
            Assert.Equal(topLevelProject.FullName, initialPath);
            Assert.False(session.HasProject);
            return Task.CompletedTask;
        });

        [Fact]
        public Task FilePreviewReadsTextWithoutCallingTheModelOrRunningAProcess() => OnDispatcher(async () =>
        {
            using var fixture = new SessionFixture();
            File.WriteAllText(Path.Combine(fixture.ProjectB, "sample.txt"), "Локальный просмотр", new UTF8Encoding(false));
            var session = fixture.CreateSession();
            session.OpenProjectFileCommand.Execute("sample.txt");
            Assert.True(session.HasFilePreview);
            Assert.Equal("Локальный просмотр", session.FilePreviewBody);
            session.ClosePreviewCommand.Execute(null);
            Assert.False(session.HasFilePreview);
            await Task.CompletedTask;
        });

        [Fact]
        public Task ASecondChatRunsWhileTheFirstIsStillReplying() => OnDispatcher(async () =>
        {
            using var fixture = new SessionFixture();
            var handler = new TwoChatHandler();
            using var client = new HttpClient(handler);
            var session = fixture.CreateSession(client);
            session.SelectedCatalog = new CatalogModel { Id = "local-test" };
            session.NewChatCommand.Execute(null);
            var first = session.SelectedEntry!.ChatId;
            session.Draft = "Первый запрос";
            session.SendCommand.Execute(null);
            await WithTimeout(handler.Stream.Paused.Task);
            Assert.True(session.IsBusy);
            Assert.True(session.CanNavigate);
            Assert.True(session.NewChatCommand.CanExecute(null));
            Assert.False(session.SendCommand.CanExecute(null));

            session.NewChatCommand.Execute(null);
            var second = session.SelectedEntry!.ChatId;
            Assert.NotEqual(first, second);
            Assert.False(session.IsBusy);
            Assert.True(session.HasRunningTurn);
            var secondDone = new TaskCompletionSource<bool>();
            session.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(ChatSession.IsBusy) && !session.IsBusy && session.Items.Any(row => row.Body == "Второй ответ"))
                {
                    secondDone.TrySetResult(true);
                }
            };
            session.Draft = "Второй запрос";
            session.SendCommand.Execute(null);
            await WithTimeout(secondDone.Task);
            Assert.Contains(session.Items, row => row.Title == "Arni" && row.Body == "Второй ответ");
            Assert.Equal(new[] { "Второй ответ" }, fixture.History.Load(second).Where(message => message.Role == "assistant").Select(message => message.Content));

            session.OpenChatCommand.Execute(first);
            Assert.Equal(first, session.SelectedEntry?.ChatId);
            Assert.True(session.IsBusy);
            Assert.Contains(session.Items, row => row.Body == "Первый запрос");
            var stopped = new TaskCompletionSource<bool>();
            session.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(ChatSession.IsBusy) && !session.IsBusy)
                {
                    stopped.TrySetResult(true);
                }
            };
            session.StopCommand.Execute(null);
            await WithTimeout(stopped.Task);
            var firstMessages = fixture.History.Load(first);
            Assert.Contains(firstMessages, message => message.Role == "assistant" && message.Content == "Часть ответа");
            Assert.Equal(new[] { "Второй ответ" }, fixture.History.Load(second).Where(message => message.Role == "assistant").Select(message => message.Content));
        });

        [Fact]
        public Task StopCancelsTheActiveStreamAndPersistsPartialTextOnce() => OnDispatcher(async () =>
        {
            using var fixture = new SessionFixture();
            var stream = new PausingStream();
            var handler = new StreamHandler(stream);
            using var client = new HttpClient(handler);
            var session = fixture.CreateSession(client);
            session.SelectedCatalog = new CatalogModel { Id = "local-test" };
            session.NewChatCommand.Execute(null);
            session.Draft = "Проверка отмены";
            var idle = new TaskCompletionSource<bool>();
            session.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(ChatSession.IsBusy) && !session.IsBusy) idle.TrySetResult(true);
            };
            session.SendCommand.Execute(null);
            await WithTimeout(stream.Paused.Task);
            Assert.True(handler.SawTools);
            Assert.True(session.IsBusy);
            Assert.True(session.StopCommand.CanExecute(null));
            session.StopCommand.Execute(null);
            await WithTimeout(idle.Task);
            var messages = fixture.History.Load(fixture.History.CurrentChatId());
            Assert.Equal(new[] { "Часть ответа" }, messages.Where(message => message.Role == "assistant").Select(message => message.Content));
            Assert.Single(session.Items.Where(row => row.Title == "Arni" && row.Body == "Часть ответа"));
            Assert.False(session.StopCommand.CanExecute(null));
        });

        private static async Task WithTimeout(Task task)
        {
            Assert.Same(task, await Task.WhenAny(task, Task.Delay(5000)));
            await task;
        }

        [Fact]
        public Task LanguageSwitchUpdatesLiveBindingsAndAccountWithoutNetworkRequests() => OnDispatcher(async () =>
        {
            using var fixture = new SessionFixture();
            var handler = new AccountHandler();
            using var client = new HttpClient(handler);
            var session = fixture.CreateSession(client);
            await session.LoadAccountAsync();
            var label = (System.Windows.Controls.TextBlock)System.Windows.Markup.XamlReader.Parse(
                "<TextBlock xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:local='clr-namespace:ArniLite;assembly=ArniLite' Text='{local:Loc Settings}' />");
            try
            {
                StringCatalog.SetLanguage("en");
                session.RefreshLocalization();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Equal("Settings", label.Text);
                Assert.Equal("Free account", session.Account!.AccountType);
                Assert.Equal("free", session.Models[0].PriceLabel);
                StringCatalog.SetLanguage("kk");
                session.RefreshLocalization();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Equal("Баптаулар", label.Text);
                Assert.Equal("Тегін аккаунт", session.Account!.AccountType);
                Assert.Equal("тегін", session.Models[0].PriceLabel);
                Assert.Equal("Задача бета", session.ChatTitle);
                Assert.Equal(1, handler.CatalogRequests);
                Assert.Equal(0, handler.ModelRequests);
            }
            finally { StringCatalog.SetLanguage("ru"); }
        });

        [Fact]
        public Task MediaPreviewDoesNotReadLargeFilesAsTextOrStartPlaybackAutomatically() => OnDispatcher(async () =>
        {
            using var fixture = new SessionFixture();
            var path = Path.Combine(fixture.ProjectB, "large.wav");
            using (var file = File.Create(path)) file.SetLength(2 * 1024 * 1024);
            var session = fixture.CreateSession();
            session.OpenProjectFileCommand.Execute("large.wav");
            Assert.True(session.HasMediaPreview);
            Assert.True(session.IsAudioPreview);
            Assert.False(session.HasTextPreview);
            Assert.Equal(string.Empty, session.FilePreviewBody);
            var view = new MediaPreviewControl { SourcePath = session.FilePreviewPath, IsAudio = true };
            var player = (System.Windows.Controls.MediaElement)view.FindName("Player");
            Assert.Null(player.Source);
            view.Release();
            Assert.Null(player.Source);
            session.ClosePreviewCommand.Execute(null);
            Assert.False(session.HasMediaPreview);
            Assert.Equal(string.Empty, session.FilePreviewPath);
            await Task.CompletedTask;
        });

        [Fact]
        public Task AccountLoadsWhenCatalogFailsAndRemainsVisibleOnRefreshFailure() => OnDispatcher(async () =>
        {
            using var fixture = new SessionFixture();
            var handler = new AccountHandler { FailCatalog = true };
            using var client = new HttpClient(handler);
            var session = fixture.CreateSession(client);
            await session.LoadAccountAsync();
            Assert.Equal("user@example.com", session.AccountTitle);
            Assert.Contains("Бесплатные шаги: 9 из 150", session.Account!.LimitLines);
            Assert.Empty(session.Models);
            handler.FailAccount = true;
            await session.RefreshAccountAsync();
            Assert.Equal("user@example.com", session.AccountTitle);
            Assert.Contains("Бесплатные шаги: 9 из 150", session.Account.LimitLines);
            Assert.Equal("Не удалось обновить лимиты. Нажмите «Обновить».", session.AccountError);
        });

        [Fact]
        public Task LimitsRefreshAfterTurnWithoutReloadingTheModelSelection() => OnDispatcher(async () =>
        {
            using var fixture = new SessionFixture();
            var handler = new AccountHandler();
            using var client = new HttpClient(handler);
            var session = fixture.CreateSession(client);
            await session.LoadAccountAsync();
            var selected = session.SelectedCatalog;
            var refreshed = new TaskCompletionSource<bool>();
            session.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(ChatSession.Account) && session.Account!.LimitLines.Contains("Бесплатные шаги: 8 из 150")) refreshed.TrySetResult(true);
            };
            session.Draft = "Ответь коротко";
            session.SendCommand.Execute(null);
            await WithTimeout(refreshed.Task);
            Assert.Same(selected, session.SelectedCatalog);
            Assert.Equal(1, handler.CatalogRequests);
            Assert.Equal(1, handler.ModelRequests);
        });

        [Fact]
        public Task DeepSeekBonusStaysSeparateAndRefreshesAfterTheSelectedModelAnswers() => OnDispatcher(async () =>
        {
            using var fixture = new SessionFixture();
            var handler = new AccountHandler { BonusBalance = 15000000 };
            using var client = new HttpClient(handler);
            var session = fixture.CreateSession(client);
            await session.LoadAccountAsync();
            var deepSeek = session.Models.Single(model => model.Id == AccountHandler.DeepSeekId);
            Assert.Equal("DeepSeek V4.1 Flash", deepSeek.Name);
            Assert.Contains(" · Бонус · ", deepSeek.Display);
            Assert.False(deepSeek.Free);
            Assert.True(session.SelectedCatalog.Free);
            Assert.Contains("$0.00", session.Account!.BalanceText);
            Assert.Contains("$15.00 из $15.00", session.Account.BonusSummary);
            Assert.Equal("$15.00*", session.AccountChip);
            Assert.StartsWith("* Из этой суммы $15.00 доступны только для DeepSeek V4.1 Flash.", session.AccountTooltip);
            Assert.Equal(new[] { "На 5 часов доступно $5.00", "На неделю доступно $10.00" }, session.Account.BonusLimits);

            session.SelectedCatalog = deepSeek;
            session.FreeOnly = true;
            Assert.DoesNotContain(deepSeek, session.Models);
            session.FreeOnly = false;
            session.SelectedCatalog = deepSeek;
            var refreshed = new TaskCompletionSource<bool>();
            session.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(ChatSession.Account) && session.Account!.BonusSummary.Contains("$0.00 из $15.00"))
                    refreshed.TrySetResult(true);
            };
            session.Draft = "Ответь коротко";
            session.SendCommand.Execute(null);
            await WithTimeout(refreshed.Task);

            Assert.Equal(AccountHandler.DeepSeekId, handler.RequestedModel);
            Assert.Same(deepSeek, session.SelectedCatalog);
            Assert.False(deepSeek.HasBonus);
            Assert.DoesNotContain(" · Бонус · ", deepSeek.Display);
            Assert.Equal("$0.00", session.AccountChip);
            Assert.Equal("user@example.com", session.AccountTooltip);
            Assert.Equal(1, handler.CatalogRequests);
        });

        [Theory]
        [InlineData("yandex", "YandexAccountIcon")]
        [InlineData("google", "GoogleAccountIcon")]
        [InlineData("vk", "VkAccountIcon")]
        [InlineData("unknown", "DefaultAccountIcon")]
        [InlineData(null, "DefaultAccountIcon")]
        public Task AccountIconUsesTheVerifiedProviderFromTheApi(string? provider, string resourceKey) => OnDispatcher(async () =>
        {
            var user = new Newtonsoft.Json.Linq.JObject { ["email"] = "fake@gmail.com", ["authProvider"] = provider };
            var account = AccountInfo.Parse(new Newtonsoft.Json.Linq.JObject { ["user"] = user }.ToString());
            var icons = (System.Windows.ResourceDictionary)System.Windows.Application.LoadComponent(
                new Uri("/ArniLite;component/UI/AccountProviderIcons.xaml", UriKind.Relative));
            var icon = new System.Windows.Controls.Image
            {
                DataContext = new { Chat = new { Account = account } },
                Style = (System.Windows.Style)icons["AccountProviderIcon"],
            };
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Same(icons[resourceKey], icon.Source);
            Assert.True(icon.Source.Width > 0);
        });

        [Fact]
        public Task RejectedModelIsRemovedWithoutSilentlySwitchingOrRetrying() => OnDispatcher(async () =>
        {
            using var fixture = new SessionFixture();
            var handler = new AccountHandler { RejectModel = true };
            using var client = new HttpClient(handler);
            var session = fixture.CreateSession(client);
            await session.LoadAccountAsync();
            var rejected = session.SelectedCatalog.Id;
            var idle = new TaskCompletionSource<bool>();
            session.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(ChatSession.IsBusy) && !session.IsBusy) idle.TrySetResult(true);
            };
            session.Draft = "Проверь";
            session.SendCommand.Execute(null);
            await WithTimeout(idle.Task);
            Assert.Null(session.SelectedCatalog);
            Assert.DoesNotContain(session.Models, model => model.Id == rejected);
            Assert.Contains(session.Items, row => row.Body == "Провайдер отклонил эту модель для Arni. Выберите другую модель.");
            Assert.Equal(1, handler.ModelRequests);
            Assert.NotEqual("Новый чат", session.ChatRows.Single(row => row == session.SelectedEntry).Title);
        });

        [Fact]
        public Task ToolRoundDoesNotDuplicateStreamedMessages() => OnDispatcher(async () =>
        {
            using var fixture = new SessionFixture();
            File.WriteAllText(Path.Combine(fixture.ProjectB, "sample.txt"), "test");
            using var client = new HttpClient(new ToolRoundHandler());
            var session = fixture.CreateSession(client);
            session.SelectedCatalog = new CatalogModel { Id = "local-test:free" };
            session.Draft = "Прочитай sample.txt";
            var idle = new TaskCompletionSource<bool>();
            session.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(ChatSession.IsBusy) && !session.IsBusy) idle.TrySetResult(true);
            };
            session.SendCommand.Execute(null);
            await WithTimeout(idle.Task);
            Assert.Equal(new[] { "Читаю файл.", "Файл прочитан." }, session.Items.Where(row => row.Title == "Arni").Select(row => row.Body));
            Assert.Contains(session.Items, row => row.Title == "read_file" && row.DisplayTitle == "Чтение файла · sample.txt");
            Assert.Equal("local-test:free → Gemini 3.5 Flash Lite · бесплатно", session.ModelRoutingNotice);
            Assert.Equal("local-test:free", session.SelectedCatalog.Id);
            Assert.False(session.ShowLoader);
            session.NewChatCommand.Execute(null);
            Assert.Empty(session.ModelRoutingNotice);
        });

        private static Task OnDispatcher(Func<Task> action)
        {
            var completion = new TaskCompletionSource<bool>();
            var thread = new Thread(() =>
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                dispatcher.BeginInvoke(new Action(async () =>
                {
                    try { await action(); completion.TrySetResult(true); }
                    catch (Exception ex) { completion.TrySetException(ex); }
                    finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Send); }
                }));
                Dispatcher.Run();
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            return completion.Task;
        }

        private sealed class SessionFixture : IDisposable
        {
            public string DirectoryPath { get; } = Path.Combine(Path.GetTempPath(), "arni-ui-tests-" + Guid.NewGuid().ToString("N"));
            public string ProjectA { get; }
            public string ProjectB { get; }
            public string ChatA { get; }
            public string ChatB { get; }
            public ChatHistory History { get; }

            public SessionFixture()
            {
                ProjectA = Path.Combine(DirectoryPath, "project-a");
                ProjectB = Path.Combine(DirectoryPath, "project-b");
                Directory.CreateDirectory(ProjectA);
                Directory.CreateDirectory(ProjectB);
                History = new ChatHistory(Path.Combine(DirectoryPath, "chats"));
                ChatA = History.NewChat();
                History.Append(ChatA, new ChatMessage { Role = "user", Content = "Задача альфа" });
                ChatB = History.NewChat();
                History.Append(ChatB, new ChatMessage { Role = "user", Content = "Задача бета" });
                File.WriteAllLines(Path.Combine(DirectoryPath, "chat-folders.txt"), new[] { ChatA + "\t" + ProjectA, ChatB + "\t" + ProjectB });
                File.WriteAllLines(Path.Combine(DirectoryPath, "folders.txt"), new[] { ProjectA, ProjectB });
            }

            public ChatSession CreateSession(HttpClient? client = null, Func<string, string?>? selectProjectFolder = null, Func<string, string, string?>? promptRename = null) => new ChatSession(
                new ArniApiClient(client ?? new HttpClient(new RejectNetwork())), new MemoryToken(), new OsFacts(), new RejectProcesses(),
                DirectoryPath, selectProjectFolder, promptRename);

            public void Dispose() => Directory.Delete(DirectoryPath, true);
        }

        private sealed class MemoryToken : ITokenStore
        {
            public string? Load() => "local-test-token";
            public void Save(string token) => throw new NotSupportedException();
            public void Clear() { }
        }

        private sealed class RejectProcesses : IProcessRunner
        {
            public Task<ProcessRunResult> RunPowerShellAsync(string command, int timeoutMs, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected process");
            public Task<ProcessRunResult> RunProcessAsync(string fileName, string arguments, string standardInput, string workingDirectory, int timeoutMs, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected process");
        }

        private sealed class RejectNetwork : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected network request");
        }

        private sealed class StreamHandler : HttpMessageHandler
        {
            private readonly Stream _stream;
            public bool SawTools { get; private set; }
            public StreamHandler(Stream stream) { _stream = stream; }
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (request.Method == HttpMethod.Post)
                {
                    var payload = Newtonsoft.Json.Linq.JObject.Parse(await request.Content.ReadAsStringAsync());
                    SawTools = payload["tools"] is Newtonsoft.Json.Linq.JArray tools && tools.Count > 0;
                }
                var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(_stream) };
                response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/event-stream");
                return response;
            }
        }

        private sealed class AccountHandler : HttpMessageHandler
        {
            public const string DeepSeekId = "deepseek/deepseek-v4.1-flash-1017";
            public bool FailCatalog { get; set; }
            public bool FailAccount { get; set; }
            public bool RejectModel { get; set; }
            public int? BonusBalance { get; set; }
            public string? RequestedModel { get; private set; }
            public int CatalogRequests { get; private set; }
            public int ModelRequests { get; private set; }
            private int _remaining = 9;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (request.RequestUri.AbsolutePath == "/api/account")
                {
                    if (FailAccount) return Json("{\"error\":\"unavailable\"}", HttpStatusCode.ServiceUnavailable);
                    var budget = BonusBalance.HasValue
                        ? "{\"enabled\":true,\"balanceMicros\":0,\"bonus\":{\"balanceMicros\":" + BonusBalance.Value
                            + ",\"grantedMicros\":15000000,\"expiresAt\":\"2099-12-14T18:59:59Z\",\"models\":[\"" + DeepSeekId
                            + "\"],\"fiveHour\":{\"remainingMicros\":5000000},\"weekly\":{\"remainingMicros\":10000000}}}"
                        : "null";
                    return Json("{\"user\":{\"email\":\"user@example.com\",\"plan\":\"FREE\",\"budget\":" + budget
                        + ",\"freeSteps\":{\"remaining\":" + _remaining + ",\"limit\":150}}}");
                }
                if (request.RequestUri.AbsolutePath == "/api/models")
                {
                    CatalogRequests++;
                    if (FailCatalog) return Json("{\"error\":\"unavailable\"}", HttpStatusCode.ServiceUnavailable);
                    var deepSeek = BonusBalance.HasValue
                        ? ",{\"id\":\"" + DeepSeekId + "\",\"name\":\"DeepSeek V4.1 Flash · бонус $15.00 до 14.12\",\"arni_provider\":\"openrouter\",\"arni_bonus\":{\"balanceMicros\":15000000}}"
                        : string.Empty;
                    return Json("{\"data\":[{\"id\":\"test/model-a\",\"arni_free\":true},{\"id\":\"test/model-b\",\"arni_free\":true}" + deepSeek + "]}");
                }
                ModelRequests++;
                if (RejectModel) return Json("{\"error\":\"test/model-a is only available on agentic harnesses.\"}", HttpStatusCode.Forbidden);
                if (BonusBalance.HasValue)
                {
                    var payload = Newtonsoft.Json.Linq.JObject.Parse(await request.Content.ReadAsStringAsync());
                    RequestedModel = (string?)payload["model"];
                    if (RequestedModel == DeepSeekId) BonusBalance = 0;
                }
                _remaining--;
                return Json("{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"Готово.\"},\"finish_reason\":\"stop\"}]}");
            }

            private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
                new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }

        private sealed class ToolRoundHandler : HttpMessageHandler
        {
            private int _requests;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var body = _requests++ == 0
                    ? "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"Читаю файл.\",\"tool_calls\":[{\"id\":\"read-1\",\"type\":\"function\",\"function\":{\"name\":\"read_file\",\"arguments\":\"{\\\"path\\\":\\\"sample.txt\\\"}\"}}]},\"finish_reason\":\"tool_calls\"}]}"
                    : "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"Файл прочитан.\"},\"finish_reason\":\"stop\"}]}";
                var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                response.Headers.Add("X-Arni-Routed-From", "local-test:free");
                response.Headers.Add("X-Arni-Served-Model", "gemini-3.5-flash-lite");
                return Task.FromResult(response);
            }
        }

        private sealed class TwoChatHandler : HttpMessageHandler
        {
            private int _posts;
            public PausingStream Stream { get; } = new PausingStream();
            public int Posts => _posts;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (request.Content != null)
                {
                    await request.Content.ReadAsStringAsync();
                }

                var completion = request.RequestUri != null && request.RequestUri.AbsolutePath.EndsWith("/api/chat/completions", StringComparison.Ordinal);
                if (!completion)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
                }

                if (Interlocked.Increment(ref _posts) == 1)
                {
                    var streaming = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(Stream) };
                    streaming.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/event-stream");
                    return streaming;
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"Второй ответ\"},\"finish_reason\":\"stop\"}]}", Encoding.UTF8, "application/json")
                };
            }
        }

        private sealed class PausingStream : Stream
        {
            private readonly byte[] _chunk = Encoding.UTF8.GetBytes("data: {\"choices\":[{\"delta\":{\"content\":\"Часть ответа\"}}]}\n\n");
            private bool _sent;
            public TaskCompletionSource<bool> Paused { get; } = new TaskCompletionSource<bool>();
            public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                if (!_sent)
                {
                    _sent = true;
                    Array.Copy(_chunk, 0, buffer, offset, _chunk.Length);
                    return _chunk.Length;
                }
                Paused.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return 0;
            }
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
