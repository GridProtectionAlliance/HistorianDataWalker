//******************************************************************************************************
//  HistorianDataWalker.cs - Gbtc
//
//  Copyright © 2017, Grid Protection Alliance.  All Rights Reserved.
//
//  Licensed to the Grid Protection Alliance (GPA) under one or more contributor license agreements. See
//  the NOTICE file distributed with this work for additional information regarding copyright ownership.
//  The GPA licenses this file to you under the MIT License (MIT), the "License"; you may not use this
//  file except in compliance with the License. You may obtain a copy of the License at:
//
//      http://opensource.org/licenses/MIT
//
//  Unless agreed to in writing, the subject software distributed under the License is distributed on an
//  "AS-IS" BASIS, WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. Refer to the
//  License for the specific language governing permissions and limitations.
//
//  Code Modification History:
//  ----------------------------------------------------------------------------------------------------
//  04/20/2017 - J. Ritchie Carroll
//       Generated original version of source code.
//
//******************************************************************************************************

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using GSF;
using GSF.Collections;
using GSF.ComponentModel;
using GSF.Diagnostics;
using GSF.IO;
using GSF.TimeSeries;
using GSF.TimeSeries.Adapters;
using GSF.Windows.Forms;
using HistorianDataWalker.HistorianAPI;
using HistorianDataWalker.HistorianAPI.Metadata;

namespace HistorianDataWalker
{
    /// <summary>
    /// Defines the main form for the Historian Data Walker application.
    /// </summary>
    public partial class HistorianDataWalker : Form
    {
        #region [ Members ]

        // Fields
        private readonly LogPublisher m_log;
        private Settings m_settings;
        private bool m_formClosing;

        #endregion

        #region [ Constructors ]

        /// <summary>
        /// Creates a new <see cref="HistorianDataWalker"/>.
        /// </summary>
        public HistorianDataWalker()
        {
            InitializeComponent();

            // Create a new log publisher instance
            m_log = Logger.CreatePublisher(typeof(HistorianDataWalker), MessageClass.Application);
        }

        #endregion

        #region [ Methods ]

        // Form Event Handlers

        private void HistorianDataWalker_Load(object sender, EventArgs e)
        {
            try
            {
                // Load current settings registering a symbolic reference to this form instance for use by default value expressions
                m_settings = new Settings(new Dictionary<string, object> {{ "Form", this }}.RegisterSymbols());

                // Restore last window size/location
                this.RestoreLayout();
            }
            catch (Exception ex)
            {
                m_log.Publish(MessageLevel.Error, "FormLoad", "Failed while loading settings", exception: ex);
            }
        }

        private void HistorianDataWalker_FormClosing(object sender, FormClosingEventArgs e)
        {
            try
            {
                m_formClosing = true;

                // Save current window size/location
                this.SaveLayout();

                // Save any updates to current screen values
                m_settings.Save();
            }
            catch (Exception ex)
            {
                m_log.Publish(MessageLevel.Error, "FormClosing", "Failed while saving settings", exception: ex);
            }
        }

        private void buttonGo_Click(object sender, EventArgs e)
        {
            SetGoButtonEnabledState(false);
            ClearUpdateMessages();
            UpdateProgressBar(0);
            SetProgressBarMaximum(100);

            // Kick off a thread to start archive read
            new Thread(ReadArchive) { IsBackground = true }.Start();
        }

        // Form Element Accessors -- these functions allow access to form elements from non-UI threads

        private void FormElementChanged(object sender, EventArgs e)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action<object, EventArgs>(FormElementChanged), sender, e);
            }
            else
            {
                if (Visible)
                    m_settings?.UpdateProperties();
            }
        }

        private void ShowUpdateMessage(string message)
        {
            if (m_formClosing)
                return;

            if (InvokeRequired)
            {
                BeginInvoke(new Action<string>(ShowUpdateMessage), message);
            }
            else
            {
                StringBuilder outputText = new StringBuilder();

                outputText.AppendLine(message);
                outputText.AppendLine();

                lock (textBoxMessageOutput)
                    textBoxMessageOutput.AppendText(outputText.ToString());

                m_log.Publish(MessageLevel.Info, "StatusMessage", message);
            }
        }

        private void ClearUpdateMessages()
        {
            if (m_formClosing)
                return;

            if (InvokeRequired)
            {
                BeginInvoke(new Action(ClearUpdateMessages));
            }
            else
            {
                lock (textBoxMessageOutput)
                    textBoxMessageOutput.Text = "";
            }
        }

        private void SetGoButtonEnabledState(bool enabled)
        {
            if (m_formClosing)
                return;

            if (InvokeRequired)
                BeginInvoke(new Action<bool>(SetGoButtonEnabledState), enabled);
            else
                buttonGo.Enabled = enabled;
        }

        private void UpdateProgressBar(int value)
        {
            if (m_formClosing)
                return;

            if (InvokeRequired)
            {
                BeginInvoke(new Action<int>(UpdateProgressBar), value);
            }
            else
            {
                if (value < progressBar.Minimum)
                    value = progressBar.Minimum;

                if (value > progressBar.Maximum)
                    progressBar.Maximum = value;

                progressBar.Value = value;
            }
        }

        private void SetProgressBarMaximum(int maximum)
        {
            if (m_formClosing)
                return;

            if (InvokeRequired)
                BeginInvoke(new Action<int>(SetProgressBarMaximum), maximum);
            else
                progressBar.Maximum = maximum;
        }

        // Internal Functions

        private class Counter
        {
            public ulong Count { get; set; }
        }

        private void ReadArchive(object state)
        {
            try
            {
                double timeRange = (m_settings.EndTime - m_settings.StartTime).TotalSeconds;
                long receivedPoints = 0;
                Ticks operationTime;
                Ticks operationStartTime;
                DataPoint point = new DataPoint();
                Dictionary<Tuple<string, DateTime>, Counter> countLookup = new Dictionary<Tuple<string, DateTime>, Counter>();

                // Load historian meta-data
                ShowUpdateMessage(">>> Loading source connection metadata...");

                operationStartTime = DateTime.UtcNow.Ticks;
                List<MetadataRecord> metadata = MetadataRecord.Query(m_settings.HostAddress, m_settings.MetadataPort, m_settings.MetadataTimeout);
                List<ulong> pointIDList = metadata.Select(record => record.PointID).ToList();
                Dictionary<ulong, string> deviceLookup = metadata.ToDictionary(record => record.PointID, record => record.DeviceName);
                operationTime = DateTime.UtcNow.Ticks - operationStartTime;

                ShowUpdateMessage("*** Metadata Load Complete ***");
                ShowUpdateMessage($"Total metadata load time {operationTime.ToElapsedTimeString(3)}...");

                Counter CreateCounter(ulong pointID, DateTime date)
                {
                    string device = deviceLookup[pointID];
                    Tuple<string, DateTime> key = Tuple.Create(device, date);
                    return countLookup.GetOrAdd(key, new Counter());
                }

                ShowUpdateMessage(">>> Starting archive read...");

                // Start historian data read
                operationStartTime = DateTime.UtcNow.Ticks;

                using (SnapDBClient historianClient = new SnapDBClient(m_settings.HostAddress, m_settings.DataPort, m_settings.InstanceName, m_settings.StartTime, m_settings.EndTime, m_settings.FrameRate, pointIDList))
                {
                    Dictionary<ulong, Counter> counterLookup = null;
                    ulong nextDate = 0Lu;

                    while (!m_formClosing)
                    {
                        // Scan to next record
                        if (!historianClient.ReadNext(point))
                            break;

                        if (point.Timestamp >= nextDate)
                        {
                            DateTime timestamp = new DateTime((long)point.Timestamp);
                            DateTime date = timestamp.Date;
                            nextDate = (ulong)date.AddDays(1.0D).Ticks;
                            counterLookup = pointIDList.ToDictionary(pointID => pointID, pointID => CreateCounter(pointID, date));
                        }

                        if (++receivedPoints % m_settings.MessageInterval == 0)
                        {
                            ShowUpdateMessage($"{Environment.NewLine}{receivedPoints:N0} points read so far averaging {receivedPoints / (DateTime.UtcNow.Ticks - operationStartTime).ToSeconds():N0} points per second.");
                            UpdateProgressBar((int)((1.0D - new Ticks(m_settings.EndTime.Ticks - (long)point.Timestamp).ToSeconds() / timeRange) * 100.0D));
                        }

                        counterLookup[point.PointID].Count++;
                    }

                    operationTime = DateTime.UtcNow.Ticks - operationStartTime;

                    if (m_formClosing)
                    {
                        ShowUpdateMessage("*** Historian Read Canceled ***");
                        UpdateProgressBar(0);
                    }
                    else
                    {
                        DumpCSV(countLookup);
                        ShowUpdateMessage("*** Historian Read Complete ***");
                        UpdateProgressBar(100);
                    }

                    // Show some operational statistics
                    string overallSummary =
                        $"Total processing time {operationTime.ToElapsedTimeString(3)} at {receivedPoints / operationTime.ToSeconds():N0} points per second.{Environment.NewLine}" +
                        $"{Environment.NewLine}" +
                        $"          Time-span covered: {timeRange:N0} seconds: {Ticks.FromSeconds(timeRange).ToElapsedTimeString(2)}{Environment.NewLine}" +
                        $"            Received points: {receivedPoints:N0}{Environment.NewLine}";

                    ShowUpdateMessage(overallSummary);
                }
            }
            catch (Exception ex)
            {
                ShowUpdateMessage($"!!! Failure during historian read: {ex.Message}");
                m_log.Publish(MessageLevel.Error, "HistorianDataRead", "Failed while reading data from the historian", exception: ex);
            }
            finally
            {
                SetGoButtonEnabledState(true);
            }
        }

        private void DumpCSV(Dictionary<Tuple<string, DateTime>, Counter> countLookup)
        {
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string csvFile = Path.Combine(userProfile, "Desktop", "dump.csv");

            List<string> devices = countLookup.Keys
                .Select(key => key.Item1)
                .Distinct()
                .OrderBy(index => index)
                .ToList();

            List<DateTime> dates = countLookup.Keys
                .Select(key => key.Item2)
                .Distinct()
                .OrderBy(date => date)
                .ToList();

            string header = string.Join(",", devices);

            using (StreamWriter writer = File.CreateText(csvFile))
            {
                writer.WriteLine($"Date,{header}");

                foreach (DateTime date in dates)
                {
                    IEnumerable<ulong> counts = devices
                        .Select(device => Tuple.Create(device, date))
                        .Select(key => countLookup[key].Count);

                    string line = string.Join(",", counts);
                    writer.WriteLine($"{date:yyyy-MM-dd},{line}");
                }
            }
        }

        #endregion

        #region [ Static ]

        // Static Constructor
        static HistorianDataWalker()
        {
            // Set default logging path
            Logger.FileWriter.SetPath(FilePath.GetAbsolutePath(""), VerboseLevel.Ultra);
        }

        #endregion
    }
}