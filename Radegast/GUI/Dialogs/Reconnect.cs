/**
 * Radegast Metaverse Client
 * Copyright(c) 2009-2014, Radegast Development Team
 * Copyright(c) 2016-2025, Sjofn, LLC
 * All rights reserved.
 *  
 * Radegast is free software: you can redistribute it and/or modify
 * it under the terms of the GNU Lesser General Public License as published
 * by the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 * 
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.See the
 * GNU General Public License for more details.
 * 
 * You should have received a copy of the GNU Lesser General Public License
 * along with this program.If not, see<https://www.gnu.org/licenses/>.
 */

using System;
using LibreMetaverse.StructuredData;

namespace Radegast
{
    public partial class frmReconnect : RadegastForm
    {
        private int reconnectTime;
        private int reconnectDelay;
        private bool reconnectAttempted;
        
        public int ReconnectTime
        {
            get => reconnectTime;
            set
            {
                reconnectTime = value;
                tmrReconnect.Enabled = true;
            }
        }

        public frmReconnect(RadegastInstanceForms instance, int time) : base(instance)
        {
            InitializeComponent();
            Disposed += frmReconnect_Disposed;
            reconnectDelay = time;
            ReconnectTime = time;
            lblAutoReconnect.Text = $"Auto reconnect in {reconnectTime} seconds.";

            GUI.GuiHelpers.ApplyGuiFixes(this);
        }

        private void frmReconnect_Disposed(object sender, EventArgs e)
        {
        }

        private void tmrReconnect_Tick(object sender, EventArgs e)
        {
            if (reconnectAttempted) return;

            reconnectTime--;
            if (reconnectTime > 0)
            {
                lblAutoReconnect.Text = $"Auto reconnect in {reconnectTime} seconds.";
                return;
            }

            // Reached zero: never display a negative value. The old code formatted
            // --reconnectTime before the <= 0 check and threw/skipped Close() when
            // Instance.Reconnect() raised, leaving the timer enabled to count
            // -1, -2, ... ("counts up") with no login ever restarting.
            lblAutoReconnect.Text = "Auto reconnect in 0 seconds.";
            AttemptReconnect();
        }

        private void AttemptReconnect()
        {
            if (reconnectAttempted) return;
            reconnectAttempted = true;
            tmrReconnect.Stop();

            try
            {
                Instance.Reconnect();
            }
            catch (Exception)
            {
                // Normally a failed login is reported asynchronously and MainForm
                // starts a fresh countdown dialog. But if Reconnect() throws before
                // a login attempt even starts, no LoginStatus event will ever arrive
                // to restart the countdown, so restart it here from the full delay
                // (and re-arm the guard) instead of closing with no retry pending.
                reconnectAttempted = false;
                reconnectTime = reconnectDelay;
                lblAutoReconnect.Text = $"Auto reconnect in {reconnectTime} seconds.";
                tmrReconnect.Start();
                return;
            }

            Close();
        }

        private void btnReconnectNow_Click(object sender, EventArgs e)
        {
            AttemptReconnect();
        }

        private void btnDisable_Click(object sender, EventArgs e)
        {
            Instance.GlobalSettings["auto_reconnect"] = OSD.FromBoolean(false);
            Instance.MainForm.InAutoReconnect = false;
            Close();
        }

        private void btnCancel_Click(object sender, EventArgs e)
        {
            Instance.MainForm.InAutoReconnect = false;
            Close();
        }
    }
}
