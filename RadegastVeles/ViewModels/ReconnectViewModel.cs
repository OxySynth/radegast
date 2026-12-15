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
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU Lesser General Public License
 * along with this program. If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using Radegast.Veles.Core;

namespace Radegast.Veles.ViewModels;

public partial class ReconnectViewModel : ObservableObject
{
    private readonly RadegastInstanceAvalonia _instance;
    private readonly INetCom _netCom;
    private DispatcherTimer? _countdownTimer;
    private readonly DispatcherTimer _watchdogTimer;

    // TickCount64 of the current attempt's start / last LoginStatus event.
    // A login attempt that produces no LoginStatus at all (e.g. Login() returning
    // early on a cancelled ClientLoggingIn, or throwing before BeginLogin) would
    // otherwise leave IsReconnecting=true forever with both buttons disabled.
    private long _attemptLastStatusTicks;

    private static readonly long AttemptWatchdogMs = 90_000;

    public event EventHandler? ReconnectSucceeded;
    public event EventHandler? ReturnToLoginRequested;

    [ObservableProperty]
    private string _disconnectReason = string.Empty;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private bool _isReconnecting;

    [ObservableProperty]
    private bool _isMfaRequired;

    [ObservableProperty]
    private string _mfaToken = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCountingDown))]
    private int _countdownSeconds;

    public bool IsCountingDown => CountdownSeconds > 0 && !IsReconnecting;

    partial void OnCountdownSecondsChanged(int value) =>
        OnPropertyChanged(nameof(IsCountingDown));

    public ReconnectViewModel(RadegastInstanceAvalonia instance, string disconnectReason)
    {
        _instance = instance;
        _netCom = instance.NetCom;
        DisconnectReason = disconnectReason;
        _netCom.ClientLoginStatus += NetCom_ClientLoginStatus;

        _watchdogTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _watchdogTimer.Tick += OnWatchdogTick;

        if (_instance.GlobalSettings["auto_reconnect"].AsBoolean())
        {
            StartCountdown();
        }
    }

    private void StartCountdown()
    {
        // Stop any previous countdown timer before replacing it: assigning a new
        // DispatcherTimer without stopping the old one leaves the old timer
        // ticking OnCountdownTick as well (double decrement / premature attempt).
        StopCountdown();
        StopWatchdog();
        int seconds = _instance.GlobalSettings["reconnect_time"].Type != OSDType.Unknown
            ? _instance.GlobalSettings["reconnect_time"].AsInteger() : 120;
        CountdownSeconds = seconds;
        StatusText = $"Auto-reconnecting in {CountdownSeconds} seconds…";
        _countdownTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, OnCountdownTick);
    }

    private void OnCountdownTick(object? sender, EventArgs e)
    {
        if (IsReconnecting)
        {
            StopCountdown();
            return;
        }

        CountdownSeconds--;
        if (CountdownSeconds > 0)
        {
            StatusText = $"Auto-reconnecting in {CountdownSeconds} seconds…";
        }
        else
        {
            StopCountdown();
            Reconnect();
        }
    }

    private void StopCountdown()
    {
        _countdownTimer?.Stop();
        _countdownTimer = null;
        CountdownSeconds = 0;
    }

    [RelayCommand]
    private void Reconnect()
    {
        if (IsReconnecting) return;

        StopCountdown();
        if (IsMfaRequired)
        {
            if (string.IsNullOrWhiteSpace(MfaToken))
            {
                StatusText = "Please enter your authenticator code.";
                return;
            }
            _netCom.LoginOptions.MfaToken = MfaToken;
        }
        else
        {
            _netCom.LoginOptions.MfaToken = string.Empty;
        }

        IsReconnecting = true;
        StatusText = "Reconnecting...";
        _attemptLastStatusTicks = Environment.TickCount64;
        _watchdogTimer.Start();
        try
        {
            _netCom.Login();
        }
        catch (Exception ex)
        {
            // Login() normally reports failure via ClientLoginStatus, but it can
            // also throw synchronously (or return early without any event, e.g. a
            // cancelled ClientLoggingIn). Without this, no event ever arrives and
            // IsReconnecting stays true forever.
            Logger.Warn("ReconnectViewModel: login attempt failed to start.", ex);
            StopWatchdog();
            IsReconnecting = false;
            if (_instance.GlobalSettings["auto_reconnect"].AsBoolean() && !IsMfaRequired)
            {
                StartCountdown();
            }
            else
            {
                StatusText = $"Reconnect failed: {ex.Message}";
            }
        }
    }

    private void StopWatchdog()
    {
        _watchdogTimer.Stop();
    }

    private void OnWatchdogTick(object? sender, EventArgs e)
    {
        if (!IsReconnecting)
        {
            StopWatchdog();
            return;
        }

        if (Environment.TickCount64 - _attemptLastStatusTicks < AttemptWatchdogMs) return;

        // The attempt produced no LoginStatus for 90s: it is stuck (Login() threw
        // or returned early, or LibreMetaverse hung mid-login). Abort it and
        // restart the auto-reconnect countdown if that is still enabled.
        StopWatchdog();
        IsReconnecting = false;
        try
        {
            _netCom.CancelLogin();
        }
        catch (Exception ex)
        {
            Logger.Warn("ReconnectViewModel: CancelLogin after watchdog timeout failed.", ex);
        }

        if (_instance.GlobalSettings["auto_reconnect"].AsBoolean())
        {
            StartCountdown();
        }
        else
        {
            StatusText = "Reconnect timed out. Please try again.";
        }
    }

    [RelayCommand]
    private void ReturnToLogin()
    {
        StopCountdown();
        Cleanup();
        ReturnToLoginRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void CancelAutoReconnect()
    {
        StopCountdown();
        StatusText = string.Empty;
        _instance.GlobalSettings["auto_reconnect"] = OSD.FromBoolean(false);
    }

    /// <summary>
    /// Stops the countdown/reconnect attempt and detaches from NetCom, without touching the
    /// auto_reconnect setting. Must be called whenever this window is torn down from outside
    /// (e.g. the owning session logged out) - otherwise the countdown timer keeps running
    /// against a NetCom/GridClient whose session was already disposed, and eventually fires an
    /// untracked Login() call that nothing is listening for (a silent, orphaned duplicate login).
    /// </summary>
    public void Cancel()
    {
        StopCountdown();
        Cleanup();
    }

    private void NetCom_ClientLoginStatus(object? sender, LoginProgressEventArgs e)
    {
        // Any LoginStatus proves the attempt is alive; the watchdog only fires
        // after 90s without one. Terminal statuses below stop the watchdog.
        if (IsReconnecting)
        {
            _attemptLastStatusTicks = Environment.TickCount64;
        }

        // FailReason can still read "mfa_challenge" on later progress events of the token retry,
        // so only a Failed status is an actual challenge.
        if (e.Status == LoginStatus.Failed && e.FailReason == "mfa_challenge")
        {
            StopWatchdog();
            IsMfaRequired = true;
            IsReconnecting = false;
            MfaToken = string.Empty;
            StatusText = "Enter your authenticator code.";
            return;
        }

        // If login failed and auto_reconnect is still on, restart the countdown
        if (e.Status == LoginStatus.Failed && e.FailReason != "tos"
            && _instance.GlobalSettings["auto_reconnect"].AsBoolean())
        {
            IsReconnecting = false;
            StartCountdown();
            return;
        }

        StatusText = e.Status switch
        {
            LoginStatus.Success => "Reconnected!",
            LoginStatus.Failed => $"Reconnect failed: {e.Message}",
            _ => e.Message
        };

        if (e.Status == LoginStatus.Success)
        {
            IsReconnecting = false;
            IsMfaRequired = false;
            Cleanup();
            ReconnectSucceeded?.Invoke(this, EventArgs.Empty);
        }
        else if (e.Status == LoginStatus.Failed)
        {
            StopWatchdog();
            IsReconnecting = false;
        }
    }

    private void Cleanup()
    {
        StopWatchdog();
        _netCom.ClientLoginStatus -= NetCom_ClientLoginStatus;
    }
}
