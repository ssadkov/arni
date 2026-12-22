using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using ArniLite.Api;
using ArniLite.Core;
using ArniLite.Windows;

namespace ArniLite
{
    public sealed partial class ChatSession
    {
        private ChatLane CreateLane(string chatId)
        {
            return new ChatLane(this, chatId, _processes);
        }

        private void LeaveVisible()
        {
            if (_lane == null || _lane.Busy)
            {
                return;
            }

            _lanes.Remove(_lane.ChatId);
            _lane.StreamTimer.Stop();
        }

        private void PublishLane()
        {
            Notify(nameof(Items));
            Notify(nameof(IsBusy));
            Notify(nameof(HasRunningTurn));
            Notify(nameof(CanChangeContext));
            Notify(nameof(CanNavigate));
            Notify(nameof(ChatTitle));
            Notify(nameof(ProjectPath));
            Notify(nameof(ProjectName));
            Notify(nameof(HasProject));
            Notify(nameof(PermissionVisible));
            Notify(nameof(PermissionTitle));
            Notify(nameof(PermissionBody));
            Notify(nameof(Activity));
            Notify(nameof(HasActivity));
            Notify(nameof(ShowLoader));
            Notify(nameof(ModelRoutingNotice));
            RaiseAll();
        }

        private sealed class ChatLane : IUserApproval, IModelCompletion
        {
            public readonly ChatSession Owner;
            public string ChatId;
            public readonly List<ChatMessage> History = new List<ChatMessage>();
            public readonly ObservableCollection<TranscriptRow> Items = new ObservableCollection<TranscriptRow>();
            public readonly WorkspaceService Workspace = new WorkspaceService();
            public readonly LocalToolHost Tools;
            public readonly object StreamGate = new object();
            public readonly StringBuilder PendingText = new StringBuilder();
            public readonly List<TranscriptRow> StreamRows = new List<TranscriptRow>();
            public readonly DispatcherTimer StreamTimer;
            public CancellationTokenSource TurnCancellation;
            public TranscriptRow LiveRow;
            public TaskCompletionSource<bool> Approval;
            public McpBundle Mcp;
            public bool Busy;
            public bool PermissionVisible;
            public string PermissionTitle = string.Empty;
            public string PermissionBody = string.Empty;
            public string Activity = string.Empty;
            public bool ShowLoader;
            public readonly List<string> RoutedModels = new List<string>();
            public string RoutingRequestedModel = string.Empty;
            public string ModelId = string.Empty;
            public bool Background;
            public string RunStatus = string.Empty;

            public ChatLane(ChatSession owner, string chatId, IProcessRunner processes)
            {
                Owner = owner;
                ChatId = chatId;
                Tools = new LocalToolHost(Workspace, processes, owner._journal, this, owner._api, () => owner._tokens.Load());
                StreamTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(60) };
                StreamTimer.Tick += (_, _) => Owner.FlushPendingText(this);
            }

            public bool AllowSideEffectsForSession => Owner._trust;

            public Task<ModelTurn> CompleteAsync(IList<ChatMessage> messages, bool withTools, Action<string> onDelta, CancellationToken cancellationToken)
            {
                return Owner.CompleteAsync(this, messages, withTools, onDelta, cancellationToken);
            }

            public Task<bool> ApproveAsync(string title, string body, CancellationToken cancellationToken)
            {
                return Owner.ApproveAsync(this, title, body, cancellationToken);
            }
        }
    }
}
