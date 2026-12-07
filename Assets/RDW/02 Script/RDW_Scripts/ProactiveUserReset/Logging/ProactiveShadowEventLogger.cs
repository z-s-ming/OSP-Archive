using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

/// <summary>
/// Records proactive intents that pass the same dispatch eligibility checks as an
/// active run while execution is explicitly suppressed by shadow mode.
/// This logger never changes user state or cooldown state.
/// </summary>
public static class ProactiveShadowEventLogger
{
    private const string FILE_NAME = "proactive_shadow_event.csv";
    private const string HEADER =
        "Date,Timestamp,runId,episodeObjectId,episodeSeed,frame,simTime,eventType," +
        "originTriggerId,originCandidateId,decisionId,selectedUserId,otherUserId," +
        "pairMinUserId,pairMaxUserId,judgeMode,selectionMode,horizonSeconds," +
        "executionSuppressed,dispatchEligible";

    private static string logFilePath = string.Empty;
    private sealed class PendingShadowEvent
    {
        public ProactiveResetFrameContext Context;
        public ProactiveResetIntent Intent;
        public float StartTime;
        public bool Completed;
    }

    private static readonly List<PendingShadowEvent> pendingEvents = new List<PendingShadowEvent>();
    private static readonly HashSet<string> emittedEventKeys = new HashSet<string>();

    public static void ResetSession(string terminalEventType = "HORIZON_CENSORED_EPISODE_END")
    {
        if (pendingEvents.Count > 0)
        {
            for (int i = 0; i < pendingEvents.Count; i++)
            {
                PendingShadowEvent pending = pendingEvents[i];
                if (pending == null || pending.Completed)
                    continue;

                AppendOutcomeRow(pending, terminalEventType);
            }
        }

        pendingEvents.Clear();
        emittedEventKeys.Clear();
        logFilePath = string.Empty;
    }

    public static void LogWouldDispatch(
        ProactiveResetFrameContext context,
        ProactiveResetIntent intent)
    {
        if (!ShouldLoggingBeEnabled() || context == null || !context.SuppressExecution)
            return;

        EnsureLogFile();
        if (string.IsNullOrEmpty(logFilePath))
            return;

        RedirectedUnit[] units = context.Units;
        if (units == null || intent.SelectedUserId < 0 || intent.SelectedUserId >= units.Length ||
            intent.OtherUserId < 0 || intent.OtherUserId >= units.Length)
        {
            return;
        }

        RedirectedUnit selectedUnit = units[intent.SelectedUserId];
        RedirectedUnit otherUnit = units[intent.OtherUserId];
        if (selectedUnit == null || otherUnit == null)
            return;

        string eventKey = BuildEventKey(intent);
        if (!emittedEventKeys.Add(eventKey))
            return;

        int pairMinUserId = Mathf.Min(intent.SelectedUserId, intent.OtherUserId);
        int pairMaxUserId = Mathf.Max(intent.SelectedUserId, intent.OtherUserId);
        int episodeObjectId = selectedUnit.controller != null ? selectedUnit.controller.GetEpisodeID() : -1;
        int episodeSeed = ResolveEpisodeSeed();

        StringBuilder sb = new StringBuilder();
        sb.Append(DateTime.Now.ToString("yyyyMMddHHmmss.fff", CultureInfo.InvariantCulture)).Append(',');
        sb.Append(ToInvariant(Time.time)).Append(',');
        sb.Append(SanitizeCsv(ResolveRunId())).Append(',');
        sb.Append(episodeObjectId).Append(',');
        sb.Append(episodeSeed == int.MinValue ? "NA" : episodeSeed.ToString(CultureInfo.InvariantCulture)).Append(',');
        sb.Append(context.FrameIndex).Append(',');
        sb.Append(ToInvariant(context.TimeSeconds)).Append(',');
        sb.Append("WOULD_DISPATCH,");
        sb.Append(intent.OriginTriggerId).Append(',');
        sb.Append(intent.OriginCandidateId).Append(',');
        sb.Append(intent.DecisionId).Append(',');
        sb.Append(intent.SelectedUserId).Append(',');
        sb.Append(intent.OtherUserId).Append(',');
        sb.Append(pairMinUserId).Append(',');
        sb.Append(pairMaxUserId).Append(',');
        sb.Append(SanitizeCsv(context.Settings != null ? context.Settings.judgeMode.ToString() : "UNKNOWN")).Append(',');
        sb.Append(SanitizeCsv(context.Settings != null ? context.Settings.userSelectionMode.ToString() : "UNKNOWN")).Append(',');
        sb.Append(ToInvariant(context.Settings != null ? context.Settings.predictionHorizonSeconds : float.NaN)).Append(',');
        sb.Append(context.SuppressExecution ? 1 : 0).Append(',');
        sb.Append(1);
        sb.AppendLine();

        AppendLineWithHeader(logFilePath, sb.ToString());
        pendingEvents.Add(new PendingShadowEvent
        {
            Context = context,
            Intent = intent,
            StartTime = context.TimeSeconds,
            Completed = false
        });
    }

    /// <summary>
    /// Observes the original controller's regular user-user reset branch.
    /// The caller invokes this only after NeedUserReset returned true; this method
    /// does not call the resetter and does not change reset state.
    /// </summary>
    public static void NotifyOrdinaryUserResetStarted(int resetUserId, int otherUserId)
    {
        if (pendingEvents.Count == 0 || resetUserId < 0 || otherUserId < 0)
            return;

        int pairMinUserId = Mathf.Min(resetUserId, otherUserId);
        int pairMaxUserId = Mathf.Max(resetUserId, otherUserId);
        float now = Time.time;

        for (int i = 0; i < pendingEvents.Count; i++)
        {
            PendingShadowEvent pending = pendingEvents[i];
            if (pending == null || pending.Completed || pending.Context == null)
                continue;

            int eventPairMin = Mathf.Min(pending.Intent.SelectedUserId, pending.Intent.OtherUserId);
            int eventPairMax = Mathf.Max(pending.Intent.SelectedUserId, pending.Intent.OtherUserId);
            float horizon = pending.Context.Settings != null
                ? Mathf.Max(0.0f, pending.Context.Settings.predictionHorizonSeconds)
                : 0.0f;

            if (eventPairMin != pairMinUserId || eventPairMax != pairMaxUserId ||
                now < pending.StartTime || now > pending.StartTime + horizon)
            {
                continue;
            }

            AppendOutcomeRow(pending, "REGULAR_USER_RESET_WITHIN_HORIZON");
            pending.Completed = true;
        }
    }

    /// <summary>
    /// Closes shadow events whose complete follow-up horizon has elapsed.
    /// </summary>
    public static void Tick()
    {
        if (pendingEvents.Count == 0)
            return;

        float now = Time.time;
        for (int i = 0; i < pendingEvents.Count; i++)
        {
            PendingShadowEvent pending = pendingEvents[i];
            if (pending == null || pending.Completed || pending.Context == null)
                continue;

            float horizon = pending.Context.Settings != null
                ? Mathf.Max(0.0f, pending.Context.Settings.predictionHorizonSeconds)
                : 0.0f;
            if (now < pending.StartTime + horizon)
                continue;

            AppendOutcomeRow(pending, "NO_REGULAR_USER_RESET_WITHIN_HORIZON");
            pending.Completed = true;
        }
    }

    private static bool ShouldLoggingBeEnabled()
    {
        RDWSimulationManager manager = RDWSimulationManager.instance;
        return manager != null &&
               manager.simulationSetting != null &&
               manager.simulationSetting.enableProactiveResetPairDistanceLogging &&
               _GCM.GM_DataRecord.instance != null;
    }

    private static void EnsureLogFile()
    {
        if (!string.IsNullOrEmpty(logFilePath))
            return;

        logFilePath = _GCM.GM_DataRecord.instance != null
            ? _GCM.GM_DataRecord.instance.GetRunRawLogPath(FILE_NAME)
            : string.Empty;
    }

    private static string ResolveRunId()
    {
        return _GCM.GM_DataRecord.instance != null
            ? _GCM.GM_DataRecord.instance.GetRunId()
            : string.Empty;
    }

    private static int ResolveEpisodeSeed()
    {
        return _GCM.GlobalCoordinationManager.instance != null
            ? _GCM.GlobalCoordinationManager.instance.CurrentEpisodeSeed
            : int.MinValue;
    }

    private static void AppendLineWithHeader(string filePath, string line)
    {
        if (string.IsNullOrEmpty(filePath) || string.IsNullOrEmpty(line))
            return;

        string directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        bool shouldWriteHeader = !File.Exists(filePath) || new FileInfo(filePath).Length == 0;
        StringBuilder payload = new StringBuilder();
        if (shouldWriteHeader)
            payload.AppendLine(HEADER);
        payload.Append(line);
        File.AppendAllText(filePath, payload.ToString());
    }

    private static void AppendOutcomeRow(PendingShadowEvent pending, string eventType)
    {
        if (pending == null || pending.Context == null ||
            string.IsNullOrEmpty(logFilePath))
        {
            return;
        }

        ProactiveResetFrameContext context = pending.Context;
        ProactiveResetIntent intent = pending.Intent;
        StringBuilder sb = new StringBuilder();
        sb.Append(DateTime.Now.ToString("yyyyMMddHHmmss.fff", CultureInfo.InvariantCulture)).Append(',');
        sb.Append(ToInvariant(Time.time)).Append(',');
        sb.Append(SanitizeCsv(ResolveRunId())).Append(',');
        int episodeObjectId = intent.SelectedUserId >= 0 && context.Units != null &&
                              intent.SelectedUserId < context.Units.Length &&
                              context.Units[intent.SelectedUserId] != null &&
                              context.Units[intent.SelectedUserId].controller != null
            ? context.Units[intent.SelectedUserId].controller.GetEpisodeID()
            : -1;
        sb.Append(episodeObjectId).Append(',');
        int episodeSeed = ResolveEpisodeSeed();
        sb.Append(episodeSeed == int.MinValue ? "NA" : episodeSeed.ToString(CultureInfo.InvariantCulture)).Append(',');
        sb.Append(context.FrameIndex).Append(',');
        sb.Append(ToInvariant(context.TimeSeconds)).Append(',');
        sb.Append(SanitizeCsv(eventType)).Append(',');
        sb.Append(intent.OriginTriggerId).Append(',');
        sb.Append(intent.OriginCandidateId).Append(',');
        sb.Append(intent.DecisionId).Append(',');
        sb.Append(intent.SelectedUserId).Append(',');
        sb.Append(intent.OtherUserId).Append(',');
        sb.Append(Mathf.Min(intent.SelectedUserId, intent.OtherUserId)).Append(',');
        sb.Append(Mathf.Max(intent.SelectedUserId, intent.OtherUserId)).Append(',');
        sb.Append(SanitizeCsv(context.Settings != null ? context.Settings.judgeMode.ToString() : "UNKNOWN")).Append(',');
        sb.Append(SanitizeCsv(context.Settings != null ? context.Settings.userSelectionMode.ToString() : "UNKNOWN")).Append(',');
        sb.Append(ToInvariant(context.Settings != null ? context.Settings.predictionHorizonSeconds : float.NaN)).Append(',');
        sb.Append(context.SuppressExecution ? 1 : 0).Append(',');
        sb.Append(1);
        sb.AppendLine();
        AppendLineWithHeader(logFilePath, sb.ToString());
    }

    private static string BuildEventKey(ProactiveResetIntent intent)
    {
        return string.Format(
            CultureInfo.InvariantCulture,
            "{0}:{1}:{2}",
            intent.OriginTriggerId,
            intent.SelectedUserId,
            intent.OtherUserId);
    }

    private static string ToInvariant(float value)
    {
        return float.IsNaN(value) || float.IsInfinity(value)
            ? "NA"
            : value.ToString("0.######", CultureInfo.InvariantCulture);
    }

    private static string SanitizeCsv(string value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        return value.Replace("\"", "\"\"").Replace(",", ";");
    }
}
