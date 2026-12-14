/*
 * Radegast Metaverse Client
 * Copyright (c) 2026, Sjofn LLC
 * All rights reserved.
 *
 * Radegast is free software: you can redistribute it and/or modify
 * it under the terms of the GNU Lesser General Public License as published
 * by the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful, but WITHOUT
 * ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS
 * FOR A PARTICULAR PURPOSE. See the GNU Lesser General Public License for more details.
 *
 * You should have received a copy of the GNU Lesser General Public License
 * along with this program. If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LibreMetaverse;
using Radegast.Veles.PluginApi;

namespace Veles.Plugin.FirestormChatLog;

/// <summary>
/// Mirrors nearby chat and IMs (incoming and outgoing) into Firestorm's
/// conversation-log directory, in Firestorm's own layout and line format, and
/// imports Firestorm history into Veles' core log files so it appears in the
/// chat/IM scrollback. The core logger keeps writing its own files as usual —
/// this plugin only adds the Firestorm copies and the history import.
/// </summary>
[VelesPlugin("Firestorm Chat Log",
    Description = "Reads and writes chat logs in Firestorm's log directory/format (auto-detected from Firestorm settings), and imports Firestorm history into Veles chat scrollback on startup.",
    Author = "Local install",
    Version = "1.0.0",
    Url = "https://radegast.life/")]
public sealed class FirestormChatLogPlugin : IVelesPlugin
{
    private const string PreferenceTabId = "firestormchatlog.settings";
    private const string CommandName = "fslogs";

    private IPluginContext _ctx = null!;
    private readonly object _gate = new();
    private readonly HashSet<string> _importedFor = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<UUID, string> _partnerNames = new();
    private readonly Dictionary<UUID, string> _knownGroups = new();

    private bool _enabled = true;
    private bool _importOnStartup = true;
    private string _dirOverride = string.Empty;

    private FirestormLogWriter? _writer;
    private string? _writerKey;

    // Preferences-tab controls (created by BuildPreferenceTab, read on Apply).
    private CheckBox? _enabledBox;
    private CheckBox? _importBox;
    private TextBox? _dirBox;
    private TextBlock? _statusText;

    public void Attach(IPluginContext context)
    {
        _ctx = context;

        _enabled = _ctx.GetSetting("enabled") != "false";
        _importOnStartup = _ctx.GetSetting("import_on_startup") != "false";
        _dirOverride = _ctx.GetSetting("dir") ?? string.Empty;

        _ctx.ChatReceived += OnChatReceived;
        _ctx.IMReceived += OnIMReceived;
        _ctx.Connected += OnConnected;
        try
        {
            _ctx.NetCom.ChatSent += OnChatSent;
            _ctx.NetCom.InstantMessageSent += OnInstantMessageSent;
        }
        catch { /* NetCom unavailable in this host version — incoming logging still works */ }

        _ctx.AddPreferenceTab(new PluginPreferenceTab(
            PreferenceTabId, "Firestorm Chat Log", BuildPreferenceTab)
        {
            OnApply = ApplyPreferenceTab,
        });

        _ctx.RegisterCommand(CommandName, "Firestorm chat log import/status",
            $"{CommandName} [import|status]", OnCommand);

        var root = ResolveRoot(GetAvatarName());
        _ctx.LogToChat(root != null
            ? $"[FirestormChatLog] Firestorm log directory: {root}" +
              (_enabled ? string.Empty : " (logging disabled in plugin preferences)")
            : "[FirestormChatLog] Firestorm log directory not found (set it in the plugin's Preferences tab).");

        Diag($"Attach enabled={_enabled} netcomNull={_ctx.NetCom == null} avatar='{GetAvatarName()}' root={ResolveRoot(GetAvatarName()) ?? "(none)"}");
        TryStartupImport();
    }

    public void Detach()
    {
        _ctx.ChatReceived -= OnChatReceived;
        _ctx.IMReceived -= OnIMReceived;
        _ctx.Connected -= OnConnected;
        try
        {
            _ctx.NetCom.ChatSent -= OnChatSent;
            _ctx.NetCom.InstantMessageSent -= OnInstantMessageSent;
        }
        catch { }
        _ctx.RemovePreferenceTab(PreferenceTabId);
        _ctx.UnregisterCommand(CommandName);
    }

    public void Dispose() => Detach();

    /// <summary>Diagnostic logging for outgoing-path troubleshooting (Veles.log).</summary>
    private static void Diag(string message)
    {
        try { LibreMetaverse.Logger.Log("[FirestormChatLog] " + message, Microsoft.Extensions.Logging.LogLevel.Information); }
        catch { }
    }

    private static string Trunc(string s) => s.Length <= 60 ? s : s[..60] + "...";

    // ── Incoming nearby chat ────────────────────────────────────────────────

    private void OnChatReceived(object? sender, ChatEventArgs e)
    {
        if (!_enabled) return;
        try
        {
            // Diagnostic for empty-text local chat lines: capture the raw
            // type byte/length of every avatar-sourced event.
            if (e.SourceType == ChatSourceType.Agent)
                Diag($"ChatRecv agent from='{e.FromName}' typeByte={(byte)e.Type} type={e.Type} audible={e.AudibleLevel} len={e.Message?.Length ?? -1} msg='{Trunc(e.Message ?? string.Empty)}'");

            if (e.Type is ChatType.StartTyping or ChatType.StopTyping) return;
            if (e.SourceType is not (ChatSourceType.Agent or ChatSourceType.Object)) return;
            if (e.SourceType == ChatSourceType.Object &&
                e.Message.StartsWith("@", StringComparison.Ordinal))
                return; // RLV command from a scripted object — the core suppresses it too.
            if (e.SourceType == ChatSourceType.Object && IsMutedObject(e)) return;

            if (e.FromName == GetAvatarName())
                Diag($"ChatReceived ECHO of own message: '{Trunc(e.Message)}'");
            var display = FormatNearby(e.FromName, e.Message, e.Type);
            GetWriter()?.WriteNearby(DateTime.Now, display);
        }
        catch (Exception ex) { Diag($"OnChatReceived failed: {ex.Message}"); }
    }

    private bool IsMutedObject(ChatEventArgs e)
    {
        try
        {
            return _ctx.Client.Self.MuteList.Values.Any(m =>
                (m.Type == MuteType.Resident && m.ID == e.OwnerID) ||
                (m.Type == MuteType.Object && m.ID == e.SourceID) ||
                (m.Type == MuteType.ByName && m.Name == e.FromName));
        }
        catch { return false; }
    }

    // ── Outgoing nearby chat ────────────────────────────────────────────────

    private void OnChatSent(object? sender, Radegast.ChatSentEventArgs e)
    {
        if (!_enabled) { Diag("ChatSent ignored (plugin disabled)"); return; }
        try
        {
            Diag($"ChatSent ch={e.Channel} type={e.Type} msg='{Trunc(e.Message)}'");
            if (e.Channel != 0) return; // Firestorm's daily files hold nearby (channel 0) chat only.
            var from = GetAvatarName();
            if (string.IsNullOrWhiteSpace(from)) { Diag("ChatSent skipped: no avatar name"); return; }
            var writer = GetWriter();
            if (writer == null) { Diag("ChatSent skipped: no Firestorm writer (dir unresolved)"); return; }
            writer.WriteNearby(DateTime.Now, FormatNearby(from, e.Message, e.Type));
        }
        catch (Exception ex) { Diag($"OnChatSent failed: {ex.Message}"); }
    }

    /// <summary>Matches the core Nearby tab's DisplayText construction.</summary>
    private static string FormatNearby(string fromName, string message, ChatType type)
    {
        if (IsEmote(message))
            return fromName + message[3..];
        var prefix = type == ChatType.Shout ? " shouts"
                   : type == ChatType.Whisper ? " whispers"
                   : string.Empty;
        return $"{fromName}{prefix}: {message}";
    }

    private static bool IsEmote(string message) =>
        message.StartsWith("/me ", StringComparison.OrdinalIgnoreCase) ||
        message.StartsWith("/me's ", StringComparison.OrdinalIgnoreCase);

    /// <summary>IM display text, matching the core IM tab's ParseMessagePose construction.</summary>
    private static string FormatIm(string fromName, string message) =>
        IsEmote(message) ? fromName + message[3..] : $"{fromName}: {message}";

    // ── Incoming IMs ────────────────────────────────────────────────────────

    private void OnIMReceived(object? sender, InstantMessageEventArgs e)
    {
        if (!_enabled) return;
        try
        {
            var im = e.IM;
            switch (im.Dialog)
            {
                case InstantMessageDialog.MessageFromAgent:
                    if (im.FromAgentName == "Second Life" || im.FromAgentID == UUID.Zero)
                        return; // system notice — the core shows it as a notification, not a session line
                    if (im.GroupIM || _ctx.Instance.Groups.ContainsKey(im.IMSessionID))
                    {
                        WriteGroupIm(im);
                    }
                    else if (im.BinaryBucket.Length > 1)
                    {
                        // ad-hoc conference — Firestorm has no separate layout for it; skipped
                    }
                    else
                    {
                        WritePersonalIm(im);
                    }
                    break;

                case InstantMessageDialog.SessionSend:
                    if (_ctx.Instance.Groups.ContainsKey(im.IMSessionID))
                        WriteGroupIm(im);
                    // anything else here is a conference session — skipped (see above)
                    break;

                case InstantMessageDialog.BusyAutoResponse:
                    WritePersonalIm(im);
                    break;

                    // All other dialog types are not conversation lines.
            }
        }
        catch { }
    }

    private void WritePersonalIm(InstantMessage im)
    {
        var fromName = _ctx.Instance.Names.Get(im.FromAgentID, im.FromAgentName);
        lock (_gate)
            _partnerNames[im.FromAgentID] = fromName;
        GetWriter()?.WriteSession(DateTime.Now, FormatIm(fromName, im.Message), fromName, isGroup: false);
    }

    private void WriteGroupIm(InstantMessage im)
    {
        var groupName = Utils.BytesToString(im.BinaryBucket);
        if (string.IsNullOrEmpty(groupName) &&
            _ctx.Instance.Groups.TryGetValue(im.IMSessionID, out var grp))
            groupName = grp.Name;
        if (string.IsNullOrEmpty(groupName))
            groupName = "Group Chat";

        lock (_gate)
            _knownGroups[im.IMSessionID] = groupName;
        var fromName = _ctx.Instance.Names.Get(im.FromAgentID, im.FromAgentName);
        GetWriter()?.WriteSession(DateTime.Now, FormatIm(fromName, im.Message), groupName, isGroup: true);
    }

    // ── Outgoing IMs ────────────────────────────────────────────────────────

    private void OnInstantMessageSent(object? sender, Radegast.InstantMessageSentEventArgs e)
    {
        if (!_enabled) { Diag("InstantMessageSent ignored (plugin disabled)"); return; }
        try
        {
            var from = !string.IsNullOrWhiteSpace(e.FromName) ? e.FromName : GetAvatarName();
            Diag($"InstantMessageSent session={e.SessionID} target={e.TargetID} from='{from}' msg='{Trunc(e.Message)}'");
            if (string.IsNullOrWhiteSpace(from)) { Diag("IMSent skipped: no sender name"); return; }

            string? label = null;
            var isGroup = false;
            if (_ctx.Instance.Groups.TryGetValue(e.SessionID, out var bySession))
            {
                label = bySession.Name;
                isGroup = true;
            }
            else if (_ctx.Instance.Groups.TryGetValue(e.TargetID, out var byTarget))
            {
                label = byTarget.Name;
                isGroup = true;
            }

            if (label == null)
            {
                lock (_gate)
                {
                    if (_knownGroups.TryGetValue(e.SessionID, out var knownGroup))
                    {
                        label = knownGroup;
                        isGroup = true;
                    }
                }
            }

            if (label == null)
            {
                var selfId = _ctx.Client.Self.AgentID;
                if (e.SessionID == (selfId ^ e.TargetID))
                {
                    label = ResolvePartnerName(e.TargetID);
                    if (string.IsNullOrWhiteSpace(label))
                    {
                        // Name cache cold and partner not in sim: resolve
                        // asynchronously instead of dropping the line.
                        Diag($"IMSent deferring (partner name unresolved): target={e.TargetID} msg='{Trunc(e.Message)}'");
                        _ = WriteOutgoingPersonalWhenNamedAsync(e);
                        return;
                    }
                    isGroup = false;
                }
                else
                {
                    Diag($"IMSent skipped: unknown session {e.SessionID} target {e.TargetID} (conference, or group not in Groups dict/learned sessions)");
                    return;
                }
            }

            var writer = GetWriter();
            if (writer == null) { Diag("IMSent skipped: no Firestorm writer (dir unresolved)"); return; }
            Diag($"IMSent writing label='{label}' group={isGroup}");
            writer.WriteSession(e.Timestamp, FormatIm(from, e.Message), label, isGroup);
        }
        catch (Exception ex) { Diag($"OnInstantMessageSent failed: {ex.Message}"); }
    }

    private async Task WriteOutgoingPersonalWhenNamedAsync(Radegast.InstantMessageSentEventArgs e)
    {
        try
        {
            string? name = null;
            for (var attempt = 0; attempt < 6 && string.IsNullOrWhiteSpace(name); attempt++)
            {
                var resolved = await _ctx.Instance.Names.GetAsync(e.TargetID).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(resolved) &&
                    resolved != Radegast.RadegastInstance.INCOMPLETE_NAME)
                    name = resolved;
                else
                    name = ResolvePartnerName(e.TargetID);
            }

            if (string.IsNullOrWhiteSpace(name))
            {
                Diag($"IMSent dropped after name retries: target={e.TargetID}");
                return;
            }

            lock (_gate) _partnerNames[e.TargetID] = name;
            var from = !string.IsNullOrWhiteSpace(e.FromName) ? e.FromName : GetAvatarName();
            if (string.IsNullOrWhiteSpace(from)) return;
            Diag($"IMSent deferred write resolved label='{name}'");
            GetWriter()?.WriteSession(e.Timestamp, FormatIm(from, e.Message), name, isGroup: false);
        }
        catch (Exception ex) { Diag($"deferred IMSent failed: {ex.Message}"); }
    }

    private string? ResolvePartnerName(UUID id)
    {
        lock (_gate)
        {
            if (_partnerNames.TryGetValue(id, out var known) && !string.IsNullOrWhiteSpace(known))
                return known;
        }

        string? name = null;
        try { name = _ctx.Instance.Names.Get(id, string.Empty); } catch { }
        if (string.IsNullOrWhiteSpace(name))
        {
            try
            {
                var sim = _ctx.Client.Network?.CurrentSim;
                if (sim != null)
                {
                    foreach (var av in sim.ObjectsAvatars.Values)
                    {
                        if (av?.ID == id && !string.IsNullOrWhiteSpace(av.Name))
                        {
                            name = av.Name;
                            break;
                        }
                    }
                }
            }
            catch { }
        }

        if (!string.IsNullOrWhiteSpace(name))
        {
            lock (_gate) _partnerNames[id] = name;
        }
        return name;
    }

    // ── Startup import ──────────────────────────────────────────────────────

    private void OnConnected(object? sender, EventArgs e) => TryStartupImport();

    private void TryStartupImport()
    {
        if (!_importOnStartup) return;
        var avatarName = GetAvatarName();
        if (string.IsNullOrWhiteSpace(avatarName)) return;

        lock (_gate)
        {
            if (!_importedFor.Add(avatarName)) return;
        }

        _ = Task.Run(() => RunImport(avatarName, reportToChat: true));
    }

    private void RunImport(string? avatarName, bool reportToChat)
    {
        try
        {
            avatarName ??= GetAvatarName();
            if (string.IsNullOrWhiteSpace(avatarName)) return;

            var accountDir = ResolveAccountDirFor(avatarName);
            if (accountDir == null) return;

            FirestormChatLogImporter.ImportResult result;
            lock (_gate)
            {
                result = FirestormChatLogImporter.Import(
                    accountDir, VelesChatLogBaseDir(), avatarName);
            }

            var message = $"[FirestormChatLog] Imported {result.MessagesAdded} new line(s) " +
                          $"from {result.FilesRead} Firestorm file(s) across {result.Sessions} session(s).";
            if (reportToChat)
            {
                try { _ctx.LogToChat(message); } catch { }
            }
            SetStatus(message);
        }
        catch (Exception ex)
        {
            try { _ctx.LogToChat($"[FirestormChatLog] Import failed: {ex.Message}"); } catch { }
        }
    }

    // ── Command ─────────────────────────────────────────────────────────────

    private void OnCommand(string[] args, Action<string> writeLine)
    {
        var sub = args.Length > 0 ? args[0] : string.Empty;
        if (string.Equals(sub, "import", StringComparison.OrdinalIgnoreCase))
        {
            var avatarName = GetAvatarName();
            if (string.IsNullOrWhiteSpace(avatarName))
            {
                writeLine("Not logged in yet — import runs automatically on connect.");
                return;
            }
            writeLine("Importing Firestorm history…");
            _ = Task.Run(() =>
            {
                RunImport(avatarName, reportToChat: true);
                writeLine("Import finished (see chat panel for counts).");
            });
            return;
        }

        var avatar = GetAvatarName();
        var root = ResolveRoot(avatar);
        writeLine($"Enabled: {_enabled}");
        writeLine($"Firestorm log directory: {root ?? "(not found — set it in Preferences > Firestorm Chat Log)"}");
        if (root != null && !string.IsNullOrWhiteSpace(avatar))
            writeLine($"Account folder: {ResolveAccountDirFor(avatar)}");
        writeLine($"Veles chat log directory: {VelesChatLogBaseDir()}");
        writeLine($"Usage: {CommandName} import");
    }

    // ── Resolution helpers ──────────────────────────────────────────────────

    private string GetAvatarName()
    {
        try
        {
            var name = _ctx.Client.Self?.Name;
            if (!string.IsNullOrWhiteSpace(name)) return name;
        }
        catch { }
        return string.Empty;
    }

    private string GetHomeDir() =>
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private string? ResolveRoot(string? avatarName) =>
        FirestormLogLocator.ResolveRoot(_dirOverride, GetHomeDir(), avatarName);

    private string? ResolveAccountDirFor(string avatarName)
    {
        var root = ResolveRoot(avatarName);
        return root == null ? null : FirestormLogLocator.ResolveAccountDir(root, avatarName);
    }

    /// <summary>
    /// Where the core logger reads/writes: honors the user's chat_log_dir
    /// preference (re-read each time, so changing it in Preferences takes
    /// effect on the next import without a restart).
    /// </summary>
    private static string VelesChatLogBaseDir() => FirestormLogLocator.ResolveVelesBaseDir(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RadegastVeles"));

    private FirestormLogWriter? GetWriter()
    {
        var avatarName = GetAvatarName();
        if (string.IsNullOrWhiteSpace(avatarName)) return null;
        var accountDir = ResolveAccountDirFor(avatarName);
        if (accountDir == null) return null;

        var key = accountDir + "|" + _dirOverride;
        lock (_gate)
        {
            if (_writer == null || _writerKey != key)
            {
                _writer = new FirestormLogWriter(accountDir);
                _writerKey = key;
            }
            return _writer;
        }
    }

    // ── Preferences tab ─────────────────────────────────────────────────────

    private Control BuildPreferenceTab()
    {
        _enabledBox = new CheckBox { Content = "Mirror chat/IM logs to Firestorm directory", IsChecked = _enabled };
        _importBox = new CheckBox { Content = "Import Firestorm history into Veles on startup", IsChecked = _importOnStartup };

        _dirBox = new TextBox
        {
            Text = _dirOverride,
            PlaceholderText = "Auto-detect from Firestorm settings when blank",
        };

        var browseButton = new Button { Content = "Browse…" };
        browseButton.Click += async (_, _) =>
        {
            try
            {
                var top = _ctx.MainTopLevel;
                if (top == null) return;
                var folders = await top.StorageProvider.OpenFolderPickerAsync(
                    new FolderPickerOpenOptions { Title = "Select Firestorm chat log directory", AllowMultiple = false });
                if (folders is [var folder] && _dirBox != null)
                    _dirBox.Text = folder.Path.LocalPath;
            }
            catch { }
        };

        var importButton = new Button { Content = "Import Firestorm history now" };
        importButton.Click += (_, _) =>
        {
            var avatarName = GetAvatarName();
            if (string.IsNullOrWhiteSpace(avatarName))
            {
                SetStatus("Not logged in yet — import runs on connect, or use the fslogs import command after login.");
                return;
            }
            SetStatus("Importing…");
            _ = Task.Run(() => RunImport(avatarName, reportToChat: true));
        };

        _statusText = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        UpdateStatusText();

        var dirRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        dirRow.Children.Add(_dirBox);
        dirRow.Children.Add(browseButton);
        Grid.SetColumn(browseButton, 1);

        var panel = new StackPanel { Margin = new Avalonia.Thickness(12), Spacing = 8 };
        panel.Children.Add(new TextBlock
        {
            Text = "Firestorm Chat Log",
            FontWeight = Avalonia.Media.FontWeight.SemiBold,
            FontSize = 14,
        });
        panel.Children.Add(_enabledBox);
        panel.Children.Add(_importBox);
        panel.Children.Add(new TextBlock
        {
            Text = "Firestorm chat log directory (blank = auto-detect from Firestorm's InstantMessageLogPath)",
        });
        panel.Children.Add(dirRow);
        panel.Children.Add(importButton);
        panel.Children.Add(_statusText);
        panel.Children.Add(new TextBlock
        {
            Text = "Nearby chat and IMs are mirrored to Firestorm's daily/monthly log files. " +
                   "Veles' own logging stays in charge of its files; the startup import merges " +
                   "Firestorm history into them (idempotent). Conference IMs are not mirrored.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        });
        return panel;
    }

    private void ApplyPreferenceTab()
    {
        if (_enabledBox != null)
        {
            _enabled = _enabledBox.IsChecked == true;
            _ctx.SetSetting("enabled", _enabled ? "true" : "false");
        }
        if (_importBox != null)
        {
            _importOnStartup = _importBox.IsChecked == true;
            _ctx.SetSetting("import_on_startup", _importOnStartup ? "true" : "false");
        }
        if (_dirBox != null)
        {
            _dirOverride = _dirBox.Text?.Trim() ?? string.Empty;
            _ctx.SetSetting("dir", _dirOverride);
        }

        lock (_gate)
        {
            _writer = null;
            _writerKey = null;
        }
        UpdateStatusText();
    }

    private void UpdateStatusText()
    {
        var avatar = GetAvatarName();
        var root = ResolveRoot(string.IsNullOrWhiteSpace(avatar) ? null : avatar);
        var accountDir = (!string.IsNullOrWhiteSpace(avatar) && root != null)
            ? FirestormLogLocator.ResolveAccountDir(root, avatar)
            : null;
        SetStatus(root == null
            ? "Firestorm log directory: not found (auto-detection found no InstantMessageLogPath)."
            : $"Firestorm log directory: {root}" +
              (accountDir != null ? $"\nAccount folder: {accountDir}" : string.Empty));
    }

    private void SetStatus(string text)
    {
        var target = _statusText;
        if (target == null) return;
        var post = () => { target.Text = text; };
        if (Dispatcher.UIThread.CheckAccess())
            post();
        else
            Dispatcher.UIThread.Post(post);
    }
}
