using System.Windows.Interop;
using System.Windows.Threading;

namespace RDCM;

/// <summary>
/// A6: the taskbar jump list (favourites and recent connections by name) and <c>--connect</c> requests from it, whether
/// RDCM was started with one or a second RDCM handed it over.
/// </summary>
public partial class MainWindow
{
    internal bool IsDemo { get; init; }

    private IJumpListPublisher? _jumpListPublisher;
    private IReadOnlyList<JumpListEntry>? _publishedJumpList;
    private bool _jumpListQueued;

    /// <summary>Where the jump list goes. Only the running app sets the Windows taskbar; checks set a double or nothing.</summary>
    internal IJumpListPublisher? JumpListPublisher
    {
        get => _jumpListPublisher;
        set
        {
            _jumpListPublisher = IsDemo ? null : value;
            _publishedJumpList = null;
            QueueJumpListUpdate();
        }
    }

    /// <summary>Rebuilds the jump list once the current change settles; it is republished only when its items change.</summary>
    private void QueueJumpListUpdate()
    {
        if (IsDemo || _jumpListPublisher is null || _jumpListQueued) return;
        _jumpListQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _jumpListQueued = false;
            if (IsDemo || _jumpListPublisher is not { } publisher) return;
            var entries = JumpListContent.Build(_profilesLoaded ? Profiles : [], _favoriteIds, _settings.RecentConnections);
            if (_publishedJumpList is not null && _publishedJumpList.SequenceEqual(entries)) return;
            _publishedJumpList = entries;
            publisher.Publish(entries);
        }));
    }

    /// <summary>
    /// A6: opens the saved connection, or selects its tab when one is already open. An identifier that isn't saved, or a
    /// request while a dialog is open, changes nothing and says so in the status bar.
    /// </summary>
    internal ConnectOutcome HandleConnectRequest(Guid profileId)
    {
        if (IsDemo) return ConnectOutcome.Busy;
        // B11: a connection asked for before the startup reopen isn't reopened (or asked about) again. One asked for while
        // the reopen's Production question is open waits until the reopen is done, instead of being refused as busy.
        if (_reopening)
        {
            _requestsDuringReopen.Add(profileId);
            return ConnectOutcome.Busy;
        }
        if (!_sessionsReopened) _requestedBeforeReopen.Add(profileId);
        var outcome = ConnectHandoff.Resolve(profileId, _profilesLoaded ? Profiles : [],
            Tabs.Select(tab => tab.Identity.ProfileId), ComponentDispatcher.IsThreadModal);
        switch (outcome)
        {
            case ConnectOutcome.Unknown:
                StatusText.Text = ConnectHandoff.UnknownMessage;
                QueueJumpListUpdate();
                break;
            case ConnectOutcome.Busy:
                StatusText.Text = ConnectHandoff.BusyMessage;
                break;
            default:
                // As Recent's buttons: select the connection when the list shows it, then open or select its tab.
                var profile = Profiles.First(item => item.Id == profileId);
                ConnectionsList.SelectedItem = profile;
                OpenTab(profile);
                break;
        }
        return outcome;
    }

    /// <summary>A --connect request without a valid identifier, given when RDCM started.</summary>
    internal void ReportMalformedConnectRequest() => StatusText.Text = ConnectHandoff.MalformedMessage;
}
